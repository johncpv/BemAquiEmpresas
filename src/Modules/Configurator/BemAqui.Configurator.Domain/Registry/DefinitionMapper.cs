using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Do documento gravado para a definição que o motor confere e calcula. Não há caminho paralelo: quem avalia é sempre o <see cref="ConfiguratorEngine"/>.</summary>
public static class DefinitionMapper
{
    /// <summary>
    /// Monta a definição do motor. A célula de item guarda o id do item no documento e o <b>código</b> no motor (<paramref name="itemCode"/>);
    /// item que não se resolve vira o id em texto, que a checagem recusa como item desconhecido.
    /// </summary>
    public static ConfiguratorDefinition ToEngine(DefinitionDoc definition, IEnumerable<TableDoc> tables, Func<Guid, string?> itemCode, bool includeBroken = false)
    {
        var baseDefinition = ToEngineBase(definition, tables, itemCode);
        var constantKeys = definition.Constants.Where(c => c.Id is not null).ToDictionary(c => c.Id!.Value, c => c.Key);
        var calculations = new List<CalculationDef>();
        foreach (var variable in definition.Variables)
        {
            // Cálculo sem fórmula (regra com erro) entra como valor qualquer só para os outros nomes não virarem erro em cascata.
            if (variable.Formula is not null || includeBroken)
            {
                calculations.Add(new CalculationDef(variable.Key, includeBroken && variable.HasIssues ? "CONSULTAR(\"regra com erro\")" : variable.Formula ?? "CONSULTAR(\"regra com erro\")"));
            }
        }

        var rules = definition.Lines
            .Where(l => l.Id is not null && l.Item?.Formula is not null && l.Quantity?.Formula is not null && !(includeBroken && l.HasIssues))
            .Select(l => new MaterialRuleDef(
                l.Id!.Value, l.Item!.Formula!, l.Quantity!.Formula!, l.When?.Formula, ScrapOf(l, constantKeys), l.GroupName, l.UnitId))
            .ToList();
        var checks = definition.Checks
            .Where(c => c.Id is not null && c.Formula is not null && !(includeBroken && c.HasIssues))
            .Select(c => new CheckDef(c.Id!.Value, c.Formula!, c.Severity, c.Message))
            .ToList();
        // CFG-06: regra de roteiro sem fórmula na parte que tem (ficou "Com erro") não entra no motor; a etapa fica com o roteiro.
        var routing = definition.RoutingRules
            .Where(r => r.Id is not null && !(includeBroken && r.HasIssues) && (r.When is null || r.When.Formula is not null) && (r.Hours is null || r.Hours.Formula is not null))
            .Select(r => new RoutingRuleDef(r.Id!.Value, r.Code, r.When?.Formula, r.Hours?.Formula))
            .ToList();
        return baseDefinition with
        {
            Calculations = calculations,
            Product = definition.ProductRule?.Formula is { } product && !(includeBroken && definition.ProductRule.HasIssues) ? new ProductRuleDef(product) : null,
            Rules = rules,
            Checks = checks,
            Routing = routing,
        };
    }

    private static string? ScrapOf(LineDoc line, Dictionary<Guid, string> constantKeys) =>
        line.ScrapConstantId is { } constant
            ? constantKeys.GetValueOrDefault(constant)
            : line.ScrapPct is { } pct && pct != 0m ? Numbers.Format(pct) : null;

    /// <summary>Só o que o cadastro tem desde a CFG-01b: perguntas, constantes técnicas e tabelas.</summary>
    public static ConfiguratorDefinition ToEngineBase(DefinitionDoc definition, IEnumerable<TableDoc> tables, Func<Guid, string?> itemCode)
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
