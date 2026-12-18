using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Identity.Contracts;
using BemAqui.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Reavaliação da conexão antes de cada aviso (INT-02 CA 8, ADR 0053 §6): conexão <c>Active</c>, autorizador ativo e o escopo na concessão ∩
/// permissões atuais do autorizador (que já se limitam aos módulos liberados). Perda de permissão vale no envio seguinte.
/// </summary>
public sealed class ConnectedAppAccess(IIdentityDb db, IPermissionService permissions, IAppDefinitions apps) : IConnectedAppAccess
{
    /// <summary>Conexão do Conecta não revogada, a mais recente (ATD-06a CA 2 e 6).</summary>
    public async Task<ConectaConnectionInfo?> ConectaConnectionAsync(CancellationToken cancellationToken = default)
    {
        var clientId = apps.Conecta.ClientId;
        var connection = await db.AppConnections.AsNoTracking()
            .Where(c => c.Status != AppConnectionStatus.Revoked && db.ConnectedApps.Any(a => a.Id == c.AppId && a.ClientId == clientId))
            .OrderByDescending(c => c.ConnectedAt).Select(c => new { c.Id, c.AppId, c.Status, c.ReconsentDueAt }).FirstOrDefaultAsync(cancellationToken);
        return connection is null ? null : new ConectaConnectionInfo(connection.Id, connection.AppId, connection.Status == AppConnectionStatus.Active, connection.ReconsentDueAt);
    }

    /// <summary>Aplicativos com alguma conexão não revogada, por nome (CAT-03a: a tabela de preço do aplicativo).</summary>
    public async Task<IReadOnlyList<ConnectedAppInfo>> AppsAsync(CancellationToken cancellationToken = default) =>
        await db.ConnectedApps.AsNoTracking()
            .Where(a => db.AppConnections.Any(c => c.AppId == a.Id && c.Status != AppConnectionStatus.Revoked))
            .OrderBy(a => a.Name).Select(a => new ConnectedAppInfo(a.Id, a.Name)).ToListAsync(cancellationToken);

    public async Task<string?> ClientIdOfAsync(Guid appId, CancellationToken cancellationToken = default) =>
        await db.ConnectedApps.AsNoTracking().Where(a => a.Id == appId).Select(a => a.ClientId).FirstOrDefaultAsync(cancellationToken);

    public const string InactiveReason = "Conexão não está ativa";
    public const string GrantorReason = "Quem autorizou não tem mais acesso";

    public async Task<string?> DenyReasonAsync(Guid connectionId, string? requiredScope, CancellationToken cancellationToken = default)
    {
        var connection = await db.AppConnections.AsNoTracking().Where(c => c.Id == connectionId)
            .Select(c => new { c.Status, c.GrantedScopes, c.GrantorUserId }).FirstOrDefaultAsync(cancellationToken);
        if (connection is null || connection.Status != AppConnectionStatus.Active)
        {
            return InactiveReason;
        }

        if (!await db.Users.AnyAsync(u => u.Id == connection.GrantorUserId && u.Status == UserStatus.Active, cancellationToken))
        {
            return GrantorReason;
        }

        if (requiredScope is null)
        {
            return null;
        }

        return connection.GrantedScopes.Contains(requiredScope, StringComparer.Ordinal)
            && (await permissions.GetAsync(connection.GrantorUserId, cancellationToken)).Has(requiredScope)
            ? null
            : OutboundWebhookCatalog.MissingScopeReason(requiredScope);
    }

    public async Task<IReadOnlyList<string>> GrantedScopesAsync(Guid connectionId, CancellationToken cancellationToken = default) =>
        await db.AppConnections.AsNoTracking().Where(c => c.Id == connectionId).Select(c => c.GrantedScopes).FirstOrDefaultAsync(cancellationToken) ?? [];
}

/// <summary>
/// Consumidores da vida da conexão (INT-02 CA 3): só encerram ou suspendem a inscrição de avisos, na transação do consumidor (outbox + inbox).
/// </summary>
public sealed class OutboundSubscriptionConsumers(IOutboundSubscriptions subscriptions)
    : IIntegrationEventConsumer<AppConnectionRevoked>, IIntegrationEventConsumer<AppConnectionSuspended>
{
    public Task HandleAsync(AppConnectionRevoked integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return subscriptions.EndForConnectionAsync(integrationEvent.ConnectionId, cancellationToken);
    }

    public Task HandleAsync(AppConnectionSuspended integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return subscriptions.HoldForConnectionAsync(integrationEvent.ConnectionId, cancellationToken);
    }
}
