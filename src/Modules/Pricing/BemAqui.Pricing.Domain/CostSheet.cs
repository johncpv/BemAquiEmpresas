using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Pricing.Domain;

/// <summary>
/// Ficha de custo padrão do item (<c>pricing.cost_sheets</c>, PRC-02): uma por item do Estoque (só o id, ADR 0006), com as exceções de preço do item
/// (campo nulo herda da exceção da categoria e da política). Guarda quantidades e escolhas; os custos unitários vêm vivos das fontes (proposta §5.1).
/// <see cref="Revision"/> sobe a cada gravação (o documento que copiar guarda a revisão, PRC-03); <see cref="Version"/> é o <c>xmin</c>.
/// </summary>
[DocumentName("Ficha de custo")]
public sealed class CostSheet : Entity, IAuditable, IConcurrencyVersioned
{
    public Guid ItemId { get; init; }

    public CostBasis? CostBasis { get; set; }

    /// <summary>% de markup ou margem do item, no modo da política.</summary>
    public decimal? Pct { get; set; }

    public decimal? TaxPct { get; set; }

    public decimal? CommissionPct { get; set; }

    public decimal? ExpensesPct { get; set; }

    public decimal? MinMarginPct { get; set; }

    /// <summary>Preço mínimo fixo do item (R$); vence a margem mínima (proposta §4.4).</summary>
    public decimal? MinPrice { get; set; }

    /// <summary>
    /// ENG-03: o material da ficha inclui os componentes da estrutura padrão liberada vigente do item (lidos pelo <c>IStandardBoms</c>, nunca
    /// copiados para as linhas). As linhas gravadas continuam como "Manual". Falso nas fichas de antes.
    /// </summary>
    public bool UseStandardBom { get; set; }

    public int Revision { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    public uint Version { get; set; }

    /// <summary>Exceções do item por cima da política já com a exceção da categoria (vazio herda).</summary>
    public PricingPolicySnapshot Over(PricingPolicySnapshot inherited) => CostSheetRules.Over(inherited, CostBasis, Pct, TaxPct, CommissionPct, ExpensesPct, MinMarginPct);
}

/// <summary>
/// Linha da ficha (<c>pricing.cost_sheet_lines</c>): natureza do orçamento (<see cref="CostType"/>), item (material; o próprio item = a base de custo),
/// cargo e centro (mão de obra), instalador, quantidade ou horas. <see cref="UnitCost"/>: nas linhas de valor é o valor; no material e na mão de obra,
/// nulo = custo vivo da fonte, preenchido = custo fixado à mão em <see cref="UnitCostFixedAt"/>.
/// </summary>
[DocumentName("Linha da ficha de custo")]
public sealed class CostSheetLine : Entity, IAuditable
{
    public Guid CostSheetId { get; init; }

    public int Sequence { get; init; }

    public CostType CostType { get; init; }

    public string? Description { get; init; }

    public Guid? ItemId { get; init; }

    public Guid? WorkCenterId { get; init; }

    public Guid? PositionId { get; init; }

    public Guid? PartyId { get; init; }

    public decimal Quantity { get; init; }

    public decimal? UnitCost { get; init; }

    public DateTimeOffset? UnitCostFixedAt { get; init; }
}

/// <summary>
/// Resultado calculado da ficha (<c>pricing.item_prices</c>, proposta §11): custo de referência, sugerido, mínimo e margem de contribuição, com a
/// revisão da ficha e a data. Nunca digitado; gravado ao salvar a ficha (o recálculo quando o custo muda é da PRC-05). Lido pelos contratos.
/// </summary>
public sealed class ItemPrice : Entity
{
    public Guid ItemId { get; init; }

    public decimal? ReferenceCost { get; set; }

    public decimal? SuggestedPrice { get; set; }

    public decimal? MinimumPrice { get; set; }

    public decimal? MarginPct { get; set; }

    public int SheetRevision { get; set; }

    public DateTimeOffset CalculatedAt { get; set; }
}

/// <summary>Como a ficha nasce (CA 3), pelo tipo do item: serviço, produto acabado ou item de estoque/revenda ("o próprio item").</summary>
public enum CostSheetKind
{
    OwnItem,
    Service,
    Finished,
}

/// <summary>
/// Linha da ficha como as regras a veem (gravada, enviada pela tela ou proposta). <c>StandardRevision</c>: linha lida da estrutura padrão (ENG-03);
/// <c>FromKit</c>: componente do kit (CAT-09). As duas são lidas por contrato e nunca gravadas.
/// </summary>
public sealed record CostLineData(
    CostType CostType, string? Description, Guid? ItemId, Guid? WorkCenterId, Guid? PositionId, Guid? PartyId, decimal Quantity, decimal? UnitCost, int? StandardRevision = null,
    bool FromKit = false);

/// <summary>Resultado da ficha (proposta §4.2 e §4.4): sem custo de referência, nada sai; sem % efetivo, não há sugerido; sem margem mínima nem mínimo fixo, não há mínimo.</summary>
public sealed record CostSheetResult(decimal? ReferenceCost, decimal? SuggestedPrice, decimal? MinimumPrice, decimal? MarginPct, decimal VariablePct);

/// <summary>Regras da ficha de custo (PRC-02): limites, proposta pelo tipo do item, herança e o resultado pelo motor único.</summary>
public static class CostSheetRules
{
    public const int MaxLines = 100;

    /// <summary>Fichas de componentes avaliadas abaixo do item (proposta §5.1).</summary>
    public const int MaxDepth = 5;

    public const decimal MaxUnitCost = 999_999_999_999.999999m;

    public const decimal MaxQuantity = 99_999_999_999_999.9999m;

    public const decimal MaxMinPrice = 9_999_999_999_999_999.99m;

    /// <summary>Exceções por cima do herdado: campo nulo herda.</summary>
    public static PricingPolicySnapshot Over(
        PricingPolicySnapshot inherited, CostBasis? basis, decimal? pct, decimal? tax, decimal? commission, decimal? expenses, decimal? minMargin)
    {
        ArgumentNullException.ThrowIfNull(inherited);
        return inherited with
        {
            CostBasis = basis ?? inherited.CostBasis,
            DefaultPct = pct ?? inherited.DefaultPct,
            TaxPct = tax ?? inherited.TaxPct,
            CommissionPct = commission ?? inherited.CommissionPct,
            ExpensesPct = expenses ?? inherited.ExpensesPct,
            MinMarginPct = minMargin ?? inherited.MinMarginPct,
        };
    }

    /// <summary>
    /// Ficha proposta pelo tipo (proposta §5.1, CA 3), nunca gravada ao ler: revenda e itens de estoque com "o próprio item"; serviço com uma hora de
    /// mão de obra; produto acabado com um material e uma hora de mão de obra a escolher.
    /// </summary>
    public static IReadOnlyList<CostLineData> Proposal(Guid itemId, CostSheetKind kind) => kind switch
    {
        CostSheetKind.Service => [Labor()],
        CostSheetKind.Finished => [new CostLineData(CostType.Material, null, null, null, null, null, 1m, null), Labor()],
        _ => [new CostLineData(CostType.Material, null, itemId, null, null, null, 1m, null)],
    };

    /// <summary>
    /// Custo de referência, sugerido, mínimo e margem (CA 9): sugerido pelo modo da política com o % e as despesas efetivos e o arredondamento da
    /// política; mínimo fixo ou o preço da margem mínima; margem de contribuição do sugerido.
    /// </summary>
    public static CostSheetResult Result(decimal? referenceCost, PricingPolicySnapshot effective, decimal? minPrice)
    {
        ArgumentNullException.ThrowIfNull(effective);
        var variable = effective.VariablePct;
        if (referenceCost is not { } cost)
        {
            return new CostSheetResult(null, null, minPrice, null, variable);
        }

        var suggested = effective.DefaultPct is { } pct ? PriceFormation.SuggestedPrice(cost, effective.Mode, pct, variable, effective.Rounding) : null;
        var minimum = minPrice ?? PriceFormation.MinimumPrice(cost, effective.MinMarginPct, variable, effective.Rounding);
        var margin = suggested is { } price ? PriceFormation.ContributionMargin(price, cost, variable) : null;
        return new CostSheetResult(cost, suggested, minimum, margin, variable);
    }

    /// <summary>Total da linha: quantidade × custo unitário, 6 casas (custo unitário, CLAUDE.md).</summary>
    public static decimal LineTotal(decimal quantity, decimal unitCost) => Math.Round(quantity * unitCost, 6, MidpointRounding.AwayFromZero);

    /// <summary>Linha de valor (instalação, frete, impostos, outros): quantidade 1 e o valor digitado.</summary>
    public static bool IsValueLine(CostType type) => type is not (CostType.Material or CostType.Labor);

    private static CostLineData Labor() => new(CostType.Labor, null, null, null, null, null, 1m, null);
}
