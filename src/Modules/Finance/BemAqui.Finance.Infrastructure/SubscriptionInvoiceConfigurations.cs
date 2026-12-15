using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>
/// REC-01b: cobrança da competência da assinatura, única por (assinatura, competência, tipo) — o job grava com <c>ON CONFLICT DO NOTHING</c> por este
/// índice; <c>subscription_id</c> sem FK (Commercial); o título é FK do próprio Finance. Versão otimista pelo xmin.
/// </summary>
internal sealed class SubscriptionInvoiceConfiguration : IEntityTypeConfiguration<SubscriptionInvoice>
{
    public void Configure(EntityTypeBuilder<SubscriptionInvoice> b)
    {
        b.ToTable("subscription_invoices", FinanceSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_subscription_invoices_competence", "EXTRACT(DAY FROM competence) = 1");
            t.HasCheckConstraint("ck_subscription_invoices_amount", "amount >= 0");
        });
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.BillingError).HasMaxLength(300);
        b.Ignore(e => e.Exhausted);
        b.Ignore(e => e.Settled);
        b.HasOne<Receivable>().WithMany().HasForeignKey(e => e.ReceivableId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.SubscriptionId, e.Competence, e.Kind }).IsUnique().HasDatabaseName(SubscriptionInvoiceService.UniqueIndex);
        // Revisão da REC-01b (B1): no máximo uma cobrança com título por competência, qualquer que seja o tipo calculado (regular ou proporcional).
        b.HasIndex(e => new { e.SubscriptionId, e.Competence }).IsUnique().HasFilter("kind IN ('Regular', 'Prorated')")
            .HasDatabaseName(SubscriptionInvoiceService.BilledCompetenceIndex);
        // REC-01c CA 4: no máximo uma cobrança que cubra a competência, qualquer que seja o tipo (inclusive a migrada); multa (Fee) fica fora e o vínculo
        // desfeito também. O job grava com ON CONFLICT DO NOTHING sem alvo, então a competência migrada nunca ganha título do ERP. REC-01e: a diferença da
        // troca de plano (Difference) também fica fora: é avulsa, sobre a competência que já tem a mensalidade.
        b.HasIndex(e => new { e.SubscriptionId, e.Competence }, SubscriptionMigrationLedger.CoveredCompetenceIndex).IsUnique()
            .HasFilter("kind NOT IN ('Fee', 'Difference') AND status <> 'Unlinked'").HasDatabaseName(SubscriptionMigrationLedger.CoveredCompetenceIndex);
        // REC-01c CA 7: um título cobre no máximo uma competência de uma assinatura (dois usuários migrando ao mesmo tempo: um para aqui).
        b.HasIndex(e => e.ReceivableId, SubscriptionMigrationLedger.MigratedReceivableIndex).IsUnique()
            .HasFilter("kind = 'Migrated' AND status = 'Migrated'").HasDatabaseName(SubscriptionMigrationLedger.MigratedReceivableIndex);
        b.HasIndex(e => e.ReceivableId);
        b.HasIndex(e => new { e.Competence, e.PartyId });
        b.HasIndex(e => e.Status).HasFilter("status = 'BillingPending'").HasDatabaseName("ix_subscription_invoices_pending");
    }
}

/// <summary>REC-01g: linhas do título da assinatura por uso, uma por (cobrança, posição); FK para a cobrança do próprio Finance; <c>item_id</c> sem FK.</summary>
internal sealed class SubscriptionInvoiceLineConfiguration : IEntityTypeConfiguration<SubscriptionInvoiceLine>
{
    public void Configure(EntityTypeBuilder<SubscriptionInvoiceLine> b)
    {
        b.ToTable("subscription_invoice_lines", FinanceSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_subscription_invoice_lines_quantity", "quantity >= 0");
            t.HasCheckConstraint("ck_subscription_invoice_lines_amount", "amount >= 0");
        });
        b.Property(e => e.Description).HasMaxLength(300);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.UnitPrice).HasPrecision(18, 2);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.HasOne<SubscriptionInvoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.InvoiceId, e.Position }).IsUnique();
    }
}
