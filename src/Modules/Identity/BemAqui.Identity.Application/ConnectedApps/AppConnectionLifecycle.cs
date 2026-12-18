using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Identity.Contracts;
using BemAqui.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Vida da conexão (INT-01 CA 12 a 14, 17, 21 e 22): revogar e suspender com os tokens, o evento, a auditoria e o aviso aos Proprietários na
/// mesma gravação; depois da gravação, o cache do token cai. Os textos, o tipo e o link das notificações são os da definição do aplicativo da conexão
/// (INT-06a-1 CA 8); os da tela são os do CA 20.
/// </summary>
public sealed class AppConnectionLifecycle(
    IIdentityDb db,
    IEventPublisher events,
    INotificationService notifications,
    IUserDirectory users,
    IAppDefinitions apps,
    AppConnectionCache cache,
    TimeProvider clock,
    ILogger<AppConnectionLifecycle> logger,
    BemAqui.BuildingBlocks.Integration.Overview.IIntegrationOverviewCache overviewCache,
    ITenantContext tenant)
{
    // Textos do Conecta com o nome padrão (referência dos testes e da ajuda); quem grava a revogação usa os da definição do aplicativo da conexão.
    public static readonly string ReuseText = AppNotificationTexts.For(ConfiguredAppDefinitions.NotificationType, "Conecta").ReuseText;
    public static readonly string ByAppText = AppNotificationTexts.For(ConfiguredAppDefinitions.NotificationType, "Conecta").ByAppText;
    public static readonly string ModuleOffText = AppNotificationTexts.For(ConfiguredAppDefinitions.NotificationType, "Conecta").ModuleOffText;

    /// <summary>
    /// Definição do aplicativo da conexão. Linha de aplicativo sem definição (parceiro retirado ou catálogo fora do ar, INT-06a-2 CA 26) recebe uma
    /// definição neutra, só para os textos da revogação ou da suspensão: com o nome da própria linha, nunca primeira parte, sem contrato e suspensa.
    /// </summary>
    public async Task<AppDefinition> DefinitionAsync(Guid appId, CancellationToken cancellationToken)
    {
        var row = await db.ConnectedApps.AsNoTracking().Where(a => a.Id == appId).Select(a => new { a.ClientId, a.Name }).FirstOrDefaultAsync(cancellationToken);
        if (apps.Find(row?.ClientId) is { } definition)
        {
            return definition;
        }

        IntegrationMetrics.DefinitionMissing(logger, row?.ClientId, "lifecycle");
        return Neutral(row?.ClientId ?? "-", string.IsNullOrWhiteSpace(row?.Name) ? row?.ClientId ?? "aplicativo" : row.Name);
    }

    /// <summary>Definição de quem não tem definição: só textos, sem nenhum direito (CA 26).</summary>
    public static AppDefinition Neutral(string clientId, string name) => new()
    {
        ClientId = clientId,
        Name = name,
        IsFirstParty = false,
        RequiredModule = BemAqui.BuildingBlocks.Modules.ModuleCatalog.PartnerAppsCode,
        Status = AppStatus.Suspended,
        Notifications = AppNotificationTexts.For(PartnerAppRules.NotificationType, name),
        SettingsPath = PartnerAppRules.SettingsPathOf(clientId),
    };

    public static string ByUserText(string? name, DateTimeOffset at) => "Desconectada por " + (name ?? "um Proprietário") + " em " + Day(at);

    public static string ReplacedText(string? name, DateTimeOffset at) => "Substituída por nova conexão em " + Day(at) + " por " + (name ?? "um Proprietário");

    public static string Day(DateTimeOffset at) => BusinessTime.ToBusiness(at).ToString("dd/MM", CultureInfo.InvariantCulture);

    /// <summary>Revoga a conexão e todos os tokens dela (sem gravar: quem chama grava na mesma transação e depois chama <see cref="AfterSave"/>).</summary>
    public async Task<bool> RevokeAsync(AppConnection connection, AppConnectionReason reason, string text, Guid? by, bool notifyOwners, CancellationToken cancellationToken,
        string? origin = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var now = clock.GetUtcNow();
        if (!connection.Revoke(reason, text, by, now))
        {
            return false;
        }

        await db.AppTokens.Where(t => t.ConnectionId == connection.Id && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), cancellationToken);
        events.Publish(new AppConnectionRevoked(connection.Id, connection.AppId));
        Audit(connection.Id, "AppConnectionRevoked", by, new { reason = reason.ToString(), text }, origin: origin);
        if (notifyOwners)
        {
            var app = await DefinitionAsync(connection.AppId, cancellationToken);
            await NotifyOwnersAsync(app, app.Notifications.OwnerPrefix + text, cancellationToken);
        }

        return true;
    }

    public async Task<bool> SuspendAsync(AppConnection connection, AppConnectionReason reason, string ownerText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!connection.Suspend(reason, clock.GetUtcNow()))
        {
            return false;
        }

        events.Publish(new AppConnectionSuspended(connection.Id, connection.AppId));
        Audit(connection.Id, "AppConnectionSuspended", null, new { reason = reason.ToString() });
        await NotifyOwnersAsync(await DefinitionAsync(connection.AppId, cancellationToken), ownerText, cancellationToken);
        return true;
    }

    public void AfterSave(AppConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cache.Invalidate(connection.Id);
        CentralChanged();
    }

    /// <summary>Central de integrações (ITG-05): a conexão mudou (nova, suspensa ou revogada); os cartões do Conecta e do WhatsApp recalculam no próximo GET.</summary>
    public void CentralChanged() => overviewCache.Invalidate(tenant.Tenant?.Id);

    /// <summary>Autorizador desativado ou desligado (USR-01): as conexões dele ficam suspensas e os Proprietários recebem "Autorizar de novo" (CA 17).</summary>
    public async Task SuspendForGrantorAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var active = await db.AppConnections.Where(c => c.GrantorUserId == userId && c.Status == AppConnectionStatus.Active).ToListAsync(cancellationToken);
        if (active.Count == 0)
        {
            return;
        }

        var name = await users.DisplayNameAsync(userId, cancellationToken) ?? "quem autorizou";
        foreach (var connection in active)
        {
            var app = await DefinitionAsync(connection.AppId, cancellationToken);
            await SuspendAsync(connection, AppConnectionReason.GrantorInactive,
                string.Format(CultureInfo.InvariantCulture, app.Notifications.GrantorSuspendedFormat, name), cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        active.ForEach(AfterSave);
    }

    /// <summary>2FA do autorizador zerado: não suspende, só avisa os Proprietários com "Ver conexão" (CA 17).</summary>
    public async Task NotifyTwoFactorResetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var appIds = await db.AppConnections.Where(c => c.GrantorUserId == userId && c.Status == AppConnectionStatus.Active).Select(c => c.AppId).Distinct()
            .ToListAsync(cancellationToken);
        if (appIds.Count == 0)
        {
            return;
        }

        var name = await users.DisplayNameAsync(userId, cancellationToken) ?? "quem autorizou";
        foreach (var appId in appIds)
        {
            var app = await DefinitionAsync(appId, cancellationToken);
            await NotifyOwnersAsync(app, string.Format(CultureInfo.InvariantCulture, app.Notifications.TwoFactorResetFormat, name, Day(clock.GetUtcNow())), cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task NotifyOwnersAsync(AppDefinition app, string title, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            notifications.Notify(owner, app.Notifications.Type, title, app.SettingsPath);
        }
    }

    public void Audit(Guid entityId, string action, Guid? userId, object details, string? ip = null, string entity = nameof(AppConnection), string? origin = null) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = entity,
            EntityId = entityId.ToString(),
            Action = action,
            UserId = userId,
            At = clock.GetUtcNow(),
            Ip = ip,
            Origin = origin,
            Changes = JsonSerializer.Serialize(details),
        });
}
