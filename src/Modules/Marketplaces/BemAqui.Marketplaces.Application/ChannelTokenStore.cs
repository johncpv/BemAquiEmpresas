using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application;

/// <summary>
/// Serviço de tokens (MKT-00b1 CA 7, A-3, S-12): a <b>única</b> peça do módulo que cifra e decifra <c>SecretKind.MarketplaceToken</c> (token da conta e
/// verificador do PKCE) e que lê o segredo do aplicativo (<see cref="IMarketplaceAppCredentials"/>). Decifra na hora, em memória, e entrega ao conector só
/// autenticadores: o conector nunca recebe token nem segredo como texto. Teste de arquitetura reprova outra referência.
/// </summary>
public sealed class ChannelTokenStore(IMarketplacesDb db, ISecretProtector secrets, IMarketplaceAppCredentials appCredentials, ITenantContext tenant)
{
    private SecretScope Scope => SecretScope.ForTenant(tenant.Tenant?.Id ?? throw new InvalidOperationException("Serviço de tokens fora de um tenant."));

    /// <summary>Cifra o verificador do PKCE com o id do <c>oauth_state</c> como item (modelo §8).</summary>
    public string ProtectVerifier(Guid stateId, Secret verifier) => secrets.Protect(Scope, SecretKind.MarketplaceToken, stateId, verifier);

    /// <summary>O verificador do PKCE do início, ou nulo se não há (exceção de PKCE) ou não decifra.</summary>
    public Secret? RevealVerifier(OAuthState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.PkceVerifierCipher is not { Length: > 0 } cipher)
        {
            return null;
        }

        try
        {
            return secrets.Unprotect(Scope, SecretKind.MarketplaceToken, state.Id, cipher);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>O aplicativo para montar a URL de autorização: sem segredo (o autenticador recusa aplicar).</summary>
    public static ChannelApp PublicApp(MarketplaceAppInfo app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return new ChannelApp(app.ClientId, app.RedirectUri, NoAppCredential.Instance);
    }

    /// <summary>O aplicativo com o autenticador que aplica o segredo (lido do catálogo e decifrado agora); nulo se o segredo não está configurado.</summary>
    public async Task<ChannelApp?> AppAsync(MarketplaceAppInfo app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        var secret = await appCredentials.RevealSecretAsync(app.Channel, cancellationToken);
        return secret is null ? null : new ChannelApp(app.ClientId, app.RedirectUri, new AppCredential(app.ClientId, secret));
    }

    /// <summary>Autenticador com os tokens recém-obtidos, só em memória (ler o vendedor e, se preciso, revogar antes de gravar).</summary>
    public static IChannelAuthenticator ForFreshTokens(ChannelTokens tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        return new BearerAuthenticator(_ => ValueTask.FromResult<Secret?>(tokens.AccessToken));
    }

    /// <summary>
    /// Grava os tokens da conta, cifrados com o id da conta como item, na transação de quem chama (CA 13). As validades vêm da <b>resposta</b> do canal, já
    /// conferidas pelo <see cref="ConnectorGuard.CheckTokens"/>.
    /// </summary>
    public ChannelAccountToken Store(Guid accountId, ChannelTokens tokens, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var access = secrets.Protect(Scope, SecretKind.MarketplaceToken, accountId, tokens.AccessToken);
        var refresh = tokens.RefreshToken is { } r ? secrets.Protect(Scope, SecretKind.MarketplaceRefreshToken, accountId, r) : null;
        var row = ChannelAccountToken.Create(accountId, access, refresh, now + (tokens.AccessLifetime ?? TimeSpan.Zero),
            tokens.RefreshLifetime is { } life ? now + life : null, tokens.Scopes, now);
        db.ChannelAccountTokens.Add(row);
        return row;
    }

    /// <summary>
    /// Autenticador de uma conta gravada (fila de chamadas, MKT-00d1): a cada chamada lê a linha, decifra o token de acesso em memória e aplica. Conta sem token
    /// ou token que não decifra: a chamada sai sem credencial e o canal responde "não autorizado".
    /// </summary>
    public IChannelAuthenticator ForAccount(Guid accountId) => new BearerAuthenticator(async ct =>
    {
        var cipher = await db.ChannelAccountTokens.AsNoTracking().Where(t => t.Id == accountId).Select(t => t.AccessCipher).FirstOrDefaultAsync(ct);
        if (cipher is null)
        {
            return null;
        }

        try
        {
            return secrets.Unprotect(Scope, SecretKind.MarketplaceToken, accountId, cipher);
        }
        catch (CryptographicException)
        {
            return null;
        }
    });

    /// <summary>Apaga os tokens da conta (desconectar, liberar vendedor), na transação de quem chama.</summary>
    public async Task DeleteAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var row = await db.ChannelAccountTokens.FirstOrDefaultAsync(t => t.Id == accountId, cancellationToken);
        if (row is not null)
        {
            db.ChannelAccountTokens.Remove(row);
        }
    }

    private sealed class BearerAuthenticator(Func<CancellationToken, ValueTask<Secret?>> token) : IChannelAuthenticator
    {
        public async ValueTask ApplyAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (await token(cancellationToken) is { } value)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", value.Reveal());
            }
        }

        public override string ToString() => "BearerAuthenticator";
    }

    /// <summary>Credencial do aplicativo: no corpo do formulário (acrescenta <c>client_id</c> e <c>client_secret</c>) ou em Basic.</summary>
    private sealed class AppCredential(string clientId, Secret secret) : IChannelAppAuthenticator
    {
        public async ValueTask ApplyAsync(HttpRequestMessage request, AppCredentialPlacement placement, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (placement == AppCredentialPlacement.BasicHeader)
            {
                var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.EscapeDataString(clientId) + ":" + Uri.EscapeDataString(secret.Reveal())));
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
                return;
            }

            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var extra = "client_id=" + Uri.EscapeDataString(clientId) + "&client_secret=" + Uri.EscapeDataString(secret.Reveal());
            request.Content = new StringContent(body.Length == 0 ? extra : body + "&" + extra, Encoding.UTF8, "application/x-www-form-urlencoded");
        }

        public override string ToString() => "AppCredential";
    }

    /// <summary>O aplicativo sem segredo, para montar a URL de autorização: aplicar é erro de programação.</summary>
    private sealed class NoAppCredential : IChannelAppAuthenticator
    {
        public static readonly NoAppCredential Instance = new();

        public ValueTask ApplyAsync(HttpRequestMessage request, AppCredentialPlacement placement, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("A credencial do aplicativo não está disponível para montar a URL de autorização.");
    }
}
