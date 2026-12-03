using System.Diagnostics;
using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a CA 8 a 13, 35, 37 e 38: análise, precedência, nós n-ários, números, erros com posição e entradas hostis.</summary>
public class FormulaParserTests
{
    private static Node Tree(string text)
    {
        var result = FormulaParser.Parse(text);
        result.Error.Should().BeNull(result.Error?.Message);
        return result.Tree!;
    }

    private static FormulaError Error(string text)
    {
        var result = FormulaParser.Parse(text);
        result.Tree.Should().BeNull();
        return result.Error!;
    }

    private static string Print(Node node) => FormulaPrinter.Print(node).Text!;

    // ---- precedência (CA 8) ----

    [Theory]
    [InlineData("1 + 2 * 3", "1 + 2 * 3")]
    [InlineData("(1 + 2) * 3", "(1 + 2) * 3")]
    [InlineData("-a * b", "-a * b")]
    [InlineData("-(a + b)", "-(a + b)")]
    [InlineData("a + b < c * d", "a + b < c * d")]
    [InlineData("a - b - c", "a - b - c")]
    [InlineData("a - (b - c)", "a - (b - c)")]
    [InlineData("a / b / c", "a / b / c")]
    [InlineData("a / (b / c)", "a / (b / c)")]
    [InlineData("a * -b", "a * -b")]
    [InlineData("SE(a = 1; 2; 3)", "SE(a = 1; 2; 3)")]
    [InlineData("((a))", "a")]
    public void Precedencia_e_impressao_canonica(string text, string printed) => Print(Tree(text)).Should().Be(printed);

    [Fact]
    public void Multiplicacao_liga_mais_que_soma_e_soma_mais_que_comparacao()
    {
        var tree = Tree("1 + 2 * 3 < 4");
        var compare = tree.Should().BeOfType<CompareNode>().Subject;
        var sum = compare.Left.Should().BeOfType<SumNode>().Subject;
        sum.Terms[1].Operand.Should().BeOfType<ProductNode>();
    }

    [Fact]
    public void Menos_unico_liga_mais_que_produto()
    {
        var product = Tree("-a * b").Should().BeOfType<ProductNode>().Subject;
        product.Factors[0].Operand.Should().BeOfType<NegNode>();
    }

    // ---- nós n-ários (CA 9) ----

    [Fact]
    public void Soma_de_muitos_termos_e_um_no_so_com_profundidade_1()
    {
        var text = string.Join("+", Enumerable.Repeat("a", 299));
        var tree = Tree(text);
        tree.Should().BeOfType<SumNode>().Which.Terms.Should().HaveCount(299);
        TreeMetrics.Measure(tree).Depth.Should().Be(1);
        TreeMetrics.Measure(tree).Nodes.Should().Be(300);
    }

    [Fact]
    public void Produto_encadeado_tambem_e_n_ario() =>
        Tree("a * b * c * d / e").Should().BeOfType<ProductNode>().Which.Factors.Should().HaveCount(5);

    [Fact]
    public void Mais_de_300_elementos_e_recusado_com_limit_exceeded() =>
        Error(string.Join(" + ", Enumerable.Repeat("a", 300))).Code.Should().Be(EngineErrorCodes.LimitExceeded);

    [Fact]
    public void Profundidade_conta_arestas_da_raiz_a_folha()
    {
        TreeMetrics.Measure(Tree("a")).Depth.Should().Be(0);
        TreeMetrics.Measure(Tree("SE(a; b; c)")).Depth.Should().Be(1);
        TreeMetrics.Measure(Tree("SE(SE(a; b; c); b; c)")).Depth.Should().Be(2);
    }

    // ---- números (CA 10) ----

    [Theory]
    [InlineData("0,65", "0.65")]
    [InlineData("0.65", "0.65")]
    [InlineData("1,0", "1")]
    [InlineData("1,00", "1")]
    [InlineData("12", "12")]
    [InlineData("0", "0")]
    [InlineData("0,000", "0")]
    [InlineData("10,50", "10.5")]
    public void Virgula_e_ponto_dao_o_mesmo_numero_normalizado(string text, string printed)
    {
        Tree(text).Should().BeOfType<NumberNode>();
        Print(Tree(text)).Should().Be(printed);
    }

    [Fact]
    public void Um_virgula_zero_e_um_virgula_zero_zero_sao_a_mesma_arvore() =>
        NodeEquality.Equal(Tree("1,0"), Tree("1,00")).Should().BeTrue();

    [Theory]
    [InlineData("1.000,50")]
    [InlineData("1,000.50")]
    [InlineData("1e5")]
    [InlineData("1E5")]
    [InlineData("10m")]
    [InlineData("5kg")]
    [InlineData("1.")]
    [InlineData("1,")]
    [InlineData(".5")]
    [InlineData(",5")]
    [InlineData("1,2,3")]
    [InlineData("0x10")]
    public void Milhar_notacao_cientifica_e_sufixo_sao_erro_de_sintaxe_com_posicao(string text)
    {
        var error = Error(text);
        error.Code.Should().Be(EngineErrorCodes.FormulaSyntax);
        error.Start.Should().BeGreaterThanOrEqualTo(0).And.BeLessThanOrEqualTo(text.Length);
        error.End.Should().BeGreaterThanOrEqualTo(error.Start);
        error.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Numero_gigante_ou_com_dígitos_demais_e_limite_nao_excecao()
    {
        Error(new string('9', 40)).Code.Should().Be(EngineErrorCodes.LimitExceeded);
        Error("0," + new string('1', 40)).Code.Should().Be(EngineErrorCodes.LimitExceeded);
        Error("99999999999999999999999999999").Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    // ---- erros com posição (CA 11) ----

    [Fact]
    public void Erro_traz_codigo_mensagem_em_portugues_e_trecho()
    {
        var error = Error("a + * b");
        error.Code.Should().Be(EngineErrorCodes.FormulaSyntax);
        error.Start.Should().Be(4);
        error.End.Should().Be(5);
        error.Message.Should().Contain("esperado");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a +")]
    [InlineData("(a")]
    [InlineData("a)")]
    [InlineData("SE(a; b")]
    [InlineData("SE(a b)")]
    [InlineData("SE(;)")]
    [InlineData("a b")]
    [InlineData("* a")]
    [InlineData("a ** b")]
    [InlineData("--a")]
    [InlineData("a == b")]
    [InlineData("a != b")]
    [InlineData("a && b")]
    [InlineData("a;")]
    [InlineData("a; b")]
    [InlineData("ARREDONDAR")]
    [InlineData("\"aberto")]
    public void Texto_com_erro_devolve_erro_nunca_excecao(string text) => Error(text).Code.Should().NotBeNullOrEmpty();

    [Fact]
    public void Texto_nulo_devolve_erro() => FormulaParser.Parse(null).Error!.Code.Should().Be(EngineErrorCodes.FormulaSyntax);

    // ---- maiúsculas, encadeamento e aspas (CA 12) ----

    [Theory]
    [InlineData("se(a; b; c)")]
    [InlineData("Se(a; b; c)")]
    [InlineData("Largura")]
    [InlineData("largura_MM")]
    [InlineData("A")]
    [InlineData("SEa(1)")]
    public void Funcao_em_minusculas_e_nome_em_maiusculas_sao_erro(string text) => Error(text).Code.Should().Be(EngineErrorCodes.FormulaSyntax);

    [Fact]
    public void Nome_de_valor_seguido_de_parenteses_nao_e_funcao() =>
        Error("largura(1)").Message.Should().Contain("MAIÚSCULAS");

    [Theory]
    [InlineData("a < b < c")]
    [InlineData("a = b = c")]
    [InlineData("a <= b > c")]
    public void Comparacao_encadeada_e_erro(string text) => Error(text).Message.Should().Contain("encadear");

    [Theory]
    [InlineData("'texto'")]
    [InlineData("a = 'x'")]
    public void Aspas_simples_sao_erro(string text) => Error(text).Message.Should().Contain("aspas duplas");

    [Fact]
    public void Texto_com_aspas_duplas_e_aceito_e_nao_tem_escape()
    {
        Tree("a = \"Redutor\"").Should().BeOfType<CompareNode>();
        Error("a = \"Re\\\"dutor\"").Code.Should().Be(EngineErrorCodes.FormulaSyntax);
    }

    [Theory]
    [InlineData("\"a\nb\"")]
    [InlineData("\"a\tb\"")]
    [InlineData("\"a\u0000b\"")]
    public void Texto_com_quebra_de_linha_controle_ou_formatacao_e_erro(string text) => Error(text).Code.Should().Be(EngineErrorCodes.FormulaSyntax);

    // ---- sem acesso a membro, indexador, atribuição (CA 37) ----

    [Theory]
    [InlineData("System.IO.File.ReadAllText(\"x\")")]
    [InlineData("a.ToString()")]
    [InlineData("a.b")]
    [InlineData("a[0]")]
    [InlineData("a := 1")]
    [InlineData("a += 1")]
    [InlineData("x = 1; y = 2")]
    [InlineData("typeof(string)")]
    [InlineData("new Foo()")]
    [InlineData("a ? b : c")]
    [InlineData("a => b")]
    [InlineData("{a}")]
    [InlineData("a | b")]
    [InlineData("a & b")]
    [InlineData("a ^ b")]
    [InlineData("!a")]
    [InlineData("$\"{a}\"")]
    [InlineData("@a")]
    [InlineData("a # b")]
    [InlineData("a \\ b")]
    [InlineData("a % b")]
    [InlineData("a ç b")]
    public void A_gramatica_nao_tem_como_expressar_acesso_a_membro_indexador_nem_atribuicao(string text) =>
        Error(text).Code.Should().Be(EngineErrorCodes.FormulaSyntax);

    [Fact]
    public void Caractere_de_controle_fora_de_texto_nao_vaza_na_mensagem()
    {
        var error = Error("a " + (char)0x202E + " b");
        error.Message.Should().Contain("U+202E").And.NotContain("" + (char)0x202E + "");
    }

    // ---- limites e entradas hostis (CA 35 e 38) ----

    [Fact]
    public void Dez_mil_parenteses_aninhados_dao_erro_de_limite_sem_estourar_a_pilha()
    {
        var text = new string('(', 10_000) + "1" + new string(')', 10_000);
        var sw = Stopwatch.StartNew();
        var error = Error(text);
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        error.Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Fact]
    public void Aninhamento_ate_o_limite_e_aceito_e_acima_dele_nao()
    {
        string Nest(int n) => new string('(', n) + "1" + new string(')', n);
        Tree(Nest(EngineLimits.MaxNesting)).Should().BeOfType<NumberNode>();
        Error(Nest(EngineLimits.MaxNesting + 1)).Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Fact]
    public void Chamadas_aninhadas_alem_do_limite_dao_erro_de_limite()
    {
        var text = string.Concat(Enumerable.Repeat("ABS(", 60)) + "1" + new string(')', 60);
        Error(text).Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Fact]
    public void Profundidade_da_arvore_acima_de_32_e_recusada()
    {
        var text = string.Concat(Enumerable.Repeat("ABS(", 33)) + "1" + new string(')', 33);
        Error(text).Message.Should().Contain("níveis");
    }

    [Fact]
    public void Texto_de_1_MB_e_recusado_antes_de_analisar()
    {
        var text = new string('1', 1_000_000);
        var sw = Stopwatch.StartNew();
        Error(text).Code.Should().Be(EngineErrorCodes.LimitExceeded);
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public void Soma_de_100_mil_termos_e_recusada_pelo_tamanho_sem_alocar_a_arvore()
    {
        var text = string.Join("+", Enumerable.Repeat("1", 100_000));
        Error(text).Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Fact]
    public void Formula_de_1000_caracteres_passa_e_de_1001_nao()
    {
        // 1000 caracteres com poucos nós: espaços entre dois termos.
        var ok = "a" + new string(' ', 997) + "+b";
        ok.Length.Should().Be(1000);
        Tree(ok).Should().BeOfType<SumNode>();
        Error(ok + " ").Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Theory]
    [InlineData(1000, '1')]
    [InlineData(1000, ',')]
    [InlineData(1000, '"')]
    [InlineData(1000, '(')]
    [InlineData(1000, 'a')]
    [InlineData(1000, 'A')]
    [InlineData(1000, '_')]
    [InlineData(1000, ';')]
    public void Tokenizador_e_linear_em_sequencias_adversariais(int length, char c)
    {
        var text = new string(c, length);
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 2_000; i++)
        {
            FormulaParser.Parse(text).Should().NotBeNull();
        }

        // 2.000 análises de 1.000 caracteres: se houvesse retrocesso quadrático ou pior, passaria muito disso.
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Texto_aleatorio_sempre_devolve_arvore_ou_erro_dentro_do_tempo()
    {
        var random = new Random(20261202);
        var alphabet = "abcXYZ_019 ,.;()\"'+-*/=<>!&|\t\n\0" + (char)0x202E + "\uD800çã{}[]#$@%^?:\\";
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 5_000; i++)
        {
            var length = random.Next(0, 80);
            var text = string.Create(length, random, (span, r) =>
            {
                for (var k = 0; k < span.Length; k++)
                {
                    span[k] = alphabet[r.Next(alphabet.Length)];
                }
            });
            var result = FormulaParser.Parse(text);
            (result.Tree is not null ^ result.Error is not null).Should().BeTrue($"'{text}'");
        }

        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Texto_aleatorio_de_pedacos_validos_tambem_nunca_lanca()
    {
        var random = new Random(7);
        string[] pieces = ["SE(", "E(", "ABS(", "BUSCAR(", "ITEM(", "\"x\"", "a", "b_1", "12", "0,5", " + ", " - ", " * ", " / ", " = ", " <> ", " <= ", "; ", ")", "(", "VERDADEIRO", "FALSO", "-"];
        for (var i = 0; i < 5_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 25)).Select(_ => pieces[random.Next(pieces.Length)]));
            var result = FormulaParser.Parse(text);
            (result.Tree is not null ^ result.Error is not null).Should().BeTrue($"'{text}'");
        }
    }
}
