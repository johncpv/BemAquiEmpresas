using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>
/// "Pediu para sair" ou "Pediu para voltar" marcado no ERP (ATD-06a CA 11): o telefone em E.164, <c>stop</c> ou <c>resume</c> e, no <c>resume</c>, o motivo
/// (obrigatório, revisão de segurança E2).
/// </summary>
public sealed record WhatsAppOptOutInput(string? Phone, string? Action, string? Reason = null);

/// <summary>
/// Resultado da marcação: telefone mascarado, se a marca de saída vale agora e a situação do Conecta (<see cref="WhatsAppOptOutConecta"/>). Não diz se o
/// telefone já estava marcado nem desde quando (revisão de segurança E6): a resposta é a mesma para o número novo e para o repetido.
/// </summary>
public sealed record WhatsAppOptOutView(string Phone, bool OptedOut, string Conecta);

/// <summary>Situação do Conecta para as marcas do ERP (E1): recebe o aviso, precisa autorizar de novo (a conexão não assina o tipo) ou não está conectado.</summary>
public static class WhatsAppOptOutConecta
{
    public const string Linked = "linked";
    public const string Reauthorize = "reauthorize";
    public const string NotConnected = "not_connected";
}

/// <summary>A mudança lida pelo Conecta (CA 11): o telefone, <c>stop</c> ou <c>resume</c> e quando. Nada além disso.</summary>
public sealed record IntegrationWhatsAppOptOutChange(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("occurred_at")] DateTimeOffset OccurredAt);

/// <summary>Opt-out vigente na reconciliação (CA 11, revisão C2/E3): o id, o telefone e desde quando. Só o Conecta lê, e a leitura é auditada (hash).</summary>
public sealed record IntegrationWhatsAppOptOutItem(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("occurred_at")] DateTimeOffset OccurredAt);

/// <summary>
/// Página da reconciliação por cursor (E3): <paramref name="NextCursor"/> é o ponto depois do último item (ou o <c>after</c> pedido, se a página veio vazia);
/// <paramref name="HasMore"/> diz se há mais itens depois dele. Sem salto nem repetição quando a lista muda no meio da leitura.
/// </summary>
public sealed record IntegrationWhatsAppOptOutPage(IReadOnlyList<IntegrationWhatsAppOptOutItem> Items, string? NextCursor, bool HasMore);

/// <summary>
/// Opt-out de WhatsApp que nasce no ERP (ATD-06a CA 11, ATD-07 CA 17 no sentido ERP → Conecta). Marcar "Pediu para sair" (ou, na WPP-01, tirar o opt-in no
/// portal) grava a marca de saída do telefone, cancela o que ainda não saiu e, <b>com a conexão do Conecta cuja inscrição assina o aviso</b> (ativa ou
/// retida; a retida é solta pelo publicador quando a conexão volta), grava na mesma transação o aviso assinado <c>whatsapp_opt_out.changed</c> com
/// <c>data = {id, action}</c>, sem telefone, só para o aplicativo do Conecta da própria empresa (<see cref="OutboundWebhookMessage.OwnerAppId"/>). Sem isso,
/// nada fica em fila: o Conecta reconcilia ao conectar, ao reativar, ao mudar as assinaturas e uma vez por dia. A mudança que veio do Conecta (CA 9) nunca
/// gera o aviso (sem laço). O telefone nunca vai para log nem aviso; na auditoria, só o HMAC (<see cref="PhoneAuditHash"/>).
/// </summary>
public sealed class WhatsAppOptOutService(
    BemAquiDbContext db, ConnectedAppContext app, IConnectedAppAccess access, IOutboundWebhookPublisher publisher, IAuditWriter audit, ITenantContext tenant,
    PhoneAuditHash phoneHash, TimeProvider clock)
{
    public const string Stop = "stop";
    public const string Resume = "resume";
    public const string MarkedOutText = "Pediu para sair pelo WhatsApp (marcado no ERP)";
    public const string MarkedBackText = "Pediu para voltar pelo WhatsApp (marcado no ERP)";
    public const string ReconcileRef = "erp-opt-outs";
    public const int MaxLimit = 100;
    public const int ReasonMinLength = 5;
    public const string ByHolderCode = "opt_out_by_holder";
    public const string ByHolderMessage = "Quem pediu para sair pelo WhatsApp volta mandando VOLTAR no WhatsApp.";
    public const string ReasonMessage = "Informe o motivo da volta (ex.: pediu por e-mail em 08/12).";
    public const string InvalidCursorMessage = "Cursor inválido. Use o nextCursor de uma resposta anterior ou leia sem after.";

    /// <summary>
    /// Marcação feita por alguém no ERP (origem <c>erp</c>). O <c>resume</c> exige motivo; o 2FA recente do <c>resume</c> é conferido na rota.
    /// </summary>
    public async Task<Result<WhatsAppOptOutView>> MarkAsync(WhatsAppOptOutInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var phone = WhatsAppRules.E164(input.Phone);
        if (phone is null)
        {
            return Invalid("phone", "Informe o telefone com DDI e DDD, como +5511999998888.");
        }

        var action = NormalizedAction(input.Action);
        if (action is null)
        {
            return Invalid("action", "Informe action: stop ou resume.");
        }

        string? reason = null;
        if (action == Resume)
        {
            if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length < ReasonMinLength)
            {
                return Invalid("reason", ReasonMessage);
            }

            reason = WhatsAppIntegrationService.Sanitize(input.Reason);
        }

        return await ChangeAsync(phone, action == Stop, WhatsAppOptOutSources.Erp, reason, cancellationToken);
    }

    /// <summary><c>stop</c> ou <c>resume</c> (sem diferença de caixa e espaço), ou nulo.</summary>
    public static string? NormalizedAction(string? action) => (action ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        Stop => Stop,
        Resume => Resume,
        _ => null,
    };

    /// <summary>
    /// Muda a marca de saída do telefone (E.164) com a origem do ERP (<c>erp</c> ou <c>portal</c>) e grava tudo. SAIR: marca (ou renova a origem) e
    /// cancela as mensagens que não saíram; VOLTAR: limpa a marca, sem recriar o opt-in (WPP-01 CA 5), e é recusado (422) quando a marca vigente veio do
    /// próprio titular pelo WhatsApp (E2). Repetido (já fora, ou já de volta) não muda nada e não avisa, mas responde igual (E6).
    /// </summary>
    public async Task<Result<WhatsAppOptOutView>> ChangeAsync(string phone, bool stop, string source, string? reason = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(phone);
        if (!WhatsAppOptOutSources.FromErp(source))
        {
            throw new ArgumentException("Só a mudança que nasce no ERP passa por aqui (a do Conecta é a rota do CA 9).", nameof(source));
        }

        var now = clock.GetUtcNow();
        var row = await db.WhatsAppOptOuts.FirstOrDefaultAsync(o => o.Phone == phone, cancellationToken);
        if (!stop && row is { Active: true } && !WhatsAppOptOutSources.FromErp(row.Source))
        {
            return Error.Validation(ByHolderCode, ByHolderMessage, new Dictionary<string, string[]> { ["action"] = [ByHolderMessage] });
        }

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

        var (conecta, connection) = await ConectaAsync(cancellationToken);
        var notified = false;
        if (changed && conecta == WhatsAppOptOutConecta.Linked)
        {
            var type = OutboundWebhookCatalog.WhatsAppOptOutChanged;
            await publisher.PublishAsync(new OutboundWebhookMessage(type, row!.Id, now, NoticeData(row.Id, stop), connection!.AppId), cancellationToken);
            notified = true;
        }

        var hash = PhoneHash(phone);
        try
        {
            var details = new Dictionary<string, object?>
            {
                ["action"] = stop ? Stop : Resume, ["category"] = "transactional", ["phone"] = hash, ["text"] = stop ? MarkedOutText : MarkedBackText,
                ["source"] = source, ["applied"] = changed, ["cancelled"] = cancelled, ["conecta_notified"] = notified,
            };
            if (reason is not null)
            {
                details["reason"] = reason;
            }

            await audit.RecordEventAsync(AuditEntity, row?.Id.ToString() ?? hash, AuditActions.WhatsAppOptOut, details, cancellationToken);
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

        return new WhatsAppOptOutView(IntegrationData.MaskPhone(phone), stop, conecta);
    }

    /// <summary>
    /// Situação do Conecta (E1): sem conexão não revogada, <c>not_connected</c>; com conexão cuja inscrição (ativa ou retida) assina o aviso, <c>linked</c>;
    /// senão (conexão antiga, de antes do aviso), <c>reauthorize</c>. Os tipos são conferidos em memória (poucas inscrições por conexão).
    /// </summary>
    private async Task<(string Status, ConectaConnectionInfo? Connection)> ConectaAsync(CancellationToken cancellationToken)
    {
        var connection = await access.ConectaConnectionAsync(cancellationToken);
        if (connection is null)
        {
            return (WhatsAppOptOutConecta.NotConnected, null);
        }

        var events = await db.OutboundSubscriptions.AsNoTracking()
            .Where(s => s.ConnectionId == connection.ConnectionId && (s.Status == OutboundSubscriptionStatus.Active || s.Status == OutboundSubscriptionStatus.Held))
            .Select(s => s.Events).ToListAsync(cancellationToken);
        var subscribed = events.Any(e => e.Contains(OutboundWebhookCatalog.WhatsAppOptOutChanged, StringComparer.Ordinal));
        return (subscribed ? WhatsAppOptOutConecta.Linked : WhatsAppOptOutConecta.Reauthorize, connection);
    }

    /// <summary>O <c>data</c> do aviso: nunca o telefone.</summary>
    public static IReadOnlyDictionary<string, object?> NoticeData(Guid id, bool stop) =>
        new Dictionary<string, object?> { ["id"] = id, ["action"] = stop ? Stop : Resume };

    /// <summary>
    /// Leitura pelo Conecta (CA 11): a mudança vigente do telefone, só se ela nasceu no ERP; a que veio do próprio Conecta, id que não existe nesta
    /// empresa ou quem não é o Conecta recebe 404 (falha fechada). Auditada com o HMAC do telefone.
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
    /// Reconciliação (CA 11, revisão C2/E3/E5): os opt-outs vigentes que nasceram no ERP, já com o telefone (o Conecta não lê item por item), em ordem de
    /// (desde quando, id), por cursor (<c>after</c>), até <see cref="MaxLimit"/> por página. Só o aplicativo do Conecta: quem não é recebe 404, nunca lista
    /// vazia. Cada página é auditada com o HMAC dos telefones lidos. O VOLTAR não entra: o Conecta encerra as linhas <c>erp</c> que não estão aqui.
    /// </summary>
    public async Task<Result<IntegrationWhatsAppOptOutPage>> ReconcileAsync(string? after, int? limit, CancellationToken cancellationToken = default)
    {
        if (!await CallerIsConectaAsync(cancellationToken))
        {
            return Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);
        }

        var take = limit ?? MaxLimit;
        if (take is < 1 or > MaxLimit)
        {
            return Invalid("limit", $"Informe limit entre 1 e {MaxLimit}.");
        }

        OutboundEventFeed.EventCursor? cursor = null;
        if (!string.IsNullOrEmpty(after))
        {
            if (!OutboundEventFeed.EventCursor.TryParse(after, out var parsed))
            {
                return Invalid("after", InvalidCursorMessage);
            }

            cursor = parsed;
        }

        var query = db.WhatsAppOptOuts.AsNoTracking()
            .Where(o => (o.ResumedAt == null || o.ResumedAt < o.OptedOutAt) && (o.Source == WhatsAppOptOutSources.Erp || o.Source == WhatsAppOptOutSources.Portal));
        if (cursor is { } c)
        {
            query = query.Where(o => EF.Functions.GreaterThan(ValueTuple.Create(o.OptedOutAt, o.Id), ValueTuple.Create(c.At, c.Id)));
        }

        var rows = await query.OrderBy(o => o.OptedOutAt).ThenBy(o => o.Id).Take(take + 1)
            .Select(o => new IntegrationWhatsAppOptOutItem(o.Id, o.Phone, o.OptedOutAt)).ToListAsync(cancellationToken);
        var items = rows.Take(take).ToList();
        var next = items.Count == 0 ? (string.IsNullOrEmpty(after) ? null : after) : new OutboundEventFeed.EventCursor(items[^1].OccurredAt, items[^1].Id).Encode();
        await audit.RecordEventAsync(AuditEntity, ReconcileRef, AuditActions.SensitiveRead, new Dictionary<string, object?>
        {
            ["count"] = items.Count, ["phones"] = items.Select(i => PhoneHash(i.To)).ToList(), ["after"] = string.IsNullOrEmpty(after) ? null : "cursor",
        }, cancellationToken);
        return new IntegrationWhatsAppOptOutPage(items, next, rows.Count > take);
    }

    /// <summary>Só o aplicativo do Conecta desta empresa lê o registro de opt-out (falha fechada para os outros: 404).</summary>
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

    private string PhoneHash(string phone) => phoneHash.Of(tenant.Tenant?.Id ?? Guid.Empty, phone);

    private static Error Invalid(string field, string message) => Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] });
}
