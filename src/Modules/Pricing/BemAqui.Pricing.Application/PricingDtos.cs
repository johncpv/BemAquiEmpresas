using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Pricing.Application;

/// <summary>Política enviada pela tela (PRC-01 CA 7 a 9). <c>Version</c> é a versão lida (<c>xmin</c>); nula só na 1ª configuração.</summary>
public sealed record PricingPolicyInput(
    CostBasis CostBasis, PriceFormationMode Mode, decimal? DefaultPct, decimal TaxPct, decimal CommissionPct, decimal ExpensesPct, PriceRounding Rounding,
    decimal? MinMarginPct, decimal CostAlertPct, uint? Version = null);

/// <summary>
/// Exemplo vivo da política (CA 7): custo de R$ 100,00 → preço sugerido, margem de contribuição e mínimo, pelo motor único. Nulos quando a soma
/// dos percentuais não deixa preço ou não há margem mínima.
/// </summary>
public sealed record PricingExample(decimal Cost, decimal VariablePct, decimal? SuggestedPrice, decimal? ContributionMarginPct, decimal? MinimumPrice);

/// <summary>
/// Política como a tela vê (CA 7). <c>Configured</c> falso: os valores são o ponto de partida (modo e % padrão antigos, despesas 0%) e nada está
/// gravado. <c>Id</c> leva ao histórico (auditoria) da política.
/// </summary>
public sealed record PricingPolicyView(
    bool Configured, CostBasis CostBasis, PriceFormationMode Mode, decimal? DefaultPct, decimal TaxPct, decimal CommissionPct, decimal ExpensesPct,
    PriceRounding Rounding, decimal? MinMarginPct, decimal CostAlertPct, uint? Version, Guid? Id, DateTimeOffset? ConfiguredAt, PricingExample Example);

/// <summary>
/// Resultado de "Salvar política" (CA 9 e 13): na 1ª configuração, quantas exceções vieram da margem do Catálogo e quais categorias do Catálogo
/// ficaram sem par no Estoque.
/// </summary>
public sealed record PricingPolicySaved(PricingPolicyView Policy, bool FirstConfiguration, int CopiedRules, IReadOnlyList<string> UnmatchedCatalogCategories);

/// <summary>Exceção por categoria (CA 11): campo nulo herda da política. <c>Version</c> da exceção que já existe (409 se mudou).</summary>
public sealed record PricingCategoryRuleInput(
    CostBasis? CostBasis, decimal? Pct, decimal? TaxPct, decimal? CommissionPct, decimal? ExpensesPct, decimal? MinMarginPct, uint? Version = null);

/// <summary>Valores efetivos da categoria (exceção por cima da política) e o exemplo com eles.</summary>
public sealed record PricingEffective(CostBasis CostBasis, decimal? Pct, decimal TaxPct, decimal CommissionPct, decimal ExpensesPct, decimal? MinMarginPct, PricingExample Example);

/// <summary>Linha da lista de exceções (CA 11 e 13). <c>CategoryName</c> "(categoria removida)" quando o Estoque já não a tem.</summary>
public sealed record PricingCategoryRuleView(
    Guid Id, Guid CategoryId, string CategoryName, bool CategoryActive, CostBasis? CostBasis, decimal? Pct, decimal? TaxPct, decimal? CommissionPct,
    decimal? ExpensesPct, decimal? MinMarginPct, bool CopiedFromCatalog, uint Version, PricingEffective Effective);

/// <summary>Categoria do Estoque no seletor da exceção, com a marca de já ter exceção.</summary>
public sealed record PricingCategoryOption(Guid Id, string Name, bool IsActive, bool HasRule);
