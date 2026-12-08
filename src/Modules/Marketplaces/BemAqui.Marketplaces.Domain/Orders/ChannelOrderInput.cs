using System.Text.RegularExpressions;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Linha crua, como o conector a devolveu (entrada não confiável).</summary>
public sealed record ChannelOrderRawLine(string? ListingId, string? VariationId, string? Title, decimal Quantity, decimal UnitPrice, decimal LineTotal);

/// <summary>
/// Pedido cru, como o conector o devolveu (entrada não confiável). Só o id e o apelido do comprador chegam aqui: o resto do dado pessoal fica no conector e é
/// descartado antes (MKT-00j1 CA 18).
/// </summary>
public sealed record ChannelOrderRaw(
    string? ExternalId,
    ChannelOrderStatus Status,
    ChannelOrderFulfillment Fulfillment,
    string? Currency,
    string? BuyerExternalId,
    string? BuyerNickname,
    IReadOnlyList<ChannelOrderRawLine>? Lines,
    decimal ShippingAmount,
    decimal Total,
    DateTimeOffset OrderedAt,
    DateTimeOffset? PaidAt,
    DateTimeOffset? ShipBy,
    string? CartId,
    IReadOnlyList<string>? CartMembers,
    string? ShipmentMode,
    string? ShipmentStatus);

/// <summary>Por que o pedido relido foi recusado (código e texto seguro, sem nada do canal).</summary>
public sealed record ChannelOrderRejection(string Code, string Message);

/// <summary>
/// Saneamento do pedido relido (MKT-00j1 CA 19, S-11): moeda diferente de BRL, quantidade ou valor negativo, mais de 200 linhas, id fora do formato e soma das
/// linhas que não fecha com o total recusam o pedido inteiro (nada é gravado pela metade). Texto com HTML ou maior que a coluna é limpo e cortado; carrinho e
/// envio com código fora do formato ficam sem o código.
/// </summary>
public static partial class ChannelOrderInput
{
    public const int MaxLines = 200;
    public const int MaxCartMembers = 50;
    public const decimal MaxAmount = 99_999_999.99m;
    public const decimal MaxQuantity = 99_999m;

    public static (ChannelOrderSnapshot? Snapshot, ChannelOrderRejection? Rejection) Sanitize(ChannelOrderRaw raw, string expectedId)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (!ChannelValues.IsExternalId(raw.ExternalId) || raw.ExternalId != expectedId)
        {
            return Reject("order_id_invalid", "O canal devolveu um pedido com número diferente do pedido.");
        }

        if (!string.Equals(raw.Currency, "BRL", StringComparison.Ordinal))
        {
            return Reject("order_currency", "Pedido em moeda diferente do real: não importado.");
        }

        if (raw.Lines is not { Count: > 0 } lines || lines.Count > MaxLines)
        {
            return Reject("order_lines", "Pedido sem linhas ou com mais de 200 linhas: não importado.");
        }

        if (!IsMoney(raw.ShippingAmount) || !IsMoney(raw.Total))
        {
            return Reject("order_amount", "Pedido com valor negativo ou inválido: não importado.");
        }

        var clean = new List<ChannelOrderLineSnapshot>(lines.Count);
        foreach (var line in lines)
        {
            if (line is null || !ChannelValues.IsExternalId(line.ListingId) || (line.VariationId is not null && !ChannelValues.IsExternalId(line.VariationId)))
            {
                return Reject("order_line_id", "Linha do pedido com anúncio fora do formato: não importado.");
            }

            if (line.Quantity <= 0 || line.Quantity > MaxQuantity || line.Quantity != decimal.Truncate(line.Quantity))
            {
                return Reject("order_line_quantity", "Linha do pedido com quantidade inválida: não importado.");
            }

            if (!IsMoney(line.UnitPrice) || !IsMoney(line.LineTotal))
            {
                return Reject("order_amount", "Pedido com valor negativo ou inválido: não importado.");
            }

            clean.Add(new ChannelOrderLineSnapshot(line.ListingId!, line.VariationId, Text(line.Title, ChannelOrderLine.TitleMax), line.Quantity, line.UnitPrice, line.LineTotal));
        }

        var itemsTotal = clean.Sum(l => l.LineTotal);
        if (itemsTotal + raw.ShippingAmount != raw.Total)
        {
            return Reject("order_total_mismatch", "A soma das linhas e do frete não fecha com o total do pedido: não importado.");
        }

        var members = (raw.CartMembers ?? []).Where(m => ChannelValues.IsExternalId(m) && m != raw.ExternalId).Distinct(StringComparer.Ordinal).Take(MaxCartMembers).ToList();
        var snapshot = new ChannelOrderSnapshot(
            raw.ExternalId!,
            raw.Status,
            raw.Fulfillment,
            ChannelValues.IsExternalId(raw.BuyerExternalId) ? raw.BuyerExternalId : null,
            Text(raw.BuyerNickname, ChannelOrder.NicknameMax),
            itemsTotal,
            raw.ShippingAmount,
            raw.Total,
            raw.OrderedAt,
            raw.PaidAt,
            raw.ShipBy,
            ChannelValues.IsExternalId(raw.CartId) ? raw.CartId : null,
            members,
            ChannelValues.IsExternalId(raw.ShipmentMode) ? raw.ShipmentMode : null,
            ChannelValues.IsExternalId(raw.ShipmentStatus) ? raw.ShipmentStatus : null,
            clean);
        return (snapshot, null);
    }

    /// <summary>Tira marcação HTML e caracteres de controle e corta no tamanho da coluna.</summary>
    public static string? Text(string? value, int max) => value is null ? null : ListingText.Clean(TagPattern().Replace(value, " "), max);

    private static bool IsMoney(decimal value) => value >= 0 && value <= MaxAmount && value == decimal.Round(value, 2);

    private static (ChannelOrderSnapshot?, ChannelOrderRejection?) Reject(string code, string message) => (null, new ChannelOrderRejection(code, message));

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex TagPattern();
}
