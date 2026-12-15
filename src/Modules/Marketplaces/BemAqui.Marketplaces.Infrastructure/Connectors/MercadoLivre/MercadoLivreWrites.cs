using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Caminho do preço no canal (MKT-01d CA 7): o campo de preço do anúncio (padrão) ou a API de preços, que o canal anunciou como substituta. Escolhido por
/// configuração (<c>Marketplaces:MercadoLivre:PricePath</c>), trocável sem código quando o canal desligar o campo antigo.
/// </summary>
public static class MercadoLivrePricePaths
{
    public const string Item = "item";
    public const string PricesApi = "prices_api";
}

/// <summary>Configuração do conector do Mercado Livre que não é número da documentação (<c>Marketplaces:MercadoLivre</c>).</summary>
public sealed class MercadoLivreOptions
{
    public const string Section = "Marketplaces:MercadoLivre";

    /// <summary>Caminho do preço (<see cref="MercadoLivrePricePaths"/>). Valor desconhecido vale o padrão.</summary>
    public string PricePath { get; set; } = MercadoLivrePricePaths.Item;

    /// <summary>
    /// MKT-01f: o conector entrega a nota ao canal (capacidade <c>InvoiceUpload</c>). Desligada por padrão: o caminho do recurso fiscal do envio e as respostas
    /// estão a confirmar na MKT-000b. Desligada, a nota dos pedidos do Mercado Livre fica "não precisa" e a pessoa a envia no canal.
    /// </summary>
    public bool InvoiceUploadEnabled { get; set; }

    /// <summary>
    /// MKT-01h CA 7 e 8: ler o relatório de repasses do Mercado Pago com o acesso da conta do Mercado Livre (caminho A). <b>Desligado</b> até a MKT-000b confirmar
    /// que o acesso alcança o relatório: desligado, o conector não declara <c>PayoutReport</c>, o host do relatório fica fora da lista do cliente HTTP e vale o
    /// envio do arquivo por pessoa (caminho B). Nunca pede usuário, senha ou credencial do Mercado Pago.
    /// </summary>
    public bool PayoutReportByApi { get; set; }
}

/// <summary>
/// Leitura e tradução das escritas de estoque e preço do Mercado Livre (MKT-01d). Tudo o que o canal devolve é entrada não confiável: só sai daqui o erro neutro
/// com a mensagem fixa da tabela (<see cref="Messages"/>), nunca o corpo; números negativos, fora da forma ou sem sentido viram nulo.
/// </summary>
public static class MercadoLivreWrites
{
    // ---- códigos neutros das recusas (CA 6, 8 e 5)

    public const string ChannelFulfillmentCode = "channel_fulfillment";
    public const string ListingClosedCode = "listing_closed";
    public const string ListingPausedCode = "listing_paused";
    public const string ListingUnderReviewCode = "listing_under_review";
    public const string NotAccountListingCode = "not_account_listing";
    public const string StockRefusedCode = "stock_refused";
    public const string StockOriginRequiredCode = ConnectorStockCodes.OriginRequired;
    public const string StockOriginNotFoundCode = ConnectorStockCodes.OriginNotFound;
    public const string StockPathChangedCode = "stock_by_origin_changed";
    public const string StockOriginUnknownCode = "stock_origin_unknown";
    public const string PriceAutomationCode = "price_automation_active";
    public const string ChannelPromotionCode = "channel_promotion_active";
    public const string PriceOutOfRangeCode = "price_out_of_range";
    public const string PriceListingNotEditableCode = "price_listing_not_editable";
    public const string PriceRefusedCode = "price_refused";

    /// <summary>A mensagem segura de cada código (lista fixa, CA 12): é o que a base guarda e a tela mostra. Nunca o texto do canal.</summary>
    public static IReadOnlyDictionary<string, string> Messages { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ChannelFulfillmentCode] = "O estoque deste anúncio fica no centro de distribuição do Mercado Livre (Full): o sistema não envia estoque para ele.",
        [ListingClosedCode] = "O anúncio está encerrado no Mercado Livre: o estoque não é enviado.",
        [ListingPausedCode] = "O Mercado Livre pausou este anúncio e não aceitou o estoque. O envio volta quando o anúncio mudar lá.",
        [ListingUnderReviewCode] = "O anúncio está em revisão no Mercado Livre: o estoque volta a ser enviado quando a revisão terminar.",
        [NotAccountListingCode] = "O anúncio não é desta conta do Mercado Livre: nada foi enviado.",
        [StockRefusedCode] = "O Mercado Livre não aceitou o estoque deste anúncio.",
        [StockOriginRequiredCode] = "Escolha a origem do estoque no Mercado Livre.",
        [StockOriginNotFoundCode] = "A origem do estoque escolhida na conta não está neste anúncio. Confira a origem nos parâmetros da conta.",
        [StockOriginUnknownCode] = "O Mercado Livre não informou onde fica o estoque deste anúncio. Importe os anúncios de novo.",
        [StockPathChangedCode] = "O anúncio passou a ter estoque por origem no Mercado Livre: o envio volta depois da próxima importação dos anúncios.",
        [PriceAutomationCode] = "O Mercado Livre controla o preço deste anúncio. Desligue a automatização de preço lá para o sistema voltar a atualizar.",
        [ChannelPromotionCode] = "O anúncio está numa promoção do Mercado Livre: o preço só muda por aqui quando a promoção terminar.",
        [PriceOutOfRangeCode] = "O Mercado Livre não aceita este preço para a categoria do anúncio. Confira a faixa de preço da categoria lá.",
        [PriceListingNotEditableCode] = "O Mercado Livre não aceitou o preço: o anúncio está pausado, encerrado ou em revisão.",
        [PriceRefusedCode] = "O Mercado Livre não aceitou o preço deste anúncio.",
    };

    public static ConnectorError Refused(string code) => ConnectorError.Rejected(code, Messages[code]);

    /// <summary>
    /// Palavras do código de causa da recusa de preço (<c>error</c> e <c>cause[].code</c>) → código neutro, na ordem (CA 8). Os códigos exatos não estão na
    /// documentação lida (benchmark §4): a confirmar na MKT-000b; o que não casa vira <see cref="PriceRefusedCode"/> (também estado, nunca nova tentativa).
    /// </summary>
    public static IReadOnlyList<(string Word, string Code)> PriceCauseWords { get; } =
    [
        ("automat", PriceAutomationCode),
        ("promotion", ChannelPromotionCode),
        ("deal", ChannelPromotionCode),
        ("campaign", ChannelPromotionCode),
        ("price.range", PriceOutOfRangeCode),
        ("price.min", PriceOutOfRangeCode),
        ("price.max", PriceOutOfRangeCode),
        ("status", PriceListingNotEditableCode),
        ("closed", PriceListingNotEditableCode),
        ("under_review", PriceListingNotEditableCode),
    ];

    /// <summary>Recusa de preço pelo canal (400, 403 ou 422) → <c>Rejected</c> com o código neutro da tabela.</summary>
    public static ConnectorError PriceRefusal(ReadOnlySpan<byte> body)
    {
        foreach (var cause in CauseCodes(body))
        {
            foreach (var (word, code) in PriceCauseWords)
            {
                if (cause.Contains(word, StringComparison.Ordinal))
                {
                    return Refused(code);
                }
            }
        }

        return Refused(PriceRefusedCode);
    }

    /// <summary>A recusa de estoque vista na releitura do anúncio: a situação dele diz o motivo (CA 6); fora disso, a recusa genérica.</summary>
    public static ConnectorError StockRefusal(ListingData? listing) => listing switch
    {
        { Fulfillment: Domain.ListingFulfillment.Channel } => Refused(ChannelFulfillmentCode),
        { Status: Domain.ListingStatus.Closed } => Refused(ListingClosedCode),
        { Status: Domain.ListingStatus.Paused } => Refused(ListingPausedCode),
        { Status: Domain.ListingStatus.UnderReview } => Refused(ListingUnderReviewCode),
        _ => Refused(StockRefusedCode),
    };

    /// <summary>
    /// Os códigos do corpo de erro do canal (<c>error</c> e até 10 <c>cause[].code</c>), só os que têm forma de código (letras minúsculas, dígitos, ponto, traço e
    /// sublinhado, até 100). Corpo inválido: vazio. Nada daqui vai para mensagem ou log: só decide o código neutro.
    /// </summary>
    public static IReadOnlyList<string> CauseCodes(ReadOnlySpan<byte> body)
    {
        var codes = new List<string>();
        if (body.IsEmpty)
        {
            return codes;
        }

        try
        {
            var reader = new Utf8JsonReader(body, new JsonReaderOptions { MaxDepth = 16 });
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return codes;
            }

            AddCode(codes, root, "error");
            if (root.TryGetProperty("cause", out var causes) && causes.ValueKind == JsonValueKind.Array)
            {
                foreach (var cause in causes.EnumerateArray().Take(10))
                {
                    if (cause.ValueKind == JsonValueKind.Object)
                    {
                        AddCode(codes, cause, "code");
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Corpo que não é JSON: nenhum código.
        }

        return codes;
    }

    private static void AddCode(List<string> codes, JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 100 } code)
        {
            var lower = code.ToLowerInvariant();
            if (lower.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '_' or '-'))
            {
                codes.Add(lower);
            }
        }
    }

    // ---- dados guardados na importação (listings.connector_data e listing_variations.connector_data)

    /// <summary>O que a escrita lê dos dados guardados do anúncio ou da variação: logística, estoque por origem e o User Product. Qualquer desvio é "não sabe".</summary>
    public sealed record Stored(string? Logistic, bool StockByOrigin, string? UserProduct);

    public static Stored ReadStored(string? data)
    {
        if (string.IsNullOrEmpty(data))
        {
            return new Stored(null, false, null);
        }

        try
        {
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new Stored(null, false, null);
            }

            var logistic = root.TryGetProperty(MercadoLivreListings.LogisticKey, out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
            var origin = root.TryGetProperty(ListingConnectorDataKeys.StockByOrigin, out var o) && o.ValueKind == JsonValueKind.True;
            var userProduct = root.TryGetProperty(MercadoLivreListings.UserProductKey, out var u) && u.ValueKind == JsonValueKind.String
                && MercadoLivreListings.IsUserProductId(u.GetString()) ? u.GetString() : null;
            return new Stored(logistic, origin, userProduct);
        }
        catch (JsonException)
        {
            return new Stored(null, false, null);
        }
    }

    /// <summary>
    /// O User Product do anúncio ou da variação lido no anúncio relido (<c>GET /items/{id}</c>), pelos dados próprios do conector. Com variação, só o da variação
    /// (revisão M2): o do anúncio gravaria o estoque de outra variação.
    /// </summary>
    public static string? UserProductOf(ListingData listing, string? variationId)
    {
        ArgumentNullException.ThrowIfNull(listing);
        if (variationId is null)
        {
            return ReadStored(listing.ConnectorData).UserProduct;
        }

        return listing.Variations.FirstOrDefault(v => v.ExternalId == variationId) is { } variation ? ReadStored(variation.ConnectorData).UserProduct : null;
    }

    // ---- estoque por origem (/user-products/{id}/stock, F10 a F12; a confirmar)

    /// <summary>Tipos de localização do estoque por origem (F11): o centro do canal não é editável; o depósito do vendedor e o endereço de venda são.</summary>
    public const string ChannelFacility = "meli_facility";
    public const string SellerWarehouse = "seller_warehouse";
    public const string SellingAddress = "selling_address";

    /// <summary>Cabeçalho da versão do estoque: lido no GET e obrigatório na escrita (400 sem ele, 409 se defasado).</summary>
    public const string VersionHeader = "x-version";

    /// <summary>Uma localização: tipo, o id da origem no depósito do vendedor (<c>store_id</c>) e a quantidade dela (nula fora da forma).</summary>
    public sealed record Location(string Type, string? StoreId, int? Quantity = null);

    /// <summary>O estoque do User Product: o dono (se informado) e as localizações conhecidas.</summary>
    public sealed record OriginStock(string? Owner, IReadOnlyList<Location> Locations);

    /// <summary>
    /// Corpo de <c>GET /user-products/{id}/stock</c>: <c>locations</c> lista; cada item com <c>type</c> texto e, no depósito do vendedor, <c>store_id</c> (texto ou
    /// número, só dígitos). Tipo desconhecido é ignorado; lista ausente ou fora da forma recusa a resposta inteira (nulo).
    /// </summary>
    public static OriginStock? ReadOriginStock(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("locations", out var list) || list.ValueKind != JsonValueKind.Array
                || list.GetArrayLength() > 100)
            {
                return null;
            }

            string? owner = null;
            if (root.TryGetProperty("user_id", out var user))
            {
                owner = DigitsOf(user);
                if (owner is null)
                {
                    return null;
                }
            }

            var locations = new List<Location>();
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                var kind = type.GetString();
                if (kind is not (ChannelFacility or SellerWarehouse or SellingAddress))
                {
                    continue;
                }

                string? store = null;
                if (kind == SellerWarehouse)
                {
                    if (!item.TryGetProperty("store_id", out var storeId) || DigitsOf(storeId) is not { } id)
                    {
                        return null;
                    }

                    store = id;
                }

                locations.Add(new Location(kind, store, QuantityOf(item)));
            }

            return new OriginStock(owner, locations);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A versão devolvida pelo canal: só dígitos, até 20 (o que volta ao canal na escrita é conferido antes).</summary>
    public static string? ReadVersion(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return response.Headers.TryGetValues(VersionHeader, out var values) && values.FirstOrDefault() is { Length: > 0 and <= 20 } v && v.All(char.IsAsciiDigit) ? v : null;
    }

    /// <summary>Corpo da escrita no depósito do vendedor: a origem escolhida e a quantidade absoluta.</summary>
    public static string WarehouseBody(string storeId, int quantity) =>
        new JsonObject { ["locations"] = new JsonArray(new JsonObject { ["store_id"] = storeId, ["quantity"] = quantity }) }.ToJsonString();

    /// <summary>Corpo da escrita no endereço de venda: a quantidade absoluta.</summary>
    public static string SellingAddressBody(int quantity) => new JsonObject { ["quantity"] = quantity }.ToJsonString();

    // ---- anúncio comum

    /// <summary>Corpo da quantidade do anúncio ou da variação (valor absoluto, nunca diferença).</summary>
    public static string QuantityBody(int quantity) => new JsonObject { ["available_quantity"] = quantity }.ToJsonString();

    /// <summary>Corpo do preço no campo do anúncio ou da variação: reais com 2 casas.</summary>
    public static string PriceBody(decimal price) => "{\"price\":" + Math.Round(price, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture) + "}";

    /// <summary>Corpo do preço na API de preços (a confirmar): valor com 2 casas e a moeda do Brasil.</summary>
    public static string PricesApiBody(decimal price) =>
        "{\"amount\":" + Math.Round(price, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture) + ",\"currency_id\":\"" + MercadoLivreListings.Currency + "\"}";

    /// <summary>
    /// O número que o canal diz ter gravado, no campo dado do objeto da resposta (ou da variação de id dado na lista <c>variations</c>). Número não negativo
    /// (inteiro, com <paramref name="wholeNumber"/>) até o teto; qualquer outro caso é nulo (a base confere de novo).
    /// </summary>
    public static decimal? Echo(byte[] body, string field, string? variationId, bool wholeNumber)
    {
        ArgumentNullException.ThrowIfNull(body);
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            var element = document.RootElement;
            if (element.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (variationId is not null && element.TryGetProperty("variations", out var variations) && variations.ValueKind == JsonValueKind.Array)
            {
                element = variations.EnumerateArray().FirstOrDefault(v => v.ValueKind == JsonValueKind.Object && v.TryGetProperty("id", out var id)
                    && DigitsOf(id) == variationId);
                if (element.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }
            }

            return element.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)
                && number >= 0 && number <= 99_999_999m && (!wholeNumber || number == decimal.Truncate(number))
                ? number
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A quantidade da localização: inteiro de 0 a 99.999.999; qualquer outro caso é nulo (a base trata como "não sabe").</summary>
    private static int? QuantityOf(JsonElement item) =>
        item.TryGetProperty("quantity", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n is >= 0 and <= 99_999_999 ? n : null;

    private static string? DigitsOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt64(out var n) && n > 0 => n.ToString(CultureInfo.InvariantCulture),
        JsonValueKind.String when value.GetString() is { Length: > 0 and <= 20 } s && s.All(char.IsAsciiDigit) => s,
        _ => null,
    };
}
