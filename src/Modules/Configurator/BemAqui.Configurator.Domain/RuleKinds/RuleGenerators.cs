using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

/// <summary>
/// Os geradores da versão 1 dos tipos de regra pronta (CFG-01c). Cada um recebe os campos já conferidos pela descrição do tipo, resolve as
/// referências pelo id estável e <b>monta a árvore</b> do motor; o texto sai da impressão canônica e nunca é concatenado (revisão M-1).
/// </summary>
internal static partial class RuleGenerators
{
    private static RuleBuilt NumberResult(Node tree, string phrase) => new(tree, phrase, FormulaType.Number);

    /// <summary>O termo fica de fora da árvore quando é o padrão: omitido no formulário ou digitado igual ao padrão.</summary>
    private static bool IsDefault(Op op, decimal value) => op.IsDefault || (op.IsLiteral && op.Number == value);

    private static Node Multiply(List<Node> factors) => factors.Count == 1 ? factors[0] : Formula.Multiply([.. factors]);

    /// <summary><c>1 + valor / 100</c>: margem e perda são digitadas em % e entram como <c>/ 100</c> (03 §0).</summary>
    private static Node OnePlusPercent(Op percent) =>
        Formula.Add(Formula.Number(1), Formula.Product((false, percent.Node), (true, Formula.Number(100))));

    public static RuleBuilt? Fixed(RuleContext c, FieldReader f)
    {
        var quantity = f.Number("quantity")!.Value;
        return NumberResult(Formula.Number(quantity), Phrases.Number(quantity));
    }

    public static RuleBuilt? PerUnit(RuleContext c, FieldReader f)
    {
        var baseOp = f.Operand("base", allowLiteral: false);
        var multiplier = f.Number("multiplier") ?? 1m;
        if (baseOp is null)
        {
            return null;
        }

        var tree = multiplier == 1m ? baseOp.Node : Formula.Multiply(baseOp.Node, Formula.Number(multiplier));
        return NumberResult(tree, $"{Phrases.Number(multiplier)} por {baseOp.Phrase}");
    }

    private static readonly Dictionary<string, (string Symbol, bool Additive, bool Negative)> MathOperators = new(StringComparer.Ordinal)
    {
        ["add"] = ("+", true, false),
        ["subtract"] = ("−", true, true),
        ["multiply"] = ("×", false, false),
        ["divide"] = ("÷", false, true),
    };

    public static RuleBuilt? SimpleMath(RuleContext c, FieldReader f)
    {
        var operators = f.Choices("operators");
        var termCount = f.Count("terms");
        if (operators.Count != termCount - 1)
        {
            c.Error(RuleErrorCodes.InvalidValue, "Informe um operador entre cada par de valores.", f.PathOf("operators"));
            return null;
        }

        var group = f.Choice("group") ?? "none";
        if (termCount == 2 && group != "none")
        {
            c.Error(RuleErrorCodes.InvalidValue, "Só uma conta com 3 valores tem o que calcular primeiro.", f.PathOf("group"));
            return null;
        }

        var terms = f.OperandsWith("terms", i => i > 0 && operators[i - 1] == "divide" ? NumRule.NonZeroDivisor : NumRule.Any);
        if (terms.Any(t => t is null))
        {
            return null;
        }

        string Sym(int i) => MathOperators[operators[i]].Symbol;
        if (termCount == 2)
        {
            return NumberResult(Combine(operators[0], terms[0]!.Node, terms[1]!.Node), $"{terms[0]!.Phrase} {Sym(0)} {terms[1]!.Phrase}");
        }

        // Sem escolha, vale a precedência de sempre: "+" e "-" depois de "×" e "÷". Soma seguida de produto agrupa à direita.
        var rightFirst = group == "last_two" || (group == "none" && MathOperators[operators[0]].Additive && !MathOperators[operators[1]].Additive);
        var (t1, t2, t3) = (terms[0]!, terms[1]!, terms[2]!);
        if (rightFirst)
        {
            var tree = Combine(operators[0], t1.Node, Combine(operators[1], t2.Node, t3.Node));
            var inner = $"{t2.Phrase} {Sym(1)} {t3.Phrase}";
            return NumberResult(tree, $"{t1.Phrase} {Sym(0)} {(group == "last_two" ? $"({inner})" : inner)}");
        }

        var left = Combine(operators[1], Combine(operators[0], t1.Node, t2.Node), t3.Node);
        var first = $"{t1.Phrase} {Sym(0)} {t2.Phrase}";
        return NumberResult(left, $"{(group == "first_two" ? $"({first})" : first)} {Sym(1)} {t3.Phrase}");
    }

    /// <summary>Um operador sobre dois nós; soma ou produto à esquerda são continuados (a árvore é n-ária, revisão M-5).</summary>
    private static Node Combine(string op, Node left, Node right)
    {
        var (_, additive, negative) = MathOperators[op];
        if (additive)
        {
            var terms = left is SumNode sum ? new List<SumTerm>(sum.Terms) : new List<SumTerm> { new(false, left) };
            terms.Add(new SumTerm(negative, right));
            return new SumNode(terms);
        }

        var factors = left is ProductNode product ? new List<ProductFactor>(product.Factors) : new List<ProductFactor> { new(false, left) };
        factors.Add(new ProductFactor(negative, right));
        return new ProductNode(factors);
    }

    public static RuleBuilt? LengthWithAllowance(RuleContext c, FieldReader f)
    {
        var measure = f.Operand("measure");
        var allowance = f.Operand("allowance", NumRule.Any, 0m);
        var multiplier = f.Operand("multiplier", NumRule.Positive, 1m);
        var margin = f.Operand("margin", NumRule.NonNegative, 0m);
        if (measure is null || allowance is null || multiplier is null || margin is null)
        {
            return null;
        }

        var phrase = measure.Phrase;
        var factors = new List<Node>();
        if (IsDefault(allowance, 0m))
        {
            factors.Add(measure.Node);
        }
        else
        {
            factors.Add(Formula.Add(measure.Node, allowance.Node));
            phrase = $"({measure.Phrase} + {allowance.Phrase})";
        }

        if (!IsDefault(multiplier, 1m))
        {
            factors.Add(multiplier.Node);
            phrase += $" × {multiplier.Phrase}";
        }

        if (!IsDefault(margin, 0m))
        {
            factors.Add(OnePlusPercent(margin));
            phrase += $", com {margin.Phrase}% de margem";
        }

        return NumberResult(Multiply(factors), phrase);
    }

    public static RuleBuilt? PiecesPerLength(RuleContext c, FieldReader f)
    {
        var length = f.Operand("length");
        var size = f.Operand("size", NumRule.PositiveDivisor);
        var lines = f.Operand("lines", NumRule.Positive, 1m);
        var extras = f.Operand("extras", NumRule.NonNegative, 0m);
        if (length is null || size is null || lines is null || extras is null)
        {
            return null;
        }

        Node tree = Formula.Call("ARREDONDAR_PARA_CIMA", Formula.Product((false, length.Node), (true, size.Node)), Formula.Number(0));
        var phrase = $"peças de {size.Phrase} para cobrir {length.Phrase}";
        if (!IsDefault(lines, 1m))
        {
            tree = Formula.Multiply(tree, lines.Node);
            phrase += $", em {lines.Phrase} linhas";
        }

        if (!IsDefault(extras, 0m))
        {
            tree = Formula.Add(tree, extras.Node);
            phrase += $", mais {extras.Phrase}";
        }

        return NumberResult(tree, phrase);
    }

    public static RuleBuilt? Area(RuleContext c, FieldReader f)
    {
        var width = f.Operand("width");
        var height = f.Operand("height");
        var quantity = f.Operand("quantity", NumRule.Positive, 1m);
        var loss = f.Operand("loss", NumRule.NonNegative, 0m);
        if (width is null || height is null || quantity is null || loss is null)
        {
            return null;
        }

        var factors = new List<Node> { width.Node, height.Node };
        var phrase = $"{width.Phrase} × {height.Phrase}";
        if (!IsDefault(quantity, 1m))
        {
            factors.Add(quantity.Node);
            phrase += $" × {quantity.Phrase}";
        }

        if (!IsDefault(loss, 0m))
        {
            factors.Add(OnePlusPercent(loss));
            phrase += $", com {loss.Phrase}% de perda";
        }

        return NumberResult(Multiply(factors), phrase);
    }

    public static RuleBuilt? BasePlusFactor(RuleContext c, FieldReader f)
    {
        var fixedPart = f.Operand("fixed");
        var factor = f.Operand("factor");
        var measure = f.Operand("measure");
        if (fixedPart is null || factor is null || measure is null)
        {
            return null;
        }

        var tree = Formula.Add(fixedPart.Node, Formula.Multiply(factor.Node, measure.Node));
        return NumberResult(tree, $"{fixedPart.Phrase} + {factor.Phrase} × {measure.Phrase}");
    }

    public static RuleBuilt? MaxMin(RuleContext c, FieldReader f)
    {
        var values = f.Operands("values");
        if (values.Any(v => v is null))
        {
            return null;
        }

        var biggest = f.Choice("mode") == "max";
        var tree = Formula.Call(biggest ? "MAXIMO" : "MINIMO", [.. values.Select(v => v!.Node)]);
        return NumberResult(tree, $"o {(biggest ? "maior" : "menor")} entre {Phrases.Join([.. values.Select(v => v!.Phrase)])}");
    }

    public static RuleBuilt? InformedOrSuggested(RuleContext c, FieldReader f)
    {
        var question = f.Value("question", Allow.Ref, FormulaType.Number);
        var suggestion = f.Operand("suggestion");
        if (question is null || suggestion is null)
        {
            return null;
        }

        if (question.Source is not { Kind: ScopeValueKind.Question, Question.IsRequired: false })
        {
            c.Error(RuleErrorCodes.QuestionRequired, "Escolha uma pergunta opcional: só ela pode ficar sem resposta.", f.PathOf("question"));
            return null;
        }

        return NumberResult(Formula.Call("PADRAO", question.Node, suggestion.Node), $"{question.Phrase} informado ou, se faltar, {suggestion.Phrase}");
    }

    public static RuleBuilt? AtLeastTimes(RuleContext c, FieldReader f)
    {
        var a = f.Operand("a");
        var n = f.Operand("times");
        var b = f.Operand("b");
        if (a is null || n is null || b is null)
        {
            return null;
        }

        var tree = Formula.Compare(CompareOperator.GreaterOrEqual, a.Node, Formula.Multiply(n.Node, b.Node));
        return new RuleBuilt(tree, $"{a.Phrase} é pelo menos {n.Phrase} vezes {b.Phrase}", FormulaType.Logical);
    }

    public static RuleBuilt? WithinRange(RuleContext c, FieldReader f)
    {
        var value = f.Operand("value");
        var min = f.Operand("min");
        var max = f.Operand("max");
        if ((f.Has("min") && min is null) || (f.Has("max") && max is null) || value is null)
        {
            return null;
        }

        if (min is null && max is null)
        {
            c.Error(RuleErrorCodes.RequiredField, "Informe o mínimo, o máximo ou os dois.", f.PathOf("min"));
            return null;
        }

        if (min is { Number: { } lower } && max is { Number: { } upper } && lower > upper)
        {
            c.Error(RuleErrorCodes.InvalidValue, "O mínimo não pode ser maior que o máximo.", f.PathOf("min"));
            return null;
        }

        if (min is not null && max is not null)
        {
            var both = Formula.Call(
                "E",
                Formula.Compare(CompareOperator.GreaterOrEqual, value.Node, min.Node),
                Formula.Compare(CompareOperator.LessOrEqual, value.Node, max.Node));
            return new RuleBuilt(both, $"{value.Phrase} fica entre {min.Phrase} e {max.Phrase}", FormulaType.Logical);
        }

        return min is not null
            ? new RuleBuilt(Formula.Compare(CompareOperator.GreaterOrEqual, value.Node, min.Node), $"{value.Phrase} é pelo menos {min.Phrase}", FormulaType.Logical)
            : new RuleBuilt(Formula.Compare(CompareOperator.LessOrEqual, value.Node, max!.Node), $"{value.Phrase} é no máximo {max.Phrase}", FormulaType.Logical);
    }

    public static RuleBuilt? Free(RuleContext c, FieldReader f)
    {
        var text = f.Text("formula")!;
        var parsed = FormulaParser.Parse(text);
        if (!parsed.IsSuccess)
        {
            c.Error(parsed.Error!.Code, parsed.Error.Message, f.PathOf("formula"));
            return null;
        }

        return new RuleBuilt(parsed.Tree, text, FormulaType.Any);
    }

    public static RuleBuilt? Always(RuleContext c, FieldReader f) => new(null, "sempre", FormulaType.Logical);

    public static RuleBuilt? FixedItem(RuleContext c, FieldReader f)
    {
        var item = f.Value("item", Allow.Item);
        return item is null ? null : new RuleBuilt(item.Node, $"{item.Item!.Info.Code} - {item.Item.Name}", FormulaType.Item);
    }
}
