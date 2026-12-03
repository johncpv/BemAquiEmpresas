using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

internal static partial class RuleGenerators
{
    private static readonly Dictionary<string, (CompareOperator Operator, string Symbol)> Comparisons = new(StringComparer.Ordinal)
    {
        ["eq"] = (CompareOperator.Equal, "="),
        ["ne"] = (CompareOperator.NotEqual, "≠"),
        ["lt"] = (CompareOperator.Less, "<"),
        ["le"] = (CompareOperator.LessOrEqual, "≤"),
        ["gt"] = (CompareOperator.Greater, ">"),
        ["ge"] = (CompareOperator.GreaterOrEqual, "≥"),
    };

    /// <summary>Uma comparação montada: a árvore, a frase corrida e a forma curta "A = B" (combinação não permitida).</summary>
    private sealed record Condition(Node Tree, string Phrase, string Simple);

    private static Condition? Compare(RuleContext c, Op left, string op, Op right, string field)
    {
        var (@operator, symbol) = Comparisons[op];
        var equality = op is "eq" or "ne";
        switch (left.Type)
        {
            case FormulaType.Number when right.Type == FormulaType.Number:
            {
                var text = $"{left.Phrase} {symbol} {right.Phrase}";
                return new Condition(Formula.Compare(@operator, left.Node, right.Node), text, text);
            }

            case FormulaType.Text when right.Type == FormulaType.Text:
            {
                if (!equality)
                {
                    c.Error(RuleErrorCodes.InvalidValue, "Texto só se compara com \"é igual a\" ou \"é diferente de\".", field);
                    return null;
                }

                var node = right.Node;
                var shown = right.Phrase;
                if (left.Source is { Question: { Kind: QuestionKind.Option, Options: { } options } } && right.IsLiteral)
                {
                    var option = options.FirstOrDefault(o => string.Equals(o, right.Text, StringComparison.OrdinalIgnoreCase));
                    if (option is null)
                    {
                        c.Error(RuleErrorCodes.InvalidValue, $"'{right.Text}' não é uma opção da pergunta '{left.Phrase}'.", field);
                        return null;
                    }

                    if (TextRules.Problem(option) is { } problem)
                    {
                        // A opção vem da definição da pergunta, não do formulário: confere do mesmo jeito antes de virar texto da fórmula.
                        c.Error(EngineErrorCodes.InvalidText, problem, field + ".text");
                        return null;
                    }

                    node = Formula.Text(option);
                    shown = option;
                }

                return new Condition(
                    Formula.Compare(@operator, left.Node, node),
                    op == "eq" ? $"{left.Phrase} é {shown}" : $"{left.Phrase} não é {shown}",
                    $"{left.Phrase} {symbol} {shown}");
            }

            case FormulaType.Logical when right.Flag is { } flag:
            {
                if (!equality)
                {
                    c.Error(RuleErrorCodes.InvalidValue, "Sim ou não só se compara com \"é igual a\" ou \"é diferente de\".", field);
                    return null;
                }

                var wanted = (op == "eq") == flag;
                var tree = wanted ? left.Node : Formula.Call("NAO", left.Node);
                return new Condition(tree, $"{left.Phrase} {(op == "eq" ? "é" : "não é")} {right.Phrase}", $"{left.Phrase} {symbol} {right.Phrase}");
            }

            default:
                c.Error(EngineErrorCodes.TypeMismatch, $"Não dá para comparar {Phrases.TypeName(left.Type)} com {Phrases.TypeName(right.Type)}.", field);
                return null;
        }
    }

    private static Condition? ReadCondition(RuleContext c, FieldReader f)
    {
        var left = f.Value("left", Allow.Ref);
        var right = f.Value("right", Allow.Number | Allow.Text | Allow.Bool | Allow.Ref);
        return left is null || right is null ? null : Compare(c, left, f.Choice("op")!, right, f.PathOf("right"));
    }

    /// <summary>De 1 a 3 condições ligadas por "todas" (<c>E</c>) ou "qualquer uma" (<c>OU</c>).</summary>
    private static (Node Tree, string Phrase)? ReadConditions(RuleContext c, FieldReader f)
    {
        var conditions = f.List("conditions").Select(r => ReadCondition(c, r)).ToList();
        if (conditions.Count == 0 || conditions.Any(x => x is null))
        {
            return null;
        }

        var any = (f.Choice("link") ?? "all") == "any";
        var tree = conditions.Count == 1 ? conditions[0]!.Tree : Formula.Call(any ? "OU" : "E", [.. conditions.Select(x => x!.Tree)]);
        return (tree, string.Join(any ? " ou " : " e ", conditions.Select(x => x!.Phrase)));
    }

    public static RuleBuilt? OnlyWhen(RuleContext c, FieldReader f) =>
        ReadConditions(c, f) is { } read ? new RuleBuilt(read.Tree, $"só quando {read.Phrase}", FormulaType.Logical) : null;

    public static RuleBuilt? ValueByCondition(RuleContext c, FieldReader f) =>
        ByCondition(c, f, Allow.Number | Allow.Text | Allow.Bool | Allow.Ref);

    public static RuleBuilt? ItemByCondition(RuleContext c, FieldReader f) => ByCondition(c, f, Allow.Item);

    /// <summary><c>SE(cond1; v1; SE(cond2; v2; senão))</c>: todos os valores do mesmo tipo e o "senão" obrigatório.</summary>
    private static RuleBuilt? ByCondition(RuleContext c, FieldReader f, Allow allow)
    {
        var cases = f.List("cases");
        var conditions = new List<(Node Tree, string Phrase)?>();
        var values = new List<Op?>();
        foreach (var @case in cases)
        {
            conditions.Add(ReadConditions(c, @case));
            values.Add(@case.Value("value", allow));
        }

        var otherwise = f.Value("otherwise", allow);
        if (conditions.Any(x => x is null) || values.Any(x => x is null) || otherwise is null)
        {
            return null;
        }

        var type = values[0]!.Type;
        for (var i = 1; i < values.Count; i++)
        {
            if (values[i]!.Type != type)
            {
                c.Error(EngineErrorCodes.TypeMismatch, "Todos os valores precisam ser do mesmo tipo.", cases[i].PathOf("value"));
                return null;
            }
        }

        if (otherwise.Type != type)
        {
            c.Error(EngineErrorCodes.TypeMismatch, "O valor do \"senão\" precisa ser do mesmo tipo dos outros.", f.PathOf("otherwise"));
            return null;
        }

        var tree = otherwise.Node;
        for (var i = values.Count - 1; i >= 0; i--)
        {
            tree = Formula.Call("SE", conditions[i]!.Value.Tree, values[i]!.Node, tree);
        }

        var parts = values.Select((v, i) => $"{v!.Phrase} quando {conditions[i]!.Value.Phrase}").Append($"senão {otherwise.Phrase}");
        return new RuleBuilt(tree, string.Join("; ", parts), type);
    }

    public static RuleBuilt? ForbiddenCombination(RuleContext c, FieldReader f)
    {
        var pairs = new List<Condition?>();
        foreach (var pair in f.List("pairs"))
        {
            var question = pair.Value("question", Allow.Ref);
            var value = pair.Value("value", Allow.Number | Allow.Text | Allow.Bool | Allow.Ref);
            if (question is not null && question.Source is not { Kind: ScopeValueKind.Question })
            {
                c.Error(RuleErrorCodes.InvalidValue, "Escolha uma pergunta.", pair.PathOf("question"));
                pairs.Add(null);
            }
            else
            {
                pairs.Add(question is null || value is null ? null : Compare(c, question, "eq", value, pair.PathOf("value")));
            }
        }

        if (pairs.Any(x => x is null))
        {
            return null;
        }

        var tree = Formula.Call("NAO", Formula.Call("E", [.. pairs.Select(x => x!.Tree)]));
        return new RuleBuilt(tree, $"não pode {string.Join(" com ", pairs.Select(x => x!.Simple))}", FormulaType.Logical);
    }
}
