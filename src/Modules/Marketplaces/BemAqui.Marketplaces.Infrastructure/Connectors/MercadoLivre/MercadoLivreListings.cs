using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Leitura dos anúncios do Mercado Livre (MKT-01c): a busca de ids do vendedor (paginação comum e varredura para listas grandes), o detalhe em lote e o anúncio
/// avulso, traduzidos para os tipos neutros. Os nomes de campo e os códigos vêm da documentação pública (F5, F8, F9, F13, F16; 07-achados §1 e §5), <b>a
/// confirmar</b> na MKT-000b com usuário de teste. Funções puras: não chamam o canal, não gravam, não logam. Tudo é entrada não confiável: o anúncio fora do
/// esperado vira um item recusado (<see cref="Refused"/>), que a base conta num evento de saúde sem derrubar a página.
/// </summary>
public static partial class MercadoLivreListings
{
    /// <summary>Formato do id do anúncio no Brasil: o site e dígitos (o mesmo do aviso).</summary>
    public const string ListingIdFormat = "^" + MercadoLivreLimits.BrazilSite + "[0-9]{1,20}\\z";

    /// <summary>Atributo do SKU do vendedor (F8): o jeito "correto" segundo o canal.</summary>
    public const string SkuAttribute = "SELLER_SKU";

    /// <summary>Campo antigo, de "uso interno do vendedor" (F8): lido só na falta do atributo.</summary>
    public const string LegacySkuField = "seller_custom_field";

    /// <summary>Atributo do código de barras.</summary>
    public const string BarcodeAttribute = "GTIN";

    /// <summary>Moeda aceita: só a operação brasileira (MKT-01a).</summary>
    public const string Currency = "BRL";

    /// <summary>Tipo de logística do centro do canal (F13: <c>fulfillment</c>, o Full).</summary>
    public const string ChannelLogistic = "fulfillment";

    /// <summary>
    /// Situações do canal (F9) → situação neutra. <c>inactive</c> e <c>payment_required</c> não têm equivalente: ficam em revisão (não recebem nada). O que não está
    /// aqui é desconhecido: também em revisão, com a observação para a saúde.
    /// </summary>
    public static IReadOnlyDictionary<string, ListingStatus> Statuses { get; } = new Dictionary<string, ListingStatus>(StringComparer.Ordinal)
    {
        ["active"] = ListingStatus.Active,
        ["paused"] = ListingStatus.Paused,
        ["closed"] = ListingStatus.Closed,
        ["under_review"] = ListingStatus.UnderReview,
        ["inactive"] = ListingStatus.UnderReview,
        ["payment_required"] = ListingStatus.UnderReview,
    };

    /// <summary>Etiquetas do anúncio que indicam estoque por origem (F10, F11: depósitos do vendedor). A confirmar.</summary>
    public static IReadOnlyList<string> StockByOriginTags { get; } = ["warehouse_management", "multiwarehouse"];

    /// <summary>Chaves próprias do conector em <c>listings.connector_data</c> (além da chave neutra de estoque por origem).</summary>
    public const string LogisticKey = "logistic_type";

    public const string CatalogProductKey = "catalog_product_id";

    /// <summary>MKT-01d: o produto do vendedor no canal (User Product) do anúncio ou da variação, para o estoque por origem (<c>/user-products/{id}/stock</c>). A confirmar.</summary>
    public const string UserProductKey = "user_product_id";

    /// <summary>Formato do id do User Product no Brasil (F17: <c>MLBU</c> e dígitos). A confirmar.</summary>
    public static bool IsUserProductId(string? value) => value is { Length: > 4 and <= 30 } && value.StartsWith(MercadoLivreLimits.BrazilSite + "U", StringComparison.Ordinal) && value[4..].All(char.IsAsciiDigit);

    // ---- cursor do conector: "o:{deslocamento}" na paginação comum; "s:{página}:{scroll}" na varredura ("s:0:" começa)

    public const string OffsetPrefix = "o:";
    public const string ScanPrefix = "s:";

    /// <summary>Teto do <c>scroll_id</c> guardado no cursor (o cursor da base vai até 380).</summary>
    public const int ScrollMax = 340;

    /// <summary>
    /// Posição na lista: deslocamento (paginação comum, com o total visto na primeira página, B1) ou varredura com o número da página, quantas vezes ela já
    /// recomeçou por <c>scroll_id</c> vencido (M3) e o <c>scroll_id</c> (vazio = começar).
    /// </summary>
    public sealed record Position(bool Scan, int Offset, int ScanPage, string Scroll, long? Total = null, int Restarts = 0);

    /// <summary>
    /// Lê o cursor: <c>o:{deslocamento}</c> ou <c>o:{deslocamento}:{total}</c>; <c>s:{página}:{scroll}</c> ou <c>s:{página}.{recomeços}:{scroll}</c>. Fora da forma:
    /// nulo (a chamada nem sai).
    /// </summary>
    public static Position? ParseCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return new Position(false, 0, 0, string.Empty);
        }

        if (cursor.StartsWith(OffsetPrefix, StringComparison.Ordinal))
        {
            var parts = cursor[OffsetPrefix.Length..].Split(':');
            if (parts.Length > 2 || Digits(parts[0], 7) is not { } offset || offset > MercadoLivreLimits.ScanThreshold)
            {
                return null;
            }

            if (parts.Length == 1)
            {
                return new Position(false, (int)offset, 0, string.Empty);
            }

            return Digits(parts[1], 9) is { } total ? new Position(false, (int)offset, 0, string.Empty, total) : null;
        }

        if (cursor.StartsWith(ScanPrefix, StringComparison.Ordinal))
        {
            var rest = cursor[ScanPrefix.Length..];
            var colon = rest.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || colon > 9)
            {
                return null;
            }

            var head = rest[..colon].Split('.');
            if (head.Length > 2 || Digits(head[0], 6) is not { } page)
            {
                return null;
            }

            var restarts = 0L;
            if (head.Length == 2 && (Digits(head[1], 2) is not { } r || (restarts = r) > MercadoLivreLimits.ScanMaxRestarts))
            {
                return null;
            }

            var scroll = rest[(colon + 1)..];
            return scroll.Length == 0 || IsScroll(scroll) ? new Position(true, 0, (int)page, scroll, null, (int)restarts) : null;
        }

        return null;
    }

    /// <summary>Número só de dígitos, de 1 até <paramref name="max"/> caracteres; senão nulo.</summary>
    private static long? Digits(string text, int max) =>
        text.Length > 0 && text.Length <= max && text.All(char.IsAsciiDigit) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    public static string OffsetCursor(int offset, long? total = null) =>
        OffsetPrefix + offset.ToString(CultureInfo.InvariantCulture) + (total is { } t ? ":" + t.ToString(CultureInfo.InvariantCulture) : string.Empty);

    public static string ScanCursor(int page, string scroll, int restarts = 0) =>
        ScanPrefix + page.ToString(CultureInfo.InvariantCulture) + (restarts > 0 ? "." + restarts.ToString(CultureInfo.InvariantCulture) : string.Empty) + ":" + scroll;

    /// <summary><c>scroll_id</c> aceito: texto visível sem espaço, até o teto (o formato não é publicado).</summary>
    public static bool IsScroll(string? value) => value is { Length: > 0 and <= ScrollMax } && value.All(c => c is > ' ' and < '\u007f');

    public static bool IsListingId(string? value) => value is { Length: > 0 and <= 30 } && ListingId().IsMatch(value);

    [GeneratedRegex(ListingIdFormat, RegexOptions.CultureInvariant, 200)]
    private static partial Regex ListingId();

    [GeneratedRegex("<[^>]{0,500}>", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Tag();

    // ---- busca de ids

    /// <summary>Uma página da busca: os ids (texto; fora do formato fica como nulo, para ser contado como recusado), o total informado e o <c>scroll_id</c>.</summary>
    public sealed record SearchPage(IReadOnlyList<string?> Ids, long? Total, string? Scroll);

    /// <summary>Resposta de <c>/users/{id}/items/search</c>: <c>results</c> lista de texto, <c>paging.total</c> inteiro e <c>scroll_id</c> opcional. Nulo: fora do esperado.</summary>
    public static SearchPage? ReadSearch(byte[] body, int maxItems)
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.ListingJsonDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array
                || results.GetArrayLength() > maxItems)
            {
                return null;
            }

            var ids = results.EnumerateArray().Select(r => r.ValueKind == JsonValueKind.String && IsListingId(r.GetString()) ? r.GetString() : null).ToList();
            long? total = null;
            if (root.TryGetProperty("paging", out var paging) && paging.ValueKind == JsonValueKind.Object && paging.TryGetProperty("total", out var t))
            {
                if (t.ValueKind != JsonValueKind.Number || !t.TryGetInt64(out var n) || n < 0)
                {
                    return null;
                }

                total = n;
            }

            string? scroll = null;
            if (root.TryGetProperty("scroll_id", out var s) && s.ValueKind != JsonValueKind.Null)
            {
                if (s.ValueKind != JsonValueKind.String || !IsScroll(s.GetString()))
                {
                    return null;
                }

                scroll = s.GetString();
            }

            return new SearchPage(ids, total, scroll);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ---- detalhe

    /// <summary>
    /// Resposta do lote (<c>/items/bulk?ids=</c>, F5): lista de <c>{ id, status_code, body }</c> (o formato antigo, com <c>code</c>, também é aceito). Devolve um
    /// anúncio por id pedido, na ordem pedida: o que não voltou, voltou com erro ou fora do esperado vira <see cref="Refused"/>. Nulo: a resposta inteira é ilegível.
    /// </summary>
    public static IReadOnlyList<ListingData>? ReadBulk(byte[] body, IReadOnlyList<string> requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.ListingJsonDepth });
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() > requested.Count * 2)
            {
                return null;
            }

            var found = new Dictionary<string, ListingData>(StringComparer.Ordinal);
            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("body", out var item) || item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var status = Int(entry, "status_code") ?? Int(entry, "code");
                var id = Text(item, "id") ?? Text(entry, "id");
                if (status != 200 || id is null || found.ContainsKey(id))
                {
                    continue;
                }

                found[id] = ReadItem(item);
            }

            return requested.Select(id => found.TryGetValue(id, out var data) && data.ExternalId == id ? data : Refused).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Resposta de <c>/items/{id}</c>: o anúncio, ou <see cref="Refused"/> se fora do esperado. Nulo: o corpo não é JSON.</summary>
    public static ListingData? ReadSingle(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.ListingJsonDepth });
            return document.RootElement.ValueKind == JsonValueKind.Object ? ReadItem(document.RootElement) : Refused;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// MKT-06i: o que a adoção precisa além do anúncio neutro: a condição (<c>condition</c>: <c>new</c>, <c>used</c>; outro valor fica nulo) e se o título é do
    /// canal (formato família: o editável é o nome do grupo).
    /// </summary>
    public static (ListingCondition? Condition, bool GroupTitle) AdoptionFacts(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.ListingJsonDepth });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, false);
            }

            ListingCondition? condition = Text(root, "condition") switch
            {
                "new" => ListingCondition.New,
                "used" => ListingCondition.Used,
                _ => null,
            };
            return (condition, IsFamilyItem(root));
        }
        catch (JsonException)
        {
            return (null, false);
        }
    }

    /// <summary>MKT-06i: a descrição em texto simples (<c>plain_text</c> de <c>GET /items/{id}/description</c>); ausente ou fora do tipo, nula.</summary>
    public static string? ReadDescription(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("plain_text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    /// <summary>
    /// O item recusado: id vazio, que a base nunca aceita (conta como "dados fora do esperado" e deixa a importação incompleta, sem marcar nada como removido).
    /// </summary>
    public static ListingData Refused { get; } = new(string.Empty, string.Empty, string.Empty, null, null, ListingStatus.UnderReview, ListingFulfillment.Seller, false, null, null, null, []);

    /// <summary>
    /// Um anúncio do canal nos tipos neutros. Recusa (devolve <see cref="Refused"/>): id fora do formato, vendedor que não é número, título vazio (depois de tirar
    /// marcação HTML), situação que não é texto, preço ou quantidade negativos ou não numéricos, variação sem id numérico ou repetida. Saneia: marcação HTML no título
    /// sai; preço em moeda diferente do real vira nulo, com a observação; situação desconhecida vira <c>UnderReview</c>, com a observação.
    /// </summary>
    public static ListingData ReadItem(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object
            || Text(item, "id") is not { } id || !IsListingId(id)
            || PositiveId(item, "seller_id") is not { } seller
            || Text(item, "title") is not { } rawTitle || CleanTitle(rawTitle) is not { Length: > 0 } title
            || Text(item, "status") is not { Length: > 0 and <= 64 } statusCode)
        {
            return Refused;
        }

        var notes = new List<ListingNote>();
        if (!Statuses.TryGetValue(statusCode, out var status))
        {
            status = ListingStatus.UnderReview;
            notes.Add(new ListingNote(ListingNoteKinds.UnknownStatus, statusCode));
        }
        else
        {
            status = WithSubStatus(statusCode, status, SubStatus(item), notes);
        }

        QualityNotes(item, notes);

        // Moeda: currency_id presente e diferente do real é moeda estrangeira (preço nulo, com a observação). Ausente não é moeda estrangeira: não abre evento;
        // o preço só é mantido se o site do anúncio for o do Brasil (site_id, ou o prefixo do id quando o site_id falta), senão fica nulo sem alarme.
        var currency = Text(item, "currency_id");
        var site = Text(item, "site_id");
        var brazil = site is null ? id.StartsWith(MercadoLivreLimits.BrazilSite, StringComparison.Ordinal) : string.Equals(site, MercadoLivreLimits.BrazilSite, StringComparison.Ordinal);
        var foreign = currency is not null && !string.Equals(currency, Currency, StringComparison.Ordinal);
        var brl = currency is null ? brazil : !foreign;
        if (!Amount(item, "price", out var price) || !Amount(item, "available_quantity", out var quantity, integer: true))
        {
            return Refused;
        }

        if (!brl && price is not null)
        {
            price = null;
            if (foreign)
            {
                notes.Add(new ListingNote(ListingNoteKinds.CurrencyNotSupported));
            }
        }

        var variations = new List<ListingVariationData>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (item.TryGetProperty("variations", out var list) && list.ValueKind != JsonValueKind.Null)
        {
            if (list.ValueKind != JsonValueKind.Array)
            {
                return Refused;
            }

            foreach (var v in list.EnumerateArray())
            {
                if (ReadVariation(v, brl) is not { } variation || !seen.Add(variation.ExternalId))
                {
                    return Refused;
                }

                variations.Add(variation);
            }
        }

        var logistic = item.TryGetProperty("shipping", out var shipping) && shipping.ValueKind == JsonValueKind.Object ? Text(shipping, "logistic_type") : null;
        var fulfillment = string.Equals(logistic, ChannelLogistic, StringComparison.Ordinal) ? ListingFulfillment.Channel : ListingFulfillment.Seller;
        var isCatalog = item.TryGetProperty("catalog_listing", out var catalog) && catalog.ValueKind == JsonValueKind.True;
        var tags = item.TryGetProperty("tags", out var tagList) && tagList.ValueKind == JsonValueKind.Array
            ? tagList.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()).ToHashSet(StringComparer.Ordinal)
            : [];
        var stockByOrigin = StockByOriginTags.Any(tags.Contains);
        var catalogProduct = Text(item, "catalog_product_id") is { Length: <= 30 } p && p.All(char.IsAsciiLetterOrDigit) ? p : null;
        var userProduct = Text(item, UserProductKey) is { } up && IsUserProductId(up) ? up : null;
        return new ListingData(
            id, seller, title, Sku(item), Attribute(item, BarcodeAttribute), status, fulfillment, isCatalog, price, quantity, Text(item, "permalink"), variations,
            ConnectorData(logistic, stockByOrigin, catalogProduct, userProduct), notes.Count == 0 ? null : notes)
        {
            Content = ReadContent(item, title),
            EditRules = ReadEditRules(item),
        };
    }

    // ---- MKT-06h2: subsituações, qualidade, conteúdo e travas

    /// <summary>As subsituações do anúncio (<c>sub_status</c>, lista de textos curtos), no máximo 20.</summary>
    public static IReadOnlySet<string> SubStatus(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty("sub_status", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Take(20).Where(s => s.ValueKind == JsonValueKind.String && s.GetString() is { Length: > 0 and <= 64 })
                .Select(s => s.GetString()!).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>O anúncio é do formato "um anúncio por variação" (modelo novo, P12): traz o nome do grupo (<c>family_name</c>).</summary>
    public static bool IsFamilyItem(JsonElement item) => Text(item, "family_name") is { } family && !string.IsNullOrWhiteSpace(family);

    /// <summary>
    /// MKT-06h2 CA 7 (P9): a subsituação refina a situação neutra. <c>under_review</c> com <c>warning</c> está no ar com correção pendente (ativo, com a
    /// observação); com <c>pending_documentation</c>, em revisão com "Documentação pedida pelo canal"; com <c>forbidden</c>, sem volta (encerrado);
    /// <c>waiting_for_patch</c> e <c>held</c> ficam em revisão. <c>paused</c> com <c>picture_downloading_pending</c> está em revisão (o canal ainda baixa a foto).
    /// <c>moderation_penalty</c> mantém a situação (o motivo vem da revisão).
    /// </summary>
    private static ListingStatus WithSubStatus(string statusCode, ListingStatus status, IReadOnlySet<string> sub, List<ListingNote> notes)
    {
        if (statusCode == "under_review")
        {
            if (sub.Contains("forbidden"))
            {
                return ListingStatus.Closed;
            }

            if (sub.Contains("pending_documentation"))
            {
                notes.Add(new ListingNote(ListingNoteKinds.DocumentationRequested));
                return ListingStatus.UnderReview;
            }

            if (sub.Contains("warning") && !sub.Contains("waiting_for_patch") && !sub.Contains("held"))
            {
                notes.Add(new ListingNote(ListingNoteKinds.CorrectionPending));
                return ListingStatus.Active;
            }

            return ListingStatus.UnderReview;
        }

        return statusCode == "paused" && sub.Contains("picture_downloading_pending") ? ListingStatus.UnderReview : status;
    }

    /// <summary>Etiquetas de qualidade do canal (CA 8, P1 e P3): fotos ou miniatura de baixa qualidade e ficha técnica incompleta. Não mudam a situação.</summary>
    public static IReadOnlyList<string> PoorPictureTags { get; } = ["poor_quality_picture", "poor_quality_thumbnail"];

    public const string IncompleteSpecsTag = "incomplete_technical_specs";

    private static void QualityNotes(JsonElement item, List<ListingNote> notes)
    {
        if (!item.TryGetProperty("tags", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var tags = list.EnumerateArray().Take(100).Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!).ToHashSet(StringComparer.Ordinal);
        if (PoorPictureTags.Any(tags.Contains))
        {
            notes.Add(new ListingNote(ListingNoteKinds.PoorPictures));
        }

        if (tags.Contains(IncompleteSpecsTag))
        {
            notes.Add(new ListingNote(ListingNoteKinds.IncompleteSpecs));
        }
    }

    /// <summary>
    /// MKT-06f CA 4 com o Mercado Livre: título (no formato família, o nome do grupo, que é o editável), fotos pelos ids, categoria, ficha técnica e tipo de anúncio.
    /// A descrição não vem em <c>GET /items</c> (fica nula: a ficha não a perde, e a impressão digital do conector a deixa de fora).
    /// </summary>
    private static ListingContent ReadContent(JsonElement item, string title)
    {
        var heading = IsFamilyItem(item) ? CleanTitle(Text(item, "family_name")) is { Length: > 0 } family ? family : title : title;
        var pictures = item.TryGetProperty("pictures", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Take(50).Where(p => p.ValueKind == JsonValueKind.Object).Select(p => Text(p, "id")).Where(MercadoLivrePublish.IsPictureId)
                .Select(p => p!).Distinct(StringComparer.Ordinal).ToList()
            : [];
        var category = Text(item, "category_id") is { } c && MercadoLivrePublish.IsCategoryId(c) ? c : null;
        var type = Text(item, "listing_type_id") is { } t && MercadoLivrePublishWrites.IsListingType(t) ? t : null;
        var attributes = new List<ListingContentFeature>();
        if (item.TryGetProperty("attributes", out var features) && features.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in features.EnumerateArray().Take(ListingSpecLimits.MaxAttributes).Where(a => a.ValueKind == JsonValueKind.Object))
            {
                var attributeId = Text(a, "id");
                if (!MercadoLivrePublish.IsAttributeId(attributeId) || attributes.Any(x => x.AttributeId == attributeId))
                {
                    continue;
                }

                var valueId = Text(a, "value_id") is { Length: > 0 and <= 20 } v && v.All(char.IsAsciiDigit) ? v : null;
                var value = ListingDraftText.Line(Text(a, "value_name"), ListingSpecLimits.ValueMax);
                if (valueId is not null || value is not null)
                {
                    attributes.Add(new ListingContentFeature(attributeId!, valueId, value));
                }
            }
        }

        return new ListingContent(heading, null, pictures, category, attributes, type);
    }

    /// <summary>
    /// MKT-06h2 CA 10 (P8 e P12): com vendas (<c>sold_quantity</c> acima de zero), o título não muda. No formato família o título é do canal e o campo neutro do
    /// título é o nome do grupo, que continua editável (sem trava). A troca única do tipo de anúncio é recusada pelo canal na segunda vez (a recusa vem com o
    /// motivo); a leitura não diz se a troca já foi feita (a confirmar na MKT-06z).
    /// </summary>
    private static ListingEditRules ReadEditRules(JsonElement item)
    {
        var sold = item.TryGetProperty("sold_quantity", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var n) && n > 0;
        var title = sold && !IsFamilyItem(item) ? MercadoLivrePublishWrites.TitleLockedMessage : null;
        // Os tipos que o canal oferece para a troca não vêm na leitura do anúncio: lista vazia (a troca é conferida pelo canal no envio).
        return new ListingEditRules(title, null, null, []);
    }

    /// <summary>
    /// Uma variação (F8): <c>id</c> numérico, <c>attribute_combinations</c> (nome e valor), preço, quantidade e o SKU próprio (atributo ou campo antigo). Nulo:
    /// fora do esperado (recusa o anúncio inteiro).
    /// </summary>
    private static ListingVariationData? ReadVariation(JsonElement v, bool brl)
    {
        if (v.ValueKind != JsonValueKind.Object || PositiveId(v, "id") is not { } id
            || !Amount(v, "price", out var price) || !Amount(v, "available_quantity", out var quantity, integer: true))
        {
            return null;
        }

        var attributes = new List<ListingAttributeData>();
        if (v.TryGetProperty("attribute_combinations", out var combinations) && combinations.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in combinations.EnumerateArray())
            {
                if (c.ValueKind == JsonValueKind.Object && Text(c, "name") is { Length: > 0 } name)
                {
                    attributes.Add(new ListingAttributeData(name, Text(c, "value_name") ?? string.Empty));
                }
            }
        }

        var userProduct = Text(v, UserProductKey) is { } up && IsUserProductId(up) ? up : null;
        return new ListingVariationData(id, Sku(v), Attribute(v, BarcodeAttribute), attributes, brl ? price : null, quantity,
            userProduct is null ? null : new JsonObject { [UserProductKey] = userProduct }.ToJsonString());
    }

    /// <summary>
    /// SKU na ordem declarada (F8): o atributo <c>SELLER_SKU</c> e, na falta dele, o campo antigo <c>seller_custom_field</c>. Sem nenhum dos dois: nulo (o anúncio
    /// vem sem sugestão e vai para o vínculo à mão).
    /// </summary>
    public static string? Sku(JsonElement element) =>
        Attribute(element, SkuAttribute) is { } sku ? sku : Text(element, LegacySkuField) is { } legacy && !string.IsNullOrWhiteSpace(legacy) ? legacy : null;

    /// <summary>O <c>value_name</c> do atributo de id dado na lista <c>attributes</c> (texto não vazio), ou nulo.</summary>
    private static string? Attribute(JsonElement element, string attributeId)
    {
        if (!element.TryGetProperty("attributes", out var attributes) || attributes.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var a in attributes.EnumerateArray())
        {
            if (a.ValueKind == JsonValueKind.Object && string.Equals(Text(a, "id"), attributeId, StringComparison.Ordinal)
                && Text(a, "value_name") is { } value && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>Os dados próprios do conector, sempre na mesma ordem (o <c>raw_hash</c> não muda pela ordem dos campos da resposta). Sem dado pessoal.</summary>
    private static string? ConnectorData(string? logistic, bool stockByOrigin, string? catalogProduct, string? userProduct)
    {
        var data = new JsonObject();
        if (logistic is { Length: > 0 and <= 40 } && logistic.All(c => char.IsAsciiLetterLower(c) || c == '_'))
        {
            data[LogisticKey] = logistic;
        }

        if (stockByOrigin)
        {
            data[ListingConnectorDataKeys.StockByOrigin] = true;
        }

        if (catalogProduct is not null)
        {
            data[CatalogProductKey] = catalogProduct;
        }

        if (userProduct is not null)
        {
            data[UserProductKey] = userProduct;
        }

        return data.Count == 0 ? null : data.ToJsonString();
    }

    /// <summary>Quanto do título bruto entra na limpeza: o tamanho da coluna com folga para a marcação HTML que sai (a regex nunca roda num texto enorme).</summary>
    public const int RawTitleMax = ListingLimits.TitleMax * 4;

    /// <summary>
    /// Corta o título bruto em <see cref="RawTitleMax"/> <b>antes</b> da regex e tira a marcação HTML (o resto do saneamento, caractere de controle e tamanho
    /// final, é da base).
    /// </summary>
    public static string? CleanTitle(string? title) =>
        title is null ? null : Tag().Replace(title.Length > RawTitleMax ? title[..RawTitleMax] : title, string.Empty).Trim();

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : null;

    /// <summary>Id numérico positivo (número ou texto só de dígitos), devolvido como texto.</summary>
    private static string? PositiveId(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) && n > 0 => n.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String when value.GetString() is { Length: > 0 and <= 20 } s && s.All(char.IsAsciiDigit) && s[0] != '0' => s,
            _ => null,
        };
    }

    /// <summary>
    /// Valor numérico opcional: ausente ou nulo é aceito (nulo); número não negativo é aceito; texto, negativo ou (com <paramref name="integer"/>) fração recusa.
    /// </summary>
    private static bool Amount(JsonElement element, string name, out decimal? value, bool integer = false)
    {
        value = null;
        if (!element.TryGetProperty(name, out var raw) || raw.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (raw.ValueKind != JsonValueKind.Number || !raw.TryGetDecimal(out var number) || number < 0 || (integer && number != decimal.Truncate(number)))
        {
            return false;
        }

        value = number;
        return true;
    }
}
