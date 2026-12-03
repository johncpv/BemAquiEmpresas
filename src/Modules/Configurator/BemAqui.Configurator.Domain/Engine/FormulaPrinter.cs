using System.Text;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Texto impresso de uma árvore, ou o erro de por que ela não pode ser impressa.</summary>
public sealed record PrintResult(string? Text, FormulaError? Error)
{
    public bool IsSuccess => Error is null;
}

/// <summary>
/// Impressor canônico (CA 13, revisão M-1): imprime a árvore, nunca concatena texto. Texto entre aspas duplas, número em formato
/// invariável (ponto decimal, sem zeros à direita) e parênteses só onde a precedência pede. Recusa texto com aspas, quebra de linha ou
/// caractere de controle (<c>invalid_text</c>) e árvore fora dos limites.
/// </summary>
public static class FormulaPrinter
{
    private const int CompareLevel = 1;
    private const int SumLevel = 2;
    private const int ProductLevel = 3;
    private const int NegLevel = 4;
    private const int PrimaryLevel = 5;

    public static PrintResult Print(Node tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var metrics = TreeMetrics.Measure(tree);
        if (metrics.Exceeded || metrics.Depth > EngineLimits.MaxTreeDepth)
        {
            return Fail(EngineErrorCodes.LimitExceeded, "A árvore passa dos limites de tamanho ou de profundidade da fórmula.");
        }

        var builder = new StringBuilder();
        var error = Write(tree, 0, builder);
        if (error is not null)
        {
            return new PrintResult(null, error);
        }

        return builder.Length > EngineLimits.MaxFormulaLength
            ? Fail(EngineErrorCodes.LimitExceeded, $"A fórmula impressa passa de {EngineLimits.MaxFormulaLength} caracteres.")
            : new PrintResult(builder.ToString(), null);
    }

    private static PrintResult Fail(string code, string message) => new(null, new FormulaError(code, message, 0, 0));

    private static FormulaError? Write(Node node, int minLevel, StringBuilder builder)
    {
        var level = LevelOf(node);
        var parenthesize = level < minLevel;
        if (parenthesize)
        {
            builder.Append('(');
        }

        var error = WriteBody(node, builder);
        if (error is not null)
        {
            return error;
        }

        if (parenthesize)
        {
            builder.Append(')');
        }

        return null;
    }

    private static int LevelOf(Node node) => node switch
    {
        CompareNode => CompareLevel,
        SumNode => SumLevel,
        ProductNode => ProductLevel,
        NegNode => NegLevel,
        _ => PrimaryLevel,
    };

    private static FormulaError? WriteBody(Node node, StringBuilder builder)
    {
        switch (node)
        {
            case NumberNode number:
                if (number.Value < 0)
                {
                    return new FormulaError(EngineErrorCodes.InvalidNode, "Número negativo se monta com o menos unário sobre o número.", 0, 0);
                }

                builder.Append(Numbers.Format(number.Value));
                return null;
            case TextNode text:
                if (text.Value.Length > EngineLimits.MaxTextValueLength)
                {
                    return new FormulaError(EngineErrorCodes.LimitExceeded, $"O texto passa de {EngineLimits.MaxTextValueLength} caracteres.", 0, 0);
                }

                if (TextRules.Problem(text.Value) is { } problem)
                {
                    return new FormulaError(EngineErrorCodes.InvalidText, problem, 0, 0);
                }

                builder.Append('"').Append(text.Value).Append('"');
                return null;
            case BoolNode flag:
                builder.Append(flag.Value ? "VERDADEIRO" : "FALSO");
                return null;
            case NameNode name:
                if (!Names.IsValidKey(name.Name))
                {
                    return new FormulaError(EngineErrorCodes.InvalidNode, $"'{Names.Safe(name.Name)}' não é um nome de valor válido.", 0, 0);
                }

                builder.Append(name.Name);
                return null;
            case NegNode neg:
                builder.Append('-');
                return Write(neg.Operand, PrimaryLevel, builder);
            case SumNode sum:
                return WriteTerms(sum, builder);
            case ProductNode product:
                return WriteFactors(product, builder);
            case CompareNode compare:
            {
                var left = Write(compare.Left, SumLevel, builder);
                if (left is not null)
                {
                    return left;
                }

                builder.Append(' ').Append(Symbol(compare.Operator)).Append(' ');
                return Write(compare.Right, SumLevel, builder);
            }

            case CallNode call:
                return WriteCall(call, builder);
            default:
                return new FormulaError(EngineErrorCodes.InvalidNode, "Elemento de fórmula desconhecido.", 0, 0);
        }
    }

    private static FormulaError? WriteTerms(SumNode sum, StringBuilder builder)
    {
        if (sum.Terms.Count < 2 || sum.Terms[0].Subtract)
        {
            return new FormulaError(EngineErrorCodes.InvalidNode, "Soma precisa de dois ou mais termos, e o primeiro não é subtraído.", 0, 0);
        }

        for (var i = 0; i < sum.Terms.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(sum.Terms[i].Subtract ? " - " : " + ");
            }

            var error = Write(sum.Terms[i].Operand, ProductLevel, builder);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    private static FormulaError? WriteFactors(ProductNode product, StringBuilder builder)
    {
        if (product.Factors.Count < 2 || product.Factors[0].Divide)
        {
            return new FormulaError(EngineErrorCodes.InvalidNode, "Produto precisa de dois ou mais fatores, e o primeiro não é divisor.", 0, 0);
        }

        for (var i = 0; i < product.Factors.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(product.Factors[i].Divide ? " / " : " * ");
            }

            var error = Write(product.Factors[i].Operand, NegLevel, builder);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    private static FormulaError? WriteCall(CallNode call, StringBuilder builder)
    {
        if (!Names.IsValidFunction(call.Function) || call.Function is "VERDADEIRO" or "FALSO")
        {
            return new FormulaError(EngineErrorCodes.InvalidNode, $"'{Names.Safe(call.Function)}' não é um nome de função válido.", 0, 0);
        }

        builder.Append(call.Function).Append('(');
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            if (i > 0)
            {
                builder.Append("; ");
            }

            var error = Write(call.Arguments[i], 0, builder);
            if (error is not null)
            {
                return error;
            }
        }

        builder.Append(')');
        return null;
    }

    private static string Symbol(CompareOperator op) => op switch
    {
        CompareOperator.Equal => "=",
        CompareOperator.NotEqual => "<>",
        CompareOperator.Less => "<",
        CompareOperator.LessOrEqual => "<=",
        CompareOperator.Greater => ">",
        _ => ">=",
    };
}

/// <summary>Formato dos nomes (03 §3): chave de valor em minúsculas e função em maiúsculas.</summary>
public static class Names
{
    /// <summary><c>[a-z][a-z0-9_]{0,39}</c>, sem expressão regular.</summary>
    public static bool IsValidKey(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > EngineLimits.MaxNameLength || name[0] is not (>= 'a' and <= 'z'))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary><c>[A-Z][A-Z_]{0,39}</c>.</summary>
    public static bool IsValidFunction(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > EngineLimits.MaxNameLength || name[0] is not (>= 'A' and <= 'Z'))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (c is not ((>= 'A' and <= 'Z') or '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Trecho de texto seguro para mensagem: corta no limite e troca o que não é imprimível.</summary>
    public static string Safe(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var c in value.Length > 60 ? value[..60] : value)
        {
            builder.Append(c is >= ' ' and <= '~' ? c : '?');
        }

        return builder.ToString();
    }
}
