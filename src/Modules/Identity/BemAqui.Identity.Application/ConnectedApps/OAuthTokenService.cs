using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Contracts;
using BemAqui.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>Cliente autenticado no <c>/oauth/token</c> ou <c>/oauth/revoke</c>: a linha do aplicativo no tenant e a definição dele.</summary>
public sealed record ClientAuthentication(ConnectedApp App, AppDefinition Definition);

public sealed record OAuthOutcome(OAuthTokenResponse? Response, OAuthError? Error)
{
    public static implicit operator OAuthOutcome(OAuthTokenResponse response) => new(response, null);

    public static implicit operator OAuthOutcome(OAuthError error) => new(null, error);
}

/// <summary>
/// <c>/oauth/token</c> e <c>/oauth/revoke</c> (INT-01 CA 11 a 13 e 22, ADR 0053 §2 e §3): cliente confidencial (<c>client_secret_basic</c>, segredo do
/// ambiente comparado em tempo constante), código de uso único com PKCE S256, renovação rotativa com detecção de reuso e revogação pelo aplicativo.
/// Nada do código, do verificador, do segredo ou dos tokens vai para o log ou para a auditoria.
/// </summary>
public sealed class OAuthTokenService(
    IIdentityDb db,
    IAppDefinitions apps,
    OAuthAuthorizeService authorize,
    AppConnectionLifecycle lifecycle,
    IOutboundSubscriptions subscriptions,
    IEventPublisher events,
    IAlertSink alerts,
    IMemoryCache memory,
    TenantContextHolder tenant,
    AuditOrigin origin,
    TimeProvider clock)
{
    public const int AuthFailureThreshold = 20;
    public static readonly TimeSpan AuthFailureWindow = TimeSpan.FromMinutes(5);

    private static OAuthError InvalidGrant(string description) => new(OAuthError.InvalidGrant, description);

    private static readonly OAuthError InvalidClient = new(OAuthError.InvalidClient, "Autenticação do cliente recusada.");

    /// <summary>
    /// Hash falso para <c>client_id</c> desconhecido (INT-06a-2 CA 12): a comparação acontece do mesmo jeito, com o mesmo tempo e o mesmo corpo de um segredo
    /// errado. É o SHA-256 de um valor aleatório gerado na subida; nunca confere.
    /// </summary>
    private static readonly AppSecretHash[] DecoyHashes =
        [new(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))))];

    /// <summary>
    /// Autentica o cliente pelo <c>Authorization: Basic</c>; 20 falhas em 5 min no tenant geram o alerta <c>integration_auth_failures</c> (CA 19). O segredo é
    /// conferido em tempo constante só contra os hashes ainda válidos do próprio aplicativo e do ambiente da empresa (INT-06a-2 CA 10 e 11; INT-12a CA 20). Parceiro fora de Homologado,
    /// não liberado para o tenant ou sem linha (nunca conectado pela tela) responde <c>invalid_client</c>, sem criar a linha (CA 7, 8 e 13).
    /// </summary>
    /// <summary>
    /// Segredo com o prefixo do ambiente errado (INT-12a CA 23): decide só pelo texto recebido, antes de qualquer hash e sem procurar o <c>client_id</c>, para que a
    /// resposta seja igual com segredo certo ou errado, aplicativo real ou inventado. Conta como falha de autenticação. Null = segue o caminho normal.
    /// </summary>
    public async Task<OAuthError?> EnvironmentMismatchAsync(string? authorization, CancellationToken cancellationToken)
    {
        if (OAuthRules.ParseBasic(authorization) is not { } credentials
            || PartnerAppRules.EnvironmentMismatch(credentials.Secret, tenant.Resolved) is not { } code)
        {
            return null;
        }

        await CountFailureAsync(cancellationToken);
        return OAuthError.WrongEnvironment(code);
    }

    public async Task<ClientAuthentication?> AuthenticateClientAsync(string? authorization, string? formClientId, CancellationToken cancellationToken)
    {
        var basic = OAuthRules.ParseBasic(authorization);
        if (basic is { } credentials)
        {
            var definition = apps.Find(credentials.ClientId);
            var matches = OAuthRules.SecretMatches(credentials.Secret, definition is null ? DecoyHashes : PartnerAppRules.AcceptedSecrets(definition, tenant.Resolved, clock.GetUtcNow()), clock.GetUtcNow());
            if (definition is not null && matches
                && (formClientId is null || string.Equals(formClientId, definition.ClientId, StringComparison.Ordinal))
                && PartnerAppRules.IsAvailable(definition, tenant.Resolved)
                && await authorize.FindAppAsync(definition, cancellationToken) is { } app)
            {
                origin.Label = "Integração " + definition.Name;
                return new ClientAuthentication(app, definition);
            }
        }

        await CountFailureAsync(cancellationToken);
        return null;
    }

    private sealed class FailureWindow
    {
        public int Count;
    }

    private async Task CountFailureAsync(CancellationToken cancellationToken)
    {
        var tenantId = tenant.Tenant?.Id ?? Guid.Empty;
        var window = memory.GetOrCreate("oauth-client-fail:" + tenantId, e =>
        {
            e.AbsoluteExpirationRelativeToNow = AuthFailureWindow;
            return new FailureWindow();
        })!;
        if (Interlocked.Increment(ref window.Count) == AuthFailureThreshold)
        {
            await alerts.RaiseAsync(new Alert(AlertKinds.IntegrationAuthFailures, tenant.Tenant?.Key,
                AuthFailureThreshold + " falhas de autenticação de aplicativo conectado em 5 minutos."), cancellationToken);
        }
    }

    /// <summary>Troca do código (CA 11 e 12). Reapresentar o código revoga a conexão que ele criou.</summary>
    public async Task<OAuthOutcome> ExchangeCodeAsync(ClientAuthentication client, string? code, string? redirectUri, string? verifier, string? ip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var app = client.App;
        if (string.IsNullOrEmpty(code))
        {
            return new OAuthError(OAuthError.InvalidRequest, "Código ausente.");
        }

        var now = clock.GetUtcNow();
        var hash = OpaqueToken.Hash(code);
        var grant = await db.AppAuthorizationCodes.FirstOrDefaultAsync(c => c.CodeHash == hash && c.AppId == app.Id, cancellationToken);
        if (grant is null)
        {
            return InvalidGrant("Código inválido.");
        }

        if (grant.UsedAt is not null)
        {
            if (grant.ConnectionId is { } issued && await db.AppConnections.FirstOrDefaultAsync(c => c.Id == issued, cancellationToken) is { } reused
                && await lifecycle.RevokeAsync(reused, AppConnectionReason.CredentialReuse, client.Definition.Notifications.ReuseText, null, notifyOwners: true, cancellationToken))
            {
                await db.SaveChangesAsync(cancellationToken);
                lifecycle.AfterSave(reused);
            }

            return InvalidGrant("Código já usado.");
        }

        if (grant.ExpiresAt <= now || !string.Equals(grant.RedirectUri, redirectUri, StringComparison.Ordinal) || !OAuthRules.VerifyPkce(verifier, grant.CodeChallenge))
        {
            return InvalidGrant("Código vencido, endereço de retorno diferente ou verificador PKCE inválido.");
        }

        var grantor = await db.Users.AsNoTracking().Where(u => u.Id == grant.UserId).Select(u => new { u.Status, u.Name }).FirstOrDefaultAsync(cancellationToken);
        if (grantor is null || grantor.Status != UserStatus.Active)
        {
            return InvalidGrant("Quem autorizou não tem mais acesso.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Uso único e prazo no mesmo UPDATE (INT-11 B1): a retirada que vence o código entre a leitura acima e aqui faz o resgate falhar.
        var redeemed = await db.AppAuthorizationCodes.Where(c => c.Id == grant.Id && c.UsedAt == null && c.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now), cancellationToken);
        if (redeemed == 0)
        {
            return InvalidGrant("Código já usado ou vencido.");
        }

        // CA 12: no máximo uma conexão não revogada por aplicativo. A anterior sai antes do índice único receber a nova; tudo na mesma transação.
        var previous = await db.AppConnections.FirstOrDefaultAsync(c => c.AppId == app.Id && c.Status != AppConnectionStatus.Revoked, cancellationToken);
        if (previous is not null)
        {
            await lifecycle.RevokeAsync(previous, AppConnectionReason.Replaced, AppConnectionLifecycle.ReplacedText(grantor.Name, now), grant.UserId, notifyOwners: false, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        var connection = AppConnection.Create(app.Id, grant.UserId, grant.Scopes, grant.AccountLabel, now);
        db.AppConnections.Add(connection);
        grant.Redeem(connection.Id, now);
        var (access, refresh) = Issue(connection.Id, Guid.CreateVersion7(), now);
        await db.SaveChangesAsync(cancellationToken);
        var secret = await subscriptions.CreateForConnectionAsync(connection.Id, app.ClientId, previous?.Id, grant.Scopes, cancellationToken);
        Carried(refresh, secret);
        events.Publish(new AppConnected(connection.Id, app.Id, app.ClientId, grant.UserId, previous?.Id));
        lifecycle.Audit(connection.Id, "AppConnected", grant.UserId, new { app = app.ClientId, scopes = grant.Scopes, replaced = previous?.Id }, ip);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (previous is not null)
        {
            lifecycle.AfterSave(previous);
        }

        lifecycle.CentralChanged(); // ITG-05: o checklist do Conecta e do WhatsApp mostra a conexão nova já no próximo GET
        return Response(access, refresh, connection, secret);
    }

    /// <summary>Renovação rotativa (CA 13): par novo na mesma família; o substituído reapresentado depois de 10 s revoga a conexão e alerta.</summary>
    public async Task<OAuthOutcome> RefreshAsync(ClientAuthentication client, string? refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var app = client.App;
        if (string.IsNullOrEmpty(refreshToken) || !refreshToken.StartsWith(AppClaims.RefreshPrefix, StringComparison.Ordinal))
        {
            return InvalidGrant("Token de renovação inválido.");
        }

        var now = clock.GetUtcNow();
        var hash = OpaqueToken.Hash(refreshToken);
        var current = await db.AppTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.Kind == AppTokenKind.Refresh, cancellationToken);
        var connection = current is null ? null : await db.AppConnections.FirstOrDefaultAsync(c => c.Id == current.ConnectionId && c.AppId == app.Id, cancellationToken);
        if (current is null || connection is null || current.RevokedAt is not null || current.ExpiresAt <= now)
        {
            return InvalidGrant("Token de renovação inválido ou vencido.");
        }

        if (current.ReplacedAt is { } replacedAt && now - replacedAt > AppToken.ReuseTolerance)
        {
            if (await lifecycle.RevokeAsync(connection, AppConnectionReason.CredentialReuse, client.Definition.Notifications.ReuseText, null, notifyOwners: true, cancellationToken))
            {
                await db.SaveChangesAsync(cancellationToken);
                lifecycle.AfterSave(connection);
                await alerts.RaiseAsync(new Alert(AlertKinds.IntegrationTokenReuse, tenant.Tenant?.Key,
                    "Aplicativo conectado reapresentou um token de renovação substituído; a conexão foi revogada."), cancellationToken);
            }

            return InvalidGrant("Token de renovação já substituído.");
        }

        if (connection.Status != AppConnectionStatus.Active)
        {
            return InvalidGrant("A conexão não está ativa.");
        }

        if (!await db.Users.AnyAsync(u => u.Id == connection.GrantorUserId && u.Status == UserStatus.Active, cancellationToken))
        {
            await lifecycle.SuspendForGrantorAsync(connection.GrantorUserId, cancellationToken);
            return InvalidGrant("Quem autorizou não tem mais acesso.");
        }

        // INT-04 CA 5: renovar com o bqr_ de uma resposta que levou o segredo prova que o aplicativo a gravou; só então o pendente é baixado. Até lá,
        // toda resposta (inclusive a repetição dentro dos 10 s de tolerância) leva o segredo de novo.
        if (current.WebhookSecretVersion is { } carried)
        {
            await subscriptions.ConfirmSecretAsync(connection.Id, carried, cancellationToken);
        }

        var (access, refresh) = Issue(connection.Id, current.FamilyId, now);
        current.ReplaceWith(db.AppTokens.Local.Single(t => t.TokenHash == OpaqueToken.Hash(refresh)).Id, now);
        var secret = await subscriptions.PendingSecretAsync(connection.Id, cancellationToken);
        Carried(refresh, secret);
        await db.SaveChangesAsync(cancellationToken);
        return Response(access, refresh, connection, secret);
    }

    /// <summary>RFC 7009 (CA 22): o aplicativo desconecta do lado dele. Token desconhecido também responde 200.</summary>
    public async Task RevokeAsync(ClientAuthentication client, string? token, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        var app = client.App;
        if (!AppClaims.IsAppToken(token))
        {
            return;
        }

        var hash = OpaqueToken.Hash(token!);
        var connectionId = await db.AppTokens.Where(t => t.TokenHash == hash).Select(t => (Guid?)t.ConnectionId).FirstOrDefaultAsync(cancellationToken);
        var connection = connectionId is null ? null : await db.AppConnections.FirstOrDefaultAsync(c => c.Id == connectionId && c.AppId == app.Id, cancellationToken);
        if (connection is not null && await lifecycle.RevokeAsync(connection, AppConnectionReason.DisconnectedByApp, client.Definition.Notifications.ByAppText, null, notifyOwners: true, cancellationToken))
        {
            await db.SaveChangesAsync(cancellationToken);
            lifecycle.AfterSave(connection);
        }
    }

    private (string Access, string Refresh) Issue(Guid connectionId, Guid familyId, DateTimeOffset now)
    {
        var access = AppClaims.AccessPrefix + OpaqueToken.New();
        var refresh = AppClaims.RefreshPrefix + OpaqueToken.New();
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(access), Kind = AppTokenKind.Access, ConnectionId = connectionId, FamilyId = familyId, CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(refresh), Kind = AppTokenKind.Refresh, ConnectionId = connectionId, FamilyId = familyId, CreatedAt = now, ExpiresAt = now + AppToken.RefreshIdleLifetime,
        });
        return (access, refresh);
    }

    /// <summary>Marca o token de renovação da resposta que leva o segredo com a versão dele (INT-04 CA 5).</summary>
    private void Carried(string refresh, PendingWebhookSecret? secret)
    {
        if (secret is not null)
        {
            var hash = OpaqueToken.Hash(refresh);
            db.AppTokens.Local.Single(t => t.TokenHash == hash).WebhookSecretVersion = secret.Version;
        }
    }

    private static OAuthTokenResponse Response(string access, string refresh, AppConnection connection, PendingWebhookSecret? secret) =>
        new(access, "Bearer", (int)AppToken.AccessLifetime.TotalSeconds, refresh, string.Join(' ', connection.GrantedScopes), connection.Id, secret?.Secret);
}
