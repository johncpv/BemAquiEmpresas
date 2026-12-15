using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a CA 14 a 17: conferência da definição (os nove casos do 03 §7), ordem de cálculo, tipos, nomes usados e itens.</summary>
public class DefinitionCheckerTests
{
    private static DefinitionCheck Check(params (string Key, string Formula)[] calculations) =>
        ConfiguratorEngine.Check(Lab.Base([.. calculations.Select(c => new CalculationDef(c.Key, c.Formula))]), Lab.Items);

    private static DefinitionIssue Single(DefinitionCheck check)
    {
        check.IsValid.Should().BeFalse();
        return check.Errors.Should().ContainSingle().Subject;
    }

    // ---- um teste por caso do 03 §7 (CA 14) ----

    [Fact]
    public void Caso1_erro_de_sintaxe_aponta_o_calculo_e_a_posicao()
    {
        var issue = Single(Check(("r", "a + * 2")));
        issue.Code.Should().Be(EngineErrorCodes.FormulaSyntax);
        issue.Location.Kind.Should().Be(LocationKind.Calculation);
        issue.Location.Key.Should().Be("r");
        issue.End.Should().BeGreaterThan(issue.Start);
    }

    [Theory]
    [InlineData("naoexiste + 1", EngineErrorCodes.UnknownName)]
    [InlineData("BUSCAR_FAIXA(nada; valor; a)", EngineErrorCodes.UnknownName)]
    [InlineData("BUSCAR_FAIXA(faixas; nada; a)", EngineErrorCodes.UnknownName)]
    [InlineData("FUNCAOQUENAOEXISTE(a)", EngineErrorCodes.UnknownName)]
    public void Caso2_nome_tabela_coluna_ou_funcao_inexistente(string formula, string code) =>
        Single(Check(("r", formula))).Code.Should().Be(code);

    [Theory]
    [InlineData("SE(f; 1)")]
    [InlineData("ABS(a; b)")]
    [InlineData("a + t")]
    [InlineData("SE(f; 1; \"x\")")]
    [InlineData("NAO(a)")]
    [InlineData("a = t")]
    [InlineData("ARREDONDAR(a; 9)")]
    [InlineData("ARREDONDAR(a; b)")]
    public void Caso3_aridade_ou_tipo_incompativel(string formula) =>
        Single(Check(("r", formula))).Code.Should().Be(EngineErrorCodes.TypeMismatch);

    [Fact]
    public void Caso4_ciclo_entre_calculos_traz_o_caminho()
    {
        var check = Check(("x", "y + 1"), ("y", "z + 1"), ("z", "x + 1"));
        var issue = check.Errors.Should().ContainSingle(e => e.Code == EngineErrorCodes.Cycle).Subject;
        issue.Message.Should().Contain("→").And.Contain("x").And.Contain("y").And.Contain("z");
    }

    [Fact]
    public void Caso4_calculo_que_usa_a_si_mesmo_e_ciclo() =>
        Check(("x", "x + 1")).Errors.Should().Contain(e => e.Code == EngineErrorCodes.Cycle);

    [Theory]
    [InlineData("BUSCAR(combo; res; t)")]
    [InlineData("BUSCAR(combo; res; t; t)")]
    [InlineData("BUSCAR(combo; res; a; b)")]
    [InlineData("BUSCAR_FAIXA(combo; res; a)")]
    [InlineData("BUSCAR(faixas; valor; a)")]
    [InlineData("BUSCAR_FAIXA(faixas; valor; t)")]
    public void Caso5_busca_com_chaves_erradas_ou_em_tabela_de_outro_tipo(string formula) =>
        Single(Check(("r", formula))).Code.Should().Be(EngineErrorCodes.LookupKeys);

    [Fact]
    public void Caso6_item_inexistente_e_erro()
    {
        var issue = Single(Check(("r", "ITEM(\"NAO-EXISTE\")")));
        issue.Code.Should().Be(EngineErrorCodes.UnknownItem);
        issue.Message.Should().Contain("NAO-EXISTE");
    }

    [Fact]
    public void Caso7_tipo_do_resultado_diferente_do_esperado_no_lugar_de_uso()
    {
        var definition = Lab.Base(new CalculationDef("r", "a + 1", FormulaType.Text));
        var issue = Single(ConfiguratorEngine.Check(definition, Lab.Items));
        issue.Code.Should().Be(EngineErrorCodes.ResultType);
    }

    [Fact]
    public void Caso7_regra_de_material_com_quantidade_que_nao_e_numero_e_erro()
    {
        var definition = Lab.Base() with { Rules = [new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "t")] };
        Single(ConfiguratorEngine.Check(definition, Lab.Items)).Code.Should().Be(EngineErrorCodes.ResultType);
    }

    [Fact]
    public void Caso7_condicao_de_verificacao_e_produto_tem_tipos_exigidos()
    {
        var definition = Lab.Base() with
        {
            Product = new ProductRuleDef("a"),
            Checks = [new CheckDef(Guid.NewGuid(), "a + 1", CheckSeverity.Block, "msg")],
            Rules = [new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1", Condition: "a")],
        };
        var check = ConfiguratorEngine.Check(definition, Lab.Items);
        check.Errors.Should().HaveCount(3).And.OnlyContain(e => e.Code == EngineErrorCodes.ResultType);
        check.Errors.Select(e => e.Location.Kind).Should().BeEquivalentTo([LocationKind.ProductRule, LocationKind.Check, LocationKind.MaterialRule]);
    }

    [Fact]
    public void Caso8_divisao_por_literal_zero()
    {
        var issue = Single(Check(("r", "a / 0")));
        issue.Code.Should().Be(EngineErrorCodes.DivisionByZero);
        issue.End.Should().BeGreaterThan(issue.Start);
    }

    [Fact]
    public void Caso9_limite_ultrapassado_na_formula_e_na_definicao()
    {
        Single(Check(("r", string.Join("+", Enumerable.Repeat("a", 600))))).Code.Should().Be(EngineErrorCodes.LimitExceeded);
        var questions = Enumerable.Range(0, 101).Select(i => new QuestionDef("p" + i, QuestionKind.Decimal)).ToList();
        ConfiguratorEngine.Check(new ConfiguratorDefinition { Questions = questions }, Lab.Items).Errors
            .Should().Contain(e => e.Code == EngineErrorCodes.LimitExceeded);
    }

    // ---- lista completa de erros, com a regra apontada ----

    [Fact]
    public void Devolve_a_lista_de_todos_os_erros_de_uma_vez_cada_um_com_sua_regra()
    {
        var definition = Lab.Base(new CalculationDef("c1", "a +"), new CalculationDef("d2", "naoexiste"), new CalculationDef("c3", "a / 0")) with
        {
            Product = new ProductRuleDef("ITEM(\"NAO-EXISTE\")"),
            Rules = [new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1 +")],
            Checks = [new CheckDef(Guid.NewGuid(), "a >", CheckSeverity.Warn, "msg")],
        };
        var check = ConfiguratorEngine.Check(definition, Lab.Items);
        check.IsValid.Should().BeFalse();
        check.Compiled.Should().BeNull();
        check.Errors.Select(e => e.Location.Kind).Should().Contain([
            LocationKind.Calculation, LocationKind.ProductRule, LocationKind.MaterialRule, LocationKind.Check]);
        check.Errors.Where(e => e.Location.Kind == LocationKind.Calculation).Select(e => e.Location.Key).Should().BeEquivalentTo(["c1", "d2", "c3"]);
        check.Errors.Single(e => e.Location.Kind == LocationKind.MaterialRule).Location.Field.Should().NotBeNullOrEmpty();
    }

    // ---- ordem, tipos e nomes usados (CA 15) ----

    [Fact]
    public void Ordem_de_calculo_e_topologica_independente_da_ordem_declarada()
    {
        var check = Check(("c", "b2 + 1"), ("b2", "a2 + 1"), ("a2", "a * 2"));
        check.IsValid.Should().BeTrue();
        check.Compiled!.Calculations.Select(c => c.Key).Should().Equal("a2", "b2", "c");
    }

    [Fact]
    public void Cada_formula_traz_o_tipo_e_os_nomes_que_usa()
    {
        var definition = Lab.Base(
            new CalculationDef("num", "a * c2 + n"),
            new CalculationDef("txt", "SE(f; t; \"z\")"),
            new CalculationDef("lg", "E(num > 3; f)"),
            new CalculationDef("it", "ITEM(\"ITEM-A\")")) with
        {
            Product = new ProductRuleDef("SE(lg; ITEM(\"PROD-1\"); ITEM(\"PROD-2\"))"),
        };
        var compiled = ConfiguratorEngine.Check(definition, Lab.Items).Compiled!;
        var byKey = compiled.Calculations.ToDictionary(c => c.Key);
        byKey["num"].Formula.Type.Should().Be(FormulaType.Number);
        byKey["num"].Formula.UsedNames.Should().BeEquivalentTo(["a", "c2", "n"]);
        byKey["txt"].Formula.Type.Should().Be(FormulaType.Text);
        byKey["lg"].Formula.Type.Should().Be(FormulaType.Logical);
        byKey["lg"].Formula.UsedNames.Should().BeEquivalentTo(["num", "f"]);
        byKey["it"].Formula.Type.Should().Be(FormulaType.Item);
        compiled.Product!.Type.Should().Be(FormulaType.Item);
        compiled.Product.UsedNames.Should().BeEquivalentTo(["lg"]);
        compiled.Calculations.Select(c => c.Key).ToList().IndexOf("num").Should().BeLessThan(compiled.Calculations.Select(c => c.Key).ToList().IndexOf("lg"));
    }

    // ---- itens (CA 16) ----

    [Fact]
    public void Item_existente_resolve_o_id_e_ativo_nao_gera_aviso()
    {
        var check = Check(("r", "ITEM(\"ITEM-A\")"));
        check.IsValid.Should().BeTrue();
        check.Warnings.Should().BeEmpty();
        check.Compiled!.Items["ITEM-A"].Id.Should().Be(FakeItems.IdOf("ITEM-A"));
        check.Compiled.ReferencedItemCodes.Should().Contain("ITEM-A");
    }

    [Fact]
    public void Item_inativo_e_aviso_ao_salvar_e_erro_so_na_liberacao()
    {
        var definition = Lab.Base(new CalculationDef("r", "ITEM(\"ITEM-INATIVO\")"));
        var save = ConfiguratorEngine.Check(definition, Lab.Items);
        save.IsValid.Should().BeTrue();
        save.Warnings.Should().ContainSingle(w => w.Code == EngineErrorCodes.InactiveItem && w.IsWarning);

        var release = ConfiguratorEngine.Check(definition, Lab.Items, new CheckOptions(ForRelease: true));
        release.IsValid.Should().BeFalse();
        release.Errors.Should().ContainSingle(e => e.Code == EngineErrorCodes.InactiveItem);
    }

    [Fact]
    public void Item_citado_em_tabela_tambem_e_conferido()
    {
        var table = new TableDef("t_item", TableKind.Exact,
            [new("k", ColumnRole.Lookup, FormulaType.Number), new("cod", ColumnRole.Value, FormulaType.Item)],
            [[TableCell.Of(1m), TableCell.Of("NAO-EXISTE")]]);
        var check = ConfiguratorEngine.Check(Lab.Base(new CalculationDef("r", "BUSCAR(t_item; cod; 1)")) with { Tables = [table] }, Lab.Items);
        check.Errors.Should().Contain(e => e.Code == EngineErrorCodes.UnknownItem);
    }

    // ---- perda divergente (CA 17) ----

    [Fact]
    public void Mesmo_item_fixo_com_perdas_diferentes_e_erro_so_na_liberacao_e_aponta_as_duas_regras()
    {
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        var definition = Lab.Base() with
        {
            Rules =
            [
                new MaterialRuleDef(r1, "ITEM(\"ITEM-A\")", "1", Scrap: "5"),
                new MaterialRuleDef(r2, "ITEM(\"ITEM-A\")", "2", Scrap: "10"),
            ],
        };
        ConfiguratorEngine.Check(definition, Lab.Items).IsValid.Should().BeTrue();

        var release = ConfiguratorEngine.Check(definition, Lab.Items, new CheckOptions(ForRelease: true));
        var issue = release.Errors.Should().ContainSingle(e => e.Code == EngineErrorCodes.ScrapMismatch).Subject;
        issue.RelatedRules.Should().BeEquivalentTo([r1, r2]);
    }

    [Fact]
    public void Mesma_perda_ou_itens_diferentes_nao_sao_erro()
    {
        var definition = Lab.Base() with
        {
            Rules =
            [
                new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1", Scrap: "5"),
                new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "2", Scrap: "5"),
                new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-B\")", "2", Scrap: "9"),
            ],
        };
        ConfiguratorEngine.Check(definition, Lab.Items, new CheckOptions(ForRelease: true)).IsValid.Should().BeTrue();
    }

    // ---- estrutura: perguntas, constantes, tabelas ----

    [Fact]
    public void Chave_repetida_ou_invalida_e_erro()
    {
        var definition = new ConfiguratorDefinition
        {
            Questions = [new("a", QuestionKind.Decimal), new("a", QuestionKind.Decimal), new("Maiuscula", QuestionKind.Decimal)],
            Constants = [new("a", 1m)],
        };
        ConfiguratorEngine.Check(definition, Lab.Items).Errors.Should().OnlyContain(e => e.Code == EngineErrorCodes.InvalidDefinition);
    }

    [Fact]
    public void Pergunta_de_opcao_exige_opcoes_validas_e_sem_repeticao()
    {
        var definition = new ConfiguratorDefinition
        {
            Questions =
            [
                new("sem", QuestionKind.Option, Options: []),
                new("dup", QuestionKind.Option, Options: ["a", "A"]),
                new("aspas", QuestionKind.Option, Options: ["com \"aspas\""]),
            ],
        };
        var errors = ConfiguratorEngine.Check(definition, Lab.Items).Errors;
        errors.Should().HaveCountGreaterThanOrEqualTo(3);
        errors.Select(e => e.Code).Should().Contain([EngineErrorCodes.InvalidDefinition, EngineErrorCodes.InvalidText]);
    }

    [Fact]
    public void Minimo_maior_que_maximo_e_erro() =>
        ConfiguratorEngine.Check(new ConfiguratorDefinition { Questions = [new("a", QuestionKind.Decimal, Min: 5, Max: 1)] }, Lab.Items)
            .Errors.Should().ContainSingle(e => e.Code == EngineErrorCodes.InvalidDefinition);

    [Fact]
    public void Tabela_por_faixa_com_ate_fora_de_ordem_e_erro()
    {
        var table = new TableDef("f", TableKind.Range,
            [new("ate", ColumnRole.Upto, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Number)],
            [[TableCell.Of(20m), TableCell.Of(1m)], [TableCell.Of(10m), TableCell.Of(2m)]]);
        ConfiguratorEngine.Check(new ConfiguratorDefinition { Tables = [table] }, Lab.Items).Errors
            .Should().ContainSingle(e => e.Code == EngineErrorCodes.InvalidDefinition && e.Message.Contains("crescente", StringComparison.Ordinal));
    }

    [Fact]
    public void Tabela_exata_com_combinacao_repetida_ou_celula_de_busca_vazia_e_erro()
    {
        var table = new TableDef("e", TableKind.Exact,
            [new("k", ColumnRole.Lookup, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Number)],
            [[TableCell.Of(1m), TableCell.Of(1m)], [TableCell.Of(1m), TableCell.Of(2m)], [TableCell.Empty, TableCell.Of(3m)]]);
        ConfiguratorEngine.Check(new ConfiguratorDefinition { Tables = [table] }, Lab.Items).Errors
            .Should().HaveCountGreaterThanOrEqualTo(2);
    }

    [Fact]
    public void Linha_com_numero_de_celulas_errado_ou_tipo_trocado_e_erro()
    {
        var table = new TableDef("e", TableKind.Exact,
            [new("k", ColumnRole.Lookup, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Number)],
            [[TableCell.Of(1m)], [TableCell.Of("texto"), TableCell.Of(1m)]]);
        ConfiguratorEngine.Check(new ConfiguratorDefinition { Tables = [table] }, Lab.Items).Errors
            .Should().HaveCountGreaterThanOrEqualTo(2);
    }

    [Fact]
    public void Casas_decimais_do_arredondamento_precisam_ser_literal_inteiro_de_0_a_6()
    {
        Check(("r", "ARREDONDAR(a; 6)")).IsValid.Should().BeTrue();
        Check(("r", "ARREDONDAR(a; 7)")).IsValid.Should().BeFalse();
        Check(("r", "ARREDONDAR(a; 1.5)")).IsValid.Should().BeFalse();
        Check(("r", "ARREDONDAR(a; -1)")).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Padrao_e_informado_so_aceitam_o_nome_de_pergunta()
    {
        Check(("r", "PADRAO(o; 1)")).IsValid.Should().BeTrue();
        Check(("r", "INFORMADO(o)")).IsValid.Should().BeTrue();
        Check(("r", "PADRAO(c2; 1)")).IsValid.Should().BeFalse();
        Check(("r", "INFORMADO(a + 1)")).IsValid.Should().BeFalse();
        Check(("r", "PADRAO(a; \"x\")")).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Consultar_combina_com_qualquer_tipo_e_exige_texto_literal()
    {
        Check(("r", "SE(f; CONSULTAR(\"sem regra\"); 1)")).IsValid.Should().BeTrue();
        Check(("r", "CONSULTAR(a)")).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Verificacao_sem_mensagem_ou_com_quebra_de_linha_e_recusada()
    {
        foreach (var message in new[] { "", "   ", "linha1\nlinha2", new string('x', 201) })
        {
            var definition = Lab.Base() with { Checks = [new CheckDef(Guid.NewGuid(), "a > 1", CheckSeverity.Block, message)] };
            ConfiguratorEngine.Check(definition, Lab.Items).IsValid.Should().BeFalse(message);
        }
    }

    [Fact]
    public void Conferencia_nao_lanca_com_definicao_hostil()
    {
        var definition = new ConfiguratorDefinition
        {
            Questions = [new(null!, QuestionKind.Decimal)],
            Calculations = [new CalculationDef("r", null!)],
        };
        var act = () => ConfiguratorEngine.Check(definition, Lab.Items);
        act.Should().NotThrow();
    }
}
