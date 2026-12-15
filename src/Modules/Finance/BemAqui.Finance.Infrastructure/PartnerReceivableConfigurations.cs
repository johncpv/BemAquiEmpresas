using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>Título do aplicativo (INT-08a): único por aplicativo + <c>externalId</c> e um por título do ERP.</summary>
internal sealed class PartnerReceivableConfiguration : IEntityTypeConfiguration<PartnerReceivable>
{
    public void Configure(EntityTypeBuilder<PartnerReceivable> b)
    {
        b.ToTable("partner_receivables", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.AppName).HasMaxLength(120);
        b.Property(e => e.ExternalId).HasMaxLength(PartnerReceivable.MaxExternalIdLength);
        b.Property(e => e.PartyExternalId).HasMaxLength(PartnerReceivable.MaxExternalIdLength);
        b.Property(e => e.ContractExternalId).HasMaxLength(PartnerReceivable.MaxExternalIdLength);
        b.Property(e => e.Category).HasMaxLength(40);
        b.Property(e => e.Collection).HasMaxLength(8);
        b.Property(e => e.BodyHash).HasMaxLength(64);
        b.Property(e => e.CollectionPending).HasMaxLength(40);
        b.Property(e => e.SettlementMethod).HasMaxLength(20);
        b.HasIndex(e => new { e.AppId, e.ExternalId }).IsUnique().HasDatabaseName(PartnerReceivableService.AppIndex);
        b.HasIndex(e => e.ReceivableId).IsUnique();
        b.HasIndex(e => new { e.AppId, e.Competence }); // fechamento × títulos (INT-09a/INT-15)
    }
}

/// <summary>Partes do título por natureza, de todas as versões (a vigente é a da <c>revision</c> do título).</summary>
internal sealed class PartnerReceivablePartConfiguration : IEntityTypeConfiguration<PartnerReceivablePart>
{
    public void Configure(EntityTypeBuilder<PartnerReceivablePart> b)
    {
        b.ToTable("partner_receivable_parts", FinanceSchema.Name);
        b.Property(e => e.Nature).HasMaxLength(30);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.HasIndex(e => new { e.PartnerReceivableId, e.Revision, e.Nature }).IsUnique();
        b.HasIndex(e => e.AccountId);
    }
}

/// <summary>Marca do aviso de vencido (INT-10 CA 2): única por título, vencimento e ciclo.</summary>
internal sealed class PartnerReceivableOverdueNoticeConfiguration : IEntityTypeConfiguration<PartnerReceivableOverdueNotice>
{
    public void Configure(EntityTypeBuilder<PartnerReceivableOverdueNotice> b)
    {
        b.ToTable("partner_receivable_overdue_notices", FinanceSchema.Name);
        b.HasIndex(e => new { e.PartnerReceivableId, e.DueDate, e.Cycle }).IsUnique().HasDatabaseName(PartnerReceivableOverdueNotices.UniqueIndex);
        b.HasIndex(e => e.ReceivableId);
    }
}
