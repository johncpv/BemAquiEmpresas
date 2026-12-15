using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a CA 18 a 24: operadores e cada função da lista fechada, arredondamento, normalização de 12 casas, texto, estados e erros.</summary>
public class FormulaCalculationTests
{
    // Respostas padrão do laboratório: a=5, b=2, n=3, t="x", f=VERDADEIRO; constante c2=2.

    [Theory]
    [InlineData("a + b", "7")]
    [InlineData("a - b - 1", "2")]
    [InlineData("a * b + 1", "11")]
    [InlineData("a + b * 2", "9")]
    [InlineData("(a + b) * 2", "14")]
    [InlineData("a / b", "2.5")]
    [InlineData("a * c2 / b", "5")]
    [InlineData("-a + 1", "-4")]
    [InlineData("0.1 + 0.2", "0.3")]
    [InlineData("1000000 * 1000000", "1000000000000")]
    public void Operadores_aritmeticos_usam_decimal(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Theory]
    [InlineData("SE(f; 1; 2)", "1")]
    [InlineData("SE(NAO(f); 1; 2)", "2")]
    [InlineData("SE(a > b; \"maior\"; \"menor\")", "maior")]
    public void Funcao_SE_escolhe_o_ramo(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Fact]
    public void Funcao_SE_so_avalia_o_ramo_escolhido()
    {
        // O ramo não escolhido teria divisão por zero; não pode contaminar o resultado.
        Lab.Text("SE(f; 1; a / (b - 2))").Should().Be("1");
        Lab.Text("SE(NAO(f); a / (b - 2); 2)").Should().Be("2");
    }

    [Theory]
    [InlineData("E(f; a > 1)", "VERDADEIRO")]
    [InlineData("E(f; a > 9)", "FALSO")]
    [InlineData("E(f; a > 1; b = 2; n < 4)", "VERDADEIRO")]
    [InlineData("OU(a > 9; b = 2)", "VERDADEIRO")]
    [InlineData("OU(NAO(f); a < 1)", "FALSO")]
    [InlineData("NAO(a > 9)", "VERDADEIRO")]
    [InlineData("NAO(f)", "FALSO")]
    [InlineData("VERDADEIRO", "VERDADEIRO")]
    [InlineData("FALSO", "FALSO")]
    public void Funcoes_E_OU_NAO(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Theory]
    [InlineData("a = 5", "VERDADEIRO")]
    [InlineData("a <> 5", "FALSO")]
    [InlineData("a < 6", "VERDADEIRO")]
    [InlineData("a <= 5", "VERDADEIRO")]
    [InlineData("a > 5", "FALSO")]
    [InlineData("a >= 5", "VERDADEIRO")]
    public void Comparacoes_de_numero(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    // ---- arredondamento (CA 19) ----

    [Theory]
    [InlineData("ARREDONDAR(0.5; 0)", "1")]
    [InlineData("ARREDONDAR(2.5; 0)", "3")]
    [InlineData("ARREDONDAR(-0.5; 0)", "-1")]
    [InlineData("ARREDONDAR(-2.5; 0)", "-3")]
    [InlineData("ARREDONDAR(1.005; 2)", "1.01")]
    [InlineData("ARREDONDAR(1.004; 2)", "1")]
    [InlineData("ARREDONDAR(1234.5678; 2)", "1234.57")]
    public void ARREDONDAR_vai_para_longe_do_zero_no_meio(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Theory]
    [InlineData("ARREDONDAR_PARA_CIMA(0.5; 0)", "1")]
    [InlineData("ARREDONDAR_PARA_CIMA(2.5; 0)", "3")]
    [InlineData("ARREDONDAR_PARA_CIMA(-0.5; 0)", "-1")]
    [InlineData("ARREDONDAR_PARA_CIMA(2.01; 0)", "3")]
    [InlineData("ARREDONDAR_PARA_CIMA(-2.01; 0)", "-3")]
    [InlineData("ARREDONDAR_PARA_CIMA(1.01; 1)", "1.1")]
    [InlineData("ARREDONDAR_PARA_CIMA(2; 0)", "2")]
    public void ARREDONDAR_PARA_CIMA_sempre_para_longe_do_zero(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Theory]
    [InlineData("ARREDONDAR_PARA_BAIXO(0.5; 0)", "0")]
    [InlineData("ARREDONDAR_PARA_BAIXO(2.5; 0)", "2")]
    [InlineData("ARREDONDAR_PARA_BAIXO(-0.5; 0)", "0")]
    [InlineData("ARREDONDAR_PARA_BAIXO(-2.9; 0)", "-2")]
    [InlineData("ARREDONDAR_PARA_BAIXO(1.19; 1)", "1.1")]
    [InlineData("ARREDONDAR_PARA_BAIXO(-1.19; 1)", "-1.1")]
    public void ARREDONDAR_PARA_BAIXO_sempre_para_perto_do_zero(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    // ---- normalização de 12 casas (CA 20) ----

    [Theory]
    [InlineData("ARREDONDAR_PARA_CIMA(55 / 5; 0)", "11")]
    [InlineData("ARREDONDAR_PARA_BAIXO(55 / 5; 0)", "11")]
    [InlineData("ARREDONDAR_PARA_CIMA((50 * 1.1) / 5; 0)", "11")]
    [InlineData("ARREDONDAR_PARA_BAIXO((50 * 1.1) / 5; 0)", "11")]
    [InlineData("ARREDONDAR_PARA_CIMA(1 / 3 * 3; 0)", "1")]
    [InlineData("ARREDONDAR_PARA_BAIXO(2 / 3 * 3; 0)", "2")]
    public void Divisao_que_deveria_ser_exata_nao_sobe_nem_desce_um_inteiro(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Theory]
    [InlineData("1 / 3 * 3 = 1", "VERDADEIRO")]
    [InlineData("2 / 3 * 3 = 2", "VERDADEIRO")]
    [InlineData("55 / 5 = 11", "VERDADEIRO")]
    [InlineData("1 / 3 * 3 >= 1", "VERDADEIRO")]
    [InlineData("1 / 3 * 3 <= 1", "VERDADEIRO")]
    [InlineData("1 / 3 * 3 < 1", "FALSO")]
    [InlineData("1 / 3 * 3 <> 1", "FALSO")]
    [InlineData("0.0000000000004 = 0", "VERDADEIRO")]
    [InlineData("0.0000000000006 = 0", "FALSO")]
    public void Comparacao_normaliza_a_12_casas_antes_de_comparar(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Fact]
    public void Valor_so_e_normalizado_na_comparacao_e_no_teto_nao_na_conta()
    {
        // 1/3 não vira 0,333333333333 na conta: só quando entra numa comparação ou no teto/piso.
        Lab.Eval("1 / 3").Number.Should().Be(1m / 3m);
        Lab.Eval("1 / 3 * 3").Number.Should().Be(1m / 3m * 3m);
    }

    // ---- MINIMO, MAXIMO, ABS ----

    [Theory]
    [InlineData("MINIMO(a; b)", "2")]
    [InlineData("MINIMO(a; b; -7; 3)", "-7")]
    [InlineData("MAXIMO(a; b)", "5")]
    [InlineData("MAXIMO(a; b; 9; 3)", "9")]
    [InlineData("ABS(-a)", "5")]
    [InlineData("ABS(a)", "5")]
    [InlineData("ABS(b - a)", "3")]
    public void Funcoes_MINIMO_MAXIMO_ABS(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    // ---- texto (CA 21) ----

    [Theory]
    [InlineData("t = \"x\"", "VERDADEIRO")]
    [InlineData("t = \"X\"", "VERDADEIRO")]
    [InlineData("t <> \"X\"", "FALSO")]
    [InlineData("t = \"y\"", "FALSO")]
    public void Texto_nao_diferencia_maiusculas(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Fact]
    public void Resposta_de_opcao_em_outra_caixa_vira_a_opcao_cadastrada()
    {
        Lab.Text("t", i => i["t"] = InputValue.Of("y")).Should().Be("Y");
        Lab.Text("t = \"Y\"", i => i["t"] = InputValue.Of("y")).Should().Be("VERDADEIRO");
    }

    [Fact]
    public void Acento_e_diferenca()
    {
        Lab.Text("t = \"acao\"", i => i["t"] = InputValue.Of("ação")).Should().Be("FALSO");
        Lab.Text("t = \"AÇÃO\"", i => i["t"] = InputValue.Of("ação")).Should().Be("VERDADEIRO");
        Lab.Text("t = \"ação\"", i => i["t"] = InputValue.Of("AÇÃO")).Should().Be("VERDADEIRO");
    }

    // ---- INFORMADO e PADRAO ----

    [Fact]
    public void INFORMADO_e_PADRAO_tratam_pergunta_opcional_sem_resposta()
    {
        Lab.Text("INFORMADO(o)").Should().Be("FALSO");
        Lab.Text("INFORMADO(o)", i => i["o"] = InputValue.Of(3m)).Should().Be("VERDADEIRO");
        Lab.Text("INFORMADO(a)").Should().Be("VERDADEIRO");
        Lab.Text("PADRAO(o; 7)").Should().Be("7");
        Lab.Text("PADRAO(o; 7)", i => i["o"] = InputValue.Of(3m)).Should().Be("3");
        Lab.Text("PADRAO(ot; \"Y\")").Should().Be("Y");
        Lab.Text("PADRAO(ot; \"Y\")", i => i["ot"] = InputValue.Of("x")).Should().Be("x");
    }

    [Fact]
    public void Pergunta_opcional_sem_resposta_em_conta_vira_A_definir_com_a_pergunta()
    {
        var value = Lab.Eval("o + 1");
        value.Kind.Should().Be(ValueKind.ToDefine);
        value.IsUnanswered.Should().BeTrue();
        value.State!.Key.Should().Be("o");
    }

    // ---- BUSCAR_FAIXA e BUSCAR (CA 22) ----

    [Theory]
    [InlineData(5, "1")]
    [InlineData(10, "1")]
    [InlineData(10.0000000000001, "1")]
    [InlineData(10.1, "2")]
    [InlineData(15, "2")]
    [InlineData(20, "2")]
    public void BUSCAR_FAIXA_pega_a_primeira_linha_com_ate_maior_ou_igual(double a, string expected) =>
        Lab.Text("BUSCAR_FAIXA(faixas; valor; a)", i => i["a"] = InputValue.Of((decimal)a)).Should().Be(expected);

    [Fact]
    public void BUSCAR_FAIXA_acima_da_ultima_faixa_e_Consultar_com_a_tabela()
    {
        var value = Lab.Eval("BUSCAR_FAIXA(faixas; valor; a)", i => i["a"] = InputValue.Of(60m));
        value.Kind.Should().Be(ValueKind.Consult);
        value.State!.Table.Should().Be("faixas");
        value.State.Reason.Should().Contain("faixas").And.Contain("60");
    }

    [Fact]
    public void Celula_vazia_e_A_definir_com_tabela_linha_e_coluna()
    {
        var value = Lab.Eval("BUSCAR_FAIXA(faixas; valor; a)", i => i["a"] = InputValue.Of(30m));
        value.Kind.Should().Be(ValueKind.ToDefine);
        value.State.Should().NotBeNull();
        value.State!.Table.Should().Be("faixas");
        value.State.Row.Should().Be(3);
        value.State.Column.Should().Be("valor");
    }

    [Fact]
    public void Constante_tecnica_sem_valor_e_A_definir_com_a_chave()
    {
        var value = Lab.Eval("c_vazia * 2");
        value.Kind.Should().Be(ValueKind.ToDefine);
        value.State!.Key.Should().Be("c_vazia");
    }

    [Theory]
    [InlineData("x", 1, "100")]
    [InlineData("x", 2, "200")]
    [InlineData("Y", 1, "300")]
    [InlineData("y", 1, "300")]
    public void BUSCAR_acha_a_combinacao_exata_sem_diferenciar_caixa(string t, int medida, string expected) =>
        Lab.Text("BUSCAR(combo; res; t; b)", i => { i["t"] = InputValue.Of(t); i["b"] = InputValue.Of(medida); }).Should().Be(expected);

    [Fact]
    public void BUSCAR_sem_linha_e_Consultar_com_a_tabela_e_as_chaves()
    {
        var value = Lab.Eval("BUSCAR(combo; res; t; b)", i => i["b"] = InputValue.Of(3m));
        value.Kind.Should().Be(ValueKind.Consult);
        value.State!.Table.Should().Be("combo");
        value.State.Reason.Should().Contain("combo").And.Contain("x").And.Contain("3");
    }

    [Fact]
    public void BUSCAR_compara_a_chave_numerica_normalizada()
    {
        Lab.Text("BUSCAR(combo; res; t; 1 / 3 * 3)").Should().Be("100");
    }

    [Fact]
    public void Busca_em_coluna_de_item_devolve_o_item()
    {
        var value = Lab.Eval("BUSCAR_FAIXA(faixas; cod; a)");
        value.Kind.Should().Be(ValueKind.Item);
        value.Item!.Code.Should().Be("ITEM-A");
        value.Item.Id.Should().Be(FakeItems.IdOf("ITEM-A"));
    }

    // ---- ITEM e CONSULTAR ----

    [Fact]
    public void ITEM_devolve_o_item_do_Estoque()
    {
        var value = Lab.Eval("ITEM(\"ITEM-B\")");
        value.Kind.Should().Be(ValueKind.Item);
        value.Item!.Id.Should().Be(FakeItems.IdOf("ITEM-B"));
    }

    [Fact]
    public void CONSULTAR_devolve_o_estado_Consultar_com_o_motivo()
    {
        var value = Lab.Eval("CONSULTAR(\"Medida fora das regras\")");
        value.Kind.Should().Be(ValueKind.Consult);
        value.Reason.Should().Be("Medida fora das regras");
        Lab.Eval("SE(f; CONSULTAR(\"x\"); 1)").Kind.Should().Be(ValueKind.Consult);
        Lab.Text("SE(NAO(f); CONSULTAR(\"x\"); 1)").Should().Be("1");
    }

    // ---- propagação de estados (CA 23) ----

    [Fact]
    public void Estado_especial_contamina_conta_comparacao_e_condicao()
    {
        Lab.Eval("CONSULTAR(\"m\") + 1").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("2 * CONSULTAR(\"m\")").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("CONSULTAR(\"m\") > 1").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("1 < CONSULTAR(\"m\")").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("SE(CONSULTAR(\"m\") > 1; 1; 2)").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("ABS(CONSULTAR(\"m\"))").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("MAXIMO(1; CONSULTAR(\"m\"))").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("ARREDONDAR(CONSULTAR(\"m\"); 0)").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("NAO(CONSULTAR(\"m\") > 1)").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("E(f; CONSULTAR(\"m\") > 1)").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("-CONSULTAR(\"m\")").Kind.Should().Be(ValueKind.Consult);
    }

    [Fact]
    public void O_primeiro_estado_encontrado_na_ordem_de_avaliacao_vence()
    {
        Lab.Eval("CONSULTAR(\"primeiro\") + c_vazia").Reason.Should().Be("primeiro");
        var second = Lab.Eval("c_vazia + CONSULTAR(\"segundo\")");
        second.Kind.Should().Be(ValueKind.ToDefine);
        second.State!.Key.Should().Be("c_vazia");
    }

    [Fact]
    public void Estado_em_cadeia_de_calculos_chega_ao_dependente_e_os_outros_seguem()
    {
        var compiled = Lab.Compile(Lab.Base(
            new CalculationDef("c1", "CONSULTAR(\"sem regra\")"),
            new CalculationDef("d2", "c1 + 1"),
            new CalculationDef("c3", "a * 2")));
        var result = ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result;
        var values = result.Values.ToDictionary(v => v.Key, v => v.Value);
        values["c1"].Kind.Should().Be(ValueKind.Consult);
        values["d2"].Kind.Should().Be(ValueKind.Consult);
        values["c3"].Number.Should().Be(10m);
        result.HasPending.Should().BeTrue();
    }

    // ---- erros de cálculo (CA 24) ----

    [Fact]
    public void Divisao_por_zero_em_tempo_de_calculo_e_erro_com_codigo_mensagem_e_posicao()
    {
        var value = Lab.Eval("a / (b - 2)");
        value.Kind.Should().Be(ValueKind.Error);
        value.Error!.Code.Should().Be(EngineErrorCodes.DivisionByZero);
        value.Error.Message.Should().NotBeNullOrWhiteSpace();
        value.Error.End.Should().BeGreaterThan(value.Error.Start);
        value.Error.Where.Should().Contain("'r'");
    }

    [Fact]
    public void Estouro_do_decimal_e_erro_de_cada_ponto_e_nao_derruba()
    {
        var value = Lab.Eval("79228162514264337593543950335 * 10");
        value.Kind.Should().Be(ValueKind.Error);
        value.Error!.Code.Should().Be(EngineErrorCodes.NumericOverflow);
        Lab.Eval("79228162514264337593543950335 + 79228162514264337593543950335").Kind.Should().Be(ValueKind.Error);
        Lab.Eval("-79228162514264337593543950335 - 79228162514264337593543950335").Kind.Should().Be(ValueKind.Error);
    }

    [Fact]
    public void Erro_se_propaga_aos_dependentes_e_os_demais_continuam()
    {
        var compiled = Lab.Compile(Lab.Base(
            new CalculationDef("r1", "a / (b - 2)"),
            new CalculationDef("r2", "r1 + 1"),
            new CalculationDef("r3", "a + b")));
        var values = ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result.Values.ToDictionary(v => v.Key, v => v.Value);
        values["r1"].Error!.Code.Should().Be(EngineErrorCodes.DivisionByZero);
        values["r2"].Kind.Should().Be(ValueKind.Error);
        values["r2"].Error!.Code.Should().Be(EngineErrorCodes.DivisionByZero);
        values["r3"].Number.Should().Be(7m);
    }

    // ---- entradas (CA 25) ----

    [Fact]
    public void Entradas_invalidas_sao_recusadas_antes_de_calcular_com_a_lista_por_chave()
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "a + b")));
        var inputs = Lab.Inputs(i =>
        {
            i["n"] = InputValue.Of(101m);
            i["t"] = InputValue.Of("inexistente");
            i["f"] = InputValue.Of(1m);
            i["a"] = InputValue.Of("texto");
            i["naoexiste"] = InputValue.Of(1m);
            i.Remove("b");
        });
        var result = ConfiguratorEngine.Calculate(compiled, inputs).Result;
        result.Status.Should().Be(CalculationStatus.InvalidInputs);
        result.Values.Should().BeEmpty();
        result.InputIssues.Select(x => x.Key).Should().BeEquivalentTo(["n", "t", "f", "a", "naoexiste", "b"]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    [InlineData(2.5)]
    public void Resposta_fora_de_minimo_maximo_ou_nao_inteira_e_recusada(double n)
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "n")));
        var result = ConfiguratorEngine.Calculate(compiled, Lab.Inputs(i => i["n"] = InputValue.Of((decimal)n))).Result;
        result.Status.Should().Be(CalculationStatus.InvalidInputs);
        result.InputIssues.Should().ContainSingle(x => x.Key == "n");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void Resposta_nos_extremos_do_intervalo_e_aceita(double n) =>
        Lab.Text("n", i => i["n"] = InputValue.Of((decimal)n)).Should().Be(((int)n).ToString(System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void Entrada_com_chave_de_texto_perigoso_e_recusada_sem_ecoar_o_texto()
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "a")));
        var inputs = Lab.Inputs(i => i["a‮\nb"] = InputValue.Of(1m));
        var result = ConfiguratorEngine.Calculate(compiled, inputs).Result;
        result.Status.Should().Be(CalculationStatus.InvalidInputs);
        result.InputIssues.Should().ContainSingle().Which.Key.Should().NotContain("‮").And.NotContain("\n");
    }

    [Fact]
    public void Calculo_nunca_lanca_por_entrada_do_usuario()
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "a")));
        var act = () => ConfiguratorEngine.Calculate(compiled, new Dictionary<string, InputValue>());
        act.Should().NotThrow();
    }
}
