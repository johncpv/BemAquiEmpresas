using System.Globalization;
using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>"Pediu para sair" ou "Pediu para voltar" marcado no ERP (ATD-06a CA 11): o telefone em E.164 e <c>stop</c> ou <c>resume</c>.</summary>
public sealed record WhatsAppOptOutInput(string? Phone, string? Action);

/// <summary>
/// Resultado da marcação: telefone mascarado, se a marca de saída vale agora, quando mudou, se mudou de fato (repetido não muda) e se o Conecta foi
/// avisado (só com a conexão ativa que assina o aviso).
/// </summary>
public sealed record WhatsAppOptOutView(string Phone, bool OptedOut, DateTimeOffset At, bool Changed, bool ConectaNotified);

/// <summary>A mudança lida pelo Conecta (CA 11): o telefone, <c>stop</c> ou <c>resume</c> e quando. Nada além disso.</summary>
public sealed record IntegrationWhatsAppOptOutChange(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("occurred_at")] DateTimeOffset OccurredAt);

/// <summary>Linha da reconciliação (CA 11): só o id e quando; o telefone é lido um a um.</summary>
public sealed record IntegrationWhatsAppOptOutRef([property: JsonPropertyName("id")] Guid Id, [property: JsonPropertyName("occurred_at")] DateTimeOffset OccurredAt);

/// <summary>
/// Opt-out de WhatsApp que nasce no ERP (ATD-06a CA 11, ATD-07 CA 17 no sentido ERP → Conecta). Marcar "Pediu para sair" (ou, na WPP-01, tirar o opt-in no
/// portal) grava a marca de saída do telefone, cancela o que ainda não saiu e, <b>só com a conexão ativa do Conecta que assina o aviso</b>, grava na mesma
/// transação o aviso assinado <c>whatsapp_opt_out.changed</c> com <c>data = {id, action}</c>, sem telefone, só para o aplicativo do Conecta da própria
/// empresa (<see cref="OutboundWebhookMessage.OwnerAppId"/>). Sem conexão, nada fica em fila: ao reconectar, o Conecta pede a reconciliação. A mudança que
/// veio do Conecta (CA 9) nunca gera o aviso (sem laço). O telefone nunca vai para log, aviso nem auditoria (na auditoria, só o hash).
/// </summary>
public sealed class WhatsAppOptOutService(
    BemAquiDbContext db, ConnectedAppContext app, IConnectedAppAccess access, IOutboundWebhookPublisher publisher, IAuditWriter audit, ITenantContext tenant, TimeProvider clock)
{
    public const string Stop = "stop";
    public const string Resume = "resume";
    public const string MarkedOutText = "Pediu para sair pelo WhatsApp (marcado no ERP)";
    public const string MarkedBackText = "Pediu para voltar pelo WhatsApp (marcado no ERP)";
    public const string ReconcileRef = "erp-opt-outs";

    /// <summary>Marcação feita por alguém no ERP (origem <c>erp</c>).</summary>
    public async Task<Result<WhatsAppOptOutView>> MarkAsync(WhatsAppOptOutInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var phone = WhatsAppRules.E164(input.Phone);
        if (phone is null)
        {
            return Invalid("phone", "Informe o telefone com DDI e DDD, como +5511999998888.");
        }

        var action = (input.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (action is not (Stop or Resume))
        {
            return Invalid("action", "Informe action: stop ou resume.");
        }

        return await ChangeAsync(phone, action == Stop, WhatsAppOptOutSources.Erp, cancellationToken);
    }

    /// <summary>
    /// Muda a marca de saída do telefone (E.164) com a origem do ERP (<c>erp</c> ou <c>portal</c>) e grava tudo. SAIR: marca (ou renova a origem) e
    /// cancela as mensagens que não saíram; VOLTAR: limpa a marca, sem recriar o opt-in (WPP-01 CA 5). Repetido (já fora, ou já de volta) não muda nada
    /// e não avisa.
    /// </summary>
    public async Task<Result<WhatsAppOptOutView>> ChangeAsync(string phone, bool stop, string source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(phone);
        if (!WhatsAppOptOutSources.FromErp(source))
        {
            throw new ArgumentException("Só a mudança que nasce no ERP passa por aqui (a do Conecta é a rota do CA 9).", nameof(source));
        }

        var now = clock.GetUtcNow();
        var row = await db.WhatsAppOptOuts.FirstOrDefaultAsync(o => o.Phone == phone, cancellationToken);
        var changed = false;
        var cancelled = 0;
        if (stop)
        {
            if (row is null)
            {
                row = new WhatsAppOptOut { Phone = phone, OptedOutAt = now, Source = source, UpdatedAt = now };
                db.WhatsAppOptOuts.Add(row);
                changed = true;
            }
            else if (!row.Active)
            {
                row.OptedOutAt = now;
                row.Source = source;
                row.UpdatedAt = now;
                changed = true;
            }

            cancelled = await CancelPendingAsync(db, phone, cancellationToken);
        }
        else if (row is { Active: true })
        {
            row.ResumedAt = now;
            row.ResumeSource = source;
            row.UpdatedAt = now;
            changed = true;
        }

        var notified = false;
        if (changed)
        {
            notified = await NoticeAsync(row!, stop, now, cancellationToken);
        }

        var hash = PhoneHash(phone);
        try
        {
            await audit.RecordEventAsync(AuditEntity, row?.Id.ToString() ?? hash, AuditActions.WhatsAppOptOut, new Dictionary<string, object?>
            {
                ["action"] = stop ? Stop : Resume, ["category"] = "transactional", ["phone"] = hash, ["text"] = stop ? MarkedOutText : MarkedBackText,
                ["source"] = source, ["applied"] = changed, ["cancelled"] = cancelled, ["conecta_notified"] = notified,
            }, cancellationToken);
        }
        catch (DbUpdateException) when (row is not null && db.Entry(row).State == EntityState.Added)
        {
            // Duas marcações simultâneas do mesmo telefone: a outra gravou; esta pede para tentar de novo.
            return Error.Conflict("concurrency_conflict", "O telefone mudou no meio. Tente de novo.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "O telefone mudou no meio. Tente de novo.");
        }

        return new WhatsAppOptOutView(IntegrationData.MaskPhone(phone), row?.Active == true, row?.CurrentAt ?? now, changed, notified);
    }

    /// <summary>
    /// Grava o aviso <c>whatsapp_opt_out.changed</c> (CA 11) só se há conexão ativa do Conecta e a inscrição dela assina o tipo: sem isso, nada (não há
    /// fila). <c>data</c> só com o id da marca e a ação; o dono é o aplicativo do Conecta, então nenhum outro aplicativo recebe.
    /// </summary>
    private async Task<bool> NoticeAsync(WhatsAppOptOut row, bool stop, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var connection = await access.ConectaConnectionAsync(cancellationToken);
        if (connection is not { Active: true })
        {
            return false;
        }

        var type = OutboundWebhookCatalog.WhatsAppOptOutChanged;
        var subscribed = await db.OutboundSubscriptions.AsNoTracking()
            .AnyAsync(s => s.ConnectionId == connection.ConnectionId && s.Status == OutboundSubscriptionStatus.Active && s.Events.Contains(type), cancellationToken);
        if (!subscribed)
        {
            return false;
        }

        await publisher.PublishAsync(new OutboundWebhookMessage(type, row.Id, now, NoticeData(row.Id, stop), connection.AppId), cancellationToken);
        return true;
    }

    /// <summary>O <c>data</c> do aviso: nunca o telefone.</summary>
    public static IReadOnlyDictionary<string, object?> NoticeData(Guid id, bool stop) =>
        new Dictionary<string, object?> { ["id"] = id, ["action"] = stop ? Stop : Resume };

    /// <summary>
    /// Leitura pelo Conecta (CA 11): a mudança vigente do telefone, só se ela nasceu no ERP; a que veio do próprio Conecta, ou id que não existe nesta
    /// empresa, é 404 (o Conecta já sabe do que ele mesmo mandou). Auditada com o telefone em hash.
    /// </summary>
    public async Task<IntegrationWhatsAppOptOutChange?> ReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await CallerIsConectaAsync(cancellationToken) ? await db.WhatsAppOptOuts.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, cancellationToken) : null;
        if (row is null || !WhatsAppOptOutSources.FromErp(row.CurrentSource))
        {
            return null;
        }

        await audit.RecordReadAsync(AuditEntity, row.Id.ToString(), "phone:" + PhoneHash(row.Phone), cancellationToken);
        return new IntegrationWhatsAppOptOutChange(row.Id, row.Phone, row.Active ? Stop : Resume, row.CurrentAt);
    }

    /// <summary>
    /// Reconciliação ao reconectar (CA 11): os opt-outs vigentes que nasceram no ERP, só id e data, paginados (até 100), auditada. O VOLTAR não entra:
    /// o Conecta encerra as linhas <c>erp</c> que não estão aqui.
    /// </summary>
    public async Task<PagedList<IntegrationWhatsAppOptOutRef>> ReconcileAsync(PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var conecta = await CallerIsConectaAsync(cancellationToken);
        var list = await db.WhatsAppOptOuts.AsNoTracking()
            .Where(o => conecta && (o.ResumedAt == null || o.ResumedAt < o.OptedOutAt) && (o.Source == WhatsAppOptOutSources.Erp || o.Source == WhatsAppOptOutSources.Portal))
            .OrderBy(o => o.OptedOutAt).ThenBy(o => o.Id)
            .Select(o => new IntegrationWhatsAppOptOutRef(o.Id, o.OptedOutAt)).ToPagedListAsync(page, cancellationToken);
        await audit.RecordReadAsync(AuditEntity, ReconcileRef, "page:" + list.Page.ToString(CultureInfo.InvariantCulture), cancellationToken);
        return list;
    }

    /// <summary>Só o aplicativo do Conecta desta empresa lê o registro de opt-out; outro aplicativo de primeira parte vê 404 e lista vazia (como nas mensagens).</summary>
    private async Task<bool> CallerIsConectaAsync(CancellationToken cancellationToken) =>
        app.Current?.AppId is { } appId && (await access.ConectaConnectionAsync(cancellationToken))?.AppId == appId;

    /// <summary>Cancela as mensagens que ainda não saíram para o telefone, inclusive o código de verificação pedido antes. Só adiciona ao contexto.</summary>
    public static async Task<int> CancelPendingAsync(BemAquiDbContext db, string phone, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var logs = await db.WhatsAppLogs.Where(l => l.To == phone
            && (l.Status == WhatsAppStatus.Queued || l.Status == WhatsAppStatus.Held || l.Status == WhatsAppStatus.Pending)).ToListAsync(cancellationToken);
        foreach (var log in logs)
        {
            log.Cancel(WhatsAppRules.OptedOutReason);
        }

        return logs.Count;
    }

    private const string AuditEntity = WhatsAppIntegrationService.OptOutEntity;

    private string PhoneHash(string phone) => IntegrationData.TermHash(tenant.Tenant?.Id ?? Guid.Empty, "phone", phone);

    private static Error Invalid(string field, string message) => Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] });
}
