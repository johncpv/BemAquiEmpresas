using BemAqui.Pricing.Application;
using BemAqui.Pricing.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Pricing.Infrastructure;

/// <summary><c>pricing.policies</c> (PRC-01): uma por tenant pela chave fixa <c>scope</c>; percentuais em <c>numeric(9,4)</c>.</summary>
internal sealed class PricingPolicyConfiguration : IEntityTypeConfiguration<PricingPolicy>
{
    public void Configure(EntityTypeBuilder<PricingPolicy> b)
    {
        b.ToTable("policies", PricingSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_policies_scope", "scope = 'tenant'");
            t.HasCheckConstraint("ck_policies_percents", "tax_pct BETWEEN 0 AND 99.9999 AND commission_pct BETWEEN 0 AND 99.9999 AND expenses_pct BETWEEN 0 AND 99.9999 AND (min_margin_pct IS NULL OR min_margin_pct BETWEEN 0 AND 99.9999) AND (default_pct IS NULL OR default_pct BETWEEN 0 AND 1000)");
            t.HasCheckConstraint("ck_policies_cost_alert", "cost_alert_pct > 0 AND cost_alert_pct <= 100");
        });
        b.Property(e => e.Scope).HasMaxLength(16);
        b.HasIndex(e => e.Scope).IsUnique().HasDatabaseName("ix_policies_scope");
        b.Property(e => e.CostBasis).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Mode).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Rounding).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.DefaultPct).HasPrecision(9, 4);
        b.Property(e => e.TaxPct).HasPrecision(9, 4);
        b.Property(e => e.CommissionPct).HasPrecision(9, 4);
        b.Property(e => e.ExpensesPct).HasPrecision(9, 4);
        b.Property(e => e.MinMarginPct).HasPrecision(9, 4);
        b.Property(e => e.CostAlertPct).HasPrecision(5, 2);
    }
}

/// <summary><c>pricing.category_rules</c> (PRC-01 CA 11): uma ativa por categoria do Estoque (só o id, sem FK para outro módulo).</summary>
internal sealed class PricingCategoryRuleConfiguration : IEntityTypeConfiguration<PricingCategoryRule>
{
    public void Configure(EntityTypeBuilder<PricingCategoryRule> b)
    {
        b.ToTable("category_rules", PricingSchema.Name, t =>
            t.HasCheckConstraint("ck_category_rules_percents", "(pct IS NULL OR pct BETWEEN 0 AND 1000) AND (tax_pct IS NULL OR tax_pct BETWEEN 0 AND 99.9999) AND (commission_pct IS NULL OR commission_pct BETWEEN 0 AND 99.9999) AND (expenses_pct IS NULL OR expenses_pct BETWEEN 0 AND 99.9999) AND (min_margin_pct IS NULL OR min_margin_pct BETWEEN 0 AND 99.9999)"));
        b.HasIndex(e => e.CategoryId).IsUnique().HasFilter("NOT is_deleted").HasDatabaseName("ix_category_rules_category_id");
        b.Property(e => e.CostBasis).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Pct).HasPrecision(9, 4);
        b.Property(e => e.TaxPct).HasPrecision(9, 4);
        b.Property(e => e.CommissionPct).HasPrecision(9, 4);
        b.Property(e => e.ExpensesPct).HasPrecision(9, 4);
        b.Property(e => e.MinMarginPct).HasPrecision(9, 4);
    }
}
