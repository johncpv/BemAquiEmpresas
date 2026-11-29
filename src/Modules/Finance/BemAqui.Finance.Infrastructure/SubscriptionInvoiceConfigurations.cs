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
        b.HasIndex(e => e.ReceivableId);
        b.HasIndex(e => new { e.Competence, e.PartyId });
        b.HasIndex(e => e.Status).HasFilter("status = 'BillingPending'").HasDatabaseName("ix_subscription_invoices_pending");
    }
}
