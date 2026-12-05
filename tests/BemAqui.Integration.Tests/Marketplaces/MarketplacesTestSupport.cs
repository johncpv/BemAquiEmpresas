using System.Collections.Concurrent;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.SharedKernel;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Autenticador de teste: só marca que foi aplicado (o conector nunca recebe o token cru).</summary>
internal sealed class FakeAuthenticator : IChannelAuthenticator
{
    public int Applied { get; private set; }

    public ValueTask ApplyAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        Applied++;
        return ValueTask.CompletedTask;
    }
}

/// <summary>O que o conector de teste viu numa troca de código (MKT-00b1 CA 10): o verificador, o corpo com a credencial do aplicativo e o cabeçalho da leitura do vendedor.</summary>
internal sealed record ExchangeSeen(string Code, string? Verifier, string Body, string? SellerAuthorization);

/// <summary>
/// Conector de teste (MKT-00a CA 9 e 10; MKT-00b1): só existe nos projetos de teste e responde com dados montados. O <c>RequiredModule</c> é um código que já
/// existe no <c>ModuleCatalog</c> com <c>view</c> e <c>edit</c>, fora de todos os perfis, escolhido pelo teste; nenhum módulo "de teste" entra no catálogo.
/// O vendedor pedido define a resposta: <c>ok</c>, <c>html</c> (apelido de marcação), <c>huge</c> (apelido gigante), <c>slash</c> (id com barra) e <c>msg</c> (rejeitado com mensagem suja).
/// Na troca do código, o código define a resposta: <c>ok:{vendedor}</c>, <c>transient</c>, <c>app</c> (credencial do aplicativo recusada), <c>owner</c> (não é
/// o titular), <c>norefresh:</c>, <c>neglife:</c>, <c>hugelife:</c>, <c>nolife:</c>, <c>hugescopes:</c> e <c>badseller</c>. Os tokens levam o canário.
/// </summary>
internal sealed class TestConnector(string channel, string requiredModule, string displayName = "Canal de teste", bool pkce = true) : IMarketplaceConnector
{
    public const string AuthorizationHost = "autorizacao.canal-teste.example";
    public const string AccessCanary = "ACESSO-CANARIO-";
    public const string RefreshCanary = "RENOVACAO-CANARIO-";

    public string Channel { get; } = channel;

    public string DisplayName { get; } = displayName;

    public string RequiredModule { get; } = requiredModule;

    /// <summary>Declara <see cref="ConnectorCapabilities.RevokesByToken"/> (achado I-2): por padrão não, como o Mercado Livre; o teste liga para ver os dois caminhos.</summary>
    public bool RevokesByToken { get; set; }

    public ConnectorCapabilities Capabilities =>
        (pkce ? ConnectorCapabilities.Variations | ConnectorCapabilities.Pkce : ConnectorCapabilities.Variations) | (RevokesByToken ? ConnectorCapabilities.RevokesByToken : ConnectorCapabilities.None);

    public ConnectorLimits Limits { get; } = new(
        CallsPerMinutePerAccount: 60,
        CallsPerMinutePerApp: 600,
        AccessLifetime: TimeSpan.FromHours(6),
        NoticeAnswerDeadline: TimeSpan.FromSeconds(5),
        MissedNoticeWindow: TimeSpan.FromDays(2),
        BatchSize: 50,
        Source: "teste: valores montados, sem canal real")
    { MaxAccessLifetime = TimeSpan.FromHours(12), MaxRefreshLifetime = TimeSpan.FromDays(200) };

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [AuthorizationHost];

    /// <summary>Trocas vistas, pelo código (o teste confere o verificador e a credencial do aplicativo).</summary>
    public ConcurrentDictionary<string, ExchangeSeen> Exchanges { get; } = new(StringComparer.Ordinal);

    /// <summary>Vendedores cujo acesso recém-obtido foi revogado.</summary>
    public ConcurrentBag<string> Revoked { get; } = [];

    /// <summary>Último desafio do PKCE pedido na URL de autorização, por state.</summary>
    public ConcurrentDictionary<string, string?> Challenges { get; } = new(StringComparer.Ordinal);

    public async Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var probe = new HttpRequestMessage(HttpMethod.Get, "https://api.canal-teste.example/me");
        await call.Authenticator.ApplyAsync(probe, cancellationToken);
        foreach (var (code, seen) in Exchanges)
        {
            if (seen.SellerAuthorization is null && probe.Headers.Authorization?.Parameter is { } token && token == AccessCanary + SellerOf(code))
            {
                Exchanges[code] = seen with { SellerAuthorization = probe.Headers.Authorization.ToString() };
            }
        }

        ConnectorResult<SellerInfo> result = call.Account.SellerId switch
        {
            "html" => ConnectorResult<SellerInfo>.Ok(new SellerInfo("html", "<img src=x onerror=alert(1)>\n<b>Loja</b>", "normal")),
            "huge" => ConnectorResult<SellerInfo>.Ok(new SellerInfo("huge", new string('x', 5000), "normal")),
            "slash" => ConnectorResult<SellerInfo>.Ok(new SellerInfo("../admin/1", "Loja Teste", "normal")),
            "msg" => ConnectorResult<SellerInfo>.Fail(ConnectorError.Rejected("bad code!", "<html>\n<body>erro</body></html>")),
            "sellernet" => throw new HttpRequestException("rede caiu na leitura do vendedor"),
            "limited" => ConnectorResult<SellerInfo>.Fail(ConnectorError.RateLimited(ConnectorScope.App, TimeSpan.FromSeconds(30))),
            _ => ConnectorResult<SellerInfo>.Ok(new SellerInfo(call.Account.SellerId, "Loja Teste", "normal")),
        };
        return result;
    }

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge)
    {
        ArgumentNullException.ThrowIfNull(app);
        Challenges[state] = pkceChallenge;
        var query = "response_type=code&client_id=" + Uri.EscapeDataString(app.ClientId) + "&redirect_uri=" + Uri.EscapeDataString(app.RedirectUri.AbsoluteUri)
            + "&state=" + Uri.EscapeDataString(state) + (pkceChallenge is null ? string.Empty : "&code_challenge=" + pkceChallenge + "&code_challenge_method=S256");
        return new Uri("https://" + AuthorizationHost + "/authorize?" + query);
    }

    public async Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(code);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.canal-teste.example/oauth/token")
        {
            Content = new FormUrlEncodedContent([new("grant_type", "authorization_code"), new("code", code.Reveal())]),
        };
        await app.Authenticator.ApplyAsync(request, AppCredentialPlacement.FormBody, cancellationToken);
        var text = code.Reveal();
        Exchanges[text] = new ExchangeSeen(text, pkceVerifier?.Reveal(), await request.Content!.ReadAsStringAsync(cancellationToken), null);
        if (text.StartsWith("netfail", StringComparison.Ordinal))
        {
            throw new HttpRequestException("rede caiu na troca do código");
        }

        var seller = SellerOf(text);
        ChannelTokens Tokens(Secret? refresh = null, TimeSpan? life = null, string? scopes = "read write", string? sellerId = null) =>
            new(new Secret(AccessCanary + seller), refresh, life, TimeSpan.FromDays(180), scopes, sellerId ?? seller);
        var good = new Secret(RefreshCanary + seller);
        return text switch
        {
            "transient" => ConnectorResult<ChannelTokens>.Fail(ConnectorError.Transient()),
            "app" => ConnectorResult<ChannelTokens>.Fail(ConnectorError.AppUnauthorized()),
            "owner" => ConnectorResult<ChannelTokens>.Fail(ConnectorError.Rejected("not_account_owner", "Operador não autoriza.")),
            "badseller" => ConnectorResult<ChannelTokens>.Ok(Tokens(good, TimeSpan.FromHours(6), sellerId: "../admin")),
            _ when text.StartsWith("norefresh:", StringComparison.Ordinal) => ConnectorResult<ChannelTokens>.Ok(Tokens(null, TimeSpan.FromHours(6))),
            _ when text.StartsWith("neglife:", StringComparison.Ordinal) => ConnectorResult<ChannelTokens>.Ok(Tokens(good, TimeSpan.FromHours(-1))),
            _ when text.StartsWith("nolife:", StringComparison.Ordinal) => ConnectorResult<ChannelTokens>.Ok(Tokens(good, null)),
            _ when text.StartsWith("hugelife:", StringComparison.Ordinal) => ConnectorResult<ChannelTokens>.Ok(Tokens(good, TimeSpan.FromDays(30))),
            _ when text.StartsWith("hugescopes:", StringComparison.Ordinal) => ConnectorResult<ChannelTokens>.Ok(Tokens(good, TimeSpan.FromHours(6), new string('s', 900))),
            _ => ConnectorResult<ChannelTokens>.Ok(Tokens(good, TimeSpan.FromHours(6))),
        };
    }

    public async Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.canal-teste.example/oauth/revoke");
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        Revoked.Add(call.Account.SellerId);
    }

    /// <summary>O vendedor do código <c>tipo:vendedor</c> (ou o próprio código).</summary>
    public static string SellerOf(string code) => code.Contains(':', StringComparison.Ordinal) ? code[(code.IndexOf(':', StringComparison.Ordinal) + 1)..] : code;
}
