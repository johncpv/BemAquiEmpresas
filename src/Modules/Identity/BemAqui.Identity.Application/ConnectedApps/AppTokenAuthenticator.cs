using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Esquema <c>App</c> (INT-01 CA 15 e 17): acha o token de acesso pelo hash, confere validade, conexão <c>Active</c> e autorizador ativo, e devolve a
/// concessão. Autorizador desativado sem a suspensão gravada (caminho que não passou pelo <c>UserLifecycle</c>) suspende aqui. O último uso e o IP
/// são gravados no máximo uma vez por minuto, fora da auditoria. A definição do aplicativo é lida <b>a cada requisição</b>, fora do cache do token
/// (INT-06a-2 CA 13, 15 e 26): sem definição, fora de Homologado ou parceiro não liberado para o tenant respondem 401 <c>invalid_token</c>; a concessão do
/// parceiro é limitada aos escopos permitidos atuais dele.
/// </summary>
public sealed class AppTokenAuthenticator(
    IIdentityDb db,
    IAppDefinitions apps,
    AppConnectionCache cache,
    AppConnectionLifecycle lifecycle,
    TenantContextHolder tenant,
    TimeProvider clock,
    ILogger<AppTokenAuthenticator> logger) : IConnectedAppAuthenticator
{
    public async Task<AppTokenResult> AuthenticateAsync(string accessToken, string? ip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accessToken);
        if (!accessToken.StartsWith(AppClaims.AccessPrefix, StringComparison.Ordinal) || accessToken.Length > 128 || tenant.Tenant is not { } current)
        {
            return AppTokenResult.Invalid;
        }

        var hash = OpaqueToken.Hash(accessToken);
        if (cache.TryGet(current.Id, hash, out var cached) && cached is not null)
        {
            return Bind(cached);
        }

        var now = clock.GetUtcNow();
        var row = await (
                from t in db.AppTokens.AsNoTracking()
                join c in db.AppConnections.AsNoTracking() on t.ConnectionId equals c.Id
                join a in db.ConnectedApps.AsNoTracking() on c.AppId equals a.Id
                join u in db.Users.AsNoTracking() on c.GrantorUserId equals u.Id
                where t.TokenHash == hash && t.Kind == AppTokenKind.Access && t.RevokedAt == null && t.ExpiresAt > now
                select new { c.Id, c.AppId, a.ClientId, c.Status, c.StatusReason, c.GrantedScopes, c.GrantorUserId, GrantorName = u.Name, GrantorStatus = u.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return AppTokenResult.Invalid;
        }

        if (row.Status == AppConnectionStatus.Active && row.GrantorStatus != UserStatus.Active)
        {
            await lifecycle.SuspendForGrantorAsync(row.GrantorUserId, cancellationToken);
            return new AppTokenResult(AppTokenStatus.GrantorInactive, null);
        }

        if (row.Status == AppConnectionStatus.Suspended && row.StatusReason == AppConnectionReason.GrantorInactive)
        {
            return new AppTokenResult(AppTokenStatus.GrantorInactive, null);
        }

        if (row.Status != AppConnectionStatus.Active)
        {
            return AppTokenResult.Invalid;
        }

        var limit = now - AppConnection.TouchInterval;
        await db.AppConnections.Where(c => c.Id == row.Id && (c.LastUsedAt == null || c.LastUsedAt < limit))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastUsedAt, now).SetProperty(c => c.LastUsedIp, ip), cancellationToken);
        var result = new AppTokenResult(AppTokenStatus.Valid,
            new ConnectedAppGrant(row.Id, row.AppId, row.ClientId, row.ClientId, row.GrantorUserId, row.GrantorName, row.GrantedScopes.ToHashSet(StringComparer.Ordinal)));
        cache.Set(current.Id, hash, row.Id, result);
        return Bind(result);
    }

    /// <summary>
    /// Concessão com o módulo, o contrato e a primeira parte da <b>definição atual</b> do aplicativo (INT-06a-1 CA 4, 10 e 12). Linha sem definição nunca
    /// recebe primeira parte nem contrato: 401 (INT-06a-2 CA 26). Aplicativo fora de Homologado ou parceiro sem liberação no tenant: 401 (CA 7 e 13).
    /// O parceiro fica com a concessão ∩ os escopos permitidos atuais dele (CA 15); o Conecta segue como hoje.
    /// </summary>
    private AppTokenResult Bind(AppTokenResult result)
    {
        if (result.Status != AppTokenStatus.Valid || result.Grant is not { } grant)
        {
            return result;
        }

        if (apps.Find(grant.ClientId) is not { } definition)
        {
            IntegrationMetrics.DefinitionMissing(logger, grant.ClientId, "token");
            return AppTokenResult.Invalid;
        }

        if (!PartnerAppRules.IsAvailable(definition, tenant.Resolved))
        {
            return AppTokenResult.Invalid;
        }

        var scopes = definition.IsFirstParty
            ? grant.Scopes
            : grant.Scopes.Where(s => definition.AllowedScopes.Contains(s, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
        return new AppTokenResult(AppTokenStatus.Valid, grant with
        {
            AppName = definition.Name,
            Scopes = scopes,
            RequiredModule = definition.RequiredModule,
            IsFirstParty = definition.IsFirstParty,
            Contracts = definition.Contracts,
            IsConecta = string.Equals(definition.ClientId, apps.Conecta.ClientId, StringComparison.Ordinal),
        });
    }
}
