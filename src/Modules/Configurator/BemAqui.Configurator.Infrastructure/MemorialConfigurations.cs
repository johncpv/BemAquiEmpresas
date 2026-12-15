using System.Text.Json;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Memorials;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Configurator.Infrastructure;

/// <summary>
/// Memorial de cálculo (02-modelo-de-dados §2.2, CFG-03a): uma raiz por memorial com o número <c>CFG-AAAA-NNNN</c>, revisões únicas por raiz e uma só
/// vigente; <c>CHECK</c> de situação e de validação completa. Os documentos derivados do cálculo ficam em jsonb.
/// </summary>
internal sealed class ConfigurationConfiguration : IEntityTypeConfiguration<Configuration>
{
    public void Configure(EntityTypeBuilder<Configuration> b)
    {
        b.ToTable("configurations", ConfiguratorSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_configurations_status", "status IN ('Suggested', 'Validated', 'Superseded', 'Cancelled')");
            t.HasCheckConstraint("ck_configurations_origin", "origin IN ('Quote', 'Project', 'Standalone')");
            // Validado (e o substituído, que já foi validado) exige quem, quando e o hash do que foi assinado.
            t.HasCheckConstraint("ck_configurations_validated", "status NOT IN ('Validated', 'Superseded') OR (validated_at IS NOT NULL AND validated_hash IS NOT NULL)");
            t.HasCheckConstraint("ck_configurations_cancelled", "status <> 'Cancelled' OR (cancelled_at IS NOT NULL AND cancel_reason IS NOT NULL)");
            t.HasCheckConstraint("ck_configurations_revision", "revision >= 0");
        });
        b.Property(e => e.Number).HasMaxLength(30);
        b.Property(e => e.DefinitionHash).HasMaxLength(64);
        b.Property(e => e.ResultHash).HasMaxLength(64);
        b.Property(e => e.ValidatedHash).HasMaxLength(64);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.ProductPending).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.ProductReason).HasMaxLength(Configuration.ReasonMax);
        b.Property(e => e.ProductDefinedReason).HasMaxLength(Configuration.ReasonMax);
        b.Property(e => e.ValidationNotes).HasMaxLength(Configuration.NotesMax);
        b.Property(e => e.ResponsibleRegister).HasMaxLength(Configuration.RegisterMax);
        b.Property(e => e.CancelReason).HasMaxLength(Configuration.ReasonMax);
        b.Property(e => e.Values).HasColumnType("jsonb");
        b.Property(e => e.Specification).HasColumnType("jsonb");
        b.Property(e => e.Explanation).HasColumnType("jsonb");
        b.Property(e => e.Notes).HasColumnType("jsonb");
        b.Property(e => e.Inputs).HasColumnType("jsonb").HasConversion(
            v => ConfiguratorSchema.Write(v),
            s => JsonSerializer.Deserialize<List<AnswerDoc>>(s, ConfiguratorSchema.Json) ?? new List<AnswerDoc>(),
            new ValueComparer<List<AnswerDoc>>((x, y) => ConfiguratorSchema.Write(x) == ConfiguratorSchema.Write(y), v => ConfiguratorSchema.Write(v).GetHashCode(StringComparison.Ordinal), v => v.ToList()));
        b.Property(e => e.EstimatedKeys).HasColumnType("jsonb").HasConversion(
            v => ConfiguratorSchema.Write(v),
            s => JsonSerializer.Deserialize<List<string>>(s, ConfiguratorSchema.Json) ?? new List<string>(),
            new ValueComparer<List<string>>((x, y) => x!.SequenceEqual(y!), v => string.Join('|', v).GetHashCode(StringComparison.Ordinal), v => v.ToList()));
        b.Property(e => e.UnvalidatedConstants).HasColumnType("jsonb").HasConversion(
            v => ConfiguratorSchema.Write(v),
            s => JsonSerializer.Deserialize<List<string>>(s, ConfiguratorSchema.Json) ?? new List<string>(),
            new ValueComparer<List<string>>((x, y) => x!.SequenceEqual(y!), v => string.Join('|', v).GetHashCode(StringComparison.Ordinal), v => v.ToList()));
        b.HasIndex(e => new { e.RootId, e.Revision }).IsUnique().HasDatabaseName(ConfigurationRules.RevisionIndex);
        b.HasIndex(e => e.RootId, ConfigurationRules.CurrentIndex).IsUnique().HasFilter("is_current").HasDatabaseName(ConfigurationRules.CurrentIndex);
        b.HasIndex(e => new { e.Number, e.Revision }).IsUnique().HasDatabaseName("ux_configurations_number_revision");
        b.HasIndex(e => new { e.Status, e.IsCurrent }).HasDatabaseName("ix_configurations_status_current");
        b.HasIndex(e => e.QuoteItemId).HasFilter("quote_item_id IS NOT NULL").HasDatabaseName("ix_configurations_quote_item");
        b.HasIndex(e => e.CalculatedBy).HasDatabaseName("ix_configurations_calculated_by");
    }
}

/// <summary>Linha do memorial: quantidade <c>numeric(18,4)</c> na unidade de estoque, perda <c>numeric(7,4)</c>; o item não repete entre as linhas sem pendência.</summary>
internal sealed class ConfigurationLineConfiguration : IEntityTypeConfiguration<ConfigurationLine>
{
    public void Configure(EntityTypeBuilder<ConfigurationLine> b)
    {
        b.ToTable("configuration_lines", ConfiguratorSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_configuration_lines_quantity", "quantity IS NULL OR quantity > 0");
            t.HasCheckConstraint("ck_configuration_lines_source", "source IN ('Rule', 'Manual')");
        });
        b.Property(e => e.GroupName).HasMaxLength(80);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.OriginalQuantity).HasPrecision(18, 4);
        b.Property(e => e.ScrapPct).HasPrecision(7, 4);
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(8);
        b.Property(e => e.Pending).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.OriginalPending).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.PendingCode).HasMaxLength(60);
        b.Property(e => e.PendingReason).HasMaxLength(Configuration.ReasonMax);
        b.Property(e => e.OverrideReason).HasMaxLength(Configuration.ReasonMax);
        b.Property(e => e.RuleIds).HasColumnType("jsonb").HasConversion(
            v => ConfiguratorSchema.Write(v),
            s => JsonSerializer.Deserialize<List<Guid>>(s, ConfiguratorSchema.Json) ?? new List<Guid>(),
            new ValueComparer<List<Guid>>((x, y) => x!.SequenceEqual(y!), v => v.Count, v => v.ToList()));
        b.Ignore(e => e.IsAdjusted);
        b.HasOne<Configuration>().WithMany().HasForeignKey(e => e.ConfigurationId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ConfigurationId, e.Sequence }).HasDatabaseName("ix_configuration_lines_configuration");
        b.HasIndex(e => new { e.ConfigurationId, e.ItemId }).IsUnique().HasFilter("item_id IS NOT NULL AND pending = 'None' AND NOT is_removed")
            .HasDatabaseName(ConfigurationRules.LineItemIndex);
    }
}

internal sealed class ConfigurationCheckConfiguration : IEntityTypeConfiguration<ConfigurationCheck>
{
    public void Configure(EntityTypeBuilder<ConfigurationCheck> b)
    {
        b.ToTable("configuration_checks", ConfiguratorSchema.Name);
        b.Property(e => e.Severity).HasConversion<string>().HasMaxLength(8);
        b.Property(e => e.State).HasConversion<string>().HasMaxLength(8);
        b.Property(e => e.Label).HasMaxLength(300);
        b.Property(e => e.Message).HasMaxLength(500);
        b.Ignore(e => e.Passed);
        b.HasOne<Configuration>().WithMany().HasForeignKey(e => e.ConfigurationId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.ConfigurationId).HasDatabaseName("ix_configuration_checks_configuration");
    }
}
