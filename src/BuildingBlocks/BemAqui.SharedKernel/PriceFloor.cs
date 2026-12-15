namespace BemAqui.SharedKernel;

/// <summary>Linha de documento para a conferência do mínimo (PRC-04): quantidade, preço unitário, desconto da linha e o mínimo (nulo = sem mínimo).</summary>
public sealed record PriceFloorLine(decimal Quantity, decimal UnitPrice, decimal Discount, decimal? MinimumPrice);

/// <summary>
/// Preço mínimo (PRC-04 CA 3, proposta §4.4): regra única do orçamento, do pedido, do PDV e do marketplace. O preço líquido da unidade é
/// (quantidade × preço − desconto da linha − parte do desconto do documento) ÷ quantidade; o desconto do documento é rateado pelo líquido das linhas
/// (maior resto, em centavos). Abaixo do mínimo quando o líquido é menor que ele (igual passa). Sem mínimo, nunca está abaixo.
/// </summary>
public static class PriceFloor
{
    /// <summary>O preço líquido da unidade está abaixo do mínimo?</summary>
    public static bool IsBelow(decimal netUnitPrice, decimal? minimumPrice) => minimumPrice is { } min && netUnitPrice < min;

    /// <summary>Líquido da unidade, sem arredondar (a comparação é exata): (bruto − descontos) ÷ quantidade; quantidade zero = o preço.</summary>
    public static decimal NetUnitPrice(decimal quantity, decimal unitPrice, decimal lineDiscount, decimal documentDiscountShare = 0m) =>
        quantity <= 0m ? unitPrice : ((quantity * unitPrice) - lineDiscount - documentDiscountShare) / quantity;

    /// <summary>Índices das linhas abaixo do mínimo, com o desconto do documento rateado pelo líquido de cada linha.</summary>
    public static IReadOnlyList<int> BelowLines(IReadOnlyList<PriceFloorLine> lines, decimal documentDiscount = 0m)
    {
        var nets = NetUnitPrices(lines, documentDiscount);
        var below = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (IsBelow(nets[i], lines[i].MinimumPrice))
            {
                below.Add(i);
            }
        }

        return below;
    }

    /// <summary>Líquido da unidade de cada linha (sem arredondar), com o desconto do documento rateado pelo líquido das linhas.</summary>
    public static IReadOnlyList<decimal> NetUnitPrices(IReadOnlyList<PriceFloorLine> lines, decimal documentDiscount = 0m)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var nets = lines.Select(l => Math.Round(l.Quantity * l.UnitPrice, 2, MidpointRounding.AwayFromZero) - l.Discount).ToList();
        var shares = Prorate(nets, documentDiscount);
        return lines.Select((l, i) => NetUnitPrice(l.Quantity, l.UnitPrice, l.Discount, shares[i])).ToList();
    }

    /// <summary>
    /// Rateio do desconto do documento pelo líquido das linhas, em centavos, pelo maior resto (empate pela ordem): a soma das partes é o desconto.
    /// Linha de líquido zero ou negativo não recebe parte.
    /// </summary>
    public static IReadOnlyList<decimal> Prorate(IReadOnlyList<decimal> nets, decimal discount)
    {
        ArgumentNullException.ThrowIfNull(nets);
        var shares = new decimal[nets.Count];
        var total = nets.Where(n => n > 0m).Sum();
        if (discount <= 0m || total <= 0m)
        {
            return shares;
        }

        var cents = (long)Math.Round(discount * 100m, MidpointRounding.AwayFromZero);
        var exact = nets.Select(n => n > 0m ? cents * n / total : 0m).ToList();
        var floors = exact.Select(e => (long)Math.Floor(e)).ToArray();
        var left = cents - floors.Sum();
        foreach (var index in exact.Select((e, i) => (Fraction: e - floors[i], i)).Where(x => nets[x.i] > 0m).OrderByDescending(x => x.Fraction).ThenBy(x => x.i)
                     .Select(x => x.i).Take((int)Math.Max(0, left)))
        {
            floors[index]++;
        }

        for (var i = 0; i < shares.Length; i++)
        {
            shares[i] = floors[i] / 100m;
        }

        return shares;
    }
}
