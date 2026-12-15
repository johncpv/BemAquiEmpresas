using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

internal sealed class PayableConfiguration : IEntityTypeConfiguration<Payable>
{
    public const string PayeeCheck = "ck_payables_payee";

    public void Configure(EntityTypeBuilder<Payable> b)
    {
        b.ToTable("payables", FinanceSchema.Name);
        b.Property(e => e.Number).HasMaxLength(20);
        b.Property(e => e.Description).HasMaxLength(200);
        foreach (var money in new[] { nameof(Payable.Amount), nameof(Payable.RetentionIss), nameof(Payable.RetentionInss), nameof(Payable.RetentionIr), nameof(Payable.RetentionPcc), nameof(Payable.PaidAmount) })
        {
            b.Property(money).HasPrecision(18, 2);
        }

        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(ReceivableOriginTraits.OriginColumnLength);
        b.Property(e => e.CostType).HasConversion<string>().HasMaxLength(16);
        b.HasIndex(e => e.ProjectId);
        b.Property(e => e.PaymentMethod).HasConversion<string>().HasMaxLength(20);
        b.Property(e => e.PaymentDetails).HasColumnType("jsonb");
        b.Property(e => e.CancelReason).HasMaxLength(200);
        // Favorecido tipado (RH-02c CA 6, ADR 0036 §1): migração de expansão; party_id passa a aceitar nulo só no título de funcionário.
        b.Property(e => e.PayeeType).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.PartyId).HasField("partyId");
        b.Ignore(e => e.IsEmployeePayee);
        b.HasIndex(e => new { e.PayeeType, e.PayeeId });
        b.ToTable(t => t.HasCheckConstraint(PayeeCheck,
            "(payee_type = 'Party' AND party_id IS NOT NULL AND payee_id = party_id) OR (payee_type = 'Employee' AND party_id IS NULL AND payee_id IS NOT NULL)"));
        b.Property(e => e.OpeningReference).HasMaxLength(40);
        b.Ignore(e => e.Retentions);
        b.Ignore(e => e.NetAmount);
        b.Ignore(e => e.Balance);
        b.Ignore(e => e.InPaymentOrder);
        b.Ignore(e => e.IsOpen);
        b.HasIndex(e => e.Number).IsUnique().HasDatabaseName(PayableService.NumberIndex);
        b.HasIndex(e => new { e.Status, e.DueDate }).HasFilter("status NOT IN ('Paid','Cancelled')").HasDatabaseName("ix_payables_open_due");
        b.HasIndex(e => e.PartyId);
        b.HasIndex(e => e.InstallmentGroupId);
        // Um título ativo por parcela da origem (ADR 0024 §2, CMP-03a CA 17) e um por competência da recorrente (CA 17), mesmo em
        // paralelo. Título cancelado não ocupa a chave (o replanejamento recria a parcela). O índice antigo (origin, origin_id) saiu em
        // dois passos: o novo nasceu na migration PurchaseOrders e o antigo foi removido na PayablesOriginIndexStep2.
        b.HasIndex(e => new { e.Origin, e.OriginId, e.Installment }).IsUnique().HasFilter("origin_id IS NOT NULL AND status <> 'Cancelled'")
            .HasDatabaseName(PayableService.OriginInstallmentIndex);
        b.HasIndex(e => new { e.RecurringExpenseId, e.Competence }).IsUnique().HasFilter("recurring_expense_id IS NOT NULL").HasDatabaseName(PayableService.CompetenceIndex);

        // DRE por competência (FIN-08 CA 17): a data do título no DRE é a competência, senão a data do documento.
        b.HasIndex(e => new { e.IssueDate, e.AccountId }).IncludeProperties(e => e.Amount).HasDatabaseName("ix_payables_issue_date");
        b.HasIndex(e => e.Competence).HasFilter("competence IS NOT NULL").HasDatabaseName("ix_payables_competence");
    }
}

internal sealed class RecurringExpenseConfiguration : IEntityTypeConfiguration<RecurringExpense>
{
    public void Configure(EntityTypeBuilder<RecurringExpense> b)
    {
        b.ToTable("recurring_expenses", FinanceSchema.Name);
        b.Property(e => e.Description).HasMaxLength(200);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.PaymentMethod).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.PaymentDetails).HasColumnType("jsonb");
    }
}
