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

    /// <summary>A credencial do aplicativo para quem monta o <see cref="ChannelApp"/> neste arquivo (o acesso do dono do aplicativo, MKT-01b2).</summary>
    internal static IChannelAppAuthenticator AppCredentialFor(string clientId, Secret secret) => new AppCredential(clientId, secret);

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

    // ---- MKT-00b2: renovação atômica (trava com dono e geração), reautorizar e segredo do aplicativo novo e antigo juntos.

    /// <summary>Estado da renovação da conta, sem nenhum segredo: geração, validades, trava e espera. Nulo se a conta não tem token.</summary>
    public Task<TokenState?> StateAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        db.ChannelAccountTokens.AsNoTracking().Where(t => t.Id == accountId)
            .Select(t => new TokenState(t.RefreshGeneration, t.AccessExpiresAt, t.RefreshExpiresAt, t.RefreshingUntil, t.RefreshOwner, t.RefreshNotBefore, t.LastRefreshedAt,
                t.FailedRefreshes, t.RefreshCipher != null, t.LastErrorCode))
            .Cast<TokenState?>().FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Toma a trava com dono (CA 3): só se a geração ainda é a lida e a trava está livre ou vencida. Uma linha afetada = esta execução é a dona até
    /// <paramref name="until"/>; zero = outra renova ou já renovou.
    /// </summary>
    public async Task<bool> TryLockAsync(Guid accountId, int generation, Guid owner, DateTimeOffset until, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        await db.ChannelAccountTokens
            .Where(t => t.Id == accountId && t.RefreshGeneration == generation && (t.RefreshingUntil == null || t.RefreshingUntil <= now))
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.RefreshingUntil, (DateTimeOffset?)until).SetProperty(t => t.RefreshOwner, (Guid?)owner), cancellationToken) == 1;

    /// <summary>O token de renovação, decifrado em memória, só para o dono da trava. Nulo se não há, não decifra ou a trava não é mais deste dono.</summary>
    public async Task<Secret?> RevealRefreshAsync(Guid accountId, Guid owner, CancellationToken cancellationToken = default)
    {
        var cipher = await db.ChannelAccountTokens.AsNoTracking().Where(t => t.Id == accountId && t.RefreshOwner == owner).Select(t => t.RefreshCipher).FirstOrDefaultAsync(cancellationToken);
        if (cipher is null)
        {
            return null;
        }

        try
        {
            return secrets.Unprotect(Scope, SecretKind.MarketplaceRefreshToken, accountId, cipher);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// Grava a renovação num único <c>UPDATE</c> condicionado à geração lida <b>e ao dono</b> (CA 3): os dois tokens cifrados (o de renovação só se o canal
    /// devolveu um novo), as validades da resposta, a geração + 1, a trava e a espera nulas. Quem não é mais o dono não grava nada (devolve falso).
    /// </summary>
    public async Task<bool> CommitRenewalAsync(Guid accountId, int generation, Guid owner, ChannelTokens fresh, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        var access = secrets.Protect(Scope, SecretKind.MarketplaceToken, accountId, fresh.AccessToken);
        var refresh = fresh.RefreshToken is { } r ? secrets.Protect(Scope, SecretKind.MarketplaceRefreshToken, accountId, r) : null;
        var accessExpires = now + (fresh.AccessLifetime ?? TimeSpan.Zero);
        DateTimeOffset? refreshExpires = fresh.RefreshLifetime is { } life ? now + life : null;
        var mine = db.ChannelAccountTokens.Where(t => t.Id == accountId && t.RefreshGeneration == generation && t.RefreshOwner == owner);
        var rows = refresh is null
            ? await mine.ExecuteUpdateAsync(u => u
                .SetProperty(t => t.AccessCipher, access).SetProperty(t => t.AccessExpiresAt, accessExpires)
                .SetProperty(t => t.RefreshExpiresAt, t => refreshExpires ?? t.RefreshExpiresAt)
                .SetProperty(t => t.RefreshGeneration, generation + 1).SetProperty(t => t.RefreshingUntil, (DateTimeOffset?)null).SetProperty(t => t.RefreshOwner, (Guid?)null)
                .SetProperty(t => t.RefreshNotBefore, (DateTimeOffset?)null).SetProperty(t => t.LastRefreshedAt, (DateTimeOffset?)now)
                .SetProperty(t => t.LastErrorCode, (string?)null).SetProperty(t => t.FailedRefreshes, 0), cancellationToken)
            : await mine.ExecuteUpdateAsync(u => u
                .SetProperty(t => t.AccessCipher, access).SetProperty(t => t.RefreshCipher, refresh).SetProperty(t => t.AccessExpiresAt, accessExpires)
                .SetProperty(t => t.RefreshExpiresAt, t => refreshExpires ?? t.RefreshExpiresAt)
                .SetProperty(t => t.RefreshGeneration, generation + 1).SetProperty(t => t.RefreshingUntil, (DateTimeOffset?)null).SetProperty(t => t.RefreshOwner, (Guid?)null)
                .SetProperty(t => t.RefreshNotBefore, (DateTimeOffset?)null).SetProperty(t => t.LastRefreshedAt, (DateTimeOffset?)now)
                .SetProperty(t => t.LastErrorCode, (string?)null).SetProperty(t => t.FailedRefreshes, 0), cancellationToken);
        return rows == 1;
    }

    /// <summary>Solta a trava, só se o dono é este (CA 6): registra o código do erro, soma a falha e, com <paramref name="notBefore"/>, a espera crescente.</summary>
    public async Task ReleaseLockAsync(Guid accountId, Guid owner, string errorCode, DateTimeOffset? notBefore, CancellationToken cancellationToken = default) =>
        await db.ChannelAccountTokens.Where(t => t.Id == accountId && t.RefreshOwner == owner)
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.RefreshingUntil, (DateTimeOffset?)null).SetProperty(t => t.RefreshOwner, (Guid?)null)
                .SetProperty(t => t.LastErrorCode, errorCode).SetProperty(t => t.FailedRefreshes, t => t.FailedRefreshes + 1)
                .SetProperty(t => t.RefreshNotBefore, notBefore), cancellationToken);

    /// <summary>Contas com token cujo acesso vence até <paramref name="until"/> e sem espera pendente (o recorrente renova estas).</summary>
    public async Task<IReadOnlyList<Guid>> DueAsync(DateTimeOffset until, DateTimeOffset now, CancellationToken cancellationToken = default) =>
        await db.ChannelAccountTokens.AsNoTracking()
            .Where(t => t.RefreshCipher != null && t.AccessExpiresAt <= until && (t.RefreshNotBefore == null || t.RefreshNotBefore <= now))
            .Select(t => t.Id).ToListAsync(cancellationToken);

    /// <summary>Contas cuja renovação vence até <paramref name="until"/> (o aviso "O acesso à conta vence em {N} dias").</summary>
    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> RefreshEndingAsync(DateTimeOffset until, CancellationToken cancellationToken = default) =>
        await db.ChannelAccountTokens.AsNoTracking().Where(t => t.RefreshExpiresAt != null && t.RefreshExpiresAt <= until)
            .Select(t => new { t.Id, t.RefreshExpiresAt }).ToDictionaryAsync(t => t.Id, t => t.RefreshExpiresAt!.Value, cancellationToken);

    /// <summary>Fim da validade da renovação da conta (só a data, nunca o token), para o aviso no detalhe.</summary>
    public Task<DateTimeOffset?> RefreshExpiresAtAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        db.ChannelAccountTokens.AsNoTracking().Where(t => t.Id == accountId).Select(t => t.RefreshExpiresAt).FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// "Reautorizar" (CA 16): troca os tokens da conta pelos recém-obtidos, na transação de quem chama. A geração avança, então uma renovação em voo com a geração
    /// antiga não grava por cima. Conta sem linha (apagada na saída da empresa) ganha uma nova.
    /// </summary>
    public async Task ReplaceAsync(Guid accountId, ChannelTokens tokens, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var row = await db.ChannelAccountTokens.FirstOrDefaultAsync(t => t.Id == accountId, cancellationToken);
        if (row is null)
        {
            Store(accountId, tokens, now);
            return;
        }

        _replaced[accountId] = (tokens, now);
        ApplyReplace(row, tokens, now);
    }

    private void ApplyReplace(ChannelAccountToken row, ChannelTokens tokens, DateTimeOffset now) =>
        row.Replace(secrets.Protect(Scope, SecretKind.MarketplaceToken, row.Id, tokens.AccessToken),
            tokens.RefreshToken is { } r ? secrets.Protect(Scope, SecretKind.MarketplaceRefreshToken, row.Id, r) : null,
            now + (tokens.AccessLifetime ?? TimeSpan.Zero), tokens.RefreshLifetime is { } life ? now + life : null, tokens.Scopes, now);

    private readonly Dictionary<Guid, (ChannelTokens Tokens, DateTimeOffset Now)> _replaced = [];

    /// <summary>Código e texto do 409 quando a gravação conflita duas vezes.</summary>
    public const string TryAgainCode = "try_again";

    public const string TryAgainMessage = "Outra operação mudou esta conta ao mesmo tempo. Tente de novo.";

    /// <summary>
    /// Grava a unidade de trabalho de quem trocou ou apagou tokens (reautorizar, desconectar, saída, liberar vendedor). Uma renovação concorrente muda a linha de
    /// tokens (versão) entre a leitura e a gravação: o conflito só na linha de tokens é relido e a mesma operação é refeita uma vez (apagar continua apagando;
    /// trocar grava o par recém-obtido por cima, com a geração avançada). Conflito de novo, ou na linha da conta, devolve falso: quem chama responde 409 "Tente
    /// de novo", nunca 500 (revisão de segurança do PR #364, item 8).
    /// </summary>
    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return true;
            }
            catch (DbUpdateConcurrencyException ex) when (attempt == 0 && ex.Entries.All(e => e.Entity is ChannelAccountToken))
            {
                foreach (var entry in ex.Entries)
                {
                    var deleting = entry.State == EntityState.Deleted;
                    var id = ((ChannelAccountToken)entry.Entity).Id;
                    await entry.ReloadAsync(cancellationToken);
                    if (entry.State == EntityState.Detached)
                    {
                        // A linha sumiu no meio: apagar já está feito; trocar grava uma linha nova.
                        if (!deleting && _replaced.TryGetValue(id, out var gone))
                        {
                            Store(id, gone.Tokens, gone.Now);
                        }

                        continue;
                    }

                    if (deleting)
                    {
                        entry.State = EntityState.Deleted;
                    }
                    else if (_replaced.TryGetValue(id, out var again))
                    {
                        ApplyReplace((ChannelAccountToken)entry.Entity, again.Tokens, again.Now);
                    }
                }
            }
            catch (DbUpdateConcurrencyException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// O aplicativo com o segredo atual e, durante a troca (CA 12), também com o anterior, nesta ordem: quem chama usa o atual e, diante de erro do aplicativo,
    /// repete uma vez com o anterior. Os segredos só existem dentro dos autenticadores.
    /// </summary>
    public async Task<IReadOnlyList<ChannelApp>> AppCandidatesAsync(MarketplaceAppInfo app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        var list = new List<ChannelApp>(2);
        if (await appCredentials.RevealSecretAsync(app.Channel, cancellationToken) is { } current)
        {
            list.Add(new ChannelApp(app.ClientId, app.RedirectUri, new AppCredential(app.ClientId, current)));
        }

        if (await appCredentials.RevealPreviousSecretAsync(app.Channel, cancellationToken) is { } previous)
        {
            list.Add(new ChannelApp(app.ClientId, app.RedirectUri, new AppCredential(app.ClientId, previous)));
        }

        return list;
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

/// <summary>
/// O acesso do dono do aplicativo (MKT-01b2), para a conferência dos avisos perdidos, que é uma por aplicativo e roda fora de empresa. Fica no arquivo do serviço
/// de tokens porque é a única peça que lê o segredo do aplicativo (teste de arquitetura). Decifra o segredo, pede o acesso ao conector e devolve só o
/// autenticador: o token fica em memória, nunca é gravado nem vai a log, e vale só para a conferência que o pediu.
/// </summary>
public sealed class ChannelAppOwnerAccess(IMarketplaceAppCredentials appCredentials)
{
    /// <summary>Código do erro quando o segredo do aplicativo não está configurado.</summary>
    public const string SecretMissingCode = "app_secret_missing";

    public async Task<ConnectorResult<IChannelAuthenticator>> AuthenticateAsync(MarketplaceAppInfo app, IMarketplaceConnector connector, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(connector);
        var secret = await appCredentials.RevealSecretAsync(app.Channel, cancellationToken);
        if (secret is null)
        {
            return ConnectorResult<IChannelAuthenticator>.Fail(ConnectorError.Rejected(SecretMissingCode, "O segredo do aplicativo não está configurado."));
        }

        var channelApp = new ChannelApp(app.ClientId, app.RedirectUri, ChannelTokenStore.AppCredentialFor(app.ClientId, secret));
        var maxAccess = app.MaxAccessLifetimeSeconds is { } a ? TimeSpan.FromSeconds(a) : connector.Limits.MaxAccessLifetime;
        var checkedTokens = ConnectorGuard.CheckTokens(await connector.RequestAppAccessAsync(channelApp, cancellationToken), maxAccess, connector.Limits.MaxRefreshLifetime, requireRefresh: false);
        return checkedTokens.IsSuccess
            ? ConnectorResult<IChannelAuthenticator>.Ok(ChannelTokenStore.ForFreshTokens(checkedTokens.Value))
            : ConnectorResult<IChannelAuthenticator>.Fail(checkedTokens.Error!);
    }
}

/// <summary>Estado da renovação de uma conta (MKT-00b2), sem segredo: o que a renovação precisa para decidir e para comparar e trocar.</summary>
public sealed record TokenState(
    int Generation,
    DateTimeOffset AccessExpiresAt,
    DateTimeOffset? RefreshExpiresAt,
    DateTimeOffset? RefreshingUntil,
    Guid? Owner,
    DateTimeOffset? NotBefore,
    DateTimeOffset? LastRefreshedAt,
    int FailedRefreshes,
    bool HasRefresh,
    string? LastErrorCode = null);
