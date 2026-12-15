using System.Globalization;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Operadores de comparação (03 §4).</summary>
public enum CompareOperator
{
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
}

/// <summary>
/// Nó da árvore de uma fórmula. A árvore é derivada do texto (nunca persistida nem aceita de fora, revisão A-1) e é imutável. O trecho
/// do texto (<see cref="Start"/> e <see cref="End"/>) serve às mensagens de erro e não entra na igualdade estrutural
/// (<see cref="NodeEquality"/>).
/// </summary>
public abstract class Node
{
    private protected Node(int start, int end, IReadOnlyList<Node> children)
    {
        Start = start;
        End = end;
        Children = children;
    }

    public int Start { get; }

    public int End { get; }

    /// <summary>Filhos na ordem de avaliação.</summary>
    public IReadOnlyList<Node> Children { get; }
}

public sealed class NumberNode : Node
{
    public NumberNode(decimal value, int start = 0, int end = 0)
        : base(start, end, [])
    {
        Value = Numbers.Normalize(value);
    }

    /// <summary>Número normalizado (sem zeros à direita): 1,0 e 1,00 são o mesmo número (CA 10).</summary>
    public decimal Value { get; }
}

public sealed class TextNode : Node
{
    public TextNode(string value, int start = 0, int end = 0)
        : base(start, end, [])
    {
        Value = value ?? throw new ArgumentNullException(nameof(value));
    }

    public string Value { get; }
}

public sealed class BoolNode : Node
{
    public BoolNode(bool value, int start = 0, int end = 0)
        : base(start, end, [])
    {
        Value = value;
    }

    public bool Value { get; }
}

public sealed class NameNode : Node
{
    public NameNode(string name, int start = 0, int end = 0)
        : base(start, end, [])
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
    }

    public string Name { get; }
}

/// <summary>Menos unário. Número negativo nunca é literal: é <see cref="NegNode"/> sobre o número.</summary>
public sealed class NegNode : Node
{
    public NegNode(Node operand, int start = 0, int end = 0)
        : base(start, end, [operand ?? throw new ArgumentNullException(nameof(operand))])
    {
        Operand = operand;
    }

    public Node Operand { get; }
}

public readonly record struct SumTerm(bool Subtract, Node Operand);

/// <summary>Soma e subtração n-ária: <c>a + b - c</c> é um só nó (revisão M-5). O primeiro termo nunca é subtraído.</summary>
public sealed class SumNode : Node
{
    public SumNode(IReadOnlyList<SumTerm> terms, int start = 0, int end = 0)
        : base(start, end, [.. (terms ?? throw new ArgumentNullException(nameof(terms))).Select(t => t.Operand)])
    {
        Terms = terms;
    }

    public IReadOnlyList<SumTerm> Terms { get; }
}

public readonly record struct ProductFactor(bool Divide, Node Operand);

/// <summary>Produto e divisão n-ária, avaliada da esquerda para a direita. O primeiro fator nunca é divisor.</summary>
public sealed class ProductNode : Node
{
    public ProductNode(IReadOnlyList<ProductFactor> factors, int start = 0, int end = 0)
        : base(start, end, [.. (factors ?? throw new ArgumentNullException(nameof(factors))).Select(f => f.Operand)])
    {
        Factors = factors;
    }

    public IReadOnlyList<ProductFactor> Factors { get; }
}

public sealed class CompareNode : Node
{
    public CompareNode(CompareOperator op, Node left, Node right, int start = 0, int end = 0)
        : base(start, end, [left ?? throw new ArgumentNullException(nameof(left)), right ?? throw new ArgumentNullException(nameof(right))])
    {
        Operator = op;
        Left = left;
        Right = right;
    }

    public CompareOperator Operator { get; }

    public Node Left { get; }

    public Node Right { get; }
}

/// <summary>Chamada de função da lista fechada (03 §5). O nome é conferido pelo checador, não pelo analisador.</summary>
public sealed class CallNode : Node
{
    public CallNode(string function, IReadOnlyList<Node> arguments, int start = 0, int end = 0)
        : base(start, end, arguments ?? throw new ArgumentNullException(nameof(arguments)))
    {
        Function = function ?? throw new ArgumentNullException(nameof(function));
    }

    public string Function { get; }

    public IReadOnlyList<Node> Arguments => Children;
}

/// <summary>
/// Montagem de árvore em memória, usada pelos geradores das regras prontas (CFG-01c, revisão M-1). Não existe API que monte fórmula
/// concatenando texto: a árvore é impressa por <see cref="FormulaPrinter"/>, que recusa texto com aspas e caractere de controle.
/// </summary>
public static class Formula
{
    /// <summary>Número; o negativo vira <see cref="NegNode"/> sobre o valor absoluto.</summary>
    public static Node Number(decimal value) =>
        value < 0 ? new NegNode(new NumberNode(-value)) : new NumberNode(value);

    public static Node Text(string value) => new TextNode(value);

    public static Node Bool(bool value) => new BoolNode(value);

    public static Node Name(string name) => new NameNode(name);

    public static Node Neg(Node operand) => new NegNode(operand);

    public static Node Sum(params (bool Subtract, Node Operand)[] terms) =>
        new SumNode([.. (terms ?? throw new ArgumentNullException(nameof(terms))).Select(t => new SumTerm(t.Subtract, t.Operand))]);

    public static Node Add(params Node[] operands) =>
        new SumNode([.. (operands ?? throw new ArgumentNullException(nameof(operands))).Select(o => new SumTerm(false, o))]);

    public static Node Multiply(params Node[] operands) =>
        new ProductNode([.. (operands ?? throw new ArgumentNullException(nameof(operands))).Select(o => new ProductFactor(false, o))]);

    public static Node Product(params (bool Divide, Node Operand)[] factors) =>
        new ProductNode([.. (factors ?? throw new ArgumentNullException(nameof(factors))).Select(f => new ProductFactor(f.Divide, f.Operand))]);

    public static Node Compare(CompareOperator op, Node left, Node right) => new CompareNode(op, left, right);

    public static Node Call(string function, params Node[] arguments) => new CallNode(function, arguments ?? throw new ArgumentNullException(nameof(arguments)));

    public static Node Item(string code) => Call("ITEM", Text(code));
}

/// <summary>Tamanho de uma árvore: nós e profundidade (uma só definição, revisão M-5).</summary>
public readonly record struct TreeMetrics(int Nodes, int Depth, bool Exceeded)
{
    /// <summary>
    /// Mede sem recursão (pilha explícita) e para ao passar de <paramref name="maxNodes"/>: árvore montada na mão nunca estoura a pilha
    /// de quem a mede. Profundidade = arestas da raiz à folha mais distante; <c>a + b + c</c> tem profundidade 1 (CA 9).
    /// </summary>
    public static TreeMetrics Measure(Node root, int maxNodes = EngineLimits.MaxNodes)
    {
        ArgumentNullException.ThrowIfNull(root);
        var stack = new Stack<(Node Node, int Depth)>();
        stack.Push((root, 0));
        var nodes = 0;
        var depth = 0;
        while (stack.Count > 0)
        {
            var (node, level) = stack.Pop();
            nodes++;
            if (nodes > maxNodes)
            {
                return new TreeMetrics(nodes, Math.Max(depth, level), true);
            }

            depth = Math.Max(depth, level);
            foreach (var child in node.Children)
            {
                stack.Push((child, level + 1));
            }
        }

        return new TreeMetrics(nodes, depth, false);
    }
}

/// <summary>Igualdade estrutural de duas árvores, sem olhar o trecho do texto. Iterativa.</summary>
public static class NodeEquality
{
    public static bool Equal(Node a, Node b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var stack = new Stack<(Node A, Node B)>();
        stack.Push((a, b));
        var visited = 0;
        while (stack.Count > 0)
        {
            var (x, y) = stack.Pop();
            if (++visited > EngineLimits.MaxNodes * 4)
            {
                return false;
            }

            if (x.Children.Count != y.Children.Count || !SameShape(x, y))
            {
                return false;
            }

            for (var i = 0; i < x.Children.Count; i++)
            {
                stack.Push((x.Children[i], y.Children[i]));
            }
        }

        return true;
    }

    private static bool SameShape(Node x, Node y) => (x, y) switch
    {
        (NumberNode n, NumberNode m) => n.Value == m.Value,
        (TextNode n, TextNode m) => string.Equals(n.Value, m.Value, StringComparison.Ordinal),
        (BoolNode n, BoolNode m) => n.Value == m.Value,
        (NameNode n, NameNode m) => string.Equals(n.Name, m.Name, StringComparison.Ordinal),
        (CompareNode n, CompareNode m) => n.Operator == m.Operator,
        (CallNode n, CallNode m) => string.Equals(n.Function, m.Function, StringComparison.Ordinal),
        (SumNode n, SumNode m) => n.Terms.Select(t => t.Subtract).SequenceEqual(m.Terms.Select(t => t.Subtract)),
        (ProductNode n, ProductNode m) => n.Factors.Select(f => f.Divide).SequenceEqual(m.Factors.Select(f => f.Divide)),
        (NegNode, NegNode) => true,
        _ => false,
    };
}

/// <summary>Aritmética de apoio do motor: normalização e formato invariável.</summary>
public static class Numbers
{
    /// <summary>Remove os zeros à direita: 1,0 e 1,00 viram 1 (para a impressão e para o hash, revisão M-5).</summary>
    public static decimal Normalize(decimal value) => value / 1.0000000000000000000000000000m;

    /// <summary>Formato invariável do motor: ponto decimal, sem separador de milhar e sem zeros à direita, em qualquer cultura.</summary>
    public static string Format(decimal value) => Normalize(value).ToString(CultureInfo.InvariantCulture);

    /// <summary>Normalização da versão 1 (CA 20): 12 casas, meio para longe do zero, antes de teto, piso e comparação.</summary>
    public static decimal Normalize12(decimal value) =>
        Math.Round(value, EngineLimits.NormalizationDecimals, MidpointRounding.AwayFromZero);
}
