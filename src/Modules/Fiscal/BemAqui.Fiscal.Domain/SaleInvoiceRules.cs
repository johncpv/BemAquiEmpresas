using System.Globalization;

namespace BemAqui.Fiscal.Domain;

/// <summary>Linha da venda vista pela nota (M1): a linha, a quantidade, o preço, o desconto e o total gravados na venda.</summary>
public sealed record SaleLineAmounts(Guid LineId, int LineNumber, decimal Quantity, decimal UnitPrice, decimal Discount, decimal Total);

/// <summary>
/// Regras puras da nota da venda (VND-02b-2): a modalidade do frete pela forma de envio do pedido (CA 28), a trava de quantidade, preço e desconto nos da
/// venda e a soma da nota igual ao total da venda (M1, CA 5 e 27) e a chave de acesso informada por fora (CA 17).
/// </summary>
public static class SaleInvoiceRules
{
    public const int FreightIssuer = 0;
    public const int FreightOwnByIssuer = 3;
    public const int FreightNoTransport = 9;

    public const string NotPickedMessage = "Separe o pedido antes de emitir a nota.";
    public const string OrderCancelledMessage = "O pedido foi cancelado: a nota não é emitida.";

    /// <summary>
    /// CA 28: <c>modFrete</c> pela forma de envio do pedido (nome do <c>SalesOrderShippingMethod</c>): entrega própria = transporte próprio por conta do
    /// emitente (3); correio = contratação por conta do emitente (0); transportadora = por conta do emitente (0) até a pessoa informar outro contratante;
    /// retirada no balcão = sem frete (9). Sem forma (ainda não informada) vale o padrão da configuração fiscal. A pessoa ajusta antes de emitir.
    /// </summary>
    public static int FreightModeFor(string? shippingMethod, int fallback) => shippingMethod switch
    {
        "OwnDelivery" => FreightOwnByIssuer,
        "Mail" => FreightIssuer,
        "Carrier" => FreightIssuer,
        "CounterPickup" => FreightNoTransport,
        _ => fallback,
    };

    /// <summary>Modalidades aceitas no <c>modFrete</c> (0 a 4 e 9).</summary>
    public static bool IsFreightMode(int mode) => mode is >= 0 and <= 4 or 9;

    /// <summary>Valor do item como a venda conta: quantidade × preço (2 casas) − desconto.</summary>
    public static decimal Net(decimal quantity, decimal unitPrice, decimal discount) => Math.Round(quantity * unitPrice, 2, MidpointRounding.AwayFromZero) - discount;

    /// <summary>
    /// M1 e CA 5: cada item igual à linha da venda (quantidade, preço e desconto) e a soma da nota (itens + frete + outras despesas) igual ao total da venda.
    /// Devolve o campo e a mensagem do primeiro desvio (a tela aponta a linha), ou null.
    /// </summary>
    public static (string Field, string Message)? Divergence(
        IReadOnlyList<(int Sequence, Guid? SaleLineId, decimal Quantity, decimal UnitPrice, decimal Discount)> items, decimal freight, decimal otherExpenses,
        IReadOnlyList<SaleLineAmounts> saleLines, decimal saleTotal)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(saleLines);
        var byLine = saleLines.ToDictionary(l => l.LineId);
        var ordered = items.OrderBy(i => i.Sequence).ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            var item = ordered[index];
            var n = item.Sequence.ToString(CultureInfo.InvariantCulture);
            if (item.SaleLineId is not { } lineId || !byLine.TryGetValue(lineId, out var line))
            {
                return ($"items[{index.ToString(CultureInfo.InvariantCulture)}]", $"O item {n} não está na venda. Recarregue a nota.");
            }

            if (item.Quantity != line.Quantity || item.UnitPrice != line.UnitPrice || item.Discount != line.Discount)
            {
                return ($"items[{index.ToString(CultureInfo.InvariantCulture)}].quantity",
                    $"Na nota da venda, a quantidade, o preço e o desconto do item {n} ficam iguais aos da linha {line.LineNumber.ToString(CultureInfo.InvariantCulture)} da venda.");
            }
        }

        if (ordered.Count != saleLines.Count)
        {
            return ("items", "A nota tem de ter todas as linhas da venda. Recarregue a nota.");
        }

        var sum = ordered.Sum(i => Net(i.Quantity, i.UnitPrice, i.Discount)) + freight + otherExpenses;
        if (sum != saleTotal)
        {
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            var lineDiff = ordered.Select((i, index) => (index, i, line: byLine[i.SaleLineId!.Value]))
                .FirstOrDefault(x => Net(x.i.Quantity, x.i.UnitPrice, x.i.Discount) != x.line.Total);
            return lineDiff.line is { } diverging
                ? ($"items[{lineDiff.index.ToString(CultureInfo.InvariantCulture)}].discount",
                    $"A linha {diverging.LineNumber.ToString(CultureInfo.InvariantCulture)} soma {Net(lineDiff.i.Quantity, lineDiff.i.UnitPrice, lineDiff.i.Discount).ToString("C", pt)} na nota e {diverging.Total.ToString("C", pt)} na venda.")
                : ("freight", $"A soma da nota ({sum.ToString("C", pt)}) tem de ser igual ao total da venda ({saleTotal.ToString("C", pt)}).");
        }

        return null;
    }

    /// <summary>Chave de acesso da NF-e: 44 dígitos.</summary>
    public static bool IsAccessKey(string? key) => key is { Length: 44 } && key.All(char.IsAsciiDigit);
}
