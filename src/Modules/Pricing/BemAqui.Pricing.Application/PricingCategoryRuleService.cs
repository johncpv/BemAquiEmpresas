using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pricing.Application;

/// <summary>
/// Exceções da política por categoria do Estoque (PRC-01 CA 11 e 12): uma ativa por categoria, campo a campo (nulo herda), validadas pelos
/// valores efetivos. A categoria é conferida no Estoque do tenant (IDOR). Sem política configurada não há exceção (409).
/// </summary>
public sealed class PricingCategoryRuleService(IPricingDb db, IItemCategories categories, TimeProvider clock, MinimumReductionAlerts minimumAlerts)
{
    public const string RemovedCategory = "(categoria removida)";

    public async Task<IReadOnlyList<PricingCategoryRuleView>> ListAsync(CancellationToken cancellationToken = default)
    {
        var policy = await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken);
        if (policy is null)
        {
            return [];
        }

        var rules = await db.PricingCategoryRules.AsNoTracking().ToListAsync(cancellationToken);
        var names = (await categories.ListAsync(cancellationToken)).ToDictionary(c => c.Id);
        return rules.Select(r => View(r, policy.ToSnapshot(), names.GetValueOrDefault(r.CategoryId)))
            .OrderBy(r => r.CategoryName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<PricingCategoryOption>> CategoryOptionsAsync(CancellationToken cancellationToken = default)
    {
        var withRule = (await db.PricingCategoryRules.AsNoTracking().Select(r => r.CategoryId).ToListAsync(cancellationToken)).ToHashSet();
        return (await categories.ListAsync(cancellationToken)).Select(c => new PricingCategoryOption(c.Id, c.Name, c.IsActive, withRule.Contains(c.Id))).ToList();
    }

    public async Task<Result<PricingCategoryRuleView>> SaveAsync(Guid categoryId, PricingCategoryRuleInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var policy = await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken);
        if (policy is null)
        {
            return NotConfigured();
        }

        var category = (await categories.ListAsync(cancellationToken)).FirstOrDefault(c => c.Id == categoryId);
        if (category is null)
        {
            return PricingPolicyService.Field("categoryId", "Escolha uma categoria do estoque.");
        }

        if (input.CostBasis is { } basis && !Enum.IsDefined(basis))
        {
            return PricingPolicyService.Field("costBasis", "Escolha uma das opções.");
        }

        var rule = await db.PricingCategoryRules.FirstOrDefaultAsync(r => r.CategoryId == categoryId, cancellationToken);
        var minBefore = rule?.MinMarginPct ?? policy.MinMarginPct;
        var now = clock.GetUtcNow();
        var candidate = new PricingCategoryRule { CategoryId = categoryId, CreatedAt = now };
        Apply(candidate, input, now);
        if (PricingRules.Validate(candidate.Over(policy.ToSnapshot()), policy.CostAlertPct) is { } bad)
        {
            return PricingPolicyService.Field(bad.Field == "defaultPct" ? "pct" : bad.Field, bad.Message);
        }

        if (rule is null)
        {
            rule = candidate;
            db.PricingCategoryRules.Add(rule);
        }
        else
        {
            if (input.Version is { } version)
            {
                db.Entry(rule).Property(r => r.Version).OriginalValue = version;
            }

            Apply(rule, input, now);
            rule.CopiedFromCatalog = false; // editada à mão, deixa de ser a cópia do Catálogo
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return Error.Conflict("concurrency_conflict", "A exceção desta categoria acabou de ser criada por outra pessoa. Recarregue.");
        }

        // Revisão de segurança da PRC-04 (M5): a margem mínima efetiva da categoria baixou: aviso ao Proprietário e histórico.
        await minimumAlerts.CheckAsync(nameof(PricingCategoryRule), rule.Id, "Exceção da categoria " + category.Name, "margem mínima", minBefore,
            rule.MinMarginPct ?? policy.MinMarginPct, percent: true, "/app/precificacao/politica", cancellationToken);
        return View(rule, policy.ToSnapshot(), category);
    }

    /// <summary>Remover é exclusão lógica (cadastro, CLAUDE.md); a categoria volta a seguir a política.</summary>
    public async Task<Result> RemoveAsync(Guid categoryId, CancellationToken cancellationToken = default)
    {
        var rule = await db.PricingCategoryRules.FirstOrDefaultAsync(r => r.CategoryId == categoryId, cancellationToken);
        if (rule is null)
        {
            return Error.NotFound("pricing_rule_not_found", "Esta categoria não tem exceção.");
        }

        var policy = await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken);
        var minBefore = rule.MinMarginPct ?? policy?.MinMarginPct;
        rule.MarkDeleted(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        // M5: sem a exceção, vale a margem mínima da política; se for menor, é redução.
        await minimumAlerts.CheckAsync(nameof(PricingCategoryRule), rule.Id, "Exceção de categoria removida", "margem mínima", minBefore, policy?.MinMarginPct, percent: true,
            "/app/precificacao/politica", cancellationToken);
        return Result.Success();
    }

    public static Error NotConfigured() => Error.Conflict("pricing_not_configured", "Configure a política de preço antes.");

    private static void Apply(PricingCategoryRule rule, PricingCategoryRuleInput input, DateTimeOffset now)
    {
        rule.CostBasis = input.CostBasis;
        rule.Pct = input.Pct;
        rule.TaxPct = input.TaxPct;
        rule.CommissionPct = input.CommissionPct;
        rule.ExpensesPct = input.ExpensesPct;
        rule.MinMarginPct = input.MinMarginPct;
        rule.UpdatedAt = now;
    }

    private static PricingCategoryRuleView View(PricingCategoryRule r, PricingPolicySnapshot policy, ItemCategoryOption? category)
    {
        var effective = r.Over(policy);
        return new PricingCategoryRuleView(r.Id, r.CategoryId, category?.Name ?? RemovedCategory, category?.IsActive ?? false, r.CostBasis, r.Pct, r.TaxPct, r.CommissionPct,
            r.ExpensesPct, r.MinMarginPct, r.CopiedFromCatalog, r.Version,
            new PricingEffective(effective.CostBasis, effective.DefaultPct, effective.TaxPct, effective.CommissionPct, effective.ExpensesPct, effective.MinMarginPct,
                PricingPolicyService.Example(effective)));
    }
}
