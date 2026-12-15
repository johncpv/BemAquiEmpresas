using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>Lote de liquidação do aplicativo (INT-14a): único por aplicativo + <c>externalId</c> e por aplicativo + conta + data (CA 5).</summary>
internal sealed class SettlementBatchConfiguration : IEntityTypeConfiguration<SettlementBatch>
{
    public void Configure(EntityTypeBuilder<SettlementBatch> b)
    {
        b.ToTable("settlement_batches", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.AppName).HasMaxLength(120);
        b.Property(e => e.ExternalId).HasMaxLength(SettlementBatch.MaxExternalIdLength);
        b.Property(e => e.AccountKey).HasMaxLength(40);
        b.Property(e => e.TotalIn).HasPrecision(18, 2);
        b.Property(e => e.TotalOut).HasPrecision(18, 2);
        b.Property(e => e.Net).HasPrecision(18, 2);
        b.Property(e => e.BodyHash).HasMaxLength(64);
        b.Property(e => e.CheckedWithoutStatementReason).HasMaxLength(200); // INT-14b CA 6
        b.Ignore(e => e.IsCheckedWithoutStatement);
        b.HasIndex(e => new { e.AppId, e.ExternalId }).IsUnique().HasDatabaseName("ix_settlement_batches_app_external");
        b.HasIndex(e => new { e.AppId, e.BankAccountId, e.Date }).IsUnique().HasDatabaseName("ix_settlement_batches_app_account_date");
        b.HasIndex(e => new { e.BankAccountId, e.Date });
        b.HasIndex(e => new { e.ClientId, e.Date }); // INT-15: saúde e pauta por aplicativo
    }
}

/// <summary>Linhas do lote, de todas as versões (a vigente tem <c>superseded_at</c> nulo).</summary>
internal sealed class SettlementBatchLineConfiguration : IEntityTypeConfiguration<SettlementBatchLine>
{
    public void Configure(EntityTypeBuilder<SettlementBatchLine> b)
    {
        b.ToTable("settlement_batch_lines", FinanceSchema.Name);
        b.Property(e => e.Type).HasMaxLength(30);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Effect).HasPrecision(18, 2);
        b.Property(e => e.ContractExternalId).HasMaxLength(SettlementBatch.MaxExternalIdLength);
        b.Property(e => e.Category).HasMaxLength(40);
        b.Property(e => e.Memo).HasMaxLength(80);
        b.Property(e => e.CounterAccountKey).HasMaxLength(40);
        b.Property(e => e.Fingerprint).HasMaxLength(64);
        b.HasIndex(e => new { e.BatchId, e.Revision, e.Sequence }).IsUnique().HasDatabaseName("ix_settlement_batch_lines_batch_id_revision_sequence");
        b.HasIndex(e => e.BankEntryId).HasFilter("bank_entry_id IS NOT NULL");
        b.HasIndex(e => e.TransferId).HasFilter("transfer_id IS NOT NULL");
        b.HasIndex(e => e.ContractExternalId).HasFilter("contract_external_id IS NOT NULL AND superseded_at IS NULL");
    }
}
