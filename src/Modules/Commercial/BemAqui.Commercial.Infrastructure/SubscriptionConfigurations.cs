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
        // INT-07b: código da assinatura no aplicativo parceiro, preço unitário e quantidade; único por contrato + código + item.
        b.Property(e => e.ExternalId).HasMaxLength(ContractExternalRef.MaxExternalIdLength);
        b.Property(e => e.ExternalUnitPrice).HasPrecision(18, 2);
        b.HasIndex(e => new { e.ContractId, e.ExternalId, e.ItemId }).IsUnique().HasFilter("external_id IS NOT NULL").HasDatabaseName("ix_contract_subscriptions_contract_external_item");
        // REC-01g: uma assinatura por código no contrato (as linhas antigas da INT-07b juntadas ficam fora pelo merged_into_id).
        b.HasIndex(e => new { e.ContractId, e.ExternalId }).IsUnique().HasFilter("external_id IS NOT NULL AND merged_into_id IS NULL").HasDatabaseName("ux_contract_subscriptions_contract_external");
        b.HasOne<ContractSubscription>().WithMany().HasForeignKey(e => e.MergedIntoId).OnDelete(DeleteBehavior.Restrict);
        b.Ignore(e => e.ByUsage);
        // Revisão da REC-01g (A1): opt-in da cobrança pelo ERP na assinatura do aplicativo; as já gravadas nascem falsas.
        b.Property(e => e.BillingByErp).HasColumnName("billing_by_erp");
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
        // REC-01e: ciclo de vida (fim, suspensão, cancelamento e multa, regra de atraso, prazo e fidelidade reiniciada). Colunas novas com padrão: nada muda
        // nas assinaturas existentes (renovação automática, sem fim, sem sugestão por atraso).
        b.Property(e => e.AutoRenew).HasDefaultValue(true).HasSentinel(true);
        b.Property(e => e.SuspendAfterDays).HasDefaultValue(SubscriptionLifecycleRules.DefaultOverdueDays).HasSentinel(SubscriptionLifecycleRules.DefaultOverdueDays);
        b.Property(e => e.SuspendReason).HasMaxLength(SubscriptionChange.ReasonMaxLength);
        b.Property(e => e.CancelReason).HasMaxLength(SubscriptionChange.ReasonMaxLength);
        b.Property(e => e.FeeAmount).HasPrecision(18, 2);
        b.Ignore(e => e.FidelityStart);
        b.Ignore(e => e.BillUntil);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.ContractId);
        b.HasIndex(e => e.PartyId);
        b.HasIndex(e => e.Status);
    }
}

/// <summary>
/// REC-01e: histórico append-only da assinatura. No máximo uma troca de plano pendente por assinatura (índice parcial); versão otimista pelo xmin.
/// </summary>
internal sealed class SubscriptionChangeConfiguration : IEntityTypeConfiguration<SubscriptionChange>
{
    public const string PendingIndex = BemAqui.Commercial.Application.SubscriptionLifecycleService.PendingIndex;

    public void Configure(EntityTypeBuilder<SubscriptionChange> b)
    {
        b.ToTable("subscription_changes", CommercialSchema.Name, t =>
            t.HasCheckConstraint("ck_subscription_changes_effective", "effective_competence IS NULL OR EXTRACT(DAY FROM effective_competence) = 1"));
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.FromStatus).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.FromPlanName).HasMaxLength(300);
        b.Property(e => e.ToPlanName).HasMaxLength(300);
        b.Property(e => e.FromAmount).HasPrecision(18, 2);
        b.Property(e => e.ToAmount).HasPrecision(18, 2);
        b.Property(e => e.DifferenceAmount).HasPrecision(18, 2);
        b.Property(e => e.ComputedFee).HasPrecision(18, 2);
        b.Property(e => e.FeeAmount).HasPrecision(18, 2);
        b.Property(e => e.Reason).HasMaxLength(SubscriptionChange.ReasonMaxLength);
        b.Property(e => e.DecisionReason).HasMaxLength(SubscriptionChange.ReasonMaxLength);
        b.Ignore(e => e.IsPending);
        b.HasOne<ContractSubscription>().WithMany().HasForeignKey(e => e.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ContractAmendment>().WithMany().HasForeignKey(e => e.AmendmentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.SubscriptionId).IsUnique().HasFilter("status = 'Pending'").HasDatabaseName(PendingIndex);
        b.HasIndex(e => new { e.SubscriptionId, e.CreatedAt });
        b.HasIndex(e => e.ContractId);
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

/// <summary>REC-01f: projeção diária da receita recorrente, uma linha por dia (idempotente por <c>snapshot_date</c>).</summary>
internal sealed class MrrSnapshotConfiguration : IEntityTypeConfiguration<MrrSnapshot>
{
    public void Configure(EntityTypeBuilder<MrrSnapshot> b)
    {
        b.ToTable("mrr_snapshots", CommercialSchema.Name, t => t.HasCheckConstraint("ck_mrr_snapshots_competence", "EXTRACT(DAY FROM competence) = 1"));
        b.Property(e => e.Mrr).HasPrecision(18, 2);
        b.Property(e => e.NewMrr).HasPrecision(18, 2);
        b.Property(e => e.ExpansionMrr).HasPrecision(18, 2);
        b.Property(e => e.ContractionMrr).HasPrecision(18, 2);
        b.Property(e => e.ChurnMrr).HasPrecision(18, 2);
        b.Property(e => e.PausedMrr).HasPrecision(18, 2);
        b.Property(e => e.ReactivationMrr).HasPrecision(18, 2);
        b.HasIndex(e => e.SnapshotDate).IsUnique().HasDatabaseName(BemAqui.Commercial.Application.MrrSnapshotService.UniqueIndex);
    }
}

/// <summary>REC-01g: itens da assinatura (quantidade × preço), únicos por (assinatura, posição).</summary>
internal sealed class SubscriptionItemConfiguration : IEntityTypeConfiguration<SubscriptionItem>
{
    public void Configure(EntityTypeBuilder<SubscriptionItem> b)
    {
        b.ToTable("subscription_items", CommercialSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_subscription_items_quantity", "quantity >= 0");
            t.HasCheckConstraint("ck_subscription_items_unit_price", "unit_price >= 0");
        });
        b.Property(e => e.Description).HasMaxLength(SubscriptionItem.MaxDescriptionLength);
        b.Property(e => e.UnitPrice).HasPrecision(18, 2);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Ignore(e => e.Amount);
        b.HasOne<ContractSubscription>().WithMany().HasForeignKey(e => e.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.SubscriptionId, e.Position }).IsUnique();
    }
}

/// <summary>REC-01g: uso da competência, único por (assinatura, competência); versão otimista pelo xmin.</summary>
internal sealed class SubscriptionUsageConfiguration : IEntityTypeConfiguration<SubscriptionUsage>
{
    public const string UniqueIndex = BemAqui.Commercial.Application.SubscriptionUsageService.UniqueIndex;

    public void Configure(EntityTypeBuilder<SubscriptionUsage> b)
    {
        b.ToTable("subscription_usages", CommercialSchema.Name, t => t.HasCheckConstraint("ck_subscription_usages_competence", "EXTRACT(DAY FROM competence) = 1"));
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.PreviousAmount).HasPrecision(18, 2);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.VariationPct).HasPrecision(9, 2);
        b.HasOne<ContractSubscription>().WithMany().HasForeignKey(e => e.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Contract>().WithMany().HasForeignKey(e => e.ContractId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.SubscriptionId, e.Competence }).IsUnique().HasDatabaseName(UniqueIndex);
        b.HasIndex(e => e.Status).HasFilter("status = 'PendingConfirmation'").HasDatabaseName("ix_subscription_usages_pending");
        b.HasIndex(e => e.ContractId);
    }
}

/// <summary>REC-01g: quantidade de cada item no uso da competência, única por (uso, item).</summary>
internal sealed class SubscriptionUsageLineConfiguration : IEntityTypeConfiguration<SubscriptionUsageLine>
{
    public void Configure(EntityTypeBuilder<SubscriptionUsageLine> b)
    {
        b.ToTable("subscription_usage_lines", CommercialSchema.Name, t => t.HasCheckConstraint("ck_subscription_usage_lines_quantity", "quantity >= 0"));
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.HasOne<SubscriptionUsage>().WithMany().HasForeignKey(e => e.UsageId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<SubscriptionItem>().WithMany().HasForeignKey(e => e.SubscriptionItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.UsageId, e.SubscriptionItemId }).IsUnique();
        b.HasIndex(e => e.SubscriptionItemId);
    }
}
