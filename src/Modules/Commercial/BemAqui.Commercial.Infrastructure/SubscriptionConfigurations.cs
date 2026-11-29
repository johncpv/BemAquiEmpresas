using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Commercial.Infrastructure;

/// <summary>REC-01a: condições da assinatura no orçamento, uma por linha (some com a linha, no rascunho).</summary>
internal sealed class QuoteSubscriptionConfiguration : IEntityTypeConfiguration<QuoteSubscription>
{
    public void Configure(EntityTypeBuilder<QuoteSubscription> b)
    {
        b.ToTable("quote_subscriptions", CommercialSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_quote_subscriptions_due_day", "due_day BETWEEN 1 AND 28");
            t.HasCheckConstraint("ck_quote_subscriptions_trigger_stage_code", MilestoneStageCheck.Sql);
        });
        b.Property(e => e.MonthlyAmount).HasPrecision(18, 2);
        b.Property(e => e.StartMode).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.TriggerEvent).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.TriggerStageCode).HasMaxLength(1).IsFixedLength();
        b.Property(e => e.FirstMonthMode).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.AdjustmentIndex).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.AdjustmentFixedPct).HasPrecision(7, 4);
        b.Property(e => e.EarlyCancelFeePct).HasPrecision(7, 4);
        b.HasOne<Quote>().WithMany().HasForeignKey(e => e.QuoteId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<QuoteItem>().WithMany().HasForeignKey(e => e.QuoteItemId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(e => e.QuoteItemId).IsUnique();
        b.HasIndex(e => e.QuoteId);
    }
}

/// <summary>REC-01a: assinatura do contrato, com as condições congeladas e a situação (versão otimista pelo xmin).</summary>
internal sealed class ContractSubscriptionConfiguration : IEntityTypeConfiguration<ContractSubscription>
{
    public void Configure(EntityTypeBuilder<ContractSubscription> b)
    {
        b.ToTable("contract_subscriptions", CommercialSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_contract_subscriptions_due_day", "due_day BETWEEN 1 AND 28");
            t.HasCheckConstraint("ck_contract_subscriptions_trigger_stage_code", MilestoneStageCheck.Sql);
            // REC-01c: o piso da cobrança é uma competência (dia 1).
            t.HasCheckConstraint("ck_contract_subscriptions_billing_start", "billing_start_competence IS NULL OR EXTRACT(DAY FROM billing_start_competence) = 1");
        });
        b.Property(e => e.PlanName).HasMaxLength(300);
        b.Property(e => e.MonthlyAmount).HasPrecision(18, 2);
        b.Property(e => e.StartMode).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.TriggerEvent).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.TriggerStageCode).HasMaxLength(1).IsFixedLength();
        b.Property(e => e.FirstMonthMode).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.AdjustmentIndex).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.AdjustmentFixedPct).HasPrecision(7, 4);
        b.Property(e => e.EarlyCancelFeePct).HasPrecision(7, 4);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(12);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.ContractId);
        b.HasIndex(e => e.PartyId);
        b.HasIndex(e => e.Status);
    }
}

/// <summary>REC-01d: variação mensal do índice (dado público do BCB, guardado por tenant), única por índice e mês.</summary>
internal sealed class IndexValueConfiguration : IEntityTypeConfiguration<IndexValue>
{
    public const string UniqueIndex = "ux_index_values_index_month";

    public void Configure(EntityTypeBuilder<IndexValue> b)
    {
        b.ToTable("index_values", CommercialSchema.Name, t => t.HasCheckConstraint("ck_index_values_month", "EXTRACT(DAY FROM reference_month) = 1"));
        b.Property(e => e.Index).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.MonthlyPct).HasPrecision(9, 6);
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(10);
        b.HasIndex(e => new { e.Index, e.ReferenceMonth }).IsUnique().HasDatabaseName(UniqueIndex);
    }
}

/// <summary>REC-01d: proposta de reajuste anual, uma por (assinatura, aniversário); versão otimista pelo xmin.</summary>
internal sealed class SubscriptionAdjustmentConfiguration : IEntityTypeConfiguration<SubscriptionAdjustment>
{
    public void Configure(EntityTypeBuilder<SubscriptionAdjustment> b)
    {
        b.ToTable("subscription_adjustments", CommercialSchema.Name, t =>
            t.HasCheckConstraint("ck_subscription_adjustments_effective", "effective_competence IS NULL OR EXTRACT(DAY FROM effective_competence) = 1"));
        b.Property(e => e.Index).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.ComputedPct).HasPrecision(9, 4);
        b.Property(e => e.AppliedPct).HasPrecision(9, 4);
        b.Property(e => e.Reason).HasMaxLength(SubscriptionAdjustment.ReasonMaxLength);
        b.Property(e => e.OldAmount).HasPrecision(18, 2);
        b.Property(e => e.NewAmount).HasPrecision(18, 2);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.NoticeError).HasMaxLength(300);
        b.HasOne<ContractSubscription>().WithMany().HasForeignKey(e => e.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.SubscriptionId, e.Anniversary }).IsUnique().HasDatabaseName(BemAqui.Commercial.Application.SubscriptionAdjustmentService.UniqueIndex);
        b.HasIndex(e => e.ContractId);
        b.HasIndex(e => e.Status);
    }
}
