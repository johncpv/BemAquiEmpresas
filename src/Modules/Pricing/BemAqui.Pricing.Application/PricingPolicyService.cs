using System.Globalization;
using System.Text;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Catalog.Contracts;
using BemAqui.Commercial.Contracts;
using BemAqui.Identity.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pricing.Application;

/// <summary>
/// Política de preço (PRC-01 CA 7 a 10 e 13, ADR 0055 §4 e §6). Ler não grava nada (regressão da Fábrica, CA 4): sem política, a tela recebe o
/// ponto de partida dos parâmetros antigos. A 1ª gravação configura o módulo e copia a margem por categoria do Catálogo.
/// </summary>
public sealed class PricingPolicyService(
    IPricingDb db, ITenantParameters tenantParameters, ICommercialParameters commercialParameters, IItemCategories categories,
    ICatalogCategoryMargins catalogMargins, ICurrentUser currentUser, TimeProvider clock, MinimumReductionAlerts minimumAlerts)
{
    /// <summary>Custo do exemplo vivo: R$ 100,00 deixa ler o preço como percentual.</summary>
    public const decimal ExampleCost = 100m;

    public const string ConflictMessage = "A política de preço mudou desde que você abriu. Recarregue e tente de novo.";

    public async Task<PricingPolicyView> GetAsync(CancellationToken cancellationToken = default)
    {
        var policy = await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken);
        if (policy is not null)
        {
            return View(policy);
        }

        var mode = await tenantParameters.PricingModeAsync(cancellationToken) == PricingMode.Margin ? PriceFormationMode.Margin : PriceFormationMode.Markup;
        var start = new PricingPolicySnapshot(mode, await commercialParameters.DefaultPricingPctAsync(cancellationToken), 0m, 0m, 0m, PriceRounding.Cent, null, CostBasis.AverageCost);
        return new PricingPolicyView(false, start.CostBasis, start.Mode, start.DefaultPct, 0m, 0m, 0m, start.Rounding, null, PricingPolicy.DefaultCostAlertPct, null, null, null,
            Example(start));
    }

    /// <summary>Exemplo vivo antes de salvar (CA 7): mesma validação do salvar, mesmo motor.</summary>
    public static Result<PricingExample> Preview(PricingPolicyInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var snapshot = Snapshot(input);
        return Invalid(snapshot, input) is { } error ? error : Example(snapshot);
    }

    public async Task<Result<PricingPolicySaved>> SaveAsync(PricingPolicyInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var snapshot = Snapshot(input);
        if (Invalid(snapshot, input) is { } invalid)
        {
            return invalid;
        }

        var now = clock.GetUtcNow();
        var policy = await db.PricingPolicies.OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken);
        var first = policy is null;
        if (policy is null)
        {
            policy = new PricingPolicy { ConfiguredAt = now, ConfiguredBy = currentUser.UserId };
            db.PricingPolicies.Add(policy);
        }
        else if (input.Version is { } version)
        {
            db.Entry(policy).Property(p => p.Version).OriginalValue = version;
        }

        var minBefore = first ? null : policy.MinMarginPct;
        Apply(policy, input, now);
        var (copied, unmatched) = first ? await CopyCatalogMarginsAsync(policy.ToSnapshot(), now, cancellationToken) : (0, []);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Duas primeiras configurações ao mesmo tempo: a chave fixa deixa só uma (ADR 0055 §4).
            return Error.Conflict("concurrency_conflict", ConflictMessage);
        }

        // Revisão de segurança da PRC-04 (M5): baixar a margem mínima avisa o Proprietário e fica no histórico.
        await minimumAlerts.CheckAsync(nameof(PricingPolicy), policy.Id, "Política de preço", "margem mínima", minBefore, policy.MinMarginPct, percent: true,
            "/app/precificacao/politica", cancellationToken);
        return new PricingPolicySaved(View(policy), first, copied, unmatched);
    }

    public static PricingExample Example(PricingPolicySnapshot policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var variable = policy.VariablePct;
        var suggested = PriceFormation.SuggestedPrice(ExampleCost, policy.Mode, policy.DefaultPct ?? 0m, variable, policy.Rounding);
        return new PricingExample(ExampleCost, variable, suggested, suggested is { } price ? PriceFormation.ContributionMargin(price, ExampleCost, variable) : null,
            PriceFormation.MinimumPrice(ExampleCost, policy.MinMarginPct, variable, policy.Rounding));
    }

    public static PricingPolicySnapshot Snapshot(PricingPolicyInput input) =>
        new(input.Mode, input.DefaultPct, input.TaxPct, input.CommissionPct, input.ExpensesPct, input.Rounding, input.MinMarginPct, input.CostBasis);

    private static Error? Invalid(PricingPolicySnapshot snapshot, PricingPolicyInput input)
    {
        if (!Enum.IsDefined(input.Mode) || !Enum.IsDefined(input.Rounding) || !Enum.IsDefined(input.CostBasis))
        {
            return Field("mode", "Escolha uma das opções.");
        }

        return PricingRules.Validate(snapshot, input.CostAlertPct) is { } bad ? Field(bad.Field, bad.Message) : null;
    }

    private static void Apply(PricingPolicy policy, PricingPolicyInput input, DateTimeOffset now)
    {
        policy.CostBasis = input.CostBasis;
        policy.Mode = input.Mode;
        policy.DefaultPct = input.DefaultPct;
        policy.TaxPct = input.TaxPct;
        policy.CommissionPct = input.CommissionPct;
        policy.ExpensesPct = input.ExpensesPct;
        policy.Rounding = input.Rounding;
        policy.MinMarginPct = input.MinMarginPct;
        policy.CostAlertPct = input.CostAlertPct;
        policy.UpdatedAt = now;
    }

    /// <summary>
    /// CA 13: cada categoria do Catálogo com margem ou markup vira exceção da categoria do Estoque de mesmo nome, convertida para o modo da
    /// política. Sem par (ou com nome repetido no Estoque, ou que deixaria a soma sem preço), entra na lista para a tela; exceção existente fica.
    /// </summary>
    private async Task<(int Copied, IReadOnlyList<string> Unmatched)> CopyCatalogMarginsAsync(PricingPolicySnapshot policy, DateTimeOffset now, CancellationToken ct)
    {
        var margins = await catalogMargins.ListAsync(ct);
        if (margins.Count == 0)
        {
            return (0, []);
        }

        var byName = (await categories.ListAsync(ct)).GroupBy(c => NameKey(c.Name)).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var existing = (await db.PricingCategoryRules.Select(r => r.CategoryId).ToListAsync(ct)).ToHashSet();
        var unmatched = new List<string>();
        var copied = 0;
        foreach (var margin in margins)
        {
            var pct = policy.Mode == PriceFormationMode.Margin
                ? margin.MarginPercent ?? (margin.MarkupPercent is { } k ? PriceFormation.MarginFromMarkup(k) : null)
                : margin.MarkupPercent ?? (margin.MarginPercent is { } m ? PriceFormation.MarkupFromMargin(m) : null);
            if (!byName.TryGetValue(NameKey(margin.Name), out var found) || found.Count != 1 || pct is null
                || PricingRules.Validate(policy with { DefaultPct = pct }, PricingPolicy.DefaultCostAlertPct) is not null)
            {
                unmatched.Add(margin.Name);
                continue;
            }

            if (existing.Add(found[0].Id))
            {
                db.PricingCategoryRules.Add(new PricingCategoryRule { CategoryId = found[0].Id, Pct = pct, CopiedFromCatalog = true, CreatedAt = now, UpdatedAt = now });
                copied++;
            }
        }

        return (copied, unmatched);
    }

    /// <summary>Nome comparável: sem espaço nas pontas, sem diferença de maiúscula nem de acento.</summary>
    public static string NameKey(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var decomposed = name.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        return new string(decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
    }

    private static PricingPolicyView View(PricingPolicy p) =>
        new(true, p.CostBasis, p.Mode, p.DefaultPct, p.TaxPct, p.CommissionPct, p.ExpensesPct, p.Rounding, p.MinMarginPct, p.CostAlertPct, p.Version, p.Id, p.ConfiguredAt,
            Example(p.ToSnapshot()));

    internal static Error Field(string field, string message) =>
        Error.Validation("validation", message, new Dictionary<string, string[]> { [field] = [message] });
}
