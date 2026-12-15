using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>Cobrança do banco simulado (INT-12b CA 2): única pelo código <c>sim-…</c>; vazia em empresa real.</summary>
internal sealed class SimulatedBankSlipConfiguration : IEntityTypeConfiguration<SimulatedBankSlip>
{
    public const string RequestIndex = "ux_simulated_bank_slips_request_id";

    public void Configure(EntityTypeBuilder<SimulatedBankSlip> b)
    {
        b.ToTable("simulated_bank_slips", FinanceSchema.Name);
        b.Property(e => e.RequestId).HasMaxLength(64);
        b.Property(e => e.OurReference).HasMaxLength(30);
        b.Property(e => e.OurNumber).HasMaxLength(30);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.PaidAmount).HasPrecision(18, 2);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.DigitableLine).HasMaxLength(47);
        b.Property(e => e.PixText).HasMaxLength(64);
        b.HasIndex(e => e.RequestId).IsUnique().HasDatabaseName(RequestIndex);
        b.HasIndex(e => new { e.BankIntegrationId, e.OurReference });
        b.HasIndex(e => new { e.BankIntegrationId, e.UpdatedAt });
    }
}

/// <summary>Extrato do banco simulado (INT-12b CA 11): único por conta e id do lançamento.</summary>
internal sealed class SimulatedStatementLineConfiguration : IEntityTypeConfiguration<SimulatedStatementLine>
{
    public void Configure(EntityTypeBuilder<SimulatedStatementLine> b)
    {
        b.ToTable("simulated_statement_lines", FinanceSchema.Name);
        b.Property(e => e.ExternalId).HasMaxLength(64);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Description).HasMaxLength(140);
        b.HasIndex(e => new { e.BankAccountId, e.ExternalId }).IsUnique();
        b.HasIndex(e => new { e.BankAccountId, e.Date });
    }
}
