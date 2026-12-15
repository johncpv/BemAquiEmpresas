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

    // ---- MKT-01e: pedidos, carrinhos, envios e faturamento montados (ids e dados fictícios)

    /// <summary>Pedidos montados por id (<c>/orders/{id}</c>); a busca da varredura lista os do vendedor, em ordem de id.</summary>
    public ConcurrentDictionary<string, JsonObject> Orders { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, JsonObject> Packs { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, JsonObject> Shipments { get; } = new(StringComparer.Ordinal);

    /// <summary>Faturamento por pedido (<c>/orders/{id}/billing_info</c>); sem a chave, 404.</summary>
    public ConcurrentDictionary<string, JsonObject> Billings { get; } = new(StringComparer.Ordinal);

    /// <summary>Resposta forçada por caminho (o status e o corpo cru), para erros e corpos malformados.</summary>
    public ConcurrentDictionary<string, (HttpStatusCode Status, string Body)> Forced { get; } = new(StringComparer.Ordinal);

    // ---- MKT-01f: a nota do envio (respostas montadas; a MKT-000b ainda não gravou respostas reais)

    /// <summary>A nota que o envio já tem (<c>GET /shipments/{id}/invoice_data/</c>); sem a chave, 404.</summary>
    public ConcurrentDictionary<string, JsonObject> InvoiceData { get; } = new(StringComparer.Ordinal);

    /// <summary>Resposta ao envio do XML por envio (status e corpo cru); sem a chave, 200 com a chave enviada.</summary>
    public ConcurrentDictionary<string, (HttpStatusCode Status, string Body)> InvoiceUpload { get; } = new(StringComparer.Ordinal);

    /// <summary>Envio montado com a subsituação (F14: <c>ready_to_ship</c>/<c>invoice_pending</c> espera a nota).</summary>
    public static JsonObject InvoiceShipmentJson(long id, string seller, string logistic = "drop_off", string status = "ready_to_ship", string? substatus = "invoice_pending")
    {
        var shipment = ShipmentJson(id, logistic, status);
        shipment["substatus"] = substatus;
        shipment["sender_id"] = long.Parse(seller, System.Globalization.CultureInfo.InvariantCulture);
        return shipment;
    }

    private HttpResponseMessage Invoice(HttpRequestMessage request, string path, string body)
    {
        var shipment = path.Split('/', StringSplitOptions.RemoveEmptyEntries)[1];
        if (request.Method == HttpMethod.Get)
        {
            return InvoiceData.TryGetValue(shipment, out var data)
                ? Json(HttpStatusCode.OK, data.ToJsonString())
                : Json(HttpStatusCode.NotFound, """{"message":"not found","error":"not_found","status":404,"cause":[]}""");
        }

        if (InvoiceUpload.TryGetValue(shipment, out var forced))
        {
            return Json(forced.Status, forced.Body);
        }

        var key = System.Text.RegularExpressions.Regex.Match(body, @"<chNFe>(\d{44})</chNFe>").Groups[1].Value;
        return Json(HttpStatusCode.OK, new JsonObject { ["fiscal_key"] = key, ["status"] = "ok" }.ToJsonString());
    }

    // ---- MKT-01i: reclamações e devoluções montadas (ids e dados fictícios)

    /// <summary>Reclamações por pedido (<c>/post-purchase/v1/claims/search?resource_id=…</c>); sem a chave, a lista vazia.</summary>
    public ConcurrentDictionary<string, List<JsonObject>> Claims { get; } = new(StringComparer.Ordinal);

    /// <summary>Pedidos cuja busca de reclamações o canal nega (403), para o carrinho com um pedido negado (revisão B3).</summary>
    public ConcurrentDictionary<string, bool> ClaimsForbidden { get; } = new(StringComparer.Ordinal);

    /// <summary>Devolução por reclamação (<c>/post-purchase/v2/claims/{id}/returns</c>); sem a chave, 404.</summary>
    public ConcurrentDictionary<string, JsonObject> Returns { get; } = new(StringComparer.Ordinal);

    /// <summary>Canário do texto do comprador, da conversa e do anexo (CA 8): está nas reclamações montadas e nunca pode sair do conector.</summary>
    public const string ClaimTextCanary = "TEXTO-DO-COMPRADOR-CANARIO";

    /// <summary>
    /// Uma reclamação montada (pós-venda), com o texto do comprador, a mensagem e o anexo canários que o conector descarta. <paramref name="due"/> é o prazo da
    /// ação obrigatória do vendedor.
    /// </summary>
    public static JsonObject ClaimJson(long id, long order, string seller, string type = "mediations", string status = "opened", string stage = "claim",
        string reason = "PDD9939", DateTimeOffset? created = null, DateTimeOffset? due = null, string? resolution = null, bool withReturn = false)
    {
        var at = created ?? DateTimeOffset.UtcNow.AddHours(-2);
        string Iso(DateTimeOffset d) => d.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture);
        return new JsonObject
        {
            ["id"] = id,
            ["resource_id"] = order,
            ["resource"] = "order",
            ["type"] = type,
            ["stage"] = stage,
            ["status"] = status,
            ["reason_id"] = reason,
            ["date_created"] = Iso(at),
            ["last_updated"] = Iso(at.AddHours(1)),
            ["description"] = "<script>alert(1)</script>" + ClaimTextCanary,
            ["messages"] = new JsonArray(new JsonObject { ["text"] = ClaimTextCanary, ["attachments"] = new JsonArray(new JsonObject { ["filename"] = ClaimTextCanary + ".jpg" }) }),
            ["related_entities"] = withReturn ? new JsonArray("return") : new JsonArray(),
            ["resolution"] = resolution is null ? null : new JsonObject { ["reason"] = resolution, ["date_created"] = Iso(at.AddDays(1)) },
            ["players"] = new JsonArray(
                new JsonObject { ["role"] = "complainant", ["type"] = "buyer", ["user_id"] = 900000001, ["available_actions"] = new JsonArray() },
                new JsonObject
                {
                    ["role"] = "respondent", ["type"] = "seller", ["user_id"] = long.Parse(seller, System.Globalization.CultureInfo.InvariantCulture),
                    ["available_actions"] = due is null ? new JsonArray() : new JsonArray(
                        new JsonObject { ["action"] = "send_message_to_complainant", ["mandatory"] = true, ["due_date"] = Iso(due.Value) },
                        new JsonObject { ["action"] = "refund", ["mandatory"] = false, ["due_date"] = Iso(due.Value.AddDays(5)) }),
                }),
        };
    }

    /// <summary>Uma devolução montada: andamento e destino (<c>seller_address</c> ou <c>warehouse</c>, o depósito do canal).</summary>
    public static JsonObject ReturnJson(string status, string destination = "seller_address") => new()
    {
        ["id"] = NewOrderId(),
        ["status"] = status,
        ["shipments"] = new JsonArray(new JsonObject { ["status"] = status, ["destination"] = new JsonObject { ["name"] = destination } }),
    };

    private HttpResponseMessage PostSale(string path, Uri uri)
    {
        if (Forced.TryGetValue(path, out var forced))
        {
            return Json(forced.Status, forced.Body);
        }

        if (path == "/post-purchase/v1/claims/search")
        {
            var order = Form(uri.Query.TrimStart('?')).GetValueOrDefault("resource_id") ?? string.Empty;
            if (ClaimsForbidden.ContainsKey(order))
            {
                return Json(HttpStatusCode.Forbidden, """{"message":"forbidden","error":"forbidden","status":403,"cause":[]}""");
            }

            var list = Claims.GetValueOrDefault(order) ?? [];
            return Json(HttpStatusCode.OK, new JsonObject
            {
                ["paging"] = new JsonObject { ["total"] = list.Count, ["offset"] = 0, ["limit"] = 30 },
                ["data"] = new JsonArray(list.Select(c => (JsonNode)c.DeepClone()).ToArray()),
            }.ToJsonString());
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts is ["post-purchase", "v2", "claims", var id, "returns"] && Returns.TryGetValue(id, out var found)
            ? Json(HttpStatusCode.OK, found.ToJsonString())
            : Json(HttpStatusCode.NotFound, """{"message":"not found","error":"not_found","status":404,"cause":[]}""");
    }

    /// <summary>Deslocamentos da busca de pedidos que falham uma vez (500).</summary>
    public ConcurrentDictionary<int, bool> SearchFailOnce { get; } = new();

    /// <summary>Canários de contato do comprador (D-11): estão nas respostas montadas e nunca podem sair do conector.</summary>
    public const string EmailCanary = "comprador.canario@exemplo.invalid";
    public const string PhoneCanary = "11987650000";

    public static long NewOrderId() => Random.Shared.NextInt64(2_000_000_000_000_000, 2_999_999_999_999_999);

    /// <summary>Uma linha de pedido (F18): anúncio, variação, título, quantidade, preço de venda e, quando houver desconto do vendedor, o preço cheio.</summary>
    public static JsonObject OrderItem(string listing, int quantity, decimal unitPrice, long? variation = null, decimal? fullPrice = null, string title = "Mesa de exemplo") => new()
    {
        ["item"] = new JsonObject { ["id"] = listing, ["title"] = title, ["variation_id"] = variation, ["seller_sku"] = "SKU-" + listing },
        ["quantity"] = quantity,
        ["unit_price"] = unitPrice,
        ["full_unit_price"] = fullPrice ?? unitPrice,
        ["currency_id"] = "BRL",
        ["sale_fee"] = decimal.Round(unitPrice * 0.12m, 2),
    };

    /// <summary>Um pagamento (aprovado por padrão) com o frete e o cupom do canal.</summary>
    public static JsonObject Payment(decimal amount, decimal shipping = 0m, string status = "approved", decimal coupon = 0m) => new()
    {
        ["id"] = NewOrderId(),
        ["status"] = status,
        ["transaction_amount"] = amount,
        ["shipping_cost"] = shipping,
        ["coupon_amount"] = coupon,
        ["total_paid_amount"] = amount + shipping - coupon,
        ["currency_id"] = "BRL",
        ["date_approved"] = status == "approved" ? "2026-12-10T10:05:00.000-03:00" : null,
    };

    /// <summary>
    /// Um pedido montado (F18), com o comprador fictício e os canários de contato (e-mail e telefone) que o conector descarta. Sem <paramref name="payments"/>, um
    /// pagamento aprovado que cobre as linhas e o frete.
    /// </summary>
    public static JsonObject OrderJson(
        long id, string seller, JsonObject[] items, string status = "paid", decimal shipping = 0m, long? pack = null, long? shipment = null, JsonObject[]? payments = null,
        DateTimeOffset? created = null, string buyer = "900000001")
    {
        var total = items.Sum(i => (decimal)i["unit_price"]! * (int)i["quantity"]!);
        var at = created ?? DateTimeOffset.UtcNow.AddMinutes(-5);
        return new JsonObject
        {
            ["id"] = id,
            ["status"] = status,
            ["date_created"] = at.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture),
            ["date_closed"] = at.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture),
            ["currency_id"] = "BRL",
            ["total_amount"] = total,
            ["paid_amount"] = total + shipping,
            ["order_items"] = new JsonArray(items.Select(i => (JsonNode)i.DeepClone()).ToArray()),
            ["payments"] = new JsonArray((payments ?? [Payment(total, shipping)]).Select(p => (JsonNode)p.DeepClone()).ToArray()),
            ["shipping"] = new JsonObject { ["id"] = shipment },
            ["pack_id"] = pack,
            ["buyer"] = new JsonObject
            {
                ["id"] = long.Parse(buyer, System.Globalization.CultureInfo.InvariantCulture), ["nickname"] = "COMPRADOR" + buyer[^4..], ["first_name"] = "Fulano",
                ["last_name"] = "De Tal", ["email"] = EmailCanary, ["phone"] = new JsonObject { ["area_code"] = "11", ["number"] = PhoneCanary },
            },
            ["seller"] = new JsonObject { ["id"] = long.Parse(seller, System.Globalization.CultureInfo.InvariantCulture) },
            ["tags"] = new JsonArray("paid"),
        };
    }

    public static JsonObject PackJson(long id, params long[] orders) => new()
    {
        ["id"] = id,
        ["status"] = "released",
        ["orders"] = new JsonArray(orders.Select(o => (JsonNode)new JsonObject { ["id"] = o }).ToArray()),
    };

    public static JsonObject ShipmentJson(long id, string logistic = "drop_off", string status = "ready_to_ship", string shipBy = "2026-12-12T18:00:00.000-03:00") => new()
    {
        ["id"] = id,
        ["status"] = status,
        ["mode"] = "me2",
        ["logistic_type"] = logistic,
        ["shipping_option"] = new JsonObject { ["cost"] = 0, ["estimated_handling_limit"] = new JsonObject { ["date"] = shipBy } },
        ["receiver_address"] = new JsonObject { ["street_name"] = "Rua da Entrega Canario", ["receiver_phone"] = PhoneCanary },
    };

    /// <summary>Faturamento montado (pessoa com CPF ou empresa com CNPJ), com os canários de contato nos campos que o conector não lê.</summary>
    public static JsonObject BillingJson(string document, bool company = false, string? stateCode = "SP", string? stateName = null, string zip = "01310100") => new()
    {
        ["billing_info"] = new JsonObject
        {
            ["doc_type"] = company ? "CNPJ" : "CPF",
            ["doc_number"] = document,
            ["additional_info"] = new JsonArray(new[]
            {
                ("FIRST_NAME", "Fulano"), ("LAST_NAME", "De Tal"), ("BUSINESS_NAME", company ? "Empresa Exemplo Ltda" : string.Empty), ("STREET_NAME", "Rua Fiscal de Exemplo"),
                ("STREET_NUMBER", "100"), ("COMMENT", "Sala 1"), ("NEIGHBORHOOD", "Centro"), ("CITY_NAME", "São Paulo"), ("STATE_CODE", stateCode ?? string.Empty),
                ("STATE_NAME", stateName ?? string.Empty), ("ZIP_CODE", zip), ("EMAIL", EmailCanary), ("PHONE", PhoneCanary),
            }.Where(p => p.Item2.Length > 0).Select(p => (JsonNode)new JsonObject { ["type"] = p.Item1, ["value"] = p.Item2 }).ToArray()),
        },
    };

    private HttpResponseMessage OrderResource(string path, Uri uri)
    {
        if (Forced.TryGetValue(path, out var forced))
        {
            return Json(forced.Status, forced.Body);
        }

        if (path == "/orders/search")
        {
            var query = Form(uri.Query.TrimStart('?'));
            var offset = int.Parse(query.GetValueOrDefault("offset") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
            var limit = int.Parse(query.GetValueOrDefault("limit") ?? "50", System.Globalization.CultureInfo.InvariantCulture);
            if (SearchFailOnce.TryRemove(offset, out _))
            {
                return Json(HttpStatusCode.InternalServerError, """{"message":"internal error","error":"internal_error","status":500,"cause":[]}""");
            }

            var seller = query.GetValueOrDefault("seller");
            var ids = Orders.Values.Where(o => o["seller"]!["id"]!.ToString() == seller).Select(o => (long)o["id"]!).Order().ToList();
            return Json(HttpStatusCode.OK, new JsonObject
            {
                ["results"] = new JsonArray(ids.Skip(offset).Take(limit).Select(i => (JsonNode)new JsonObject { ["id"] = i, ["status"] = "paid" }).ToArray()),
                ["paging"] = new JsonObject { ["total"] = ids.Count, ["offset"] = offset, ["limit"] = limit },
            }.ToJsonString());
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var found = parts switch
        {
            ["orders", var id, "billing_info"] => Billings.GetValueOrDefault(id),
            ["orders", var id] => Orders.GetValueOrDefault(id),
            ["packs", var id] => Packs.GetValueOrDefault(id),
            ["shipments", var id] => Shipments.GetValueOrDefault(id),
            _ => null,
        };
        return found is null
            ? Json(HttpStatusCode.NotFound, """{"message":"not found","error":"not_found","status":404,"cause":[]}""")
            : Json(HttpStatusCode.OK, found.ToJsonString());
    }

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

        if (path.StartsWith("/shipments/", StringComparison.Ordinal) && path.EndsWith("/invoice_data/", StringComparison.Ordinal))
        {
            return Invoice(request, path, body);
        }

        if (request.Method == HttpMethod.Get && (path.StartsWith("/orders/", StringComparison.Ordinal) || path.StartsWith("/packs/", StringComparison.Ordinal)
            || path.StartsWith("/shipments/", StringComparison.Ordinal)))
        {
            return OrderResource(path, request.RequestUri!);
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/post-purchase/", StringComparison.Ordinal))
        {
            return PostSale(path, request.RequestUri!);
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
