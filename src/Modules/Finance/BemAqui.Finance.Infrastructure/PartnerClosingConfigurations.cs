using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>Fechamento de competência do aplicativo (INT-09a): um por aplicativo e <c>externalId</c>; nunca apagado (aceitar e recusar mudam só a situação).</summary>
internal sealed class PartnerPeriodClosingConfiguration : IEntityTypeConfiguration<PartnerPeriodClosing>
{
    public void Configure(EntityTypeBuilder<PartnerPeriodClosing> b)
    {
        b.ToTable("partner_period_closings", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.AppName).HasMaxLength(120);
        b.Property(e => e.ExternalId).HasMaxLength(PartnerPeriodClosing.MaxExternalIdLength);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(e => e.BodyHash).HasMaxLength(64);
        b.Property(e => e.RejectionReason).HasMaxLength(500);
        foreach (var money in new[]
                 {
                     nameof(PartnerPeriodClosing.Revenue), nameof(PartnerPeriodClosing.TaxDeductions), nameof(PartnerPeriodClosing.PassThroughCosts), nameof(PartnerPeriodClosing.Fees),
                     nameof(PartnerPeriodClosing.Adjustments), nameof(PartnerPeriodClosing.Result), nameof(PartnerPeriodClosing.AdvancesOpening), nameof(PartnerPeriodClosing.AdvancesTopups),
                     nameof(PartnerPeriodClosing.AdvancesConsumed), nameof(PartnerPeriodClosing.AdvancesClosing), nameof(PartnerPeriodClosing.CashReceived),
                     nameof(PartnerPeriodClosing.CashPassedThrough), nameof(PartnerPeriodClosing.CashFees), nameof(PartnerPeriodClosing.BatchReceived),
                     nameof(PartnerPeriodClosing.BatchPassedThrough), nameof(PartnerPeriodClosing.BatchFees), nameof(PartnerPeriodClosing.TitlesRevenue),
                 })
        {
            b.Property(money).HasPrecision(18, 2);
        }

        b.HasIndex(e => new { e.AppId, e.ExternalId }).IsUnique().HasDatabaseName("ix_partner_period_closings_app_external");
        b.HasIndex(e => new { e.AppId, e.Competence });
        b.HasIndex(e => new { e.ClientId, e.Competence });
    }
}

/// <summary>Totais por contrato do fechamento.</summary>
internal sealed class PartnerPeriodClosingContractConfiguration : IEntityTypeConfiguration<PartnerPeriodClosingContract>
{
    public void Configure(EntityTypeBuilder<PartnerPeriodClosingContract> b)
    {
        b.ToTable("partner_period_closing_contracts", FinanceSchema.Name);
        b.HasOne<PartnerPeriodClosing>().WithMany().HasForeignKey(e => e.ClosingId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.ContractExternalId).HasMaxLength(80);
        b.Property(e => e.ContractNumber).HasMaxLength(40);
        foreach (var money in new[]
                 {
                     nameof(PartnerPeriodClosingContract.Revenue), nameof(PartnerPeriodClosingContract.TaxDeductions), nameof(PartnerPeriodClosingContract.PassThroughCosts),
                     nameof(PartnerPeriodClosingContract.Fees), nameof(PartnerPeriodClosingContract.Adjustments), nameof(PartnerPeriodClosingContract.Result),
                     nameof(PartnerPeriodClosingContract.AdvancesOpening), nameof(PartnerPeriodClosingContract.AdvancesTopups), nameof(PartnerPeriodClosingContract.AdvancesConsumed),
                     nameof(PartnerPeriodClosingContract.AdvancesClosing), nameof(PartnerPeriodClosingContract.AdvancesLedger),
                 })
        {
            b.Property(money).HasPrecision(18, 2);
        }

        b.HasIndex(e => new { e.ClosingId, e.ContractExternalId }).IsUnique().HasDatabaseName("ix_partner_period_closing_contracts_key");
        b.HasIndex(e => e.ContractId);
    }
}

/// <summary>Linhas do fechamento, com a conta e o centro de custo do mapa na chegada.</summary>
internal sealed class PartnerPeriodClosingLineConfiguration : IEntityTypeConfiguration<PartnerPeriodClosingLine>
{
    public void Configure(EntityTypeBuilder<PartnerPeriodClosingLine> b)
    {
        b.ToTable("partner_period_closing_lines", FinanceSchema.Name);
        b.HasOne<PartnerPeriodClosing>().WithMany().HasForeignKey(e => e.ClosingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.ContractExternalId).HasMaxLength(80);
        b.Property(e => e.LineType).HasMaxLength(40);
        b.Property(e => e.Category).HasMaxLength(40);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Memo).HasMaxLength(80);
        b.HasIndex(e => new { e.ClosingId, e.Position });
    }
}

/// <summary>Tentativas recusadas na chegada (INT-09a CA 2), por aplicativo.</summary>
internal sealed class PartnerClosingRefusalConfiguration : IEntityTypeConfiguration<PartnerClosingRefusal>
{
    public void Configure(EntityTypeBuilder<PartnerClosingRefusal> b)
    {
        b.ToTable("partner_closing_refusals", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.AppName).HasMaxLength(120);
        b.Property(e => e.ExternalId).HasMaxLength(PartnerPeriodClosing.MaxExternalIdLength);
        b.Property(e => e.Reasons).HasColumnType("jsonb");
        b.HasIndex(e => new { e.AppId, e.ReceivedAt });
        b.HasIndex(e => new { e.ClientId, e.ReceivedAt });
    }
}

/// <summary>Lançamentos do fechamento aceito (INT-09b): fonte do DRE e do resultado do contrato; nunca apagados.</summary>
internal sealed class PartnerClosingEntryConfiguration : IEntityTypeConfiguration<PartnerClosingEntry>
{
    public void Configure(EntityTypeBuilder<PartnerClosingEntry> b)
    {
        b.ToTable("partner_closing_entries", FinanceSchema.Name);
        b.HasOne<PartnerPeriodClosing>().WithMany().HasForeignKey(e => e.ClosingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(30);
        b.Property(e => e.ContractExternalId).HasMaxLength(80);
        b.Property(e => e.ContractNumber).HasMaxLength(40);
        b.Property(e => e.LineType).HasMaxLength(40);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.HasIndex(e => e.ClosingId);
        b.HasIndex(e => new { e.Competence, e.AccountId });
        b.HasIndex(e => e.ContractId);
    }
}

/// <summary>Saldo de adiantamentos anterior à integração (INT-09b, decisão do PO): um por aplicativo e contrato.</summary>
internal sealed class PartnerAdvanceOpeningConfiguration : IEntityTypeConfiguration<PartnerAdvanceOpening>
{
    public void Configure(EntityTypeBuilder<PartnerAdvanceOpening> b)
    {
        b.ToTable("partner_advance_openings", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.ContractExternalId).HasMaxLength(80);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.HasIndex(e => new { e.AppId, e.ContractExternalId }).IsUnique().HasDatabaseName("ix_partner_advance_openings_app_contract");
    }
}
