using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Commercial.Infrastructure;

internal static class CommercialSchema
{
    public const string Name = "commercial";
}

internal sealed class QuoteConfiguration : IEntityTypeConfiguration<Quote>
{
    public void Configure(EntityTypeBuilder<Quote> b)
    {
        b.ToTable("quotes", CommercialSchema.Name);
        b.Property(e => e.Number).HasMaxLength(20);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.PricingMode).HasConversion<string>().HasMaxLength(10);
        // ATD-03b: 2.200 para caber "Pedido de orçamento pelo Conecta:" + o texto do cliente (até 2.000); aumentar é aditivo.
        b.Property(e => e.Notes).HasMaxLength(QuoteRequestRules.NotesMaxLength);
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(16).HasDefaultValue(QuoteOrigin.Backoffice).HasSentinel(QuoteOrigin.Backoffice);
        b.Property(e => e.SourceAppName).HasMaxLength(80);
        b.Property(e => e.ExternalId).HasMaxLength(QuoteRequestRules.ExternalIdMaxLength);
        b.Property(e => e.ExternalHash).HasMaxLength(64);
        // ATD-03b: pedido de orçamento único por origem, aplicativo e id externo (dono = aplicativo + empresa, INT-04 CA 6).
        b.HasIndex(e => new { e.Origin, e.SourceAppId, e.ExternalId }).IsUnique().HasFilter("external_id IS NOT NULL")
            .HasDatabaseName(QuoteRequestRules.ExternalIndex);
        // Limites do pedido de orçamento (por cliente em 24 h e por empresa no dia) leem só os de aplicativo.
        b.HasIndex(e => new { e.SourceAppId, e.CreatedAt }).HasFilter("source_app_id IS NOT NULL").HasDatabaseName("ix_quotes_app_created");
        // COM-10a: textos de termos (até 20.000 caracteres, validados pelo TermsMarkup) e o congelado (JSON dos blocos).
        b.Property(e => e.TermsText).HasMaxLength(20000);
        b.Property(e => e.ContractTermsText).HasMaxLength(20000);
        b.Property(e => e.TermsFrozen).HasColumnType("jsonb");
        b.Property(e => e.TotalCost).HasPrecision(18, 2);
        b.Property(e => e.TotalPrice).HasPrecision(18, 2);
        b.Property(e => e.MarginPct).HasPrecision(9, 4);
        b.Property(e => e.LostReason).HasConversion<string>().HasMaxLength(20);
        b.Property(e => e.LostDetail).HasMaxLength(500);
        // Número com revisão (ADR 0016 adendo M7).
        b.HasIndex(e => new { e.Number, e.Revision }).IsUnique();
        b.HasIndex(e => e.Number).IsUnique().HasFilter("is_current").HasDatabaseName("ux_quotes_number_current");
        b.HasIndex(e => e.PartyId);
        // Minha pauta (DSH-04 CA 12): "Orçamentos vencendo" lê só os enviados atuais pela validade.
        b.HasIndex(e => e.ValidUntil).HasFilter("is_current AND status = 'Sent'").HasDatabaseName("ix_quotes_sent_valid_until");
    }
}

internal sealed class QuoteItemConfiguration : IEntityTypeConfiguration<QuoteItem>
{
    public void Configure(EntityTypeBuilder<QuoteItem> b)
    {
        b.ToTable("quote_items", CommercialSchema.Name);
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.Description).HasMaxLength(300);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.UnitCost).HasPrecision(18, 6);
        b.Property(e => e.Pct).HasPrecision(7, 4);
        b.Property(e => e.UnitPrice).HasPrecision(18, 2);
        b.Property(e => e.MinimumPrice).HasPrecision(18, 2);
        b.Property(e => e.PriceSource).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.PriceListName).HasMaxLength(80); // CAT-03a: snapshot do nome da tabela
        b.Property(e => e.CostOrigin).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.TaxPct).HasPrecision(7, 4);
        b.Property(e => e.CommissionPct).HasPrecision(7, 4);
        b.Property(e => e.ExpensesPct).HasPrecision(7, 4);
        // CFG-03b: o memorial aplicado ao item (só colunas anuláveis ou com padrão; nenhum dado muda).
        b.Property(e => e.ConfigurationNumber).HasMaxLength(20);
        b.Property(e => e.AppliedResultHash).HasMaxLength(64);
        b.Property(e => e.AppliedContentHash).HasMaxLength(64);
        b.Property(e => e.ConfiguredProductOverridden).HasDefaultValue(false);
        b.HasIndex(e => e.ConfigurationRootId).HasFilter("configuration_root_id IS NOT NULL").HasDatabaseName("ix_quote_items_configuration_root");
        b.Property(e => e.ConfigurationSpec).HasColumnType("jsonb"); // CFG-03d: cópia da especificação aplicada, sem custo
        b.HasIndex(e => e.RoutingTemplateId);
        b.HasOne<Quote>().WithMany().HasForeignKey(e => e.QuoteId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.QuoteId);
        b.HasIndex(e => e.ItemId);
    }
}

internal sealed class QuoteItemCostConfiguration : IEntityTypeConfiguration<QuoteItemCost>
{
    public void Configure(EntityTypeBuilder<QuoteItemCost> b)
    {
        b.ToTable("quote_item_costs", CommercialSchema.Name);
        b.Property(e => e.CostType).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Description).HasMaxLength(200);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.UnitCost).HasPrecision(18, 6);
        b.Property(e => e.Total).HasPrecision(18, 2);
        b.Property(e => e.CostSource).HasMaxLength(16);
        b.Property(e => e.Origin).HasMaxLength(20);
        b.HasOne<QuoteItem>().WithMany().HasForeignKey(e => e.QuoteItemId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.QuoteItemId);
        b.HasIndex(e => e.ItemId);
        b.HasIndex(e => e.PartyId);
        b.HasIndex(e => e.WorkCenterId);
    }
}

internal sealed class QuoteMilestoneConfiguration : IEntityTypeConfiguration<QuoteMilestone>
{
    public void Configure(EntityTypeBuilder<QuoteMilestone> b)
    {
        b.ToTable("quote_milestones", CommercialSchema.Name, t => t.HasCheckConstraint("ck_quote_milestones_trigger_stage_code", MilestoneStageCheck.Sql));
        b.Property(e => e.TriggerStageCode).HasMaxLength(1).IsFixedLength();
        b.Property(e => e.Description).HasMaxLength(120);
        b.Property(e => e.Percent).HasPrecision(7, 4);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Trigger).HasConversion<string>().HasMaxLength(10);
        b.Property(e => e.TriggerEvent).HasConversion<string>().HasMaxLength(24);
        b.HasOne<Quote>().WithMany().HasForeignKey(e => e.QuoteId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.QuoteId);
    }
}

internal sealed class CommercialParameterConfiguration : IEntityTypeConfiguration<CommercialParameter>
{
    public void Configure(EntityTypeBuilder<CommercialParameter> b)
    {
        // Nomes próprios: finance.parameters já usa pk_parameters e ix_parameters_key.
        b.ToTable("parameters", CommercialSchema.Name);
        b.HasKey(e => e.Id).HasName("pk_commercial_parameters");
        b.Property(e => e.Key).HasMaxLength(64);
        b.HasIndex(e => e.Key).IsUnique().HasDatabaseName("ix_commercial_parameters_key");
        b.Property(e => e.Value).HasPrecision(7, 4);
        b.Property(e => e.TextValue).HasMaxLength(40);
    }
}
