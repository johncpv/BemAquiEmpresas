using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Do documento gravado para a definição que o motor confere e calcula. Não há caminho paralelo: quem avalia é sempre o <see cref="ConfiguratorEngine"/>.</summary>
public static class DefinitionMapper
{
    /// <summary>
    /// Monta a definição do motor. A célula de item guarda o id do item no documento e o <b>código</b> no motor (<paramref name="itemCode"/>);
    /// item que não se resolve vira o id em texto, que a checagem recusa como item desconhecido.
    /// </summary>
    public static ConfiguratorDefinition ToEngine(DefinitionDoc definition, IEnumerable<TableDoc> tables, Func<Guid, string?> itemCode)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(itemCode);
        return new ConfiguratorDefinition
        {
            Questions = definition.Questions.Select(q => new QuestionDef(q.Key, q.Kind, q.IsRequired, q.Min, q.Max, q.Options?.Select(o => o.Value).ToList())).ToList(),
            Constants = definition.Constants.Select(c => new ConstantDef(c.Key, c.Value)).ToList(),
            Tables = tables.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => Table(t, itemCode)).ToList(),
        };
    }

    private static TableDef Table(TableDoc table, Func<Guid, string?> itemCode)
    {
        var columns = table.Columns.Select(c => new ColumnDef(c.Key, c.Role, c.Kind switch
        {
            ColumnKind.Number => FormulaType.Number,
            ColumnKind.Item => FormulaType.Item,
            _ => FormulaType.Text,
        })).ToList();
        var rows = table.Rows.Select(row => (IReadOnlyList<TableCell>)row.Select((cell, i) => Cell(cell, i < table.Columns.Count ? table.Columns[i].Kind : ColumnKind.Text, itemCode)).ToList()).ToList();
        return new TableDef(table.Key, table.Kind, columns, rows);
    }

    private static TableCell Cell(string? raw, ColumnKind kind, Func<Guid, string?> itemCode)
    {
        if (raw is null)
        {
            return TableCell.Empty;
        }

        return kind switch
        {
            ColumnKind.Number => decimal.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? TableCell.Of(n) : TableCell.Empty,
            ColumnKind.Item => TableCell.Of(Guid.TryParse(raw, out var id) ? itemCode(id) ?? raw : raw),
            _ => TableCell.Of(raw),
        };
    }
}
