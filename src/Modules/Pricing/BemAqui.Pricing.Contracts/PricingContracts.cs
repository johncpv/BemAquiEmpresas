using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Pricing.Contracts;

/// <summary>
/// Base do custo de referência (proposta §4.1, ADR 0055 §7): custo médio do estoque (padrão), última compra ou valor manual na ficha. Usada pela
/// ficha de custo (PRC-02); a PRC-01 só a guarda na política e nas exceções.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<CostBasis>))]
public enum CostBasis
{
    AverageCost,
    LastPurchase,
    Manual,
}

/// <summary>
/// Política de preço gravada (PRC-01): modo e % padrão, despesas "por dentro" (impostos, comissão, despesas variáveis), arredondamento, margem
/// mínima (nula = sem mínimo) e base de custo. <see cref="VariablePct"/> é a soma das despesas (sem a tarifa do canal, que vem da tabela).
/// </summary>
public sealed record PricingPolicySnapshot(
    PriceFormationMode Mode, decimal? DefaultPct, decimal TaxPct, decimal CommissionPct, decimal ExpensesPct, PriceRounding Rounding, decimal? MinMarginPct,
    CostBasis CostBasis)
{
    public decimal VariablePct => TaxPct + CommissionPct + ExpensesPct;
}

/// <summary>
/// Política de preço do tenant para os outros módulos (ADR 0055 §4): nula enquanto ninguém configurou a Precificação. Com ela, o modo e o %
/// padrão do orçamento saem daqui (fonte única) e a margem por categoria do Catálogo fica só leitura.
/// </summary>
public interface IPricingPolicy
{
    Task<PricingPolicySnapshot?> CurrentAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Linha da ficha como o orçamento copia (PRC-03 CA 2 e 3): as escolhas da ficha e o custo unitário vivo do momento (nulo = "Sem custo").
/// <c>Source</c>: a origem do custo (<c>AverageCost</c>, <c>LastPurchase</c>, <c>Manual</c>, <c>Sheet</c>, <c>HourlyCost</c>, <c>Fixed</c>, <c>Value</c>, <c>None</c>).
/// </summary>
public sealed record PricedCostLine(
    CostType CostType, string? Description, Guid? ItemId, Guid? WorkCenterId, Guid? PositionId, Guid? PartyId, decimal Quantity, decimal? UnitCost, string Source);

/// <summary>
/// O que o orçamento copia do item (PRC-03): a revisão da ficha (nula = sem ficha), as linhas (a ficha gravada, ou "o próprio item" para revenda e itens
/// de estoque sem ficha; vazia para serviço e acabado sem ficha), o custo de referência e o sugerido (nulos com linha sem custo) e os % efetivos
/// (ficha → exceção da categoria → política), no modo e com o arredondamento da política.
/// </summary>
public sealed record ItemPricingSnapshot(
    Guid ItemId, int? SheetRevision, IReadOnlyList<PricedCostLine> Lines, decimal? ReferenceCost, decimal? SuggestedPrice, PriceFormationMode Mode, decimal? Pct,
    decimal TaxPct, decimal CommissionPct, decimal ExpensesPct, PriceRounding Rounding)
{
    public decimal VariablePct => TaxPct + CommissionPct + ExpensesPct;
}

/// <summary>
/// Resultado da ficha do item para o Catálogo (CAT-08): versão da ficha (nula = sem ficha gravada), custo de referência, sugerido, mínimo e margem
/// de contribuição do sugerido (nulos quando a ficha não tem custo ou não há mínimo) e as despesas "por dentro" efetivas, para a margem de outro preço.
/// </summary>
public sealed record ItemPriceResult(
    Guid ItemId, int? SheetRevision, decimal? ReferenceCost, decimal? SuggestedPrice, decimal? MinimumPrice, decimal? SuggestedMarginPct, decimal VariablePct);

/// <summary>
/// Preço mínimo por item (PRC-04, dono: Pricing): o orçamento, o pedido, o PDV e o marketplace (MKT-00) leem por aqui e comparam com
/// <see cref="PriceFloor"/>. Só os itens que têm mínimo (margem mínima efetiva da política/categoria/ficha ou mínimo fixo da ficha, com custo de
/// referência); vazio sem política ou sem nenhum mínimo configurado. Nunca devolve custo.
/// </summary>
public interface IMinimumPrices
{
    Task<IReadOnlyDictionary<Guid, decimal>> ForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
}

/// <summary>Custo unitário vivo de um item usado como material (PRC-03 CA 7): a ficha dele, senão a base de custo efetiva; nulo = sem custo.</summary>
public sealed record LiveUnitCost(Guid ItemId, decimal? UnitCost, string Source);

/// <summary>
/// Ficha e custo vivo do item para o orçamento (PRC-03, ADR 0006): o Commercial lê a Precificação só por aqui. Sem política configurada, nada
/// (nulo e lista vazia): o orçamento da Fábrica segue como antes (CA 1).
/// </summary>
public interface IItemPricing
{
    /// <summary>A ficha a copiar; nulo sem política ou com o item inexistente/excluído.</summary>
    Task<ItemPricingSnapshot?> ForItemAsync(Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Custo de referência, sugerido, mínimo e margem do item para o Catálogo (CAT-08), a mesma conta da aba "Custo e preço"; nulo sem política ou
    /// com o item inexistente/excluído.
    /// </summary>
    Task<ItemPriceResult?> ResultForItemAsync(Guid itemId, CancellationToken cancellationToken = default);

    /// <summary>Custo vivo de cada item como material de uma linha (uma unidade); vazio sem política.</summary>
    Task<IReadOnlyList<LiveUnitCost>> LiveUnitCostsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
}
