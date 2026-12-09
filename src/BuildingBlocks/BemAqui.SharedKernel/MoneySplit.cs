namespace BemAqui.SharedKernel;

/// <summary>
/// Rateio de um valor em reais pelo peso de cada parte (MKT-00n CA 15): cada parte recebe <c>valor × peso ÷ soma dos pesos</c>, arredondado em centavos, e o resto
/// dos centavos fica na parte de maior peso (empate: a primeira). A soma das partes é sempre igual ao valor. Pesos todos zero (ou negativos): tudo na primeira parte.
/// Só leitura gerencial: não gera lançamento.
/// </summary>
public static class MoneySplit
{
    public static decimal[] ByWeight(decimal amount, IReadOnlyList<decimal> weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        var parts = new decimal[weights.Count];
        if (parts.Length == 0)
        {
            return parts;
        }

        var largest = 0;
        for (var i = 1; i < weights.Count; i++)
        {
            if (weights[i] > weights[largest])
            {
                largest = i;
            }
        }

        var total = weights.Where(w => w > 0m).Sum();
        if (total <= 0m)
        {
            parts[0] = amount;
            return parts;
        }

        for (var i = 0; i < weights.Count; i++)
        {
            parts[i] = weights[i] > 0m ? Math.Round(amount * weights[i] / total, 2, MidpointRounding.AwayFromZero) : 0m;
        }

        parts[largest] += amount - parts.Sum();
        return parts;
    }
}
