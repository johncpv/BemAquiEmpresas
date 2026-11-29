using BemAqui.SharedKernel;

namespace BemAqui.Catalog.Domain;

/// <summary>Origem do preço resolvido (CAT-03a CA 7), na ordem de prioridade inversa.</summary>
public enum PriceCandidateOrigin
{
    Default,
    Channel,
    Customer,
    Promotion,
}

/// <summary>
/// Uma tabela candidata com preço para o produto: origem, se é da loja/aplicativo (vence a geral do mesmo canal) e o preço efetivo.
/// </summary>
public sealed record PriceCandidate(Guid ListId, PriceCandidateOrigin Origin, bool Specific, decimal Price);

/// <summary>
/// Regras puras das tabelas de preço (CAT-03a): preço da derivada, vigência, validação da regra e a ordem da resolução
/// (promoção &gt; cliente &gt; canal da loja/aplicativo &gt; canal geral &gt; padrão; entre promoções, o menor preço).
/// </summary>
public static class PriceListRules
{
    public const int NameMax = 80;
    public const decimal MinAdjustPct = -99.9999m;
    public const decimal MaxAdjustPct = 1000m;
    public const decimal MaxAdjustAmount = 999_999m;

    /// <summary>Tabelas ativas por tenant, sem contar a "Balcão" (revisão A1: limita o volume da propagação).</summary>
    public const int MaxActiveLists = 30;

    /// <summary>Derivadas ativas por base (revisão A1).</summary>
    public const int MaxDerivedPerBase = 10;

    /// <summary>Produtos por página da prévia e por confirmação da geração pelo custo (revisão A2).</summary>
    public const int MaxCostLines = 500;

    /// <summary>
    /// Preço da derivada a partir do preço da base: base × (1 + %) ou base + R$, com o arredondamento da tabela. Nulo quando o resultado não fica
    /// acima de zero (o produto fica sem preço nesta tabela).
    /// </summary>
    public static decimal? Derive(decimal basePrice, decimal? adjustPct, decimal? adjustAmount, PriceRounding rounding)
    {
        var raw = adjustPct is { } pct ? basePrice * (1m + (pct / 100m)) : basePrice + (adjustAmount ?? 0m);
        if (raw <= 0m)
        {
            return null;
        }

        var price = PriceFormation.Round(raw, rounding);
        return price > 0m ? price : null;
    }

    /// <summary>Preço derivado pela regra da tabela; nulo quando a tabela não é derivada de outra.</summary>
    public static decimal? Derive(decimal basePrice, PriceList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.RuleKind == PriceRuleKind.BaseList ? Derive(basePrice, list.AdjustPct, list.AdjustAmount, list.Rounding) : null;
    }

    /// <summary>Preço pelo custo de referência com a margem de contribuição da tabela e as despesas "por dentro" (motor único, ADR 0055).</summary>
    public static decimal? FromCost(decimal referenceCost, decimal marginPct, decimal variablePct, PriceRounding rounding) =>
        referenceCost <= 0m ? null : PriceFormation.SuggestedPrice(referenceCost, PriceFormationMode.Margin, marginPct, variablePct, rounding);

    /// <summary>Ativa e dentro da vigência (início e fim inclusivos; nulos = sem limite). A padrão vale sempre que ativa.</summary>
    public static bool IsInForce(PriceList list, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.IsActive && (list.IsDefault || ((list.ValidFrom is null || list.ValidFrom <= today) && (list.ValidTo is null || list.ValidTo >= today)));
    }

    /// <summary>O % da derivada: de −99,9999 a 1000, até 4 casas.</summary>
    public static bool IsValidAdjustPct(decimal pct) => pct is >= MinAdjustPct and <= MaxAdjustPct && decimal.Round(pct, 4) == pct;

    /// <summary>O valor da derivada: até R$ 999.999,00 para mais ou para menos, até 2 casas, diferente de zero.</summary>
    public static bool IsValidAdjustAmount(decimal amount) => amount != 0m && Math.Abs(amount) <= MaxAdjustAmount && decimal.Round(amount, 2) == amount;

    /// <summary>A margem da tabela pelo custo: de 0 a 99,99%, até 4 casas.</summary>
    public static bool IsValidMarginPct(decimal pct) => pct is >= 0m and < 100m && decimal.Round(pct, 4) == pct;

    /// <summary>
    /// A melhor candidata (CA 7): promoção (o menor preço) &gt; cliente &gt; canal da loja/aplicativo &gt; canal geral &gt; padrão. Desempate estável
    /// pelo id da tabela. Nula sem candidata. A promoção só vence se o preço dela for menor ou igual ao que valeria sem ela (revisão M2): promoção
    /// nunca encarece.
    /// </summary>
    public static PriceCandidate? Resolve(IEnumerable<PriceCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var all = candidates.ToList();
        var regular = all.Where(c => c.Origin != PriceCandidateOrigin.Promotion)
            .OrderByDescending(c => c.Origin)
            .ThenByDescending(c => c.Specific)
            .ThenBy(c => c.ListId)
            .FirstOrDefault();
        var promotion = all.Where(c => c.Origin == PriceCandidateOrigin.Promotion).OrderBy(c => c.Price).ThenBy(c => c.ListId).FirstOrDefault();
        return promotion is not null && (regular is null || promotion.Price <= regular.Price) ? promotion : regular;
    }
}
