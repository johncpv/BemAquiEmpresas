using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

/// <summary>
/// Passa a árvore gerada pela mesma impressão e checagem estática de uma fórmula livre (CA 7): imprime, relê o texto, confere que a
/// releitura é a mesma árvore e confere o texto numa definição mínima feita só com o que a fórmula usa. Nenhum caminho paralelo de avaliação.
/// </summary>
internal static class RuleChecker
{
    private const string ProbeKey = "zz_regra_pronta";

    public static (string Formula, FormulaType Type)? Run(RuleContext c, Node tree, FormulaType? expected, string field)
    {
        var print = FormulaPrinter.Print(tree);
        if (!print.IsSuccess)
        {
            c.Error(print.Error!.Code, print.Error.Message, field);
            return null;
        }

        var formula = print.Text!;
        var parsed = FormulaParser.Parse(formula);
        if (!parsed.IsSuccess || !NodeEquality.Equal(tree, parsed.Tree!))
        {
            c.Error(RuleErrorCodes.GeneratorDefect, "A regra gerou uma fórmula que não se lê de volta igual. Avise o suporte.", field);
            return null;
        }

        var used = DefinitionChecker.UsedNameList(tree);
        var questions = new List<QuestionDef>();
        var constants = new List<ConstantDef>();
        var calculations = new List<CalculationDef>();
        foreach (var name in used)
        {
            if (c.Scope.ValueByKey(name) is not { } value)
            {
                continue;
            }

            switch (value.Kind)
            {
                case ScopeValueKind.Question:
                    questions.Add(value.Question!);
                    break;
                case ScopeValueKind.Constant:
                    constants.Add(new ConstantDef(value.Key, value.ConstantValue));
                    break;
                default:
                    calculations.Add(new CalculationDef(value.Key, Stub(value.Type)));
                    break;
            }
        }

        var probe = ProbeKey;
        while (c.Scope.ValueByKey(probe) is not null || used.Contains(probe))
        {
            probe += "_x";
        }

        calculations.Add(new CalculationDef(probe, formula, expected));
        var definition = new ConfiguratorDefinition
        {
            Questions = questions,
            Constants = constants,
            Tables = UsedTables(c, tree),
            Calculations = calculations,
        };
        var check = ConfiguratorEngine.Check(definition, new CatalogLookup(c.Scope.Items));
        if (!check.IsValid)
        {
            foreach (var issue in check.Errors)
            {
                c.Error(issue.Code, issue.Message, field);
            }

            return null;
        }

        return (formula, check.Compiled!.Calculations.Single(x => x.Key == probe).Formula.Type);
    }

    /// <summary>O cálculo é um nome com o tipo inferido: um valor qualquer do mesmo tipo basta para conferir quem o usa.</summary>
    private static string Stub(FormulaType type) => type switch
    {
        FormulaType.Number => "0",
        FormulaType.Text => "\"x\"",
        FormulaType.Logical => "VERDADEIRO",
        _ => "CONSULTAR(\"x\")",
    };

    private static List<TableDef> UsedTables(RuleContext c, Node tree)
    {
        var tables = new List<TableDef>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<Node>();
        stack.Push(tree);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is CallNode { Function: "BUSCAR" or "BUSCAR_FAIXA", Arguments: [NameNode table, ..] }
                && seen.Add(table.Name) && c.Scope.TableByKey(table.Name) is { } found)
            {
                tables.Add(found.Table);
            }

            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }

        return tables;
    }

    private sealed class CatalogLookup(IRuleItemCatalog catalog) : IItemLookup
    {
        public ItemInfo? Find(string code) => catalog.FindByCode(code)?.Info;
    }
}
