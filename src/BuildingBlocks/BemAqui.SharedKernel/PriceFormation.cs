using System.Text.Json.Serialization;

namespace BemAqui.SharedKernel;

/// <summary>Como o % padrão se aplica (ADR 0055 §3): markup sobre o custo ou margem sobre o preço.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceFormationMode>))]
public enum PriceFormationMode
{
    Markup,
    Margin,
}

/// <summary>
/// Arredondamento do preço sugerido (ADR 0055 §3): centavo (padrão), para cima em R$ 0,10, R$ 0,50 ou R$ 1,00, ou o menor preço com
/// terminação ,90 ou ,99 que não fica abaixo do calculado. Nunca vale para preço digitado.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceRounding>))]
public enum PriceRounding
{
    Cent,
    Up010,
    Up050,
    Up100,
    End90,
    End99,
}

/// <summary>
/// Motor único de formação de preço (PRC-01, ADR 0055): o orçamento, o Catálogo e a Precificação calculam aqui. Despesas % (impostos,
/// comissão, despesas variáveis e tarifa do canal) ficam "por dentro" do preço (markup divisor). Com despesas 0% as fórmulas são as de antes
/// (COM-01a CA 12 e CAT-01 CA 11). Percentuais em pontos (40 = 40%).
/// </summary>
public static class PriceFormation
{
    public static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal Pct(decimal value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Preço sem arredondar. Margem: custo ÷ (1 − (despesas + margem)); markup: custo × (1 + markup) ÷ (1 − despesas). Nulo quando a soma
    /// que divide chega a 100% (não existe preço).
    /// </summary>
    public static decimal? RawPrice(decimal unitCost, PriceFormationMode mode, decimal pct, decimal variablePct = 0m)
    {
        var divisor = mode == PriceFormationMode.Margin ? 1m - ((variablePct + pct) / 100m) : 1m - (variablePct / 100m);
        if (divisor <= 0m)
        {
            return null;
        }

        return mode == PriceFormationMode.Margin ? unitCost / divisor : unitCost * (1m + (pct / 100m)) / divisor;
    }

    /// <summary>Preço sugerido com o arredondamento da política; nulo quando não existe preço (soma ≥ 100%).</summary>
    public static decimal? SuggestedPrice(decimal unitCost, PriceFormationMode mode, decimal pct, decimal variablePct = 0m, PriceRounding rounding = PriceRounding.Cent) =>
        RawPrice(unitCost, mode, pct, variablePct) is { } raw ? Round(raw, rounding) : null;

    /// <summary>A soma dos percentuais permite preço (margem: despesas + margem &lt; 100%; markup: despesas &lt; 100%).</summary>
    public static bool HasPrice(PriceFormationMode mode, decimal pct, decimal variablePct) =>
        mode == PriceFormationMode.Margin ? variablePct + pct < 100m : variablePct < 100m;

    public static decimal Round(decimal price, PriceRounding rounding) => rounding switch
    {
        PriceRounding.Up010 => Up(price, 0.10m),
        PriceRounding.Up050 => Up(price, 0.50m),
        PriceRounding.Up100 => Up(price, 1.00m),
        PriceRounding.End90 => Ending(price, 0.90m),
        PriceRounding.End99 => Ending(price, 0.99m),
        _ => Money(price),
    };

    /// <summary>Teto no centavo (o "arredonda para cima" do Catálogo, CAT-01 CA 11).</summary>
    public static decimal CeilingCent(decimal price) => decimal.Ceiling(price * 100m) / 100m;

    /// <summary>% do item a partir do preço (preço digitado): markup sobre o custo ou margem sobre o preço; 4 casas.</summary>
    public static decimal? PctOf(decimal unitCost, decimal unitPrice, PriceFormationMode mode) => mode switch
    {
        PriceFormationMode.Markup => unitCost > 0 ? Pct(((unitPrice / unitCost) - 1) * 100) : null,
        _ => unitPrice > 0 ? Pct((unitPrice - unitCost) / unitPrice * 100) : null,
    };

    /// <summary>Markup equivalente a uma margem (rótulo "Margem 40,00% · Markup 66,67%").</summary>
    public static decimal? MarkupFromMargin(decimal margin) => margin >= 100 ? null : Pct(margin / (100 - margin) * 100);

    /// <summary>Margem equivalente a um markup (rótulo "Markup 40,00% · Margem 28,57%").</summary>
    public static decimal MarginFromMarkup(decimal markup) => markup <= -100 ? 0 : Pct(markup / (100 + markup) * 100);

    /// <summary>Margem de contribuição em %: (preço − custo − preço × despesas) ÷ preço; nula sem preço. 4 casas.</summary>
    public static decimal? ContributionMargin(decimal price, decimal unitCost, decimal variablePct = 0m) =>
        price > 0 ? Pct((price - unitCost - (price * variablePct / 100m)) / price * 100m) : null;

    /// <summary>Preço mínimo: o preço que dá exatamente a margem mínima de contribuição (modo margem), com o mesmo arredondamento. Nulo sem margem mínima.</summary>
    public static decimal? MinimumPrice(decimal unitCost, decimal? minMarginPct, decimal variablePct = 0m, PriceRounding rounding = PriceRounding.Cent) =>
        minMarginPct is { } min ? SuggestedPrice(unitCost, PriceFormationMode.Margin, min, variablePct, rounding) : null;

    private static decimal Up(decimal price, decimal step) => decimal.Ceiling(Money(price) / step) * step;

    /// <summary>O menor X,90 (ou X,99) que não fica abaixo do preço.</summary>
    private static decimal Ending(decimal price, decimal ending)
    {
        var cents = Money(price);
        var candidate = decimal.Floor(cents) + ending;
        return candidate >= cents ? candidate : candidate + 1m;
    }
}
