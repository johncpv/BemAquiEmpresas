using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>Montagem enxuta do documento "Portão sob medida" (produto fictício) para os testes do cadastro (CFG-01b).</summary>
internal static class RegistryLab
{
    public static QuestionDoc Number(string key, string label, QuestionKind kind = QuestionKind.Decimal, Guid? id = null, decimal? min = null, decimal? max = null, string? initial = null) =>
        new(id, key, label, kind, "mm", true, min, max, null, initial, "Medidas", AnsweredBy.Sales, false, true, false, null);

    public static QuestionDoc Choice(string key, string label, string[] values, Guid? id = null, string? initial = null) =>
        new(id, key, label, QuestionKind.Option, null, true, null, null, values.Select(v => new OptionDoc(v, v)).ToList(), initial, null, AnsweredBy.Sales, false, true, false, null);

    public static ConstantDoc Constant(string key, string label, decimal? value, Guid? id = null) => new(id, key, label, value, "kg", null);

    public static ColumnDoc Column(string key, ColumnRole role, ColumnKind kind = ColumnKind.Number, Guid? id = null) => new(id, key, key, kind, role, null);

    public static TableDoc Exact(string key, string[] lookups, string[] values, IReadOnlyList<IReadOnlyList<string?>> rows, Guid? id = null, uint? version = null) =>
        new(id, version, key, key, TableKind.Exact, null,
            lookups.Select(k => Column(k, ColumnRole.Lookup, ColumnKind.Text)).Concat(values.Select(k => Column(k, ColumnRole.Value))).ToList(), rows);

    public static TableDoc Range(string key, IReadOnlyList<IReadOnlyList<string?>> rows, Guid? id = null) =>
        new(id, null, key, key, TableKind.Range, null, [Column("ate", ColumnRole.Upto), Column("valor", ColumnRole.Value)], rows);

    public static IReadOnlyList<string?> Row(params string?[] cells) => cells;

    public static DefinitionDoc Doc(IEnumerable<QuestionDoc>? questions = null, IEnumerable<ConstantDoc>? constants = null) =>
        new(DefinitionDoc.CurrentSchemaVersion, (questions ?? []).ToList(), (constants ?? []).ToList());

    public static (ValidatedContent Content, ValidationBag Bag) Validate(DefinitionDoc doc, IReadOnlyList<TableDoc>? tables = null, ValidationContext? context = null)
    {
        var bag = new ValidationBag();
        var content = DefinitionValidator.Validate(doc, tables ?? [], context ?? Context(), bag);
        return (content, bag);
    }

    public static ValidationContext Context(DefinitionDoc? existing = null, DefinitionDoc? reference = null, IEnumerable<TableDoc>? existingTables = null, IEnumerable<TableDoc>? referenceTables = null) =>
        new()
        {
            NewId = Guid.CreateVersion7,
            Existing = existing ?? DefinitionDoc.Empty,
            Reference = reference,
            ExistingTables = (existingTables ?? []).ToDictionary(t => t.Id!.Value),
            ReferenceTables = (referenceTables ?? []).ToDictionary(t => t.Id!.Value),
        };
}
