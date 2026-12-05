using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Por que um anúncio não foi aceito: <see cref="Foreign"/> é de outro vendedor; <see cref="Invalid"/> tem dado fora do esperado.</summary>
public enum ListingRejection
{
    None,
    Invalid,
    Foreign,
}

public sealed record SanitizedListing(ListingSnapshot? Snapshot, ListingRejection Rejection, bool Capped = false);

public sealed record SanitizedPage(IReadOnlyList<ListingSnapshot> Accepted, int Invalid, int Foreign, bool Truncated, bool ItemsCapped = false);

/// <summary>
/// Tudo que o conector devolve de anúncio é entrada não confiável (MKT-00e1 CA 6, 7 e 8): vendedor conferido, ids como ids, título, SKU e atributos sem caractere de
/// controle e cortados, atributos e variações com teto, preço e quantidade negativos recusam o <b>item</b> (nunca a página), link só <c>https</c> e do endereço do
/// canal. Funções puras: não tocam banco nem conector.
/// </summary>
public static class ListingSanitizer
{
    public static SanitizedListing Sanitize(ListingData? data, string accountSellerId, IReadOnlyCollection<string> channelHosts, ListingImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (data is null || !ChannelValues.IsExternalId(data.ExternalId) || !ChannelValues.IsExternalId(data.SellerId))
        {
            return new SanitizedListing(null, ListingRejection.Invalid);
        }

        // O anúncio de outro vendedor nunca entra, nem por id vindo de aviso forjado ou de outra conta da mesma empresa (CA 8).
        if (!string.Equals(data.SellerId, accountSellerId, StringComparison.Ordinal))
        {
            return new SanitizedListing(null, ListingRejection.Foreign);
        }

        var title = ListingText.Clean(data.Title, ListingLimits.TitleMax);
        if (title is null
            || !Enum.IsDefined(data.Status) || !Enum.IsDefined(data.Fulfillment)
            || !ListingText.IsValidAmount(data.Price, ListingLimits.PriceMax) || !ListingText.IsValidAmount(data.Quantity, ListingLimits.QuantityMax))
        {
            return new SanitizedListing(null, ListingRejection.Invalid);
        }

        var capped = (data.Variations?.Count ?? 0) > Math.Max(0, options.MaxVariationsPerListing);
        var variations = new List<VariationSnapshot>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variation in (data.Variations ?? []).Take(Math.Max(0, options.MaxVariationsPerListing)))
        {
            if (variation is null || !ChannelValues.IsExternalId(variation.ExternalId) || !seen.Add(variation.ExternalId)
                || !ListingText.IsValidAmount(variation.Price, ListingLimits.PriceMax) || !ListingText.IsValidAmount(variation.Quantity, ListingLimits.QuantityMax))
            {
                return new SanitizedListing(null, ListingRejection.Invalid);
            }

            capped |= (variation.Attributes?.Count ?? 0) > Math.Max(0, options.MaxAttributesPerVariation);
            var attributes = new List<ListingProperty>();
            foreach (var attribute in (variation.Attributes ?? []).Take(Math.Max(0, options.MaxAttributesPerVariation)))
            {
                var name = attribute is null ? null : ListingText.Clean(attribute.Name, ListingLimits.AttributeNameMax);
                if (name is null)
                {
                    continue;
                }

                attributes.Add(new ListingProperty(name, ListingText.Clean(attribute!.Value, ListingLimits.AttributeValueMax) ?? string.Empty));
            }

            variations.Add(new VariationSnapshot(
                variation.ExternalId, ListingText.Clean(variation.SellerSku, ListingLimits.SkuMax), ListingText.Clean(variation.Barcode, ListingLimits.BarcodeMax), attributes,
                Money(variation.Price), Quantity(variation.Quantity), ListingText.SafeJsonObject(variation.ConnectorData)));
        }

        var snapshot = new ListingSnapshot(
            data.ExternalId, title, ListingText.Clean(data.SellerSku, ListingLimits.SkuMax), ListingText.Clean(data.Barcode, ListingLimits.BarcodeMax), data.Status, data.Fulfillment,
            data.IsCatalog, Money(data.Price), Quantity(data.Quantity), ListingText.SafeLink(data.Permalink, channelHosts), ListingText.SafeJsonObject(data.ConnectorData), variations);
        return new SanitizedListing(snapshot, ListingRejection.None, capped);
    }

    /// <summary>
    /// A página inteira: acima do limite de itens do conector, o excesso é cortado (e a página fica marcada como cortada, para a importação não marcar nada como
    /// removido); item repetido na página vale o primeiro; item recusado não derruba a página.
    /// </summary>
    public static SanitizedPage SanitizePage(ListingPage? page, string accountSellerId, IReadOnlyCollection<string> channelHosts, int pageLimit, ListingImportOptions options)
    {
        if (page?.Items is null)
        {
            return new SanitizedPage([], 0, 0, false);
        }

        var limit = Math.Max(1, pageLimit);
        var truncated = page.Items.Count > limit;
        var accepted = new List<ListingSnapshot>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var invalid = 0;
        var foreign = 0;
        var itemsCapped = false;
        foreach (var item in page.Items.Take(limit))
        {
            var result = Sanitize(item, accountSellerId, channelHosts, options);
            itemsCapped |= result.Capped;
            switch (result.Rejection)
            {
                case ListingRejection.Invalid:
                    invalid++;
                    break;
                case ListingRejection.Foreign:
                    foreign++;
                    break;
                default:
                    if (ids.Add(result.Snapshot!.ExternalId))
                    {
                        accepted.Add(result.Snapshot);
                    }

                    break;
            }
        }

        return new SanitizedPage(accepted, invalid, foreign, truncated, itemsCapped);
    }

    private static decimal? Money(decimal? value) => value is null ? null : Math.Round(value.Value, 2, MidpointRounding.AwayFromZero);

    private static decimal? Quantity(decimal? value) => value is null ? null : Math.Round(value.Value, 4, MidpointRounding.AwayFromZero);
}
