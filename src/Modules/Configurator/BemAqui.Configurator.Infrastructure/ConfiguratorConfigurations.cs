using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Registry;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Configurator.Infrastructure;

internal static class ConfiguratorSchema
{
    public const string Name = "configurator";

    /// <summary>Formato do jsonb: camelCase, enum em texto e nulos gravados; o mesmo do contrato da API.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static T Read<T>(string text)
        where T : new() => JsonSerializer.Deserialize<T>(text, Json) ?? new T();
}

internal sealed class ProductConfiguratorConfiguration : IEntityTypeConfiguration<ProductConfigurator>
{
    public void Configure(EntityTypeBuilder<ProductConfigurator> b)
    {
        b.ToTable("configurators", ConfiguratorSchema.Name);
        b.Property(e => e.Code).HasMaxLength(RegistryLimits.CodeMax);
        b.Property(e => e.Name).HasMaxLength(RegistryLimits.NameMax);
        b.Property(e => e.Description).HasMaxLength(RegistryLimits.DescriptionMax);
        b.Property(e => e.ResponsibilityNotice).HasMaxLength(RegistryLimits.NoticeMax);
        // CA 5: o código é único entre os não excluídos (o excluído libera o código).
        b.HasIndex(e => e.Code).IsUnique().HasFilter("NOT is_deleted").HasDatabaseName(ConfiguratorRules.CodeIndex);
    }
}

/// <summary>
/// Revisão (02-modelo-de-dados §2.1): a definição é um jsonb numa linha só. Uma liberada e um rascunho por configurador (índices únicos parciais); os
/// <c>CHECK</c>s de situação entram por SQL na migration.
/// </summary>
internal sealed class ConfiguratorRevisionConfiguration : IEntityTypeConfiguration<ConfiguratorRevision>
{
    public void Configure(EntityTypeBuilder<ConfiguratorRevision> b)
    {
        b.ToTable("configurator_revisions", ConfiguratorSchema.Name);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.DefinitionHash).HasMaxLength(64);
        b.Property(e => e.ResponsibilityNoticeAccepted).HasMaxLength(RegistryLimits.NoticeMax);
        b.Property(e => e.LastChangeSummary).HasColumnType("jsonb");
        b.Property(e => e.Definition).HasColumnType("jsonb").HasConversion(
            v => ConfiguratorSchema.Write(v),
            s => JsonSerializer.Deserialize<DefinitionDoc>(s, ConfiguratorSchema.Json) ?? DefinitionDoc.Empty,
            new ValueComparer<DefinitionDoc>((x, y) => ConfiguratorSchema.Write(x) == ConfiguratorSchema.Write(y), v => ConfiguratorSchema.Write(v).GetHashCode(StringComparison.Ordinal), v => v));
        b.HasOne<ProductConfigurator>().WithMany().HasForeignKey(e => e.ConfiguratorId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ConfiguratorId, e.Revision }).IsUnique().HasDatabaseName(ConfiguratorRules.RevisionIndex);
        b.HasIndex(e => e.ConfiguratorId, ConfiguratorRules.ReleasedIndex).IsUnique().HasFilter("status = 'Released'").HasDatabaseName(ConfiguratorRules.ReleasedIndex);
        b.HasIndex(e => e.ConfiguratorId, ConfiguratorRules.DraftIndex).IsUnique().HasFilter("status = 'Draft'").HasDatabaseName(ConfiguratorRules.DraftIndex);
    }
}

internal sealed class ConfiguratorTableConfiguration : IEntityTypeConfiguration<ConfiguratorTable>
{
    public void Configure(EntityTypeBuilder<ConfiguratorTable> b)
    {
        b.ToTable("configurator_tables", ConfiguratorSchema.Name);
        b.Property(e => e.Key).HasMaxLength(40);
        b.Property(e => e.Name).HasMaxLength(RegistryLimits.LabelMax);
        b.Property(e => e.Notes).HasMaxLength(RegistryLimits.NotesMax);
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(8);
        b.Property(e => e.Columns).HasColumnType("jsonb").HasConversion(
            v => ConfiguratorSchema.Write(v),
            s => JsonSerializer.Deserialize<List<ColumnDoc>>(s, ConfiguratorSchema.Json) ?? new List<ColumnDoc>(),
            new ValueComparer<List<ColumnDoc>>((x, y) => ConfiguratorSchema.Write(x) == ConfiguratorSchema.Write(y), v => ConfiguratorSchema.Write(v).GetHashCode(StringComparison.Ordinal), v => v.ToList()));
        b.Property(e => e.Rows).HasColumnType("jsonb").HasConversion(
            v => ConfiguratorSchema.Write(v),
            s => JsonSerializer.Deserialize<List<List<string?>>>(s, ConfiguratorSchema.Json) ?? new List<List<string?>>(),
            new ValueComparer<List<List<string?>>>((x, y) => ConfiguratorSchema.Write(x) == ConfiguratorSchema.Write(y), v => ConfiguratorSchema.Write(v).GetHashCode(StringComparison.Ordinal),
                v => v.Select(r => r.ToList()).ToList()));
        b.HasOne<ConfiguratorRevision>().WithMany().HasForeignKey(e => e.RevisionId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.RevisionId, e.Key }).IsUnique().HasDatabaseName(ConfiguratorRules.TableKeyIndex);
        b.HasIndex(e => new { e.RevisionId, e.TableId }).IsUnique().HasDatabaseName("ux_configurator_tables_table_id");
    }
}

internal sealed class EngineCheckConfiguration : IEntityTypeConfiguration<EngineCheck>
{
    public void Configure(EntityTypeBuilder<EngineCheck> b)
    {
        b.ToTable("engine_checks", ConfiguratorSchema.Name);
        b.Property(e => e.Summary).HasColumnType("jsonb");
        b.HasOne<ProductConfigurator>().WithMany().HasForeignKey(e => e.ConfiguratorId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ConfiguratorRevision>().WithMany().HasForeignKey(e => e.RevisionId).OnDelete(DeleteBehavior.Restrict);
        // Uma linha por revisão e versão do motor: rodar de novo troca o relatório.
        b.HasIndex(e => new { e.RevisionId, e.ToVersion }).IsUnique().HasDatabaseName("ux_engine_checks_revision_version");
        b.HasIndex(e => new { e.ConfiguratorId, e.RanAt });
    }
}

internal sealed class EngineCheckStateConfiguration : IEntityTypeConfiguration<EngineCheckState>
{
    public void Configure(EntityTypeBuilder<EngineCheckState> b)
    {
        b.ToTable("engine_check_state", ConfiguratorSchema.Name);
        b.HasIndex(s => s.OnlyRow).IsUnique().HasDatabaseName("ux_engine_check_state_single");
    }
}
