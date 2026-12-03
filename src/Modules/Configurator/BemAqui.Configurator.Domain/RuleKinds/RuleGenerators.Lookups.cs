using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

internal static partial class RuleGenerators
{
    private static TableDef? ResolveTable(RuleContext c, FieldReader f, TableKind kind, out string label)
    {
        label = string.Empty;
        var field = f.PathOf("table");
        if (f.Id("table") is not { } id || c.Scope.Table(id) is not { } scoped)
        {
            c.Error(RuleErrorCodes.UnknownReference, "A tabela não existe nesta definição.", field);
            return null;
        }

        if (scoped.Table.Kind != kind)
        {
            c.Error(RuleErrorCodes.InvalidValue, kind == TableKind.Range ? "A tabela precisa ser por faixa." : "A tabela precisa ser exata, pela combinação de colunas.", field);
            return null;
        }

        label = scoped.Label;
        return scoped.Table;
    }

    /// <summary>A coluna de resultado: do tipo que o lugar aceita (número na quantidade, item no item e no produto, número ou texto no cálculo).</summary>
    private static ColumnDef? ResolveColumn(RuleContext c, FieldReader f, TableDef table)
    {
        var field = f.PathOf("column");
        var key = f.Text("column")!;
        var column = table.Columns.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.Ordinal));
        if (column is null)
        {
            c.Error(RuleErrorCodes.InvalidValue, "A coluna não existe na tabela.", field);
            return null;
        }

        if (column.Role != ColumnRole.Value)
        {
            c.Error(RuleErrorCodes.InvalidValue, "Escolha uma coluna de resultado.", field);
            return null;
        }

        var fits = c.Site switch
        {
            RuleSite.Quantity => column.Type == FormulaType.Number,
            RuleSite.Item or RuleSite.Product => column.Type == FormulaType.Item,
            _ => column.Type is FormulaType.Number or FormulaType.Text,
        };
        if (!fits)
        {
            c.Error(EngineErrorCodes.TypeMismatch, $"A coluna '{key}' é {Phrases.TypeName(column.Type)}, e aqui o resultado não pode ser.", field);
            return null;
        }

        return column;
    }

    public static RuleBuilt? PickByRange(RuleContext c, FieldReader f)
    {
        var table = ResolveTable(c, f, TableKind.Range, out var label);
        var column = table is null ? null : ResolveColumn(c, f, table);
        var value = f.Operand("value");
        if (table is null || column is null || value is null)
        {
            return null;
        }

        var tree = Formula.Call("BUSCAR_FAIXA", Formula.Name(table.Key), Formula.Name(column.Key), value.Node);
        return new RuleBuilt(tree, $"da tabela {label}, coluna {column.Key}, pelo {value.Phrase}", column.Type);
    }

    public static RuleBuilt? PickByCombination(RuleContext c, FieldReader f)
    {
        var table = ResolveTable(c, f, TableKind.Exact, out var label);
        var column = table is null ? null : ResolveColumn(c, f, table);
        if (table is null || column is null)
        {
            return null;
        }

        var lookups = table.Columns.Where(x => x.Role == ColumnRole.Lookup).ToList();
        if (f.Count("keys") != lookups.Count)
        {
            c.Error(RuleErrorCodes.InvalidValue, $"A tabela procura por {lookups.Count} coluna(s): escolha uma pergunta ou cálculo para cada uma, na ordem da tabela.", f.PathOf("keys"));
            return null;
        }

        var keys = f.Refs("keys", i => lookups[i].Type);
        if (keys.Any(k => k is null))
        {
            return null;
        }

        var tree = Formula.Call("BUSCAR", [Formula.Name(table.Key), Formula.Name(column.Key), .. keys.Select(k => k!.Node)]);
        return new RuleBuilt(tree, $"da tabela {label}, por {Phrases.Join([.. keys.Select(k => k!.Phrase)])}", column.Type);
    }
}
