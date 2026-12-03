using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Domain.Portable;

/// <summary>De onde sai o arquivo: o cabeçalho do configurador, o conteúdo da revisão e as portas que levam id de item e de unidade para o código.</summary>
public sealed record ExportSource(
    string Code,
    string Name,
    string? Description,
    string ResponsibilityNotice,
    DefinitionDoc Definition,
    IReadOnlyList<TableDoc> Tables,
    Func<Guid, string?> ItemCode,
    Func<Guid, string?> UnitCode);

/// <summary>
/// Monta o arquivo do configurador a partir de uma revisão (CFG-02e CA 1 e 2). Só o conteúdo do documento: sem custo, usuário, tenant, id de item ou de
/// unidade, id da revisão ou do cadastro, situação de validação nem histórico. Regra pronta sai com o tipo, a versão do tipo e os campos (a fórmula e a
/// frase ficam de fora); fórmula livre sai com o texto.
/// </summary>
public static class PortableExporter
{
    public static ConfiguratorFile Export(ExportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var doc = source.Definition;
        var itemCode = source.ItemCode;
        return new ConfiguratorFile
        {
            FormatVersion = FileFormat.Current,
            EngineVersion = EngineLimits.EngineVersion,
            Configurator = new FileHeader(source.Code, source.Name, source.Description, source.ResponsibilityNotice),
            Questions = [.. doc.Questions.Select(q => q with { Extra = null })],
            Constants = [.. doc.Constants.Select(c => new FileConstant(c.Id, c.Key, c.Label, c.Value, c.UnitLabel, c.Notes))],
            Tables = [.. source.Tables.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => Table(t, itemCode))],
            Variables = [.. doc.Variables.Select(v => v with
            {
                RuleParams = Params(v, itemCode), Formula = null, Phrase = null, Issues = null, ResultType = null, Extra = null,
            })],
            ProductRule = doc.ProductRule is { } product
                ? product with { RuleParams = Params(product, itemCode), Formula = null, Phrase = null, Issues = null, ResultType = null, Extra = null }
                : null,
            Lines = [.. doc.Lines.Select(l => Line(l, itemCode, source.UnitCode))],
            Checks = [.. doc.Checks.Select(c => c with
            {
                RuleParams = Params(c, itemCode), Formula = null, Phrase = null, Issues = null, ResultType = null, Extra = null,
            })],
            Scenarios = [.. doc.Scenarios.Select(s => Scenario(s, itemCode))],
        };
    }

    private static System.Text.Json.JsonElement? Params(RuleFields fields, Func<Guid, string?> itemCode) =>
        fields.RuleParams is { } parameters ? PortableParams.ToFile(parameters, itemCode) : null;

    private static RulePartDoc? Part(RulePartDoc? part, Func<Guid, string?> itemCode) =>
        part is null ? null : part with { RuleParams = Params(part, itemCode), Formula = null, Phrase = null, Issues = null, ResultType = null, Extra = null };

    private static FileLine Line(LineDoc line, Func<Guid, string?> itemCode, Func<Guid, string?> unitCode) => new()
    {
        Id = line.Id,
        GroupName = line.GroupName,
        Item = Part(line.Item, itemCode),
        Quantity = Part(line.Quantity, itemCode),
        When = Part(line.When, itemCode),
        UnitCode = line.UnitId is { } unit ? unitCode(unit) : null,
        ScrapPct = line.ScrapPct,
        ScrapConstantId = line.ScrapConstantId,
        Notes = line.Notes,
    };

    private static FileTable Table(TableDoc table, Func<Guid, string?> itemCode)
    {
        var rows = table.Rows.Select(row => (IReadOnlyList<string?>?)row.Select((cell, i) =>
            i < table.Columns.Count && table.Columns[i].Kind == ColumnKind.Item && cell is not null
                ? Guid.TryParse(cell, out var id) ? itemCode(id) : null
                : cell).ToList()).ToList();
        return new FileTable(table.Id, table.Key, table.Name, table.Kind, table.Notes, [.. table.Columns.Select(c => c with { Extra = null })], rows);
    }

    private static FileScenario Scenario(ScenarioDoc scenario, Func<Guid, string?> itemCode) =>
        new(scenario.Id, scenario.Name, scenario.Notes, scenario.Answers?.Select(a => (ScenarioAnswerDoc?)(a with { Extra = null })).ToList(),
            scenario.Expected?.Select(e => (code: itemCode(e.ItemId), e.Quantity)).Where(e => e.code is not null).Select(e => (FileExpected?)new FileExpected(e.code, e.Quantity)).ToList());
}
