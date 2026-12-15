using BemAqui.Pricing.Application;
using BemAqui.Pricing.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Pricing.Infrastructure;

/// <summary><c>pricing.price_reviews</c> (PRC-05): uma revisão aberta por item (índice único parcial); item só por id.</summary>
internal sealed class PriceReviewConfiguration : IEntityTypeConfiguration<PriceReview>
{
    public void Configure(EntityTypeBuilder<PriceReview> b)
    {
        b.ToTable("price_reviews", PricingSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_price_reviews_prices", "(list_price IS NULL OR list_price >= 0) AND (suggested_price IS NULL OR suggested_price >= 0) AND (minimum_price IS NULL OR minimum_price >= 0) AND (applied_price IS NULL OR applied_price > 0)");
        });
        b.HasIndex(e => e.ItemId).IsUnique().HasFilter("status = 'Open'").HasDatabaseName("ux_price_reviews_item_open");
        b.HasIndex(e => new { e.Status, e.Reason }).HasDatabaseName("ix_price_reviews_status_reason");
        b.Property(e => e.Reason).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.ListPrice).HasPrecision(18, 2);
        b.Property(e => e.PreviousSuggestedPrice).HasPrecision(18, 2);
        b.Property(e => e.SuggestedPrice).HasPrecision(18, 2);
        b.Property(e => e.MinimumPrice).HasPrecision(18, 2);
        b.Property(e => e.AppliedPrice).HasPrecision(18, 2);
        b.Property(e => e.ReferenceCost).HasPrecision(18, 6);
        b.Property(e => e.VariablePct).HasPrecision(9, 4);
    }
}

/// <summary><c>pricing.price_recalc_queue</c> (PRC-05): fila de itens a recalcular, uma linha por item.</summary>
internal sealed class PriceRecalcRequestConfiguration : IEntityTypeConfiguration<PriceRecalcRequest>
{
    public void Configure(EntityTypeBuilder<PriceRecalcRequest> b)
    {
        b.ToTable("price_recalc_queue", PricingSchema.Name);
        b.HasKey(e => e.ItemId);
        b.Property(e => e.ItemId).ValueGeneratedNever();
        b.HasIndex(e => e.RequestedAt).HasDatabaseName("ix_price_recalc_queue_requested_at");
    }
}

/// <summary><c>pricing.price_recalc_schedule</c> (PRC-05): uma linha (id 1) com o horário do job agendado.</summary>
internal sealed class PriceRecalcScheduleConfiguration : IEntityTypeConfiguration<PriceRecalcSchedule>
{
    public void Configure(EntityTypeBuilder<PriceRecalcSchedule> b)
    {
        b.ToTable("price_recalc_schedule", PricingSchema.Name, t => t.HasCheckConstraint("ck_price_recalc_schedule_singleton", "id = 1"));
        b.HasKey(e => e.Id);
        b.Property(e => e.Id).ValueGeneratedNever();
    }
}
