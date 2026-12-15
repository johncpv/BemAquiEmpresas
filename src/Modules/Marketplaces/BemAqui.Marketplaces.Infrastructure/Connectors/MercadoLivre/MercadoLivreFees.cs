using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Leitura das tarifas de um pedido do Mercado Livre (MKT-01h CA 2 a 6): a tarifa de venda de cada linha do pedido (<c>/orders/{id}</c>) e o custo do frete do vendedor
/// com os descontos do canal (<c>/shipments/{id}/costs</c>), traduzidos para os tipos neutros da base pelas tabelas abaixo. Os nomes de campo e de tipo vêm da
/// documentação pública e estão <b>a confirmar na MKT-000b</b> (<see cref="MercadoLivreLimits.Table"/>). Funções puras: não chamam o canal, não gravam, não logam.
/// Entrada não confiável: valor fora da faixa é recusado <b>antes</b> de qualquer conta (nada de <see cref="OverflowException"/> envenenando a fila); a base confere
/// moeda, casas, sinal, repetição e o total de novo antes de gravar. Nenhum valor é calculado por percentual: tarifa sem leitura não existe.
/// </summary>
public static class MercadoLivreFees
{
    /// <summary>
    /// Campo da linha do pedido → tipo neutro (CA 2). <c>sale_fee</c> é a tarifa de venda <b>por unidade</b> (multiplicada pela quantidade; a confirmar). A parte fixa
    /// vem dentro dela pela documentação pública; se a MKT-000b mostrar um campo separado, ele entra aqui como <see cref="ChannelFeeKinds.FixedFee"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ItemFeeFields { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sale_fee"] = ChannelFeeKinds.Commission,
    };

    /// <summary>
    /// Tipo do desconto do frete do vendedor (<c>senders[].discounts[].type</c>) → tipo neutro (CA 3): todos são crédito do frete. Tipo fora da tabela vai com o
    /// próprio código, e a base o lança como "Outras tarifas" com alerta na Saúde (CA 4), nunca somado à comissão.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ShippingDiscountKinds { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["loyal"] = ChannelFeeKinds.SellerShipping,
        ["mandatory"] = ChannelFeeKinds.SellerShipping,
        ["promotion"] = ChannelFeeKinds.SellerShipping,
    };

    /// <summary>
    /// <c>senders[].cost</c> é o custo que o vendedor paga <b>depois</b> dos descontos (a confirmar). Verdadeiro: a cobrança é o custo mais os descontos e cada
    /// desconto vira um crédito (o total fica o custo informado, sem abater calado). Falso: a cobrança é o custo e os descontos abatem dele.
    /// </summary>
    public static bool ShippingCostIsNet { get; } = true;

    /// <summary>Prefixos da referência externa: a linha do pedido (anúncio e variação) e o envio (o mesmo em todos os pedidos de um carrinho, CA 5).</summary>
    public const string ItemRefPrefix = "item:";

    public const string ShipmentRefPrefix = "shp-";

    /// <summary>O que as tarifas do pedido precisam do corpo do pedido: o vendedor, o envio e as tarifas por linha já traduzidas.</summary>
    public sealed record OrderFees(string Id, string SellerId, string? Currency, decimal? OrderTotal, string? ShipmentId, IReadOnlyList<ChannelFeeData> Fees, DateOnly? ExpectedPayout);

    /// <summary>
    /// Lê as tarifas do <c>/orders/{id}</c> (CA 2 e 6). O total do pedido é o mesmo da leitura do pedido (MKT-01e: linhas pelo preço de venda − cupom + frete dos
    /// pagamentos aprovados), para a base conferir com o pedido de venda; sem pagamento aprovado, fica sem total. A data prevista do repasse é a
    /// <c>money_release_date</c> dos pagamentos aprovados em real (a confirmar), a mais tardia, só quando todos a informam; senão, vazia (a base usa o parâmetro da
    /// conta). Nulo: resposta fora da forma ou valor fora da faixa.
    /// </summary>
    public static OrderFees? ReadOrder(JsonElement root)
    {
        try
        {
            return Read(root);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static OrderFees? Read(JsonElement root)
    {
        if (MercadoLivreOrders.ReadOrder(root) is not { } body || !root.TryGetProperty("order_items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var fees = new List<ChannelFeeData>();
        foreach (var entry in items.EnumerateArray())
        {
            // ReadOrder já conferiu a forma de cada linha (anúncio, variação, quantidade inteira e na faixa).
            var item = entry.GetProperty("item");
            var listing = item.GetProperty("id").GetString()!;
            var variation = item.TryGetProperty("variation_id", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64().ToString(CultureInfo.InvariantCulture) : null;
            var quantity = entry.GetProperty("quantity").GetDecimal();
            foreach (var (field, kind) in ItemFeeFields)
            {
                if (!entry.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var unit) || unit < 0 || unit > ChannelOrderInput.MaxUnitPrice)
                {
                    return null;
                }

                var amount = unit * quantity;
                if (amount > ChannelOrderInput.MaxAmount)
                {
                    return null;
                }

                if (amount > 0)
                {
                    var reference = ItemRefPrefix + listing + (variation is null ? string.Empty : ":" + variation) + (kind == ChannelFeeKinds.Commission ? string.Empty : ":" + field);
                    fees.Add(new ChannelFeeData(kind, amount, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource, reference));
                }
            }
        }

        decimal? total = body.ApprovedShipping is { } shipping ? body.LinesAtSalePrice - body.Coupon + shipping : null;
        return new OrderFees(body.Id, body.SellerId, body.Currency, total, body.ShipmentId, fees, ExpectedPayout(root));
    }

    private static DateOnly? ExpectedPayout(JsonElement root)
    {
        if (!root.TryGetProperty("payments", out var payments) || payments.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        DateOnly? latest = null;
        foreach (var payment in payments.EnumerateArray())
        {
            if (payment.ValueKind != JsonValueKind.Object || Text(payment, "status") != MercadoLivreOrders.ApprovedPayment
                || (Text(payment, "currency_id") is { } currency && currency != MercadoLivreOrders.Currency))
            {
                continue;
            }

            // O canal não calcula a data aqui: sem a data em algum pagamento aprovado, a data fica vazia e a base usa o parâmetro da conta (CA 6).
            if (Text(payment, "money_release_date") is not { Length: > 0 and <= 40 } text
                || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            {
                return null;
            }

            var day = DateOnly.FromDateTime(BusinessTime.ToBusiness(at).DateTime);
            latest = latest is { } current && current >= day ? current : day;
        }

        return latest;
    }

    /// <summary>
    /// Lê <c>/shipments/{id}/costs</c> (CA 3): o custo do vendedor (<c>senders[]</c> com o <c>user_id</c> do vendedor) e os descontos dados pelo canal, como
    /// <see cref="ChannelFeeKinds.SellerShipping"/> com origem <see cref="ChannelFeeSource.ShipmentResource"/> e a referência do envio. Vendedor fora da lista: o
    /// comprador paga o frete, nenhuma tarifa. Nulo: fora da forma ou valor fora da faixa.
    /// </summary>
    public static IReadOnlyList<ChannelFeeData>? ReadShipmentCosts(JsonElement root, string shipmentId, string sellerId)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("senders", out var senders) || senders.ValueKind != JsonValueKind.Array || senders.GetArrayLength() > 10)
        {
            return null;
        }

        var fees = new List<ChannelFeeData>();
        var reference = ShipmentRefPrefix + shipmentId;
        foreach (var sender in senders.EnumerateArray())
        {
            if (sender.ValueKind != JsonValueKind.Object || !sender.TryGetProperty("user_id", out var user)
                || (user.ValueKind == JsonValueKind.Number ? user.TryGetInt64(out var n) ? n.ToString(CultureInfo.InvariantCulture) : null : user.ValueKind == JsonValueKind.String ? user.GetString() : null) != sellerId)
            {
                continue;
            }

            if (Money(sender, "cost") is not { } cost || cost < 0 || cost > ChannelOrderInput.MaxAmount)
            {
                return null;
            }

            var credits = new List<(string Kind, decimal Amount, string Code)>();
            if (sender.TryGetProperty("discounts", out var discounts) && discounts.ValueKind != JsonValueKind.Null)
            {
                if (discounts.ValueKind != JsonValueKind.Array || discounts.GetArrayLength() > 20)
                {
                    return null;
                }

                foreach (var discount in discounts.EnumerateArray())
                {
                    if (discount.ValueKind != JsonValueKind.Object || Money(discount, "promoted_amount") is not { } amount || amount < 0 || amount > ChannelOrderInput.MaxAmount)
                    {
                        return null;
                    }

                    var code = Code(Text(discount, "type"));
                    if (amount > 0)
                    {
                        credits.Add((ShippingDiscountKinds.GetValueOrDefault(code, code), amount, code));
                    }
                }
            }

            // Somas só depois de cada parcela conferida na faixa: o teto do pedido vezes 21 parcelas ainda cabe em decimal.
            var charge = ShippingCostIsNet ? cost + credits.Sum(c => c.Amount) : cost;
            if (charge > ChannelOrderInput.MaxAmount)
            {
                return null;
            }

            if (charge > 0)
            {
                fees.Add(new ChannelFeeData(ChannelFeeKinds.SellerShipping, charge, ChannelFeeDirection.Charge, ChannelFeeSource.ShipmentResource, reference));
            }

            fees.AddRange(credits.Select(c => new ChannelFeeData(c.Kind, c.Amount, ChannelFeeDirection.Credit, ChannelFeeSource.ShipmentResource, reference + ":" + c.Code)));
            break;
        }

        return fees;
    }

    /// <summary>
    /// Código do canal como código curto: só <c>a-z</c>, dígitos e <c>_</c> (hífen e espaço viram <c>_</c>), até 24; vazio vira <c>sem_tipo</c>. Nunca texto livre.
    /// </summary>
    public static string Code(string? value)
    {
        var code = new string((value ?? string.Empty).ToLowerInvariant().Select(c => c is '-' or ' ' ? '_' : c)
            .Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(24).ToArray());
        return code.Length == 0 ? "sem_tipo" : code;
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static decimal? Money(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var amount) ? amount : null;
}
