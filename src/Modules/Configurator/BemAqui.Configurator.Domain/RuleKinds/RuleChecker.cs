using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

/// <summary>
/// Passa a árvore gerada pela mesma impressão e checagem estática de uma fórmula livre (CA 7): imprime, relê o texto, confere que a
/// releitura é a mesma árvore e confere o texto numa definição mínima feita só com o que a fórmula usa. Nenhum caminho paralelo de avaliação.
/// </summary>
internal static class RuleChecker
{
    private const string ProbeKey = "zz_regra_pronta";
    private const string StubItemCode = "zz_item_de_calculo";

    public static (string Formula, FormulaType Type)? Run(RuleContext c, Node tree, FormulaType? expected, string field, Func<string, ParseResult>? reader = null)
    {
        var print = FormulaPrinter.Print(tree);
        if (!print.IsSuccess)
        {
            c.Error(print.Error!.Code, print.Error.Message, field);
            return null;
        }

        var formula = print.Text!;
        var parsed = (reader ?? FormulaParser.Parse)(formula);
        if (!parsed.IsSuccess || !NodeEquality.Equal(tree, parsed.Tree!))
        {
            c.Error(RuleErrorCodes.GeneratorDefect, "A regra gerou uma fórmula que não se lê de volta igual. Avise o suporte.", field);
            return null;
        }

        var used = DefinitionChecker.UsedNameList(tree);
        var stubItem = StubItemCode;
        var texts = TextsOf(tree);
        while (texts.Contains(stubItem) || c.Scope.Items.FindByCode(stubItem) is not null)
        {
            stubItem += "_x";
        }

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
                    calculations.Add(new CalculationDef(value.Key, Stub(value.Type, stubItem)));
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
        var check = ConfiguratorEngine.Check(definition, new CatalogLookup(c.Scope.Items, stubItem));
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
    private static string Stub(FormulaType type, string stubItem) => type switch
    {
        FormulaType.Number => "0",
        FormulaType.Text => "\"x\"",
        FormulaType.Logical => "VERDADEIRO",
        FormulaType.Item => $"ITEM(\"{stubItem}\")",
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

    private static HashSet<string> TextsOf(Node tree)
    {
        var texts = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<Node>();
        stack.Push(tree);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is TextNode text)
            {
                texts.Add(text.Value);
            }

            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }

        return texts;
    }

    /// <summary>O catálogo, mais um item de mentira (código que a árvore não usa) para o cálculo do tipo item ter tipo item de verdade.</summary>
    private sealed class CatalogLookup(IRuleItemCatalog catalog, string stubItem) : IItemLookup
    {
        private static readonly ItemInfo Stub = new(Guid.Empty, string.Empty, true, Guid.Empty);

        public ItemInfo? Find(string code) => code == stubItem ? Stub with { Code = code } : catalog.FindByCode(code)?.Info;
    }
}
