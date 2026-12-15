using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>Despesa do canal (MKT-00m2): uma ativa por origem e tipo; nunca apagada.</summary>
internal sealed class ChannelExpenseConfiguration : IEntityTypeConfiguration<ChannelExpense>
{
    public void Configure(EntityTypeBuilder<ChannelExpense> b)
    {
        b.ToTable("channel_expenses", FinanceSchema.Name);
        b.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CostCenter>().WithMany().HasForeignKey(e => e.CostCenterId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<BankAccount>().WithMany().HasForeignKey(e => e.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.SourceNumber).HasMaxLength(ChannelExpense.SourceNumberMax);
        b.Property(e => e.Kind).HasMaxLength(ChannelExpense.KindMax);
        b.Property(e => e.Description).HasMaxLength(ChannelExpense.DescriptionMax);
        b.Property(e => e.ReversalReason).HasMaxLength(200);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.HasIndex(e => new { e.SourceId, e.Kind }).IsUnique().HasFilter("reversed_at IS NULL").HasDatabaseName(ChannelExpense.ActiveIndex);
        b.HasIndex(e => new { e.Date, e.AccountId });
    }
}

/// <summary>Confirmação do repasse no Financeiro (MKT-00m2): uma ativa por origem; nunca apagada.</summary>
internal sealed class ChannelSettlementConfiguration : IEntityTypeConfiguration<ChannelSettlement>
{
    public void Configure(EntityTypeBuilder<ChannelSettlement> b)
    {
        b.ToTable("channel_settlements", FinanceSchema.Name);
        b.HasOne<BankAccount>().WithMany().HasForeignKey(e => e.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.SourceNumber).HasMaxLength(ChannelExpense.SourceNumberMax);
        b.Property(e => e.UndoReason).HasMaxLength(200);
        b.Property(e => e.Cash).HasPrecision(18, 2);
        b.Property(e => e.Expenses).HasPrecision(18, 2);
        b.HasIndex(e => e.SourceId).IsUnique().HasFilter("undone_at IS NULL").HasDatabaseName(ChannelSettlement.ActiveIndex);
        b.HasIndex(e => e.StatementLineId);
    }
}

internal sealed class ChannelSettlementItemConfiguration : IEntityTypeConfiguration<ChannelSettlementItem>
{
    public void Configure(EntityTypeBuilder<ChannelSettlementItem> b)
    {
        b.ToTable("channel_settlement_items", FinanceSchema.Name);
        b.HasOne<ChannelSettlement>().WithMany().HasForeignKey(e => e.ChannelSettlementId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Receivable>().WithMany().HasForeignKey(e => e.ReceivableId).OnDelete(DeleteBehavior.Restrict);
        foreach (var money in new[] { nameof(ChannelSettlementItem.PreviousExpectedFee), nameof(ChannelSettlementItem.PreviousNet), nameof(ChannelSettlementItem.PreviousAmount),
                     nameof(ChannelSettlementItem.ExpectedFee), nameof(ChannelSettlementItem.Cash) })
        {
            b.Property(money).HasPrecision(18, 2);
        }

        b.HasIndex(e => e.ChannelSettlementId);
        b.HasIndex(e => e.ReceivableId);
    }
}
