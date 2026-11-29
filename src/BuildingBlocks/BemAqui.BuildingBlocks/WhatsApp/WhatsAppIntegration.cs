using System.Globalization;
using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>Variáveis da mensagem (CA 3): <c>link</c> é sempre do host do tenant e nunca leva credencial; <c>code</c> só no código de verificação.</summary>
public sealed record IntegrationWhatsAppVariables(
    [property: JsonPropertyName("first_name")] string? FirstName,
    [property: JsonPropertyName("company_name")] string? CompanyName,
    [property: JsonPropertyName("link")] string? Link,
    [property: JsonPropertyName("code")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null);

/// <summary>Carimbo do opt-in da WPP-01 (nulo no modelo de autenticação).</summary>
public sealed record IntegrationWhatsAppOptIn([property: JsonPropertyName("at")] DateTimeOffset At, [property: JsonPropertyName("text_version")] string? TextVersion);

/// <summary>A mensagem lida pelo Conecta (CA 3).</summary>
public sealed record IntegrationWhatsAppMessage(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("template")] string Template,
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("variables")] IntegrationWhatsAppVariables Variables,
    [property: JsonPropertyName("not_after")] DateTimeOffset NotAfter,
    [property: JsonPropertyName("opt_in")] IntegrationWhatsAppOptIn? OptIn);

/// <summary>Linha da varredura (CA 4): só o id e o prazo.</summary>
public sealed record IntegrationWhatsAppMessageRef([property: JsonPropertyName("id")] Guid Id, [property: JsonPropertyName("not_after")] DateTimeOffset NotAfter);

/// <summary>Situação informada pelo Conecta (CA 5): <c>sent</c> (com <c>provider_message_id</c>), <c>delivered</c>, <c>read</c> ou <c>failed</c> (com o motivo).</summary>
public sealed record IntegrationWhatsAppStatusInput(
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("provider_message_id")] string? ProviderMessageId,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record IntegrationWhatsAppStatusResult([property: JsonPropertyName("id")] Guid Id, [property: JsonPropertyName("status")] string Status);

/// <summary>SAIR ou VOLTAR informado pelo Conecta (CA 9). O <c>keyword</c> (texto do cliente) nunca é guardado.</summary>
public sealed record IntegrationWhatsAppOptOutInput(
    [property: JsonPropertyName("to")] string? To,
    [property: JsonPropertyName("keyword")] string? Keyword,
    [property: JsonPropertyName("category")] string? Category,
    [property: JsonPropertyName("action")] string? Action,
    [property: JsonPropertyName("occurred_at")] DateTimeOffset? OccurredAt);

/// <summary><c>applied</c>: mudou a marca de saída no ERP (o <c>marketing</c> só é registrado).</summary>
public sealed record IntegrationWhatsAppOptOutResult([property: JsonPropertyName("applied")] bool Applied);

/// <summary>
/// Rotas do Conecta para o WhatsApp do ERP (ATD-06a CA 3, 4, 5 e 9). Ler, varrer e informar a situação exigem o escopo <c>conecta.send_whatsapp</c> e só
/// enxergam as mensagens do aplicativo da conexão (outro aplicativo ou inexistente: 404 igual). O SAIR exige só o token da conexão. Toda leitura e todo
/// SAIR vão para a auditoria com o telefone em hash; o telefone nunca vai para log.
/// </summary>
public sealed class WhatsAppIntegrationService(
    BemAquiDbContext db, ConnectedAppContext app, IAuditWriter audit, ITenantContext tenant, IAlertSink alerts, INotificationService notifications, IUserDirectory users,
    TimeProvider clock)
{
    public const string AuditEntity = "WhatsAppMessage";
    public const string OptOutEntity = "WhatsAppOptOut";
    public const string NotSendableCode = "message_not_sendable";
    public const string NotSendableMessage = "A mensagem não pode mais ser enviada.";
    public const string FailedNotification = "whatsapp_failed";
    public const string CapNotification = "whatsapp_daily_cap";

    public static readonly string[] Categories = ["transactional", "marketing", "all"];
    public static readonly string[] Actions = ["stop", "resume"];

    public enum ReadOutcome
    {
        Ok,
        NotFound,
        Gone,
    }

    public async Task<(ReadOutcome Outcome, IntegrationWhatsAppMessage? Message)> ReadAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var log = await OwnedAsync(id, tracked: false, cancellationToken);
        if (log is null)
        {
            return (ReadOutcome.NotFound, null);
        }

        var now = clock.GetUtcNow();
        var template = WhatsAppTemplates.Find(log.Template);
        var optedOut = await db.WhatsAppOptOuts.AsNoTracking().Where(o => o.Phone == log.To).Select(o => (DateTimeOffset?)o.OptedOutAt).FirstOrDefaultAsync(cancellationToken);
        if (log.Status != WhatsAppStatus.Pending || now > log.NotAfter || template is null || !WhatsAppRules.OptInValid(template.Category, log.OptInAt, optedOut))
        {
            return (ReadOutcome.Gone, null);
        }

        await audit.RecordReadAsync(AuditEntity, log.Id.ToString(), "phone:" + PhoneHash(log.To), cancellationToken);
        var v = WhatsAppVariables.Parse(log.Variables);
        return (ReadOutcome.Ok, new IntegrationWhatsAppMessage(log.Id, log.To, log.Template, WhatsAppTemplate.Language,
            new IntegrationWhatsAppVariables(v.GetValueOrDefault("first_name"), v.GetValueOrDefault("company_name"), v.GetValueOrDefault("link"), v.GetValueOrDefault("code")),
            log.NotAfter, log.OptInAt is { } at ? new IntegrationWhatsAppOptIn(at, log.OptInTextVersion) : null));
    }

    /// <summary>Varredura (CA 4): só ids e <c>not_after</c> das pendentes do aplicativo, até 100 por página.</summary>
    public async Task<PagedList<IntegrationWhatsAppMessageRef>> PendingAsync(PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var appId = app.Current?.AppId ?? Guid.Empty;
        var now = clock.GetUtcNow();
        var list = await db.WhatsAppLogs.AsNoTracking().Where(l => l.AppId == appId && l.Status == WhatsAppStatus.Pending && l.NotAfter >= now)
            .OrderBy(l => l.CreatedAt).Select(l => new IntegrationWhatsAppMessageRef(l.Id, l.NotAfter)).ToPagedListAsync(page, cancellationToken);
        await audit.RecordReadAsync(AuditEntity, "pending", "page:" + list.Page.ToString(CultureInfo.InvariantCulture), cancellationToken);
        return list;
    }

    /// <summary>
    /// Situação (CA 5): só para a frente; repetida ou atrasada não muda nada. <c>failed</c> conta uma tentativa: até a 3ª volta para a fila com espera
    /// crescente; na 3ª, <c>Failed</c>, alerta e aviso aos Proprietários.
    /// </summary>
    public async Task<Result<IntegrationWhatsAppStatusResult>> UpdateStatusAsync(Guid id, IntegrationWhatsAppStatusInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var next = (input.Status ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "sent" => WhatsAppStatus.Sent,
            "delivered" => WhatsAppStatus.Delivered,
            "read" => WhatsAppStatus.Read,
            "failed" => WhatsAppStatus.Failed,
            _ => (WhatsAppStatus?)null,
        };
        if (next is null)
        {
            return Invalid("status", "Informe status: sent, delivered, read ou failed.");
        }

        if (input.ProviderMessageId is { Length: > 128 })
        {
            return Invalid("provider_message_id", "provider_message_id com até 128 caracteres.");
        }

        var log = await OwnedAsync(id, tracked: true, cancellationToken);
        if (log is null)
        {
            return Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);
        }

        var now = clock.GetUtcNow();
        var exhausted = false;
        if (next == WhatsAppStatus.Failed)
        {
            if (log.Status is WhatsAppStatus.Pending or WhatsAppStatus.Sent)
            {
                log.Attempts++;
                var reason = "Falhou no Conecta: " + Sanitize(input.Reason);
                if (log.Attempts >= WhatsAppRules.MaxAttempts)
                {
                    log.Fail(reason);
                    exhausted = true;
                }
                else
                {
                    log.Status = WhatsAppStatus.Queued;
                    log.Error = reason.Length <= WhatsAppLog.ErrorMaxLength ? reason : reason[..WhatsAppLog.ErrorMaxLength];
                    log.ScheduledFor = now + WhatsAppRules.RetryDelay(log.Attempts);
                }
            }
        }
        else if (WhatsAppRules.IsForward(log.Status, next.Value))
        {
            log.Status = next.Value;
            if (next == WhatsAppStatus.Sent)
            {
                log.SentAt = now;
                log.ProviderMessageId = string.IsNullOrWhiteSpace(input.ProviderMessageId) ? log.ProviderMessageId : input.ProviderMessageId.Trim();
            }
            else if (next == WhatsAppStatus.Delivered)
            {
                log.DeliveredAt = now;
            }
            else
            {
                log.ReadAt = now;
            }

            log.SentAt ??= now;
            log.RedactSecrets();
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "A mensagem mudou no meio. Tente de novo.");
        }

        if (exhausted)
        {
            await alerts.RaiseAsync(new Alert(AlertKinds.WhatsApp, tenant.Tenant?.Key, "WhatsApp: mensagem falhou depois de " + WhatsAppRules.MaxAttempts + " tentativas", null,
                WhatsAppLinks.Settings), cancellationToken);
            var day = Time.BusinessTime.Today(clock).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
            {
                await notifications.NotifyOnceAsync(owner, FailedNotification, "Mensagens de WhatsApp não saíram pelo Conecta. Confira a integração.", WhatsAppLinks.Settings,
                    FailedNotification + ":" + day, cancellationToken);
            }
        }

        return new IntegrationWhatsAppStatusResult(log.Id, log.Status.ToString().ToLowerInvariant());
    }

    /// <summary>
    /// SAIR e VOLTAR (CA 9). <c>stop</c> com <c>transactional</c> ou <c>all</c>: marca de saída no telefone (vale para todos os contatos com ele) e as
    /// mensagens ainda não enviadas para ele são canceladas; <c>marketing</c>: só registra (o ERP não manda marketing). <c>resume</c>: limpa a marca sem
    /// recriar o opt-in. Evento mais velho que o último registrado não muda nada.
    /// </summary>
    public async Task<Result<IntegrationWhatsAppOptOutResult>> OptOutAsync(IntegrationWhatsAppOptOutInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var phone = WhatsAppRules.E164(input.To);
        if (phone is null)
        {
            return Invalid("to", "Informe o telefone em E.164 (+5511999998888).");
        }

        var category = (input.Category ?? string.Empty).Trim().ToLowerInvariant();
        if (!Categories.Contains(category))
        {
            return Invalid("category", "Informe category: transactional, marketing ou all.");
        }

        var action = (input.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (!Actions.Contains(action))
        {
            return Invalid("action", "Informe action: stop ou resume.");
        }

        if (input.OccurredAt is not { } occurred)
        {
            return Invalid("occurred_at", "Informe occurred_at.");
        }

        if (input.Keyword is { Length: > 64 })
        {
            return Invalid("keyword", "keyword com até 64 caracteres.");
        }

        var now = clock.GetUtcNow();
        var at = occurred > now ? now : occurred;
        var row = await db.WhatsAppOptOuts.FirstOrDefaultAsync(o => o.Phone == phone, cancellationToken);
        var applied = false;
        var cancelled = 0;
        string text;
        if (action == "stop" && category == "marketing")
        {
            text = "Pediu para sair do marketing pelo WhatsApp (o ERP não manda marketing)";
        }
        else if (action == "stop")
        {
            text = WhatsAppRules.OptedOutReason;
            if (row is null)
            {
                row = new WhatsAppOptOut { Phone = phone, OptedOutAt = at, UpdatedAt = now };
                db.WhatsAppOptOuts.Add(row);
                applied = true;
            }
            else if (at > row.OptedOutAt)
            {
                row.OptedOutAt = at;
                row.Source = "conecta";
                row.UpdatedAt = now;
                applied = true;
            }

            // As que ainda não saíram para esse telefone, inclusive o código de verificação pedido antes.
            foreach (var log in await db.WhatsAppLogs.Where(l => l.To == phone
                         && (l.Status == WhatsAppStatus.Queued || l.Status == WhatsAppStatus.Held || l.Status == WhatsAppStatus.Pending)).ToListAsync(cancellationToken))
            {
                log.Cancel(WhatsAppRules.OptedOutReason);
                cancelled++;
            }
        }
        else
        {
            text = "Pediu para voltar pelo WhatsApp";
            if (row is not null && at > row.OptedOutAt && (row.ResumedAt is null || at > row.ResumedAt))
            {
                row.ResumedAt = at;
                row.UpdatedAt = now;
                applied = true;
            }
        }

        var hash = PhoneHash(phone);
        try
        {
            await audit.RecordEventAsync(OptOutEntity, row?.Id.ToString() ?? hash, AuditActions.WhatsAppOptOut, new Dictionary<string, object?>
            {
                ["action"] = action, ["category"] = category, ["phone"] = hash, ["text"] = text, ["applied"] = applied, ["cancelled"] = cancelled,
            }, cancellationToken);
        }
        catch (DbUpdateException) when (row is not null && db.Entry(row).State == EntityState.Added)
        {
            // Dois SAIR simultâneos do mesmo telefone: o outro gravou a marca; este responde como repetido.
            return Error.Conflict("concurrency_conflict", "O pedido mudou no meio. Tente de novo.");
        }

        return new IntegrationWhatsAppOptOutResult(applied);
    }

    private async Task<WhatsAppLog?> OwnedAsync(Guid id, bool tracked, CancellationToken cancellationToken)
    {
        var appId = app.Current?.AppId;
        if (appId is null)
        {
            return null;
        }

        var query = tracked ? db.WhatsAppLogs : db.WhatsAppLogs.AsNoTracking();
        return await query.FirstOrDefaultAsync(l => l.Id == id && l.AppId == appId, cancellationToken);
    }

    private string PhoneHash(string phone) => IntegrationData.TermHash(tenant.Tenant?.Id ?? Guid.Empty, "phone", phone);

    /// <summary>Motivo do Conecta sem dígito em sequência (nunca um telefone no erro gravado), até 120 caracteres.</summary>
    public static string Sanitize(string? reason)
    {
        var text = string.IsNullOrWhiteSpace(reason) ? "sem motivo" : reason.Trim();
        var chars = text.Select(c => char.IsAsciiDigit(c) ? '#' : char.IsControl(c) ? ' ' : c).ToArray();
        var clean = new string(chars);
        return clean.Length <= 120 ? clean : clean[..120];
    }

    private static Error Invalid(string field, string message) => Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] });
}
