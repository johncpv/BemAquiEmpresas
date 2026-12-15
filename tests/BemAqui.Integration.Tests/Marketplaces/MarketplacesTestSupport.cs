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
        (pkce ? ConnectorCapabilities.Variations | ConnectorCapabilities.Pkce : ConnectorCapabilities.Variations) | (RevokesByToken ? ConnectorCapabilities.RevokesByToken : ConnectorCapabilities.None)
        | ConnectorCapabilities.RefreshRotates | (CreatesTestUsers ? ConnectorCapabilities.TestUsers : ConnectorCapabilities.None);

    // ---- MKT-000b1: usuário de teste na conta do dono do aplicativo.

    /// <summary>Declara <see cref="ConnectorCapabilities.TestUsers"/> (por padrão não: o teste liga).</summary>
    public bool CreatesTestUsers { get; set; }

    /// <summary>Resposta da criação: <c>ok</c>, <c>refused</c> (regra do canal), <c>unauthorized</c> (acesso do dono recusado) ou <c>netfail</c>.</summary>
    public string TestUserMode { get; set; } = "ok";

    /// <summary>Cabeçalho de autorização visto em cada criação (o teste confere que é o acesso do dono, recém-obtido).</summary>
    public ConcurrentQueue<string?> TestUserAuthorizations { get; } = new();

    /// <summary>Senha devolvida pelo canal de teste: o canário que nunca pode aparecer em log, auditoria nem lista.</summary>
    public const string PasswordCanary = "SENHA-CANARIO-";

    private int _testUsers;

    public async Task<ConnectorResult<ChannelTestUser>> CreateTestUserAsync(ChannelCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.canal-teste.example/users/test_user");
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        TestUserAuthorizations.Enqueue(request.Headers.Authorization?.ToString());
        switch (TestUserMode)
        {
            case "refused":
                return ConnectorResult<ChannelTestUser>.Fail(ConnectorError.Rejected("test_user_limit_reached", "A conta já tem o máximo de usuários de teste."));
            case "unauthorized":
                return ConnectorResult<ChannelTestUser>.Fail(ConnectorError.Unauthorized());
            case "netfail":
                throw new HttpRequestException("rede caiu na criação do usuário de teste");
        }

        var n = Interlocked.Increment(ref _testUsers);
        var id = (900_000 + n).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ConnectorResult<ChannelTestUser>.Ok(new ChannelTestUser(id, "TESTE" + id, new Secret(PasswordCanary + id)));
    }

    // ---- MKT-00b2: renovação de uso único (como a do levantamento da MKT-000): cada renovação devolve um token de renovação novo e o usado deixa de valer.

    /// <summary>Token de renovação que vale agora, por vendedor. Reusar outro (já girado) dá erro da conta.</summary>
    public ConcurrentDictionary<string, string> CurrentRefresh { get; } = new(StringComparer.Ordinal);

    /// <summary>Comportamento da renovação por vendedor: <c>transient</c>, <c>account</c>, <c>app</c>, <c>crash</c> (gira o token e "perde" a resposta) ou <c>slow:{ms}</c>.</summary>
    public ConcurrentDictionary<string, string> RefreshMode { get; } = new(StringComparer.Ordinal);

    /// <summary>Segredos do aplicativo que o canal aceita na renovação (vazio: qualquer um).</summary>
    public ConcurrentBag<string> AcceptedSecrets { get; } = [];

    /// <summary>Renovações que chegaram ao canal, por vendedor, e os corpos vistos (para o canário).</summary>
    public ConcurrentDictionary<string, int> RefreshCalls { get; } = new(StringComparer.Ordinal);

    public ConcurrentBag<string> RefreshBodies { get; } = [];

    /// <summary>Faz a revogação falhar (desconectar segue mesmo assim).</summary>
    public bool RevokeFails { get; set; }

    private int _rotation;

    /// <summary>Token de renovação inicial de um vendedor (o que a troca do código devolve).</summary>
    public string InitialRefresh(string seller)
    {
        var token = RefreshCanary + seller;
        CurrentRefresh[seller] = token;
        return token;
    }

    public async Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(refreshToken);
        var presented = refreshToken.Reveal();
        var seller = presented.StartsWith(RefreshCanary, StringComparison.Ordinal) ? presented[RefreshCanary.Length..].Split('~')[0] : "?";
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.canal-teste.example/oauth/token")
        {
            Content = new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", presented)]),
        };
        await app.Authenticator.ApplyAsync(request, AppCredentialPlacement.FormBody, cancellationToken);
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        RefreshBodies.Add(body);
        RefreshCalls.AddOrUpdate(seller, 1, (_, n) => n + 1);
        var mode = RefreshMode.TryGetValue(seller, out var m) ? m : "ok";
        if (mode.StartsWith("slow:", StringComparison.Ordinal))
        {
            await Task.Delay(int.Parse(mode[5..], System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
        }

        var secrets = AcceptedSecrets.ToArray();
        if (secrets.Length > 0 && !secrets.Any(x => body.Contains("client_secret=" + Uri.EscapeDataString(x), StringComparison.Ordinal)))
        {
            return ConnectorResult<ChannelTokens>.Fail(ConnectorError.AppUnauthorized());
        }

        switch (mode)
        {
            case "transient":
                return ConnectorResult<ChannelTokens>.Fail(ConnectorError.Transient());
            case "account":
                return ConnectorResult<ChannelTokens>.Fail(ConnectorError.Unauthorized());
            case "app":
                return ConnectorResult<ChannelTokens>.Fail(ConnectorError.AppUnauthorized());
        }

        // Uso único: só o último vale; o já usado é erro da conta (o canal responde invalid_grant).
        if (!CurrentRefresh.TryGetValue(seller, out var current) || current != presented)
        {
            return ConnectorResult<ChannelTokens>.Fail(ConnectorError.Unauthorized());
        }

        var n = Interlocked.Increment(ref _rotation);
        var next = RefreshCanary + seller + "~" + n;
        if (!CurrentRefresh.TryUpdate(seller, next, presented))
        {
            return ConnectorResult<ChannelTokens>.Fail(ConnectorError.Unauthorized());
        }

        if (mode == "crash")
        {
            // O canal girou o token, mas a resposta se perdeu (processo morto entre o canal e a gravação).
            throw new HttpRequestException("resposta perdida depois de girar");
        }

        return ConnectorResult<ChannelTokens>.Ok(new ChannelTokens(new Secret(AccessCanary + seller + "~" + n), new Secret(next), TimeSpan.FromHours(6), TimeSpan.FromDays(180), "read write", seller));
    }

    public ConnectorLimits Limits { get; } = new(
        CallsPerMinutePerAccount: 60,
        CallsPerMinutePerApp: 600,
        AccessLifetime: TimeSpan.FromHours(6),
        NoticeAnswerDeadline: TimeSpan.FromSeconds(5),
        MissedNoticeWindow: TimeSpan.FromDays(2),
        BatchSize: 50,
        Source: "teste: valores montados, sem canal real")
    { MaxAccessLifetime = TimeSpan.FromHours(12), MaxRefreshLifetime = TimeSpan.FromDays(200), NoticeSourcesUrl = OfficialSourcesUrl, TestUserLimit = 3 };

    /// <summary>Página "oficial" de origens do canal de teste (MKT-00c3): o "Sincronizar" nunca a lê de verdade; o teste troca o leitor.</summary>
    public static readonly Uri OfficialSourcesUrl = new("https://canal-teste.example/origens-dos-avisos");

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
        var good = new Secret(InitialRefresh(seller));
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
        if (RevokeFails)
        {
            throw new HttpRequestException("revogação falhou");
        }

        Revoked.Add(call.Account.SellerId);
    }

    // ---- MKT-00c2: avisos no formato do canal de teste: {"user_id":"S1","application_id":"cliente-test","topic":"orders","resource":"/orders/123"}.

    /// <summary>Tópicos do canal de teste traduzidos para os neutros.</summary>
    public static readonly IReadOnlyDictionary<string, string> TestTopics = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["orders"] = BemAqui.Marketplaces.Domain.ChannelNoticeTopics.Order,
        ["items"] = BemAqui.Marketplaces.Domain.ChannelNoticeTopics.Listing,
        ["shipments"] = BemAqui.Marketplaces.Domain.ChannelNoticeTopics.Shipment,
    };

    /// <summary>Lê o aviso do canal de teste; corpo com <c>"boom"</c> faz o conector lançar (o núcleo trata como ilegível).</summary>
    public ChannelNotice? ParseNotification(ReadOnlyMemory<byte> body)
    {
        using var document = System.Text.Json.JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("boom", out _))
        {
            throw new InvalidOperationException("conector de teste explodiu");
        }

        var topic = root.GetProperty("topic").GetString();
        if (topic is null || !TestTopics.TryGetValue(topic, out var neutral))
        {
            return null;
        }

        // O recurso vem como caminho ("/orders/123"): o conector tira o id do fim; o núcleo nunca usa o recurso como endereço.
        var resource = root.GetProperty("resource").GetString() ?? string.Empty;
        var prefix = "/" + topic + "/";
        var id = resource.StartsWith(prefix, StringComparison.Ordinal) ? resource[prefix.Length..] : resource;
        var user = root.GetProperty("user_id");
        var seller = user.ValueKind == System.Text.Json.JsonValueKind.Number ? user.GetRawText() : user.GetString()!;
        var app = root.TryGetProperty("application_id", out var a) ? a.ToString() : null;
        return new ChannelNotice(seller, app, neutral, id);
    }

    public IReadOnlyDictionary<string, string> NoticeResourceFormats { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [BemAqui.Marketplaces.Domain.ChannelNoticeTopics.Order] = "^[0-9]{1,20}$",
        [BemAqui.Marketplaces.Domain.ChannelNoticeTopics.Listing] = "^ITM[0-9]{1,20}$",
        [BemAqui.Marketplaces.Domain.ChannelNoticeTopics.Shipment] = "^[0-9]{1,20}$",
    };

    /// <summary>O vendedor do código <c>tipo:vendedor</c> (ou o próprio código).</summary>
    public static string SellerOf(string code) => code.Contains(':', StringComparison.Ordinal) ? code[(code.IndexOf(':', StringComparison.Ordinal) + 1)..] : code;
}
