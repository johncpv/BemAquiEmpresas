using System.Text.RegularExpressions;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Linha crua, como o conector a devolveu (entrada não confiável).</summary>
public sealed record ChannelOrderRawLine(string? ListingId, string? VariationId, string? Title, decimal Quantity, decimal UnitPrice, decimal LineTotal);

/// <summary>
/// Pedido cru, como o conector o devolveu (entrada não confiável). Do comprador chegam o id, o apelido e o dado fiscal (nome, documento e endereço, MKT-00j2);
/// telefone e e-mail ficam no conector e são descartados antes (D-11).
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
    string? ShipmentStatus,
    ChannelBuyerSnapshot? Buyer = null,
    ChannelCancelOrigin? CancelOrigin = null,
    DateTimeOffset? CancelledAt = null)
{
    /// <summary>Sem o comprador (id e apelido são dado pessoal): o objeto pode ir para log sem vazar.</summary>
    public override string ToString() =>
        $"ChannelOrderRaw {{ ExternalId = {ExternalId}, Status = {Status}, Total = {Total.ToString(System.Globalization.CultureInfo.InvariantCulture)}, Lines = {Lines?.Count ?? 0} }}";
}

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
    public const decimal MaxQuantity = 999_999m;

    /// <summary>Mesmo teto do Vendas para preço unitário e frete (revisão M4).</summary>
    public const decimal MaxUnitPrice = 9_999_999.99m;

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

        if (!IsMoney(raw.ShippingAmount) || raw.ShippingAmount > MaxUnitPrice || !IsMoney(raw.Total))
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

            if (!IsMoney(line.UnitPrice) || line.UnitPrice > MaxUnitPrice || !IsMoney(line.LineTotal))
            {
                return Reject("order_amount", "Pedido com valor negativo ou inválido: não importado.");
            }

            clean.Add(new ChannelOrderLineSnapshot(line.ListingId!, line.VariationId, Text(line.Title, ChannelOrderLine.TitleMax), line.Quantity, line.UnitPrice, line.LineTotal));
        }

        // Revisão M5: o cupom do canal é desconto do pedido (itens + frete − total), aceito quando cabe nos itens; total acima da soma não fecha.
        var itemsTotal = clean.Sum(l => l.LineTotal);
        var discount = itemsTotal + raw.ShippingAmount - raw.Total;
        if (discount < 0 || discount > itemsTotal)
        {
            return Reject("order_total_mismatch", "A soma das linhas e do frete não fecha com o total do pedido: não importado.");
        }

        // Revisão M4: o Vendas não aceita pedido pago fora com total zero (tudo em desconto ou brinde); recusado aqui, com o motivo no espelho.
        if (itemsTotal - discount <= 0)
        {
            return Reject("order_total_zero", "Pedido com total zero (brinde ou desconto do valor inteiro): não importado.");
        }

        // Revisão M7: sem o id do comprador, o apelido não é gravado (não haveria como achá-lo para exportar ou anonimizar).
        var buyerId = ChannelValues.IsExternalId(raw.BuyerExternalId) ? raw.BuyerExternalId : null;
        var members = (raw.CartMembers ?? []).Where(m => ChannelValues.IsExternalId(m) && m != raw.ExternalId).Distinct(StringComparer.Ordinal).Take(MaxCartMembers).ToList();
        var snapshot = new ChannelOrderSnapshot(
            raw.ExternalId!,
            raw.Status,
            raw.Fulfillment,
            buyerId,
            buyerId is null ? null : Text(raw.BuyerNickname, ChannelOrder.NicknameMax),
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
            clean,
            discount,
            buyerId is null ? null : Buyer(raw.Buyer),
            // Revisão B4: origem fora do enum vira "sem origem"; a data do cancelamento nunca fica antes da data do pedido.
            CancelOrigin: raw.Status == ChannelOrderStatus.Cancelled && raw.CancelOrigin is { } origin && Enum.IsDefined(origin) ? origin : null,
            CancelledAt: raw.Status == ChannelOrderStatus.Cancelled && raw.CancelledAt is { } cancelledAt ? (cancelledAt < raw.OrderedAt ? raw.OrderedAt : cancelledAt) : null);
        return (snapshot, null);
    }

    /// <summary>
    /// MKT-00j2 CA 6: o dado fiscal do comprador só segue com documento válido (dígito inválido vale como sem documento, e nada dele é guardado). Textos sem
    /// marcação, cortados no tamanho das colunas; CEP com 8 dígitos e UF com 2 letras, senão o endereço fica de fora.
    /// </summary>
    public static ChannelBuyerSnapshot? Buyer(ChannelBuyerSnapshot? raw)
    {
        if (raw is null || !BemAqui.SharedKernel.BrazilianDocuments.IsValid(raw.Document))
        {
            return null;
        }

        var zip = BemAqui.SharedKernel.BrazilianDocuments.Normalize(raw.Zip);
        var state = Text(raw.State, 2)?.ToUpperInvariant();
        var street = Text(raw.Street, 200);
        var city = Text(raw.City, 100);
        var ok = zip.Length == 8 && zip.All(char.IsAsciiDigit) && state is { Length: 2 } && state.All(char.IsAsciiLetterUpper) && street is not null && city is not null;
        var ibge = BemAqui.SharedKernel.BrazilianDocuments.Normalize(raw.IbgeCode);
        return new ChannelBuyerSnapshot(
            Text(raw.Name, ChannelOrder.BuyerNameMax),
            BemAqui.SharedKernel.BrazilianDocuments.Normalize(raw.Document),
            ok ? zip : null,
            ok ? street : null,
            ok ? Text(raw.Number, 20) : null,
            ok ? Text(raw.Complement, 100) : null,
            ok ? Text(raw.District, 100) : null,
            ok ? city : null,
            ok ? state : null,
            ok && ibge.Length == 7 && ibge.All(char.IsAsciiDigit) ? ibge : null);
    }

    /// <summary>Tira marcação HTML e caracteres de controle e corta no tamanho da coluna.</summary>
    public static string? Text(string? value, int max) => value is null ? null : ListingText.Clean(TagPattern().Replace(value, " "), max);

    private static bool IsMoney(decimal value) => value >= 0 && value <= MaxAmount && value == decimal.Round(value, 2);

    private static (ChannelOrderSnapshot?, ChannelOrderRejection?) Reject(string code, string message) => (null, new ChannelOrderRejection(code, message));

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex TagPattern();
}

/// <summary>
/// Carrinho (MKT-00j2 CA 14, A-10): vários pedidos do mesmo comprador pagos juntos no canal viram <b>um</b> espelho, com a chave do carrinho, as linhas dos pedidos
/// vivos (na ordem dos pedidos) e o frete uma vez (o maior informado: o canal repete o frete do envio único em cada pedido). Revisão A1: pedido cancelado ou
/// devolvido sai das linhas e dos valores, e a situação de cada um vai no hash. Revisão M2: pedidos com envios diferentes (centro do canal e vendedor) fazem o
/// carrinho "misto", que fica no espelho. Revisão B1: mais de 200 linhas recusa o carrinho, como o pedido avulso.
/// </summary>
public static class ChannelOrderCart
{
    /// <summary>Linhas dos pedidos vivos acima do teto: o carrinho é recusado inteiro (nada pela metade).</summary>
    public static ChannelOrderRejection? Check(IReadOnlyList<ChannelOrderSnapshot> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var live = Live(members);
        return (live.Count == 0 ? members : live).Sum(m => m.Lines.Count) > ChannelOrderInput.MaxLines
            ? new ChannelOrderRejection("order_lines", "Carrinho com mais de 200 linhas: não importado.")
            : null;
    }

    public static ChannelOrderSnapshot Merge(string cartId, IReadOnlyList<ChannelOrderSnapshot> members)
    {
        ArgumentException.ThrowIfNullOrEmpty(cartId);
        ArgumentNullException.ThrowIfNull(members);
        if (members.Count == 0)
        {
            throw new ArgumentException("Carrinho sem pedidos.", nameof(members));
        }

        var ordered = members.OrderBy(m => m.ExternalId, StringComparer.Ordinal).ToList();
        var ids = ordered.Select(m => m.ExternalId).Concat(ordered.SelectMany(m => m.CartMembers)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Take(ChannelOrderInput.MaxCartMembers).ToList();
        var live = Live(ordered);
        // Todos cancelados: o carrinho fica com as linhas de todos e a situação cancelada (a rota o segura no espelho, ou abre o cancelado no canal).
        var counted = live.Count > 0 ? live : ordered;
        var lines = counted.SelectMany(m => m.Lines).ToList();
        var items = lines.Sum(l => l.LineTotal);
        var shipping = counted.Max(m => m.ShippingAmount);
        var discount = counted.Sum(m => m.OrderDiscount);
        var status = live.Count == 0 ? ordered[0].Status : live.Min(m => m.Status);
        var buyer = ordered.FirstOrDefault(m => m.BuyerExternalId is not null) ?? ordered[0];
        var shipBy = counted.Where(m => m.ShipBy is not null).Select(m => m.ShipBy).Min();
        var fulfillment = counted.All(m => m.Fulfillment == ChannelOrderFulfillment.Seller) ? ChannelOrderFulfillment.Seller
            : counted.All(m => m.Fulfillment == ChannelOrderFulfillment.Channel) ? ChannelOrderFulfillment.Channel
            : ChannelOrderFulfillment.Mixed;
        return new ChannelOrderSnapshot(
            cartId,
            status,
            fulfillment,
            buyer.BuyerExternalId,
            buyer.BuyerNickname,
            items,
            shipping,
            items + shipping - discount,
            ordered.Min(m => m.OrderedAt),
            live.Count > 0 && live.All(m => m.PaidAt is not null) ? live.Max(m => m.PaidAt) : null,
            shipBy,
            cartId,
            ids,
            counted[0].ShipmentMode,
            counted[0].ShipmentStatus,
            lines,
            discount,
            buyer.Buyer,
            [.. ordered.Select(m => new ChannelCartMemberState(m.ExternalId, m.Status, m.Total))],
            live.Count == 0 ? ordered.Select(m => m.CancelOrigin).FirstOrDefault(o => o is not null) : null,
            live.Count == 0 ? ordered.Select(m => m.CancelledAt).Where(a => a is not null).Max() : null);
    }

    private static List<ChannelOrderSnapshot> Live(IEnumerable<ChannelOrderSnapshot> members) =>
        members.Where(m => m.Status is not (ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)).ToList();
}
