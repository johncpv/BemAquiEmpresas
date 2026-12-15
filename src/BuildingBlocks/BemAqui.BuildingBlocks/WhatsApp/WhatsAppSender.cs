using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>Seção <c>Integrations:WhatsAppDailyCap</c> (CA 7): tetos diários por conexão e por destinatário.</summary>
public sealed class WhatsAppOptions
{
    public const string Section = "Integrations:WhatsAppDailyCap";

    public int PerConnection { get; set; } = 500;

    public int PerRecipient { get; set; } = 3;
}

/// <summary>
/// Pedido de mensagem (ATD-06a CA 1). <paramref name="LinkPath"/> é um caminho do host do tenant, sem query nem credencial (CA 3). Aviso (categoria
/// <c>Utility</c>) exige o carimbo do opt-in da WPP-01; o código de verificação (autenticação) não.
/// </summary>
public sealed record WhatsAppRequest(
    string To, string Template, IReadOnlyDictionary<string, string?> Variables, string DedupKey, string? RelatedType = null, Guid? RelatedId = null,
    DateTimeOffset? ScheduledFor = null, DateTimeOffset? NotAfter = null, DateTimeOffset? OptInAt = null, string? OptInTextVersion = null, string? LinkPath = null);

/// <summary>Resultado do pedido: a mensagem (nova ou a da mesma <c>dedup_key</c>), a situação e o motivo quando não saiu.</summary>
public sealed record WhatsAppEnqueued(Guid Id, WhatsAppStatus Status, string? Error);

/// <summary>
/// Transporte de WhatsApp do ERP (ATD-06a, adendo à ADR 0041): como o <c>IEmailSender</c>, grava na transação do comando. O único adaptador é o
/// <see cref="ConectaWhatsAppSender"/> (o ERP avisa "há mensagem" e o Conecta lê numa rota com o escopo <c>conecta.send_whatsapp</c>); não há BSP.
/// </summary>
public interface IWhatsAppSender
{
    /// <summary>
    /// Grava <c>whatsapp_logs</c> e, se já está na hora, libera: o aviso <c>whatsapp_message.requested</c> vai junto, sem telefone, nome ou variáveis.
    /// Só adiciona ao DbContext: quem chama grava. A mesma <c>dedup_key</c> devolve a mensagem que já existe.
    /// </summary>
    Task<WhatsAppEnqueued> EnqueueAsync(WhatsAppRequest request, CancellationToken cancellationToken = default);

    /// <summary>Null quando dá para mandar agora (envio ligado, Conecta conectado com o escopo e o aviso assinado); senão o motivo em português.</summary>
    Task<string?> UnavailableReasonAsync(CancellationToken cancellationToken = default);
}

public sealed class ConectaWhatsAppSender(BemAquiDbContext db, WhatsAppDispatcher dispatcher, ITenantContext tenant, TimeProvider clock) : IWhatsAppSender
{
    public async Task<WhatsAppEnqueued> EnqueueAsync(WhatsAppRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var template = WhatsAppTemplates.Find(request.Template) ?? throw new ArgumentException("Modelo de WhatsApp desconhecido: " + request.Template, nameof(request));
        var to = WhatsAppRules.E164(request.To) ?? throw new ArgumentException("Telefone fora do formato E.164.", nameof(request));
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DedupKey, nameof(request));
        if (request.LinkPath is not null && !WhatsAppRules.IsSafeLinkPath(request.LinkPath))
        {
            throw new ArgumentException("Link da mensagem precisa ser um caminho do próprio host, sem query nem credencial.", nameof(request));
        }

        var extra = request.Variables.Keys.Where(k => !template.Variables.Contains(k, StringComparer.Ordinal) || k == "link").ToList();
        if (extra.Count > 0)
        {
            throw new ArgumentException("Variável fora do modelo " + template.Name + ": " + string.Join(", ", extra), nameof(request));
        }

        var dedupKey = request.DedupKey.Trim();
        var existing = await db.WhatsAppLogs.AsNoTracking().Where(l => l.DedupKey == dedupKey).Select(l => new { l.Id, l.Status, l.Error }).FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            return new WhatsAppEnqueued(existing.Id, existing.Status, existing.Error);
        }

        var now = clock.GetUtcNow();
        var scheduled = request.ScheduledFor is { } at && at > now ? at : now;
        var variables = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["first_name"] = request.Variables.GetValueOrDefault("first_name"),
            ["company_name"] = request.Variables.GetValueOrDefault("company_name") ?? CompanyName(),
            ["link"] = request.LinkPath is null ? null : Absolute(request.LinkPath),
        };
        foreach (var (key, value) in request.Variables.Where(v => !variables.ContainsKey(v.Key)))
        {
            variables[key] = value;
        }

        var log = new WhatsAppLog
        {
            To = to,
            Template = template.Name,
            Variables = WhatsAppVariables.Serialize(variables),
            RelatedType = request.RelatedType,
            RelatedId = request.RelatedId,
            DedupKey = dedupKey,
            ScheduledFor = scheduled,
            NotAfter = request.NotAfter ?? scheduled + WhatsAppRules.DefaultLifetime,
            OptInAt = request.OptInAt,
            OptInTextVersion = request.OptInTextVersion,
            CreatedAt = now,
        };
        db.WhatsAppLogs.Add(log);
        if (template.Category == WhatsAppTemplateCategory.Utility)
        {
            var optedOut = await dispatcher.OptedOutAtAsync(to, cancellationToken);
            if (!WhatsAppRules.OptInValid(template.Category, log.OptInAt, optedOut))
            {
                log.Cancel(optedOut is null ? WhatsAppRules.OptInMissingReason : WhatsAppRules.OptedOutReason);
                return new WhatsAppEnqueued(log.Id, log.Status, log.Error);
            }
        }

        if (scheduled <= now)
        {
            await dispatcher.ReleaseAsync(log, now, cancellationToken);
        }

        return new WhatsAppEnqueued(log.Id, log.Status, log.Error);
    }

    public async Task<string?> UnavailableReasonAsync(CancellationToken cancellationToken = default) =>
        (await dispatcher.ChannelAsync(cancellationToken)).Reason;

    private string? CompanyName() => (tenant as TenantContextHolder)?.Resolved is { } resolved ? resolved.TradeName ?? resolved.LegalName : null;

    private string? Absolute(string path) =>
        (tenant as TenantContextHolder)?.Resolved?.PrimaryHost is { Length: > 0 } host ? "https://" + host + path : null;
}

/// <summary>
/// Liberação da mensagem (CA 2 e 7), comum ao pedido e ao varredor: confere o envio ligado, a conexão do Conecta com o escopo efetivo e o aviso
/// assinado, os tetos do dia e só então grava o aviso <c>whatsapp_message.requested</c> na mesma transação.
/// </summary>
public sealed class WhatsAppDispatcher(
    BemAquiDbContext db, IConnectedAppAccess access, IOutboundWebhookPublisher publisher, IAlertSink alerts, ITenantContext tenant, IOptions<WhatsAppOptions> options)
{
    public const string Scope = "conecta.send_whatsapp";

    /// <summary>Canal agora: a conexão (se houver) e o motivo de não dar para mandar (null quando dá).</summary>
    public sealed record Channel(ConectaConnectionInfo? Connection, string? Reason, bool Enabled, bool ScopeMissing, bool EventMissing);

    public async Task<Channel> ChannelAsync(CancellationToken cancellationToken = default)
    {
        // INT-12a CA 13: WhatsApp é do Conecta, que nunca existe em empresa de teste; sem empresa resolvida também não sai (falha fechada).
        if (Sandbox.SandboxEffects.RefusesBarred(tenant))
        {
            return new Channel(null, Sandbox.SandboxErrors.UnavailableMessage, false, false, false);
        }

        var enabled = await db.WhatsAppSettingsRows.AsNoTracking().AnyAsync(s => s.Enabled, cancellationToken);
        var connection = await access.ConectaConnectionAsync(cancellationToken);
        if (connection is not { Active: true })
        {
            return new Channel(connection, WhatsAppRules.NotConnectedReason, enabled, false, false);
        }

        var scopeMissing = await access.DenyReasonAsync(connection.ConnectionId, Scope, cancellationToken) is not null;
        var type = OutboundWebhookCatalog.WhatsAppMessageRequested;
        var eventMissing = !await db.OutboundSubscriptions.AsNoTracking()
            .AnyAsync(s => s.ConnectionId == connection.ConnectionId && s.Status == OutboundSubscriptionStatus.Active && s.Events.Contains(type), cancellationToken);
        var reason = scopeMissing || eventMissing ? WhatsAppRules.NotConnectedReason : enabled ? null : WhatsAppRules.DisabledReason;
        return new Channel(connection, reason, enabled, scopeMissing, eventMissing);
    }

    /// <summary>Marca de saída vigente do telefone (CA 9), ou null.</summary>
    public async Task<DateTimeOffset?> OptedOutAtAsync(string phone, CancellationToken cancellationToken = default)
    {
        var row = await db.WhatsAppOptOuts.AsNoTracking().Where(o => o.Phone == phone).Select(o => new { o.OptedOutAt, o.ResumedAt }).FirstOrDefaultAsync(cancellationToken);
        // O VOLTAR não recria o opt-in: a última saída continua sendo o limite do carimbo, voltando ou não.
        return row?.OptedOutAt;
    }

    /// <summary>Libera a mensagem (<c>Queued</c> ou <c>Held</c>) agora; só adiciona ao DbContext.</summary>
    public async Task ReleaseAsync(WhatsAppLog log, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (now > log.NotAfter)
        {
            log.Fail(WhatsAppRules.NotConfirmedReason);
            return;
        }

        var template = WhatsAppTemplates.Find(log.Template);
        if (template is null || !WhatsAppRules.OptInValid(template.Category, log.OptInAt, await OptedOutAtAsync(log.To, cancellationToken)))
        {
            log.Cancel(WhatsAppRules.OptedOutReason);
            return;
        }

        var channel = await ChannelAsync(cancellationToken);
        if (channel.Reason is { } reason)
        {
            log.Fail(reason);
            if (reason == WhatsAppRules.NotConnectedReason)
            {
                await alerts.RaiseAsync(new Alert(AlertKinds.WhatsApp, tenant.Tenant?.Key, "WhatsApp: " + reason, null, WhatsAppLinks.Settings), cancellationToken);
            }

            return;
        }

        var connection = channel.Connection!;
        var dayStart = WhatsAppRules.DayStart(now);
        var cap = options.Value;
        var perConnection = await db.WhatsAppLogs.AsNoTracking().CountAsync(l => l.ConnectionId == connection.ConnectionId && l.ReleasedAt >= dayStart, cancellationToken);
        var perRecipient = await db.WhatsAppLogs.AsNoTracking().CountAsync(l => l.To == log.To && l.ReleasedAt >= dayStart, cancellationToken);
        if (perConnection >= cap.PerConnection || perRecipient >= cap.PerRecipient)
        {
            // CA 7: fica para o dia seguinte; o varredor avisa os Proprietários uma vez por dia (envio anormal pode ser abuso).
            log.Status = WhatsAppStatus.Held;
            log.Error = WhatsAppRules.DailyCapReason;
            log.ScheduledFor = WhatsAppRules.NextBusinessDay(now);
            return;
        }

        log.Status = WhatsAppStatus.Pending;
        log.Error = null;
        log.ConnectionId = connection.ConnectionId;
        log.AppId = connection.AppId;
        log.ReleasedAt = now;
        await NoticeAsync(log, now, cancellationToken);
    }

    /// <summary>Grava o aviso <c>whatsapp_message.requested</c>: só id, modelo e prazo (CA 2).</summary>
    public async Task NoticeAsync(WhatsAppLog log, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(log);
        log.LastNoticeAt = now;
        log.Notices++;
        await publisher.PublishAsync(new OutboundWebhookMessage(OutboundWebhookCatalog.WhatsAppMessageRequested, log.Id, now, NoticeData(log)), cancellationToken);
    }

    /// <summary>O <c>data</c> do aviso: nunca telefone, nome ou variáveis.</summary>
    public static IReadOnlyDictionary<string, object?> NoticeData(WhatsAppLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        return new Dictionary<string, object?> { ["id"] = log.Id, ["template"] = log.Template, ["not_after"] = OutboundWebhookBody.Utc(log.NotAfter) };
    }
}

/// <summary>Tela que os alertas do WhatsApp abrem (todo alerta leva à ação, R-PRP-5).</summary>
public static class WhatsAppLinks
{
    public const string Settings = "/app/configuracoes/integracoes/whatsapp";
}
