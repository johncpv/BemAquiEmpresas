using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// O que a Plataforma faz dentro de um tenant pelo aplicativo parceiro (INT-11 CA 3, 18 e 22), sempre no escopo do tenant: a Plataforma não lê tabela de
/// tenant. Nenhum texto escrito pelo super admin (motivo) chega aqui: só o <c>clientId</c>, o instante e o tipo do fato.
/// </summary>
public sealed class PartnerAppTenantOps(
    IIdentityDb db,
    AppConnectionLifecycle lifecycle,
    INotificationService notifications,
    IUserDirectory users,
    IAppDefinitions apps,
    AuditOrigin origin) : IPartnerAppTenantOps
{
    public const string PlatformOrigin = "Plataforma";

    /// <summary>Situação da conexão mais recente não revogada e o último uso (aproximado: gravado no máximo uma vez por minuto).</summary>
    public async Task<PartnerAppTenantUsage> UsageAsync(string clientId, CancellationToken cancellationToken = default)
    {
        var appId = await AppIdAsync(clientId, cancellationToken);
        if (appId is null)
        {
            return new PartnerAppTenantUsage(PartnerAppConnectionState.NotConnected, null);
        }

        var rows = await db.AppConnections.AsNoTracking().Where(c => c.AppId == appId)
            .Select(c => new { c.Status, c.ConnectedAt, c.LastUsedAt }).ToListAsync(cancellationToken);
        var current = rows.Where(r => r.Status != AppConnectionStatus.Revoked).OrderByDescending(r => r.ConnectedAt).FirstOrDefault();
        var state = current?.Status switch
        {
            AppConnectionStatus.Active => PartnerAppConnectionState.Connected,
            AppConnectionStatus.Suspended => PartnerAppConnectionState.NeedsReauthorization,
            _ => PartnerAppConnectionState.NotConnected,
        };
        return new PartnerAppTenantUsage(state, rows.Max(r => r.LastUsedAt));
    }

    /// <summary>
    /// Retirada da liberação (CA 18), numa transação explícita do tenant: revoga toda conexão não revogada do aplicativo criada até a retirada (com os tokens,
    /// motivo <see cref="AppConnectionReason.ReleaseWithdrawn"/>), expira os códigos de autorização e as intenções de conexão pendentes criados até lá e avisa
    /// os Proprietários uma vez. Idempotente: na segunda vez não há o que revogar e ninguém é avisado de novo.
    /// </summary>
    public async Task<int> RevokeForWithdrawalAsync(string clientId, DateTimeOffset withdrawnAt, CancellationToken cancellationToken = default)
    {
        var appId = await AppIdAsync(clientId, cancellationToken);
        if (appId is null)
        {
            return 0;
        }

        origin.Label ??= PlatformOrigin;
        var revoked = new List<AppConnection>();
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var open = await db.AppConnections.Where(c => c.AppId == appId && c.Status != AppConnectionStatus.Revoked && c.ConnectedAt <= withdrawnAt)
                .ToListAsync(cancellationToken);
            foreach (var connection in open)
            {
                if (await lifecycle.RevokeAsync(connection, AppConnectionReason.ReleaseWithdrawn, AppNotificationTexts.ReleaseWithdrawnReason, null, notifyOwners: false,
                        cancellationToken, PlatformOrigin))
                {
                    revoked.Add(connection);
                }
            }

            // Consentimento em andamento não vira conexão depois de liberar de novo (M11): o código e a intenção expiram agora.
            await db.AppAuthorizationCodes.Where(c => c.AppId == appId && c.UsedAt == null && c.CreatedAt <= withdrawnAt && c.ExpiresAt > withdrawnAt)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.ExpiresAt, withdrawnAt), cancellationToken);
            await db.AppConnectIntents.Where(i => i.AppId == appId && i.UsedAt == null && i.CreatedAt <= withdrawnAt && i.ExpiresAt > withdrawnAt)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.ExpiresAt, withdrawnAt), cancellationToken);

            if (revoked.Count > 0)
            {
                var name = apps.Find(clientId)?.Name ?? await db.ConnectedApps.AsNoTracking().Where(a => a.Id == appId).Select(a => a.Name).FirstAsync(cancellationToken);
                foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
                {
                    notifications.Notify(owner, PartnerAppRules.NotificationType, AppNotificationTexts.PartnerWithdrawn(name), AppNotificationTexts.PartnerListPath);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        revoked.ForEach(lifecycle.AfterSave);
        return revoked.Count;
    }

    /// <summary>Aviso do CA 22 aos Proprietários, só se a empresa tem conexão não revogada com o aplicativo; uma vez por conexão, fato e instante.</summary>
    public async Task NotifyOwnersAsync(string clientId, PartnerAppNotice notice, DateTimeOffset at, string? previousName, CancellationToken cancellationToken = default)
    {
        var appId = await AppIdAsync(clientId, cancellationToken);
        if (appId is null)
        {
            return;
        }

        var connectionId = await db.AppConnections.AsNoTracking().Where(c => c.AppId == appId && c.Status != AppConnectionStatus.Revoked)
            .OrderByDescending(c => c.ConnectedAt).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(cancellationToken);
        if (connectionId is null)
        {
            return;
        }

        var name = apps.Find(clientId)?.Name ?? await db.ConnectedApps.AsNoTracking().Where(a => a.Id == appId).Select(a => a.Name).FirstAsync(cancellationToken);
        var title = AppNotificationTexts.PartnerNotice(notice, name, previousName);
        var key = "partner-app|" + connectionId.Value.ToString("N") + "|" + notice + "|" + at.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            await notifications.NotifyOnceAsync(owner, PartnerAppRules.NotificationType, title, PartnerAppRules.SettingsPathOf(clientId), key, cancellationToken);
        }
    }

    private Task<Guid?> AppIdAsync(string clientId, CancellationToken cancellationToken) =>
        db.ConnectedApps.AsNoTracking().Where(a => a.ClientId == clientId).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(cancellationToken);
}
