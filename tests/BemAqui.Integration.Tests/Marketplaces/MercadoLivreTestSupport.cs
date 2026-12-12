using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>As respostas saneadas da MKT-000 (pasta <c>Samples/mercadolivre</c>, com o índice): lidas da árvore do repositório, nunca de chamada real.</summary>
internal static class MercadoLivreSamples
{
    public static string Folder { get; } = FindFolder();

    public static string Read(string file) => File.ReadAllText(Path.Combine(Folder, file));

    public static byte[] Bytes(string file) => Encoding.UTF8.GetBytes(Read(file));

    /// <summary>Raiz do repositório (onde está a solução): a pasta de exemplos é lida da árvore, como a varredura de dado real. Sobe a partir do arquivo-fonte, porque no container os binários ficam fora da árvore.</summary>
    public static string RepositoryRoot() => OpenApiDocumentTests.RepositoryRoot();

    private static string FindFolder() => Path.Combine(RepositoryRoot(), "tests", "BemAqui.Integration.Tests", "Marketplaces", "Samples", "mercadolivre");
}

/// <summary>Uma chamada que o canal falso recebeu: método, endereço, corpo e o cabeçalho de autorização (o teste confere o PKCE e o autenticador).</summary>
internal sealed record FakeChannelCall(HttpMethod Method, Uri Uri, string Body, string? Authorization);

/// <summary>
/// Servidor HTTP falso do Mercado Livre (MKT-01a), servindo as respostas saneadas da MKT-000 com o vendedor e os tokens trocados por valores do teste.
/// O código da troca define a resposta: <c>ok-{vendedor}</c>, <c>outro-{vendedor}</c> (conta de outro site), <c>app-…</c> (credencial do aplicativo
/// recusada), <c>dono-…</c> (operador), <c>concessao-…</c> (concessão inválida). Com um desafio registrado para o código, o verificador precisa bater (S256).
/// </summary>
internal sealed class FakeMercadoLivre
{
    public const string AccessPrefix = "APP_USR-EXEMPLO-ACESSO-";
    public const string RefreshPrefix = "TG-EXEMPLO-RENOVACAO-";

    public ConcurrentQueue<FakeChannelCall> Calls { get; } = new();

    /// <summary>Desafio do PKCE esperado por código (o que a URL de autorização levou).</summary>
    public ConcurrentDictionary<string, string> Challenges { get; } = new(StringComparer.Ordinal);

    /// <summary>Vendedores cuja revogação falha (desconectar segue mesmo assim).</summary>
    public ConcurrentDictionary<string, bool> RevokeFails { get; } = new(StringComparer.Ordinal);

    /// <summary>Vendedores de outro site.</summary>
    private readonly ConcurrentDictionary<string, bool> _otherSite = new(StringComparer.Ordinal);

    /// <summary>MKT-01b: avisos perdidos montados por tópico do canal (cada item é o JSON de um aviso, com ids fictícios).</summary>
    public ConcurrentDictionary<string, List<string>> Missed { get; } = new(StringComparer.Ordinal);

    /// <summary>MKT-01b: página da lista de perdidos que falha (tópico → deslocamento), para a falha no meio da conferência.</summary>
    public ConcurrentDictionary<string, int> MissedFailAt { get; } = new(StringComparer.Ordinal);

    /// <summary>Revisão de segurança M2: o canal recusa a lista de perdidos com o token do vendedor (403).</summary>
    public bool MissedRefused { get; set; }

    /// <summary>MKT-01b2: prefixo do acesso do dono do aplicativo (fictício). A lista de perdidos só é lida com ele; o token do vendedor recebe 403.</summary>
    public const string OwnerPrefix = "APP_USR-EXEMPLO-DONO-";

    /// <summary>MKT-01b2: o canal recusa a credencial do aplicativo no pedido de acesso do dono.</summary>
    public bool AppAccessRefused { get; set; }

    /// <summary>MKT-01c: anúncios montados por vendedor, na ordem da busca (cada item é o JSON do anúncio, com ids fictícios).</summary>
    public ConcurrentDictionary<string, List<JsonObject>> Listings { get; } = new(StringComparer.Ordinal);

    /// <summary>MKT-01c: deslocamento máximo aceito na paginação comum (acima disso, 400, como o canal faz com listas grandes).</summary>
    public int MaxOffset { get; set; } = 1000;

    /// <summary>Um anúncio montado (F5, F8): sem variações, à venda pelo vendedor, com SKU no atributo, ids fictícios.</summary>
    public static JsonObject Item(string id, string seller, string title = "Mesa de exemplo", decimal price = 100m, int quantity = 3, string? sku = null) => new()
    {
        ["id"] = id,
        ["site_id"] = "MLB",
        ["title"] = title,
        ["seller_id"] = long.Parse(seller, System.Globalization.CultureInfo.InvariantCulture),
        ["price"] = price,
        ["currency_id"] = "BRL",
        ["available_quantity"] = quantity,
        ["status"] = "active",
        ["permalink"] = "https://produto.mercadolivre.com.br/" + id[..3] + "-" + id[3..] + "-exemplo-_JM",
        ["catalog_listing"] = false,
        ["shipping"] = new JsonObject { ["mode"] = "me2", ["logistic_type"] = "drop_off" },
        ["tags"] = new JsonArray("good_quality_thumbnail"),
        ["attributes"] = new JsonArray(new JsonObject { ["id"] = "SELLER_SKU", ["name"] = "SKU", ["value_name"] = sku ?? "SKU-" + id }),
        ["variations"] = new JsonArray(),
    };

    /// <summary>Uma variação montada (F8): id numérico, cor e tamanho, SKU no atributo.</summary>
    public static JsonObject Variation(long id, string color, string size, string sku, decimal price = 59.9m, int quantity = 10) => new()
    {
        ["id"] = id,
        ["price"] = price,
        ["available_quantity"] = quantity,
        ["attribute_combinations"] = new JsonArray(
            new JsonObject { ["id"] = "COLOR", ["name"] = "Cor", ["value_name"] = color },
            new JsonObject { ["id"] = "SIZE", ["name"] = "Tamanho", ["value_name"] = size }),
        ["attributes"] = new JsonArray(new JsonObject { ["id"] = "SELLER_SKU", ["name"] = "SKU", ["value_name"] = sku }),
    };

    /// <summary>Id fictício de anúncio do Brasil.</summary>
    public static string NewListingId() => "MLB" + Random.Shared.NextInt64(1_000_000_000, 9_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private JsonObject? FindListing(string id) =>
        Listings.Values.SelectMany(l => { lock (l) { return l.ToList(); } }).FirstOrDefault(i => (string?)i["id"] == id);

    /// <summary>Busca de anúncios do vendedor (F5): paginação comum até <see cref="MaxOffset"/> e varredura com <c>scroll_id</c>.</summary>
    private HttpResponseMessage SearchListings(string seller, Uri uri)
    {
        var query = Form(uri.Query.TrimStart('?'));
        List<string> ids;
        var list = Listings.GetValueOrDefault(seller) ?? [];
        lock (list)
        {
            ids = list.Select(i => (string)i["id"]!).ToList();
        }

        var limit = int.Parse(query.GetValueOrDefault("limit") ?? "50", System.Globalization.CultureInfo.InvariantCulture);
        if (limit > 100)
        {
            return Json(HttpStatusCode.BadRequest, """{"message":"invalid limit","error":"bad_request","status":400,"cause":[]}""");
        }

        if (query.GetValueOrDefault("search_type") == "scan")
        {
            // F5: scroll_id não se mistura com limit nem offset; o tamanho da página fica o da primeira chamada (guardado no próprio scroll_id falso).
            var scroll = query.GetValueOrDefault("scroll_id");
            if (scroll is not null && (query.ContainsKey("limit") || query.ContainsKey("offset")))
            {
                return Json(HttpStatusCode.BadRequest, """{"message":"scroll_id with limit/offset","error":"bad_request","status":400,"cause":[]}""");
            }

            var parts = scroll is null ? null : scroll["ESCROLL-".Length..].Split('-');
            var from = parts is null ? 0 : int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
            if (parts is { Length: 2 })
            {
                limit = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            }

            var slice = ids.Skip(from).Take(limit).ToList();
            var next = from + slice.Count;
            var scrollId = slice.Count == 0 ? null : "ESCROLL-" + next.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Json(HttpStatusCode.OK, new JsonObject
            {
                ["seller_id"] = seller,
                ["results"] = new JsonArray(slice.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
                ["paging"] = new JsonObject { ["total"] = ids.Count, ["limit"] = limit },
                ["scroll_id"] = scrollId,
            }.ToJsonString());
        }

        var offset = int.Parse(query.GetValueOrDefault("offset") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        if (offset >= MaxOffset)
        {
            return Json(HttpStatusCode.BadRequest, """{"message":"offset too large, use scan","error":"bad_request","status":400,"cause":[]}""");
        }

        return Json(HttpStatusCode.OK, new JsonObject
        {
            ["seller_id"] = seller,
            ["results"] = new JsonArray(ids.Skip(offset).Take(limit).Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
            ["paging"] = new JsonObject { ["total"] = ids.Count, ["offset"] = offset, ["limit"] = limit },
        }.ToJsonString());
    }

    /// <summary>Detalhe em lote (F5, <c>/items/bulk</c>): <c>{ id, status_code, body }</c> por id; o que não existe volta 404 no item.</summary>
    private HttpResponseMessage BulkListings(Uri uri)
    {
        var ids = (Form(uri.Query.TrimStart('?')).GetValueOrDefault("ids") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
        var entries = ids.Select(id => FindListing(id) is { } item
            ? new JsonObject { ["id"] = id, ["status_code"] = 200, ["body"] = item.DeepClone() }
            : new JsonObject { ["id"] = id, ["status_code"] = 404, ["body"] = new JsonObject { ["message"] = "not found" } });
        return Json(HttpStatusCode.OK, new JsonArray(entries.Select(e => (JsonNode)e).ToArray()).ToJsonString());
    }

    /// <summary>Um anúncio (<c>/items/{id}</c>): o JSON montado ou 404.</summary>
    private HttpResponseMessage SingleListing(string id) =>
        FindListing(id) is { } item ? Json(HttpStatusCode.OK, item.ToJsonString()) : Json(HttpStatusCode.NotFound, """{"message":"Item not found","error":"not_found","status":404,"cause":[]}""");

    /// <summary>Um aviso no formato do canal (F2), com ids fictícios.</summary>
    public static string Notice(string topic, string resource, string seller, string? app = "1234567890", string sent = "2026-12-06T12:00:00.000Z") =>
        new JsonObject
        {
            ["_id"] = Guid.NewGuid().ToString("N"),
            ["resource"] = resource,
            ["user_id"] = long.Parse(seller, System.Globalization.CultureInfo.InvariantCulture),
            ["topic"] = topic,
            ["application_id"] = app is null ? null : long.Parse(app, System.Globalization.CultureInfo.InvariantCulture),
            ["attempts"] = 1,
            ["sent"] = sent,
            ["received"] = sent,
        }.ToJsonString();

    private HttpResponseMessage MissedFeeds(Uri uri, string? authorization)
    {
        var query = Form(uri.Query.TrimStart('?'));
        var topic = query.GetValueOrDefault("topic") ?? string.Empty;
        if (MissedRefused || !(authorization ?? string.Empty).StartsWith("Bearer " + OwnerPrefix, StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.Forbidden, """{"message":"forbidden","error":"forbidden","status":403,"cause":[]}""");
        }

        if (topic == "items" && query.GetValueOrDefault("site_id") != "MLB")
        {
            return Json(HttpStatusCode.BadRequest, """{"message":"site_id is required","error":"bad_request","status":400,"cause":[]}""");
        }

        var offset = int.Parse(query.GetValueOrDefault("offset") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        var limit = int.Parse(query.GetValueOrDefault("limit") ?? "10", System.Globalization.CultureInfo.InvariantCulture);
        if (MissedFailAt.TryGetValue(topic, out var failing) && failing == offset)
        {
            return Json(HttpStatusCode.InternalServerError, """{"message":"internal error","error":"internal_error","status":500,"cause":[]}""");
        }

        var items = Missed.TryGetValue(topic, out var list) ? list.Skip(offset).Take(limit).ToList() : [];
        return Json(HttpStatusCode.OK, "{\"messages\":[" + string.Join(',', items) + "],\"total\":" + items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
    }

    public static string NewSeller() => Random.Shared.NextInt64(100_000_000, 9_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public HttpMessageHandler Handler() => new Forwarder(this);

    public async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Calls.Enqueue(new FakeChannelCall(request.Method, request.RequestUri!, body, request.Headers.Authorization?.ToString()));
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Post && path == "/oauth/token")
        {
            return Token(Form(body));
        }

        if (request.Method == HttpMethod.Get && path == "/users/me")
        {
            var token = request.Headers.Authorization?.Parameter ?? string.Empty;
            if (!token.StartsWith(AccessPrefix, StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.Unauthorized, """{"message":"invalid access token","error":"invalid_token","status":401,"cause":[]}""");
            }

            var seller = token[AccessPrefix.Length..].Split('-')[0];
            var sample = JsonNode.Parse(MercadoLivreSamples.Read(_otherSite.ContainsKey(seller) ? "vendedor-outro-pais.json" : "vendedor.json"))!;
            sample["id"] = long.Parse(seller, System.Globalization.CultureInfo.InvariantCulture);
            return Json(HttpStatusCode.OK, sample.ToJsonString());
        }

        if (request.Method == HttpMethod.Get && path == "/missed_feeds")
        {
            return MissedFeeds(request.RequestUri!, request.Headers.Authorization?.ToString());
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/users/", StringComparison.Ordinal) && path.EndsWith("/items/search", StringComparison.Ordinal))
        {
            return SearchListings(path.Split('/')[2], request.RequestUri!);
        }

        if (request.Method == HttpMethod.Get && path == "/items/bulk")
        {
            return BulkListings(request.RequestUri!);
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/items/", StringComparison.Ordinal))
        {
            return SingleListing(path["/items/".Length..]);
        }

        if (request.Method == HttpMethod.Delete && path.StartsWith("/users/", StringComparison.Ordinal))
        {
            var seller = path.Split('/')[2];
            return RevokeFails.ContainsKey(seller) ? Json(HttpStatusCode.InternalServerError, "{}") : Json(HttpStatusCode.OK, "{}");
        }

        return Json(HttpStatusCode.NotFound, """{"message":"not found","error":"not_found","status":404,"cause":[]}""");
    }

    private HttpResponseMessage Token(IReadOnlyDictionary<string, string> form)
    {
        if (form.GetValueOrDefault("grant_type") == "client_credentials")
        {
            return AppAccessRefused || string.IsNullOrEmpty(form.GetValueOrDefault("client_secret"))
                ? Json(HttpStatusCode.BadRequest, MercadoLivreSamples.Read("erro-invalid-client.json"))
                : Json(HttpStatusCode.OK, "{\"access_token\":\"" + OwnerPrefix + Guid.NewGuid().ToString("N") + "\",\"token_type\":\"bearer\",\"expires_in\":21600,\"scope\":\"read\",\"user_id\":111111111}");
        }

        if (form.GetValueOrDefault("grant_type") == "refresh_token")
        {
            var refresh = form.GetValueOrDefault("refresh_token") ?? string.Empty;
            var seller = refresh.StartsWith(RefreshPrefix, StringComparison.Ordinal) ? refresh[RefreshPrefix.Length..].Split('-')[0] : string.Empty;
            return seller.Length == 0 ? Json(HttpStatusCode.BadRequest, MercadoLivreSamples.Read("erro-invalid-grant.json")) : Tokens("token-renovacao.json", seller, "r");
        }

        var code = form.GetValueOrDefault("code") ?? string.Empty;
        if (Challenges.TryGetValue(code, out var challenge) && Pkce.Challenge(form.GetValueOrDefault("code_verifier") ?? string.Empty) != challenge)
        {
            return Json(HttpStatusCode.BadRequest, MercadoLivreSamples.Read("erro-invalid-grant.json"));
        }

        var dash = code.IndexOf('-', StringComparison.Ordinal);
        var kind = dash > 0 ? code[..dash] : code;
        var rest = dash > 0 ? code[(dash + 1)..] : string.Empty;
        switch (kind)
        {
            case "app":
                return Json(HttpStatusCode.BadRequest, MercadoLivreSamples.Read("erro-invalid-client.json"));
            case "dono":
                return Json(HttpStatusCode.BadRequest, MercadoLivreSamples.Read("erro-invalid-operator.json"));
            case "concessao":
                return Json(HttpStatusCode.BadRequest, MercadoLivreSamples.Read("erro-invalid-grant.json"));
            case "outro":
                _otherSite[rest] = true;
                return Tokens("token-troca.json", rest, "t");
            default:
                return Tokens("token-troca.json", rest, "t");
        }
    }

    private static HttpResponseMessage Tokens(string sampleFile, string seller, string round)
    {
        var sample = JsonNode.Parse(MercadoLivreSamples.Read(sampleFile))!;
        sample["user_id"] = long.Parse(seller, System.Globalization.CultureInfo.InvariantCulture);
        sample["access_token"] = AccessPrefix + seller + "-" + round + Guid.NewGuid().ToString("N")[..8];
        sample["refresh_token"] = RefreshPrefix + seller + "-" + round + Guid.NewGuid().ToString("N")[..8];
        return Json(HttpStatusCode.OK, sample.ToJsonString());
    }

    private static Dictionary<string, string> Form(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0].Replace('+', ' ')), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : string.Empty, StringComparer.Ordinal);

    public static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>Um handler novo a cada montagem do cliente (a fábrica descarta o handler no fim da vida útil; o canal falso continua).</summary>
    private sealed class Forwarder(FakeMercadoLivre channel) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => channel.HandleAsync(request, cancellationToken);
    }
}

/// <summary>Fábrica de cliente HTTP do teste de unidade: um cliente sobre o handler dado (o conector nunca monta o próprio).</summary>
internal sealed class HandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

/// <summary>Handler de unidade: responde com a função dada e conta as chamadas.</summary>
internal sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public int Calls { get; private set; }

    public string? LastBody { get; private set; }

    public HttpRequestMessage? Last { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        Last = request;
        LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        return respond(request);
    }
}

/// <summary>Credencial do aplicativo de teste: acrescenta <c>client_id</c> e o segredo canário ao corpo, como o serviço de tokens faz.</summary>
internal sealed class FormAppCredential(string clientId, string secret) : IChannelAppAuthenticator
{
    public async ValueTask ApplyAsync(HttpRequestMessage request, AppCredentialPlacement placement, CancellationToken cancellationToken = default)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        request.Content = new StringContent(body + "&client_id=" + Uri.EscapeDataString(clientId) + "&client_secret=" + Uri.EscapeDataString(secret), Encoding.UTF8,
            "application/x-www-form-urlencoded");
    }
}

/// <summary>Autenticador de teste que põe um Bearer canário (o conector nunca vê o token: só chama o autenticador).</summary>
internal sealed class BearerCanary(string token) : IChannelAuthenticator
{
    public int Applied { get; private set; }

    public ValueTask ApplyAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        Applied++;
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return ValueTask.CompletedTask;
    }
}
