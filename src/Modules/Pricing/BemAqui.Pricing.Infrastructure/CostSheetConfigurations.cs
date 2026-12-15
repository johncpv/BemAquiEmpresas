using BemAqui.Pricing.Application;
using BemAqui.Pricing.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Pricing.Infrastructure;

/// <summary><c>pricing.cost_sheets</c> (PRC-02): uma por item do Estoque (só o id, sem FK para outro módulo); exceções do item anuláveis (herdam).</summary>
internal sealed class CostSheetConfiguration : IEntityTypeConfiguration<CostSheet>
{
    public void Configure(EntityTypeBuilder<CostSheet> b)
    {
        b.ToTable("cost_sheets", PricingSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_cost_sheets_percents", "(pct IS NULL OR pct BETWEEN 0 AND 1000) AND (tax_pct IS NULL OR tax_pct BETWEEN 0 AND 99.9999) AND (commission_pct IS NULL OR commission_pct BETWEEN 0 AND 99.9999) AND (expenses_pct IS NULL OR expenses_pct BETWEEN 0 AND 99.9999) AND (min_margin_pct IS NULL OR min_margin_pct BETWEEN 0 AND 99.9999)");
            t.HasCheckConstraint("ck_cost_sheets_min_price", "min_price IS NULL OR min_price >= 0");
            t.HasCheckConstraint("ck_cost_sheets_revision", "revision > 0");
        });
        b.HasIndex(e => e.ItemId).IsUnique().HasDatabaseName("ix_cost_sheets_item_id");
        b.Property(e => e.CostBasis).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Pct).HasPrecision(9, 4);
        b.Property(e => e.TaxPct).HasPrecision(9, 4);
        b.Property(e => e.CommissionPct).HasPrecision(9, 4);
        b.Property(e => e.ExpensesPct).HasPrecision(9, 4);
        b.Property(e => e.MinMarginPct).HasPrecision(9, 4);
        b.Property(e => e.MinPrice).HasPrecision(18, 2);
    }
}

/// <summary><c>pricing.cost_sheet_lines</c> (PRC-02): linhas da ficha, apagadas junto com ela; item, cargo, centro e instalador só por id.</summary>
internal sealed class CostSheetLineConfiguration : IEntityTypeConfiguration<CostSheetLine>
{
    public void Configure(EntityTypeBuilder<CostSheetLine> b)
    {
        b.ToTable("cost_sheet_lines", PricingSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_cost_sheet_lines_quantity", "quantity > 0");
            t.HasCheckConstraint("ck_cost_sheet_lines_unit_cost", "unit_cost IS NULL OR unit_cost >= 0");
        });
        b.HasOne<CostSheet>().WithMany().HasForeignKey(e => e.CostSheetId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(e => new { e.CostSheetId, e.Sequence }).HasDatabaseName("ix_cost_sheet_lines_sheet_sequence");
        b.HasIndex(e => e.ItemId).HasDatabaseName("ix_cost_sheet_lines_item_id");
        b.Property(e => e.CostType).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Description).HasMaxLength(200);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.UnitCost).HasPrecision(18, 6);
    }
}

/// <summary><c>pricing.item_prices</c> (PRC-02): resultado calculado por item (um por item), nunca digitado.</summary>
internal sealed class ItemPriceConfiguration : IEntityTypeConfiguration<ItemPrice>
{
    public void Configure(EntityTypeBuilder<ItemPrice> b)
    {
        b.ToTable("item_prices", PricingSchema.Name);
        b.HasIndex(e => e.ItemId).IsUnique().HasDatabaseName("ix_item_prices_item_id");
        b.Property(e => e.ReferenceCost).HasPrecision(18, 6);
        b.Property(e => e.SuggestedPrice).HasPrecision(18, 2);
        b.Property(e => e.MinimumPrice).HasPrecision(18, 2);
        b.Property(e => e.MarginPct).HasPrecision(9, 4);
    }
}
