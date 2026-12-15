using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a CA 8 e 13 (revisão M-1): impressão canônica, recusa de texto inválido e propriedade imprimir-analisar-imprimir.</summary>
public class FormulaPrinterTests
{
    [Fact]
    public void Arvore_montada_em_memoria_imprime_em_forma_canonica()
    {
        var tree = Formula.Call("SE",
            Formula.Compare(CompareOperator.Greater, Formula.Name("velocidade"), Formula.Number(1m)),
            Formula.Item("COD-1"),
            Formula.Item("COD-2"));
        FormulaPrinter.Print(tree).Text.Should().Be("SE(velocidade > 1; ITEM(\"COD-1\"); ITEM(\"COD-2\"))");
    }

    [Fact]
    public void Numero_sai_em_formato_invariavel_em_qualquer_cultura()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("pt-BR");
            FormulaPrinter.Print(Formula.Number(1234.50m)).Text.Should().Be("1234.5");
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            FormulaPrinter.Print(Formula.Number(0.65m)).Text.Should().Be("0.65");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Numero_negativo_vira_menos_unario_sobre_o_valor()
    {
        FormulaPrinter.Print(Formula.Number(-5m)).Text.Should().Be("-5");
        var parsed = FormulaParser.Parse("-5").Tree!;
        NodeEquality.Equal(parsed, Formula.Number(-5m)).Should().BeTrue();
    }

    [Fact]
    public void Numero_negativo_literal_montado_a_mao_e_recusado() =>
        FormulaPrinter.Print(new NumberNode(-1m)).Error!.Code.Should().Be(EngineErrorCodes.InvalidNode);

    [Theory]
    [InlineData("com \"aspas\"")]
    [InlineData("quebra\nde linha")]
    [InlineData("quebra\r\nde linha")]
    [InlineData("tab\tulação")]
    [InlineData("nulo\0")]
    public void Texto_opcao_ou_codigo_com_aspas_ou_controle_e_recusado_com_invalid_text(string text)
    {
        FormulaPrinter.Print(Formula.Text(text)).Error!.Code.Should().Be(EngineErrorCodes.InvalidText);
        FormulaPrinter.Print(Formula.Item(text)).Error!.Code.Should().Be(EngineErrorCodes.InvalidText);
        FormulaPrinter.Print(Formula.Compare(CompareOperator.Equal, Formula.Name("a"), Formula.Text(text))).Error!.Code.Should().Be(EngineErrorCodes.InvalidText);
    }

    [Fact]
    public void Conteudo_digitado_nao_muda_a_forma_da_formula()
    {
        // Tentativa clássica de injeção: fechar o texto e acrescentar condição.
        var attack = "x\" OU VERDADEIRO OU a = \"y";
        FormulaPrinter.Print(Formula.Compare(CompareOperator.Equal, Formula.Name("a"), Formula.Text(attack))).IsSuccess.Should().BeFalse();
        // Texto legítimo com acento, espaço e pontuação passa e volta igual.
        var ok = FormulaPrinter.Print(Formula.Compare(CompareOperator.Equal, Formula.Name("a"), Formula.Text("Portão (inox) 2,5 m; tipo-1")));
        FormulaParser.Parse(ok.Text).Tree.Should().BeOfType<CompareNode>().Which.Right.Should().BeOfType<TextNode>().Which.Value.Should().Be("Portão (inox) 2,5 m; tipo-1");
    }

    [Theory]
    [InlineData("Largura")]
    [InlineData("1a")]
    [InlineData("a b")]
    [InlineData("a.b")]
    [InlineData("")]
    public void Nome_de_valor_invalido_e_recusado(string name) =>
        FormulaPrinter.Print(Formula.Name(name)).Error!.Code.Should().Be(EngineErrorCodes.InvalidNode);

    [Theory]
    [InlineData("se")]
    [InlineData("A1")]
    [InlineData("SE(")]
    [InlineData("")]
    public void Nome_de_funcao_invalido_e_recusado(string name) =>
        FormulaPrinter.Print(Formula.Call(name, Formula.Number(1m))).Error!.Code.Should().Be(EngineErrorCodes.InvalidNode);

    [Fact]
    public void Soma_e_produto_mal_formados_sao_recusados()
    {
        FormulaPrinter.Print(new SumNode([new SumTerm(false, Formula.Name("a"))])).Error.Should().NotBeNull();
        FormulaPrinter.Print(new SumNode([new SumTerm(true, Formula.Name("a")), new SumTerm(false, Formula.Name("b"))])).Error.Should().NotBeNull();
        FormulaPrinter.Print(new ProductNode([new ProductFactor(true, Formula.Name("a")), new ProductFactor(false, Formula.Name("b"))])).Error.Should().NotBeNull();
    }

    [Fact]
    public void Arvore_montada_acima_do_limite_de_profundidade_ou_nos_e_recusada_sem_recursar()
    {
        Node deep = Formula.Name("a");
        for (var i = 0; i < 100_000; i++)
        {
            deep = Formula.Neg(deep);
        }

        FormulaPrinter.Print(deep).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        FormulaPrinter.Print(Formula.Add([.. Enumerable.Repeat(Formula.Name("a"), 1_000)])).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Fact]
    public void Soma_aninhada_precisa_de_parenteses_para_voltar_igual()
    {
        var tree = Formula.Add(Formula.Name("a"), Formula.Add(Formula.Name("b"), Formula.Name("c")));
        var text = FormulaPrinter.Print(tree).Text!;
        text.Should().Be("a + (b + c)");
        NodeEquality.Equal(FormulaParser.Parse(text).Tree!, tree).Should().BeTrue();
    }

    // ---- propriedade: imprimir e analisar de novo dá a mesma árvore (CA 8) ----

    [Fact]
    public void Arvore_aleatoria_impressa_e_analisada_de_novo_volta_igual_e_a_impressao_e_estavel()
    {
        var random = new Random(1202);
        for (var i = 0; i < 3_000; i++)
        {
            var tree = Generate(random, 3);
            var printed = FormulaPrinter.Print(tree);
            printed.IsSuccess.Should().BeTrue(printed.Error?.Message);
            var parsed = FormulaParser.Parse(printed.Text);
            parsed.Error.Should().BeNull($"'{printed.Text}': {parsed.Error?.Message}");
            NodeEquality.Equal(parsed.Tree!, tree).Should().BeTrue($"'{printed.Text}'");
            FormulaPrinter.Print(parsed.Tree!).Text.Should().Be(printed.Text);
        }
    }

    [Fact]
    public void Texto_valido_aleatorio_analisado_impresso_e_analisado_de_novo_da_a_mesma_arvore()
    {
        var random = new Random(99);
        for (var i = 0; i < 2_000; i++)
        {
            var text = FormulaPrinter.Print(Generate(random, 3)).Text!;
            var once = FormulaParser.Parse(text).Tree!;
            var again = FormulaParser.Parse(FormulaPrinter.Print(once).Text).Tree!;
            NodeEquality.Equal(once, again).Should().BeTrue(text);
        }
    }

    private static Node Generate(Random random, int depth)
    {
        if (depth == 0 || random.Next(4) == 0)
        {
            return random.Next(5) switch
            {
                0 => Formula.Number(random.Next(-5, 1000) / (random.Next(2) == 0 ? 1m : 8m)),
                1 => Formula.Name("n" + random.Next(1, 6)),
                2 => Formula.Text(new[] { "x", "Portão", "a b", "Ação 2" }[random.Next(4)]),
                3 => Formula.Bool(random.Next(2) == 0),
                _ => Formula.Item("COD-" + random.Next(100)),
            };
        }

        switch (random.Next(6))
        {
            case 0:
                return Formula.Neg(Generate(random, depth - 1));
            case 1:
                return Formula.Sum([.. Enumerable.Range(0, random.Next(2, 5)).Select(k => (k > 0 && random.Next(2) == 0, Generate(random, depth - 1)))]);
            case 2:
                return Formula.Product([.. Enumerable.Range(0, random.Next(2, 5)).Select(k => (k > 0 && random.Next(2) == 0, Generate(random, depth - 1)))]);
            case 3:
                return Formula.Compare((CompareOperator)random.Next(6), Generate(random, depth - 1), Generate(random, depth - 1));
            case 4:
                return Formula.Call(new[] { "SE", "E", "OU", "NAO", "MAXIMO" }[random.Next(5)], [.. Enumerable.Range(0, random.Next(1, 4)).Select(_ => Generate(random, depth - 1))]);
            default:
                return Formula.Call("ARREDONDAR", Generate(random, depth - 1), Formula.Number(random.Next(0, 7)));
        }
    }
}
