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
