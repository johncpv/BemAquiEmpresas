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
