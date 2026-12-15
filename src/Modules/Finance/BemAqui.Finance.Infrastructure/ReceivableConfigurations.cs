using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

internal sealed class ReceivableConfiguration : IEntityTypeConfiguration<Receivable>
{
    public void Configure(EntityTypeBuilder<Receivable> b)
    {
        // EXE-05a CA 1: a letra da etapa existe se e só se o gatilho é StageCompleted.
        b.ToTable("receivables", FinanceSchema.Name, t => t.HasCheckConstraint("ck_receivables_trigger_stage_code", "(trigger_stage_code IS NOT NULL) = (trigger_event IS NOT DISTINCT FROM 'StageCompleted')"));
        b.Property(e => e.TriggerStageCode).HasMaxLength(1).IsFixedLength();
        b.Property(e => e.Number).HasMaxLength(20);
        b.Property(e => e.Description).HasMaxLength(200);
        foreach (var money in new[] { nameof(Receivable.Amount), nameof(Receivable.PaidAmount), nameof(Receivable.Interest), nameof(Receivable.Fine), nameof(Receivable.Discount) })
        {
            b.Property(money).HasPrecision(18, 2);
        }

        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(ReceivableOriginTraits.OriginColumnLength);
        b.Property(e => e.CancelReason).HasMaxLength(200);
        b.Property(e => e.OpeningReference).HasMaxLength(40);
        b.Ignore(e => e.Balance);
        b.Ignore(e => e.IsOpen);
        b.Ignore(e => e.IsFromSales);

        // Recebível de venda (VND-01): colunas novas, todas anuláveis; os títulos de antes ficam com nulo.
        b.Property(e => e.SaleChannel).HasMaxLength(16);
        b.Property(e => e.GrossAmount).HasPrecision(18, 2);
        b.Property(e => e.ExpectedFee).HasPrecision(18, 2);
        b.Property(e => e.NetAmount).HasPrecision(18, 2);
        b.Property(e => e.SaleGroupKey).HasMaxLength(200);
        b.HasIndex(e => e.SaleGroupKey).IsUnique().HasFilter("sale_group_key IS NOT NULL").HasDatabaseName(SaleReceivableWriter.GroupKeyIndex);
        b.HasIndex(e => e.CashSessionId).HasFilter("cash_session_id IS NOT NULL");
        b.HasIndex(e => new { e.IssueDate, e.SaleChannel }).HasFilter("sale_channel IS NOT NULL").HasDatabaseName("ix_receivables_sale_day_channel");
        b.HasIndex(e => e.Number).IsUnique().HasDatabaseName(ReceivableService.NumberIndex);
        b.HasIndex(e => new { e.Status, e.DueDate }).HasFilter("status NOT IN ('Paid','Cancelled')").HasDatabaseName("ix_receivables_open_due");
        b.HasIndex(e => e.PartyId);
        b.HasIndex(e => e.InstallmentGroupId);
        b.HasIndex(e => new { e.Origin, e.OriginId });
        // VND-02a: um título ativo por pedido de venda (dois "Gerar cobrança" ao mesmo tempo: um só grava).
        b.HasIndex(e => e.OriginId).IsUnique().HasFilter("origin = 'SalesOrder' AND status <> 'Cancelled'").HasDatabaseName(BemAqui.Finance.Application.OrderChargeService.ActiveIndex);
        b.Property(e => e.TriggerEvent).HasConversion<string>().HasMaxLength(24);

        // Uma parcela por marco do contrato (COM-04b CA 3): a reentrega do ContractSigned para aqui.
        b.HasIndex(e => e.OriginId).IsUnique().HasFilter("origin = 'Contract'").HasDatabaseName(ReceivableService.ContractMilestoneIndex);
        // REC-01b CA 2: um título por cobrança de competência da assinatura (o origin_id é o subscription_invoices.id).
        b.HasIndex(e => e.OriginId, BemAqui.Finance.Application.SubscriptionInvoiceService.ReceivableIndex).IsUnique().HasFilter("origin = 'Subscription'")
            .HasDatabaseName(BemAqui.Finance.Application.SubscriptionInvoiceService.ReceivableIndex);
        // MKT-00l CA 11: um título por pedido de venda na origem do canal (grava o valor; duas execuções ao mesmo tempo deixam um).
        b.HasIndex(e => e.OriginId, ChannelReceivableWriter.OriginIndex).IsUnique().HasFilter("origin = 'MarketplaceOrder'").HasDatabaseName(ChannelReceivableWriter.OriginIndex);
        b.HasIndex(e => e.ContractId);
        b.HasIndex(e => e.ProjectId);
        b.HasIndex(e => e.BillingSlipId).HasFilter("billing_slip_id IS NOT NULL");

        // DRE por competência (FIN-08 CA 17): agregação por conta e data de emissão.
        b.HasIndex(e => new { e.IssueDate, e.AccountId }).IncludeProperties(e => e.Amount).HasDatabaseName("ix_receivables_issue_date");
    }
}

internal sealed class ProjectTriggerEventConfiguration : IEntityTypeConfiguration<ProjectTriggerEvent>
{
    public void Configure(EntityTypeBuilder<ProjectTriggerEvent> b)
    {
        b.ToTable("project_trigger_events", FinanceSchema.Name);
        b.Property(e => e.Event).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.StageCode).HasMaxLength(1).IsFixedLength();
        // EXE-05a CA 6: um gatilho por (projeto, evento, etapa); NULLS NOT DISTINCT faz o nulo dos eventos antigos contar como um valor só
        // (o mesmo efeito do coalesce(stage_code, '') da story, mas visível ao modelo do EF).
        b.HasIndex(e => new { e.ProjectId, e.Event, e.StageCode }).IsUnique().AreNullsDistinct(false).HasDatabaseName(ReceivableService.TriggerEventIndex);
        b.Property(e => e.RevertNote).HasMaxLength(300);
    }
}

internal sealed class ReceivableSettlementConfiguration : IEntityTypeConfiguration<ReceivableSettlement>
{
    public void Configure(EntityTypeBuilder<ReceivableSettlement> b)
    {
        b.ToTable("receivable_settlements", FinanceSchema.Name);
        foreach (var money in new[] { nameof(ReceivableSettlement.Principal), nameof(ReceivableSettlement.Interest), nameof(ReceivableSettlement.Fine), nameof(ReceivableSettlement.Discount), nameof(ReceivableSettlement.Total), nameof(ReceivableSettlement.BalanceBefore) })
        {
            b.Property(money).HasPrecision(18, 2);
        }

        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(e => e.BackdateReason).HasMaxLength(200);
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.ReversalReason).HasMaxLength(200);
        b.HasOne<Receivable>().WithMany().HasForeignKey(e => e.ReceivableId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.ReceivableId);
        b.HasIndex(e => e.Date);
    }
}

internal sealed class FinancialTransactionConfiguration : IEntityTypeConfiguration<FinancialTransaction>
{
    public void Configure(EntityTypeBuilder<FinancialTransaction> b)
    {
        b.ToTable("financial_transactions", FinanceSchema.Name);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Type).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Description).HasMaxLength(200);
        b.HasOne<BankAccount>().WithMany().HasForeignKey(e => e.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.BankAccountId, e.Date }).IncludeProperties(e => e.Amount);
        b.HasIndex(e => e.PayableId);
        b.HasIndex(e => e.TransferId);
        b.HasIndex(e => e.BankEntryId);
        b.HasIndex(e => e.ReceivableId);
        b.HasIndex(e => e.BillingSlipId);
        b.HasIndex(e => e.StatementLineId);
    }
}

internal sealed class FinanceParameterConfiguration : IEntityTypeConfiguration<FinanceParameter>
{
    public void Configure(EntityTypeBuilder<FinanceParameter> b)
    {
        b.ToTable("parameters", FinanceSchema.Name);
        b.Property(e => e.Key).HasMaxLength(64);
        b.HasIndex(e => e.Key).IsUnique();
        b.Property(e => e.Value).HasPrecision(18, 4);
        b.Property(e => e.Text).HasMaxLength(64);
        b.Property(e => e.ReviewState).HasConversion<string>().HasMaxLength(16);
    }
}

/// <summary>Marca da última consulta do DRE (FIN-08 CA 9): uma por usuário, fora da auditoria.</summary>
internal sealed class DreViewMarkConfiguration : IEntityTypeConfiguration<DreViewMark>
{
    public void Configure(EntityTypeBuilder<DreViewMark> b)
    {
        b.ToTable("dre_view_marks", FinanceSchema.Name);
        b.HasIndex(e => e.UserId).IsUnique().HasDatabaseName(DreService.ViewMarkIndex);
    }
}
