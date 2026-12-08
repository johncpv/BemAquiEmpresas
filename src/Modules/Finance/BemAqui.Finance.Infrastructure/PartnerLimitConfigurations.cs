using BemAqui.Finance.Application.PartnerLimits;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>Consumo do teto (INT-18 CA 13): uma linha por aplicativo e dia de São Paulo; o contador transacional atualiza esta linha.</summary>
internal sealed class PartnerLimitUsageConfiguration : IEntityTypeConfiguration<PartnerLimitUsage>
{
    public void Configure(EntityTypeBuilder<PartnerLimitUsage> b)
    {
        b.ToTable(PartnerLimitGate.UsageTable, FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.HasIndex(e => new { e.ClientId, e.Day }).IsUnique().HasDatabaseName(PartnerLimitGate.UsageIndex);
    }
}

/// <summary>
/// Operação aguardando aprovação (INT-18 CA 26): no máximo uma pendente por aplicativo, título e tipo (índice único parcial, gravado sob a trava do título); fila
/// por situação e pedido; título com pendente (pausa da régua e do vencido).
/// </summary>
internal sealed class PartnerPendingOperationConfiguration : IEntityTypeConfiguration<PartnerPendingOperation>
{
    public void Configure(EntityTypeBuilder<PartnerPendingOperation> b)
    {
        b.ToTable("partner_pending_operations", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.AppName).HasMaxLength(120);
        b.Property(e => e.ExternalId).HasMaxLength(PartnerReceivable.MaxExternalIdLength);
        b.Property(e => e.Kind).HasMaxLength(12);
        b.Property(e => e.Status).HasMaxLength(20);
        b.Property(e => e.Reason).HasMaxLength(24);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Body).HasColumnType("jsonb");
        b.Property(e => e.BodyHash).HasMaxLength(64);
        b.Property(e => e.DecisionText).HasMaxLength(300);
        b.Property(e => e.RejectCode).HasMaxLength(20);
        b.Property(e => e.Note).HasMaxLength(PartnerPendingOperation.MaxNoteLength);
        b.Property(e => e.NotExecutedCode).HasMaxLength(60);
        b.HasIndex(e => new { e.ClientId, e.ExternalId, e.Kind }).IsUnique().HasFilter("status = 'pending_approval'")
            .HasDatabaseName(PartnerLimitGate.PendingIndex);
        b.HasIndex(e => new { e.Status, e.RequestedAt });
        b.HasIndex(e => e.ReceivableId);
        b.HasIndex(e => new { e.ClientId, e.ExternalId, e.BodyHash });
    }
}

/// <summary>Alterações do teto (D13): por aplicativo e instante.</summary>
internal sealed class PartnerLimitChangeConfiguration : IEntityTypeConfiguration<PartnerLimitChange>
{
    public void Configure(EntityTypeBuilder<PartnerLimitChange> b)
    {
        b.ToTable("partner_limit_changes", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.Summary).HasMaxLength(400);
        b.HasIndex(e => new { e.ClientId, e.ChangedAt });
    }
}
