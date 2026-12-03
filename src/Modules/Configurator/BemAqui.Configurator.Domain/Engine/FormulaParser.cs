using System.Globalization;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Resultado da análise de uma fórmula: a árvore ou um erro com a posição (CA 11).</summary>
public sealed record ParseResult(Node? Tree, FormulaError? Error)
{
    public bool IsSuccess => Error is null;
}

/// <summary>
/// Analisador da linguagem de fórmulas (03 §6): tokenizador escrito à mão, caractere a caractere, e descendente recursivo com contador
/// de aninhamento e de nós. Nunca lança para o chamador: devolve a árvore ou o erro com a posição. A árvore sai n-ária (somas e
/// produtos são um nó só) e dentro dos limites de tamanho, profundidade e nós.
/// </summary>
public static class FormulaParser
{
    public static ParseResult Parse(string? text)
    {
        if (text is null || (text.Length <= EngineLimits.MaxFormulaLength && text.AsSpan().Trim().Length == 0))
        {
            return Fail(EngineErrorCodes.FormulaSyntax, "A fórmula está vazia.", 0, 0);
        }

        if (text.Length > EngineLimits.MaxFormulaLength)
        {
            return Fail(EngineErrorCodes.LimitExceeded, $"A fórmula passa de {EngineLimits.MaxFormulaLength} caracteres.", EngineLimits.MaxFormulaLength, text.Length);
        }

        try
        {
            var parser = new Parser(text);
            var tree = parser.ParseAll();
            var metrics = TreeMetrics.Measure(tree);
            return metrics.Exceeded || metrics.Depth > EngineLimits.MaxTreeDepth
                ? Fail(EngineErrorCodes.LimitExceeded, metrics.Exceeded
                    ? $"A fórmula passa de {EngineLimits.MaxNodes} elementos."
                    : $"A fórmula passa de {EngineLimits.MaxTreeDepth} níveis de profundidade.", tree.Start, tree.End)
                : new ParseResult(tree, null);
        }
        catch (SyntaxAbort abort)
        {
            return new ParseResult(null, abort.Error);
        }
    }

    private static ParseResult Fail(string code, string message, int start, int end) => new(null, new FormulaError(code, message, start, end));

    private sealed class SyntaxAbort(FormulaError error) : Exception(error.Message)
    {
        public FormulaError Error { get; } = error;
    }

    private enum TokenKind
    {
        End,
        Number,
        Text,
        Name,
        Function,
        True,
        False,
        LeftParen,
        RightParen,
        Semicolon,
        Plus,
        Minus,
        Star,
        Slash,
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual,
    }

    private readonly record struct Token(TokenKind Kind, int Start, int End, string? Text = null, decimal Number = 0);

    private sealed class Parser
    {
        private readonly string _text;
        private int _position;
        private int _nodes;
        private Token _current;

        public Parser(string text)
        {
            _text = text;
            _current = Next();
        }

        public Node ParseAll()
        {
            var tree = ParseFormula(0);
            if (_current.Kind != TokenKind.End)
            {
                throw Error(_current, _current.Kind == TokenKind.Semicolon
                    ? "O ponto e vírgula só separa argumentos de função."
                    : "Esperava o fim da fórmula, mas há mais texto.");
            }

            return tree;
        }

        // ---- sintaxe ----

        private Node ParseFormula(int level)
        {
            if (level > EngineLimits.MaxNesting)
            {
                throw new SyntaxAbort(new FormulaError(EngineErrorCodes.LimitExceeded, $"A fórmula passa de {EngineLimits.MaxNesting} níveis de parênteses.", _current.Start, _current.End));
            }

            var left = ParseSum(level);
            if (!TryCompareOperator(_current.Kind, out var op))
            {
                return left;
            }

            Advance();
            var right = ParseSum(level);
            if (TryCompareOperator(_current.Kind, out _))
            {
                throw Error(_current, "Não se pode encadear comparações (a < b < c). Use E(a < b; b < c).");
            }

            Count(_current);
            return new CompareNode(op, left, right, left.Start, right.End);
        }

        private Node ParseSum(int level)
        {
            var first = ParseProduct(level);
            if (_current.Kind is not (TokenKind.Plus or TokenKind.Minus))
            {
                return first;
            }

            var terms = new List<SumTerm> { new(false, first) };
            var last = first;
            while (_current.Kind is TokenKind.Plus or TokenKind.Minus)
            {
                var subtract = _current.Kind == TokenKind.Minus;
                Advance();
                last = ParseProduct(level);
                terms.Add(new SumTerm(subtract, last));
            }

            Count(_current);
            return new SumNode(terms, first.Start, last.End);
        }

        private Node ParseProduct(int level)
        {
            var first = ParseUnary(level);
            if (_current.Kind is not (TokenKind.Star or TokenKind.Slash))
            {
                return first;
            }

            var factors = new List<ProductFactor> { new(false, first) };
            var last = first;
            while (_current.Kind is TokenKind.Star or TokenKind.Slash)
            {
                var divide = _current.Kind == TokenKind.Slash;
                Advance();
                last = ParseUnary(level);
                factors.Add(new ProductFactor(divide, last));
            }

            Count(_current);
            return new ProductNode(factors, first.Start, last.End);
        }

        private Node ParseUnary(int level)
        {
            if (_current.Kind != TokenKind.Minus)
            {
                return ParsePrimary(level);
            }

            var start = _current.Start;
            Advance();
            var operand = ParsePrimary(level);
            Count(_current);
            return new NegNode(operand, start, operand.End);
        }

        private Node ParsePrimary(int level)
        {
            var token = _current;
            switch (token.Kind)
            {
                case TokenKind.Number:
                    Advance();
                    Count(token);
                    return new NumberNode(token.Number, token.Start, token.End);
                case TokenKind.Text:
                    Advance();
                    Count(token);
                    return new TextNode(token.Text!, token.Start, token.End);
                case TokenKind.True or TokenKind.False:
                    Advance();
                    Count(token);
                    return new BoolNode(token.Kind == TokenKind.True, token.Start, token.End);
                case TokenKind.Name:
                    Advance();
                    if (_current.Kind == TokenKind.LeftParen)
                    {
                        throw Error(token, $"'{token.Text}' é um nome de valor, não uma função. Funções se escrevem em MAIÚSCULAS.");
                    }

                    Count(token);
                    return new NameNode(token.Text!, token.Start, token.End);
                case TokenKind.Function:
                    return ParseCall(level);
                case TokenKind.LeftParen:
                {
                    Advance();
                    var inner = ParseFormula(level + 1);
                    if (_current.Kind != TokenKind.RightParen)
                    {
                        throw Error(_current, "Faltou fechar o parêntese.");
                    }

                    Advance();
                    return inner;
                }

                case TokenKind.End:
                    throw Error(token, "A fórmula termina onde era esperado um valor.");
                default:
                    throw Error(token, "Era esperado um número, texto, nome, função ou parêntese.");
            }
        }

        private CallNode ParseCall(int level)
        {
            var name = _current;
            Advance();
            if (_current.Kind != TokenKind.LeftParen)
            {
                throw Error(name, $"'{name.Text}' não é uma função conhecida nem VERDADEIRO ou FALSO; funções levam parênteses.");
            }

            Advance();
            var arguments = new List<Node>();
            if (_current.Kind == TokenKind.RightParen)
            {
                var close = _current;
                Advance();
                Count(close);
                return new CallNode(name.Text!, arguments, name.Start, close.End);
            }

            while (true)
            {
                arguments.Add(ParseFormula(level + 1));
                if (_current.Kind == TokenKind.Semicolon)
                {
                    Advance();
                    continue;
                }

                if (_current.Kind == TokenKind.RightParen)
                {
                    var close = _current;
                    Advance();
                    Count(close);
                    return new CallNode(name.Text!, arguments, name.Start, close.End);
                }

                throw Error(_current, "Esperava ';' entre argumentos ou ')' para fechar a função.");
            }
        }

        private static bool TryCompareOperator(TokenKind kind, out CompareOperator op)
        {
            op = kind switch
            {
                TokenKind.Equal => CompareOperator.Equal,
                TokenKind.NotEqual => CompareOperator.NotEqual,
                TokenKind.Less => CompareOperator.Less,
                TokenKind.LessOrEqual => CompareOperator.LessOrEqual,
                TokenKind.Greater => CompareOperator.Greater,
                TokenKind.GreaterOrEqual => CompareOperator.GreaterOrEqual,
                _ => default,
            };
            return kind is TokenKind.Equal or TokenKind.NotEqual or TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual;
        }

        private void Count(Token at)
        {
            if (++_nodes > EngineLimits.MaxNodes)
            {
                throw new SyntaxAbort(new FormulaError(EngineErrorCodes.LimitExceeded, $"A fórmula passa de {EngineLimits.MaxNodes} elementos.", at.Start, at.End));
            }
        }

        private void Advance() => _current = Next();

        private static SyntaxAbort Error(Token at, string message) => new(new FormulaError(EngineErrorCodes.FormulaSyntax, message, at.Start, Math.Max(at.End, at.Start)));

        // ---- tokenizador: uma passada, sem retrocesso e sem expressão regular (CA 38) ----

        private Token Next()
        {
            while (_position < _text.Length && _text[_position] is ' ' or '\t' or '\r' or '\n')
            {
                _position++;
            }

            if (_position >= _text.Length)
            {
                return new Token(TokenKind.End, _text.Length, _text.Length);
            }

            var start = _position;
            var c = _text[start];
            if (c is >= '0' and <= '9')
            {
                return ReadNumber(start);
            }

            if (c is >= 'a' and <= 'z')
            {
                return ReadName(start);
            }

            if (c is >= 'A' and <= 'Z')
            {
                return ReadFunction(start);
            }

            if (c == '"')
            {
                return ReadText(start);
            }

            _position++;
            switch (c)
            {
                case '(':
                    return new Token(TokenKind.LeftParen, start, _position);
                case ')':
                    return new Token(TokenKind.RightParen, start, _position);
                case ';':
                    return new Token(TokenKind.Semicolon, start, _position);
                case '+':
                    return new Token(TokenKind.Plus, start, _position);
                case '-':
                    return new Token(TokenKind.Minus, start, _position);
                case '*':
                    return new Token(TokenKind.Star, start, _position);
                case '/':
                    return new Token(TokenKind.Slash, start, _position);
                case '=':
                    if (Peek() == '=')
                    {
                        throw Error(new Token(TokenKind.Equal, start, _position + 1), "Use um só '=' para comparar.");
                    }

                    return new Token(TokenKind.Equal, start, _position);
                case '<':
                    if (Peek() == '>')
                    {
                        _position++;
                        return new Token(TokenKind.NotEqual, start, _position);
                    }

                    if (Peek() == '=')
                    {
                        _position++;
                        return new Token(TokenKind.LessOrEqual, start, _position);
                    }

                    return new Token(TokenKind.Less, start, _position);
                case '>':
                    if (Peek() == '=')
                    {
                        _position++;
                        return new Token(TokenKind.GreaterOrEqual, start, _position);
                    }

                    return new Token(TokenKind.Greater, start, _position);
                case '\'':
                    throw Error(new Token(TokenKind.Text, start, _position), "Texto vai entre aspas duplas (\"), não simples.");
                case '.' or ',':
                    throw Error(new Token(TokenKind.Number, start, _position), "O ponto e a vírgula só valem dentro de um número. Separe argumentos com ';'.");
                default:
                    throw Error(new Token(TokenKind.End, start, _position), char.IsControl(c)
                        ? "Caractere de controle não é aceito na fórmula."
                        : c is >= '!' and <= '~' ? $"O caractere '{c}' não é aceito na fórmula." : $"O caractere U+{(int)c:X4} não é aceito na fórmula.");
            }
        }

        private char Peek() => _position < _text.Length ? _text[_position] : '\0';

        private Token ReadNumber(int start)
        {
            while (_position < _text.Length && _text[_position] is >= '0' and <= '9')
            {
                _position++;
            }

            var fractionDigits = 0;
            if (_position < _text.Length && _text[_position] is ',' or '.')
            {
                _position++;
                var fractionStart = _position;
                while (_position < _text.Length && _text[_position] is >= '0' and <= '9')
                {
                    _position++;
                }

                fractionDigits = _position - fractionStart;
                if (fractionDigits == 0)
                {
                    throw Error(new Token(TokenKind.Number, start, _position), "Faltam dígitos depois do separador decimal.");
                }

                if (_position < _text.Length && _text[_position] is ',' or '.')
                {
                    throw Error(new Token(TokenKind.Number, start, _position + 1), "Separador de milhar não é aceito: escreva o número sem ele (1000,5).");
                }

            }

            if (_position < _text.Length && (char.IsLetter(_text[_position]) || _text[_position] == '_'))
            {
                throw Error(new Token(TokenKind.Number, start, _position + 1), "Número seguido de letra: notação científica e sufixos não são aceitos.");
            }

            var length = _position - start;
            if (length > EngineLimits.MaxNumberLength || fractionDigits > 28)
            {
                throw new SyntaxAbort(new FormulaError(EngineErrorCodes.LimitExceeded, "O número tem dígitos demais.", start, _position));
            }

            var literal = _text.Substring(start, length).Replace(',', '.');
            return decimal.TryParse(literal, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                ? new Token(TokenKind.Number, start, _position, Number: value)
                : throw new SyntaxAbort(new FormulaError(EngineErrorCodes.LimitExceeded, "O número é grande demais.", start, _position));
        }

        private Token ReadName(int start)
        {
            while (_position < _text.Length && (_text[_position] is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
            {
                _position++;
            }

            if (_position < _text.Length && char.IsLetter(_text[_position]))
            {
                throw Error(new Token(TokenKind.Name, start, _position + 1), "Nome de valor só tem letras minúsculas sem acento, números e _.");
            }

            if (_position - start > EngineLimits.MaxNameLength)
            {
                throw new SyntaxAbort(new FormulaError(EngineErrorCodes.LimitExceeded, $"Nome com mais de {EngineLimits.MaxNameLength} caracteres.", start, _position));
            }

            return new Token(TokenKind.Name, start, _position, _text.Substring(start, _position - start));
        }

        private Token ReadFunction(int start)
        {
            while (_position < _text.Length && (_text[_position] is >= 'A' and <= 'Z' or '_'))
            {
                _position++;
            }

            if (_position < _text.Length && (char.IsLetterOrDigit(_text[_position])))
            {
                throw Error(new Token(TokenKind.Function, start, _position + 1), "Função se escreve só com MAIÚSCULAS e _, e nome de valor só com minúsculas.");
            }

            if (_position - start > EngineLimits.MaxNameLength)
            {
                throw new SyntaxAbort(new FormulaError(EngineErrorCodes.LimitExceeded, $"Nome com mais de {EngineLimits.MaxNameLength} caracteres.", start, _position));
            }

            var word = _text.Substring(start, _position - start);
            return word switch
            {
                "VERDADEIRO" => new Token(TokenKind.True, start, _position, word),
                "FALSO" => new Token(TokenKind.False, start, _position, word),
                _ => new Token(TokenKind.Function, start, _position, word),
            };
        }

        private Token ReadText(int start)
        {
            _position++;
            var contentStart = _position;
            while (_position < _text.Length && _text[_position] != '"')
            {
                _position++;
            }

            if (_position >= _text.Length)
            {
                throw Error(new Token(TokenKind.Text, start, _text.Length), "Faltou fechar as aspas do texto.");
            }

            var content = _text.Substring(contentStart, _position - contentStart);
            _position++;
            return TextRules.Problem(content) is { } problem
                ? throw Error(new Token(TokenKind.Text, start, _position), problem)
                : new Token(TokenKind.Text, start, _position, content);
        }
    }
}
