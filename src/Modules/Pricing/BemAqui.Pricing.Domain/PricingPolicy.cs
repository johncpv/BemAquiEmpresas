using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Pricing.Domain;

/// <summary>
/// Política de preço do tenant (<c>pricing.policies</c>, PRC-01, ADR 0055 §4): uma por tenant (chave fixa <see cref="TenantScope"/> com índice
/// único), auditada e versionada pelo <c>xmin</c>. Gravada, ela é a fonte do modo e do % padrão; antes disso, o módulo fica "aguardando configuração".
/// </summary>
[DocumentName("Política de preço")]
public sealed class PricingPolicy : Entity, IAuditable, IConcurrencyVersioned
{
    public const string TenantScope = "tenant";

    /// <summary>Padrão do limite do aviso de custo (proposta §8): o sugerido que muda mais que isso entra em "Preços a revisar" (PRC-05).</summary>
    public const decimal DefaultCostAlertPct = 5m;

    public string Scope { get; init; } = TenantScope;

    public CostBasis CostBasis { get; set; } = CostBasis.AverageCost;

    public PriceFormationMode Mode { get; set; } = PriceFormationMode.Markup;

    /// <summary>% padrão de markup ou margem (pontos, 4 casas); nulo = sem padrão (o item informa).</summary>
    public decimal? DefaultPct { get; set; }

    public decimal TaxPct { get; set; }

    public decimal CommissionPct { get; set; }

    /// <summary>Despesas variáveis sobre o preço (cartão, frete grátis), em %.</summary>
    public decimal ExpensesPct { get; set; }

    public PriceRounding Rounding { get; set; } = PriceRounding.Cent;

    /// <summary>Margem mínima de contribuição; nula = sem preço mínimo (proposta §4.4).</summary>
    public decimal? MinMarginPct { get; set; }

    public decimal CostAlertPct { get; set; } = DefaultCostAlertPct;

    public DateTimeOffset ConfiguredAt { get; init; }

    public Guid? ConfiguredBy { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public uint Version { get; set; }

    public PricingPolicySnapshot ToSnapshot() => new(Mode, DefaultPct, TaxPct, CommissionPct, ExpensesPct, Rounding, MinMarginPct, CostBasis);
}

/// <summary>
/// Exceção da política por categoria do Estoque (<c>pricing.category_rules</c>, PRC-01 CA 11): cada campo nulo herda da política. Uma ativa por
/// categoria (índice único filtrado); remover é exclusão lógica. <see cref="CopiedFromCatalog"/> marca a que veio da margem do Catálogo (CA 13).
/// </summary>
[DocumentName("Exceção de preço da categoria")]
public sealed class PricingCategoryRule : Entity, IAuditable, ISoftDeletable, IConcurrencyVersioned
{
    /// <summary>Categoria do Estoque (só o id, sem FK para outro módulo, ADR 0006).</summary>
    public Guid CategoryId { get; init; }

    public CostBasis? CostBasis { get; set; }

    /// <summary>% de markup ou margem, no modo da política.</summary>
    public decimal? Pct { get; set; }

    public decimal? TaxPct { get; set; }

    public decimal? CommissionPct { get; set; }

    public decimal? ExpensesPct { get; set; }

    public decimal? MinMarginPct { get; set; }

    public bool CopiedFromCatalog { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public uint Version { get; set; }

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
    }

    /// <summary>Política com os campos desta exceção por cima (vazio herda).</summary>
    public PricingPolicySnapshot Over(PricingPolicySnapshot policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy with
        {
            CostBasis = CostBasis ?? policy.CostBasis,
            DefaultPct = Pct ?? policy.DefaultPct,
            TaxPct = TaxPct ?? policy.TaxPct,
            CommissionPct = CommissionPct ?? policy.CommissionPct,
            ExpensesPct = ExpensesPct ?? policy.ExpensesPct,
            MinMarginPct = MinMarginPct ?? policy.MinMarginPct,
        };
    }
}

/// <summary>Regras da política (PRC-01 CA 8): faixas dos percentuais e a soma que precisa deixar preço. Devolve (campo, mensagem) ou nulo.</summary>
public static class PricingRules
{
    public const decimal MaxPct = 99.9999m;
    public const decimal MaxMarkupPct = 1000m;
    public const string NoPriceMessage = "Não existe preço com essa soma de percentuais.";

    public static (string Field, string Message)? Validate(PricingPolicySnapshot policy, decimal costAlertPct)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if ((Percent("taxPct", policy.TaxPct) ?? Percent("commissionPct", policy.CommissionPct) ?? Percent("expensesPct", policy.ExpensesPct)) is { } bad)
        {
            return bad;
        }

        if (policy.MinMarginPct is { } min && Percent("minMarginPct", min) is { } badMin)
        {
            return badMin;
        }

        if (policy.DefaultPct is { } pct)
        {
            var max = policy.Mode == PriceFormationMode.Markup ? MaxMarkupPct : MaxPct;
            if (pct < 0m || pct > max || decimal.Round(pct, 4) != pct)
            {
                return ("defaultPct", policy.Mode == PriceFormationMode.Markup ? "Informe um markup de 0% a 1.000%, com até 4 casas." : "Informe uma margem de 0% a 99,99%, com até 4 casas.");
            }
        }

        if (!PriceFormation.HasPrice(policy.Mode, policy.DefaultPct ?? 0m, policy.VariablePct))
        {
            return (policy.Mode == PriceFormationMode.Margin && policy.DefaultPct is not null ? "defaultPct" : "expensesPct", NoPriceMessage);
        }

        if (policy.MinMarginPct is { } minimum && !PriceFormation.HasPrice(PriceFormationMode.Margin, minimum, policy.VariablePct))
        {
            return ("minMarginPct", NoPriceMessage);
        }

        if (costAlertPct < 0.1m || costAlertPct > 100m || decimal.Round(costAlertPct, 2) != costAlertPct)
        {
            return ("costAlertPct", "Informe um limite de 0,1% a 100%, com até 2 casas.");
        }

        return null;
    }

    private static (string, string)? Percent(string field, decimal value) =>
        value < 0m || value > MaxPct || decimal.Round(value, 4) != value ? (field, "Informe um percentual de 0% a 99,99%, com até 4 casas.") : null;
}
