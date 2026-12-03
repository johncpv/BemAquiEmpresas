using System.Globalization;
using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a CA 26 a 29: regras de material, soma por item com conversão, produto, verificações, determinismo e explicação.</summary>
public class MaterialAndResultTests
{
    private static MaterialRuleDef Rule(string item, string quantity, string? condition = null, string? scrap = null, string? group = null, Guid? unit = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), $"ITEM(\"{item}\")", quantity, condition, scrap, group, unit);

    private static CalculationResult Run(IEnumerable<MaterialRuleDef> rules, IUnitConverter? converter = null, Action<Dictionary<string, InputValue>>? tweak = null)
    {
        var definition = Lab.Base() with { Rules = [.. rules] };
        var compiled = Lab.Compile(definition);
        return ConfiguratorEngine.Calculate(compiled, Lab.Inputs(tweak), converter).Result;
    }

    // ---- regras do 03 §8.3 (CA 26) ----

    [Fact]
    public void Linha_entra_com_a_quantidade_e_na_unidade_de_estoque()
    {
        var result = Run([Rule("ITEM-A", "a * 2", group: "Estrutura")]);
        var line = result.Lines.Should().ContainSingle().Subject;
        line.Sequence.Should().Be(1);
        line.ItemCode.Should().Be("ITEM-A");
        line.ItemId.Should().Be(FakeItems.IdOf("ITEM-A"));
        line.Quantity.Should().Be(10m);
        line.UnitId.Should().Be(FakeItems.StockUnit);
        line.Group.Should().Be("Estrutura");
        line.Pending.Should().Be(PendingKind.None);
        line.ScrapPct.Should().Be(0m);
    }

    [Fact]
    public void Condicao_falsa_tira_a_linha_com_o_motivo_na_explicacao()
    {
        var id = Guid.NewGuid();
        var compiled = Lab.Compile(Lab.Base() with { Rules = [Rule("ITEM-A", "1", condition: "a > 99", id: id)] });
        var output = ConfiguratorEngine.Calculate(compiled, Lab.Inputs(), options: new CalculationOptions { IncludeExplanation = true });
        output.Result.Lines.Should().BeEmpty();
        var note = output.Explanation!.Rules.Should().ContainSingle().Subject;
        note.RuleId.Should().Be(id);
        note.Included.Should().BeFalse();
        note.Reason.Should().Contain("falso");
    }

    [Fact]
    public void Condicao_verdadeira_deixa_a_linha_entrar() =>
        Run([Rule("ITEM-A", "1", condition: "f")]).Lines.Should().ContainSingle();

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("a - 5")]
    [InlineData("0.00004")]
    public void Quantidade_zero_negativa_ou_que_zera_ao_arredondar_tira_a_linha(string quantity) =>
        Run([Rule("ITEM-A", quantity)]).Lines.Should().BeEmpty();

    [Fact]
    public void Quantidade_zero_explica_o_motivo()
    {
        var compiled = Lab.Compile(Lab.Base() with { Rules = [Rule("ITEM-A", "0"), Rule("ITEM-B", "-2")] });
        var output = ConfiguratorEngine.Calculate(compiled, Lab.Inputs(), options: new CalculationOptions { IncludeExplanation = true });
        output.Explanation!.Rules.Select(r => r.Reason).Should().Equal("A quantidade deu zero.", "A quantidade deu negativa.");
    }

    [Theory]
    [InlineData("1 / 3", "0.3333")]
    [InlineData("2 / 3", "0.6667")]
    [InlineData("0.00005", "0.0001")]
    [InlineData("1.23455", "1.2346")]
    public void Quantidade_e_arredondada_a_4_casas_com_o_meio_para_longe_do_zero(string quantity, string expected)
    {
        var line = Run([Rule("ITEM-A", quantity)]).Lines.Should().ContainSingle().Subject;
        Numbers.Format(line.Quantity!.Value).Should().Be(expected);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("101")]
    public void Perda_fora_de_0_a_100_e_erro_de_calculo_da_linha(string scrap)
    {
        var line = Run([Rule("ITEM-A", "1", scrap: scrap)]).Lines.Should().ContainSingle().Subject;
        line.Pending.Should().Be(PendingKind.Error);
        line.PendingCode.Should().Be(EngineErrorCodes.InvalidScrap);
        line.Quantity.Should().BeNull();
    }

    [Fact]
    public void Perda_valida_acompanha_a_linha_sem_alterar_a_quantidade()
    {
        var line = Run([Rule("ITEM-A", "10", scrap: "5")]).Lines.Should().ContainSingle().Subject;
        line.ScrapPct.Should().Be(5m);
        line.Quantity.Should().Be(10m);
    }

    // ---- pendências ----

    [Fact]
    public void Quantidade_em_estado_especial_vira_pendencia_com_o_item_e_o_motivo()
    {
        var line = Run([Rule("ITEM-A", "BUSCAR_FAIXA(faixas; valor; a)")], tweak: i => i["a"] = InputValue.Of(60m)).Lines.Should().ContainSingle().Subject;
        line.Pending.Should().Be(PendingKind.Consult);
        line.ItemCode.Should().Be("ITEM-A");
        line.Quantity.Should().BeNull();
        line.PendingReason.Should().Contain("faixas");
    }

    [Fact]
    public void Celula_vazia_na_quantidade_e_A_definir_e_condicao_sem_valor_tambem_pende()
    {
        Run([Rule("ITEM-A", "BUSCAR_FAIXA(faixas; valor; a)")], tweak: i => i["a"] = InputValue.Of(30m)).Lines.Single().Pending.Should().Be(PendingKind.ToDefine);
        var line = Run([Rule("ITEM-A", "1", condition: "o > 1")]).Lines.Should().ContainSingle().Subject;
        line.Pending.Should().Be(PendingKind.ToDefine);
        line.ItemCode.Should().BeNull();
    }

    [Fact]
    public void Divisao_por_zero_na_quantidade_vira_pendencia_de_erro_com_o_codigo()
    {
        var line = Run([Rule("ITEM-A", "a / (b - 2)")]).Lines.Should().ContainSingle().Subject;
        line.Pending.Should().Be(PendingKind.Error);
        line.PendingCode.Should().Be(EngineErrorCodes.DivisionByZero);
    }

    [Fact]
    public void Item_em_estado_especial_vira_pendencia_sem_item()
    {
        var definition = Lab.Base() with { Rules = [new MaterialRuleDef(Guid.NewGuid(), "BUSCAR_FAIXA(faixas; cod; a)", "1")] };
        var result = ConfiguratorEngine.Calculate(Lab.Compile(definition), Lab.Inputs(i => i["a"] = InputValue.Of(60m))).Result;
        var line = result.Lines.Should().ContainSingle().Subject;
        line.Pending.Should().Be(PendingKind.Consult);
        line.ItemId.Should().BeNull();
        result.HasPending.Should().BeTrue();
    }

    // ---- soma de regras do mesmo item (CA 27) ----

    [Fact]
    public void Regras_do_mesmo_item_somam_numa_linha_so_com_as_regras_de_origem()
    {
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        var result = Run([Rule("ITEM-A", "1.5", id: r1), Rule("ITEM-B", "1"), Rule("ITEM-A", "2.25", id: r2)]);
        result.Lines.Should().HaveCount(2);
        var line = result.Lines.Single(l => l.ItemCode == "ITEM-A");
        line.Quantity.Should().Be(3.75m);
        line.RuleIds.Should().Equal(r1, r2);
        result.Lines.Select(l => l.Sequence).Should().Equal(1, 2);
        result.Lines[0].ItemCode.Should().Be("ITEM-A");
    }

    [Fact]
    public void Soma_converte_cada_quantidade_para_a_unidade_de_estoque()
    {
        var result = Run([Rule("ITEM-A", "1"), Rule("ITEM-A", "1", unit: FakeItems.OtherUnit)], new FakeConverter(2.5m));
        var line = result.Lines.Should().ContainSingle().Subject;
        line.Quantity.Should().Be(3.5m);
        line.UnitId.Should().Be(FakeItems.StockUnit);
        line.RuleIds.Should().HaveCount(2);
    }

    [Fact]
    public void Sem_conversao_cadastrada_a_linha_vira_pendencia()
    {
        var result = Run([Rule("ITEM-A", "1"), Rule("ITEM-A", "1", unit: FakeItems.OtherUnit)], new FakeConverter(0m));
        var line = result.Lines.Should().ContainSingle().Subject;
        line.Pending.Should().Be(PendingKind.Error);
        line.PendingCode.Should().Be(EngineErrorCodes.UnitConversionMissing);
        line.Quantity.Should().BeNull();
        Run([Rule("ITEM-A", "1", unit: FakeItems.OtherUnit)]).Lines.Single().PendingCode.Should().Be(EngineErrorCodes.UnitConversionMissing);
    }

    [Fact]
    public void Perda_diferente_com_item_de_formula_vira_pendencia_sem_escolher_uma()
    {
        var definition = Lab.Base() with
        {
            Rules =
            [
                new MaterialRuleDef(Guid.NewGuid(), "SE(f; ITEM(\"ITEM-A\"); ITEM(\"ITEM-B\"))", "1", Scrap: "5"),
                new MaterialRuleDef(Guid.NewGuid(), "SE(f; ITEM(\"ITEM-A\"); ITEM(\"ITEM-B\"))", "2", Scrap: "10"),
            ],
        };
        Lab.Compile(definition, options: new CheckOptions(ForRelease: true));
        var line = ConfiguratorEngine.Calculate(Lab.Compile(definition), Lab.Inputs()).Result.Lines.Should().ContainSingle().Subject;
        line.Pending.Should().Be(PendingKind.Error);
        line.PendingCode.Should().Be(EngineErrorCodes.ScrapMismatch);
        line.Quantity.Should().BeNull();
        line.RuleIds.Should().HaveCount(2);
    }

    [Fact]
    public void Mesma_perda_soma_normalmente_e_a_soma_que_zera_tira_a_linha()
    {
        Run([Rule("ITEM-A", "1", scrap: "5"), Rule("ITEM-A", "2", scrap: "5")]).Lines.Single().Quantity.Should().Be(3m);
        Run([Rule("ITEM-A", "0.00003"), Rule("ITEM-A", "0.00003")]).Lines.Single().Quantity.Should().Be(0.0001m);
    }

    // ---- produto ----

    [Fact]
    public void Produto_recomendado_vem_da_formula()
    {
        var definition = Lab.Base() with { Product = new ProductRuleDef("SE(a > 1; ITEM(\"PROD-1\"); ITEM(\"PROD-2\"))") };
        var compiled = Lab.Compile(definition);
        var big = ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result.Product!;
        big.ItemCode.Should().Be("PROD-1");
        big.ItemId.Should().Be(FakeItems.IdOf("PROD-1"));
        big.Pending.Should().Be(PendingKind.None);
        ConfiguratorEngine.Calculate(compiled, Lab.Inputs(i => i["a"] = InputValue.Of(0m))).Result.Product!.ItemCode.Should().Be("PROD-2");
    }

    [Fact]
    public void Produto_fora_das_regras_e_pendencia_que_o_vendedor_le_como_Depende_da_Engenharia()
    {
        var definition = Lab.Base() with { Product = new ProductRuleDef("SE(a > 1; CONSULTAR(\"Medida especial\"); ITEM(\"PROD-2\"))") };
        var product = ConfiguratorEngine.Calculate(Lab.Compile(definition), Lab.Inputs()).Result.Product!;
        product.Pending.Should().Be(PendingKind.Consult);
        product.ItemId.Should().BeNull();
        product.PendingReason.Should().Be("Medida especial");
    }

    [Fact]
    public void Sem_regra_de_produto_o_resultado_nao_tem_produto() =>
        ConfiguratorEngine.Calculate(Lab.Compile(Lab.Base()), Lab.Inputs()).Result.Product.Should().BeNull();

    // ---- verificações ----

    [Fact]
    public void Verificacao_falsa_mostra_a_mensagem_com_o_valor_trocado_so_como_texto()
    {
        var id = Guid.NewGuid();
        var definition = Lab.Base() with
        {
            Checks =
            [
                new CheckDef(id, "a > 99", CheckSeverity.Block, "A largura {a} passa de {c2} e {naoexiste} fica; {a"),
                new CheckDef(Guid.NewGuid(), "a > 1", CheckSeverity.Warn, "ok"),
                new CheckDef(Guid.NewGuid(), "c_vazia > 1", CheckSeverity.Block, "sem valor"),
            ],
        };
        var checks = ConfiguratorEngine.Calculate(Lab.Compile(definition), Lab.Inputs()).Result.Checks;
        checks[0].State.Should().Be(CheckState.Failed);
        checks[0].Id.Should().Be(id);
        checks[0].Severity.Should().Be(CheckSeverity.Block);
        checks[0].Message.Should().Be("A largura 5 passa de 2 e {naoexiste} fica; {a");
        checks[1].State.Should().Be(CheckState.Passed);
        checks[1].Message.Should().BeNull();
        checks[2].State.Should().Be(CheckState.Pending);
        checks[2].Message.Should().Contain("Não foi possível verificar");
    }

    // ---- determinismo e hash (CA 28) ----

    private static ConfiguratorDefinition RichDefinition() => Lab.Base(
        new CalculationDef("area", "a * b / 3"),
        new CalculationDef("faixa", "BUSCAR_FAIXA(faixas; valor; a)")) with
    {
        Product = new ProductRuleDef("SE(a > 1; ITEM(\"PROD-1\"); ITEM(\"PROD-2\"))"),
        Rules = [Rule("ITEM-A", "area", id: Guid.Parse("00000000-0000-7000-8000-0000000000a1")), Rule("ITEM-B", "1 / 3", id: Guid.Parse("00000000-0000-7000-8000-0000000000a2"))],
        Checks = [new CheckDef(Guid.Parse("00000000-0000-7000-8000-0000000000c1"), "a > 1", CheckSeverity.Warn, "x")],
    };

    [Fact]
    public void Mesmas_entradas_e_definicao_dao_o_mesmo_resultado_e_o_mesmo_hash_em_qualquer_cultura()
    {
        var compiled = Lab.Compile(RichDefinition());
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var hashes = new List<string>();
            foreach (var name in new[] { "pt-BR", "de-DE", "en-US", "ar-SA", "tr-TR", "fr-FR" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                CultureInfo.CurrentUICulture = new CultureInfo(name);
                var first = ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result;
                var second = ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result;
                first.ResultHash.Should().Be(second.ResultHash);
                hashes.Add(first.ResultHash!);
            }

            hashes.Distinct().Should().ContainSingle();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Hash_muda_quando_o_resultado_muda_e_nao_depende_do_modo_de_calculo()
    {
        var compiled = Lab.Compile(RichDefinition());
        var baseline = ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result.ResultHash;
        ConfiguratorEngine.Calculate(compiled, Lab.Inputs(i => i["a"] = InputValue.Of(6m))).Result.ResultHash.Should().NotBe(baseline);
        ConfiguratorEngine.Calculate(compiled, Lab.Inputs(), options: new CalculationOptions { UseIndexes = false }).Result.ResultHash.Should().Be(baseline);
        ConfiguratorEngine.Calculate(compiled, Lab.Inputs(), options: new CalculationOptions { IncludeExplanation = true }).Result.ResultHash.Should().Be(baseline);
        baseline.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public void Hash_usa_numeros_normalizados_e_nao_o_ruido_do_ultimo_digito()
    {
        // 55/5 e 11 têm o mesmo valor normalizado: o hash tem de ser o mesmo.
        string HashOf(string formula) => ConfiguratorEngine.Calculate(Lab.Compile(Lab.Base(new CalculationDef("r", formula))), Lab.Inputs()).Result.ResultHash!;
        HashOf("1 / 3 * 3").Should().Be(HashOf("1"));
        HashOf("55 / 5").Should().Be(HashOf("11"));
    }

    [Fact]
    public void Resultado_leva_a_versao_do_motor()
    {
        ConfiguratorEngine.Version.Should().Be(1);
        ConfiguratorEngine.Calculate(Lab.Compile(RichDefinition()), Lab.Inputs()).Result.EngineVersion.Should().Be(1);
    }

    // ---- explicação (CA 29) ----

    [Fact]
    public void Explicacao_vem_separada_e_so_quando_pedida()
    {
        var compiled = Lab.Compile(RichDefinition());
        ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Explanation.Should().BeNull();
        var output = ConfiguratorEngine.Calculate(compiled, Lab.Inputs(), options: new CalculationOptions { IncludeExplanation = true });
        output.Explanation.Should().NotBeNull();
        output.Result.GetType().GetProperties().Select(p => p.Name).Should().NotContain(n => n.Contains("Explanation", StringComparison.Ordinal));
    }

    [Fact]
    public void Explicacao_traz_formula_nomes_com_valor_e_a_linha_escolhida_da_tabela()
    {
        var output = ConfiguratorEngine.Calculate(Lab.Compile(RichDefinition()), Lab.Inputs(), options: new CalculationOptions { IncludeExplanation = true });
        var explanation = output.Explanation!;

        var area = explanation.Calculations.Single(c => c.Key == "area").Explanation;
        area.Formula.Should().Be("a * b / 3");
        area.Names.Should().BeEquivalentTo([new NameUse("a", "5"), new NameUse("b", "2")]);
        area.Result.Should().Be(Numbers.Format(Numbers.Normalize12(10m / 3m)));

        var faixa = explanation.Calculations.Single(c => c.Key == "faixa").Explanation;
        faixa.Lookups.Should().ContainSingle().Which.Should().Be(new LookupUse("faixas", "valor", 1, "5"));

        explanation.Product.Should().NotBeNull();
        explanation.Rules.Should().HaveCount(2);
        explanation.Rules[0].Included.Should().BeTrue();
        explanation.Rules[0].Quantity!.Names.Should().ContainSingle(n => n.Name == "area");
        explanation.Checks.Should().ContainSingle();
    }

    [Fact]
    public void Busca_sem_linha_registra_linha_nula_na_explicacao()
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "BUSCAR_FAIXA(faixas; valor; a)")));
        var output = ConfiguratorEngine.Calculate(compiled, Lab.Inputs(i => i["a"] = InputValue.Of(99m)), options: new CalculationOptions { IncludeExplanation = true });
        output.Explanation!.Calculations.Single().Explanation.Lookups.Single().Row.Should().BeNull();
    }

    [Fact]
    public void Resultado_e_explicacao_nunca_levam_custo()
    {
        var names = typeof(CalculationResult).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(CalculationResult).Namespace)
            .SelectMany(t => t.GetProperties().Select(p => p.Name))
            .ToList();
        names.Should().NotContain(n => n.Contains("Cost", StringComparison.OrdinalIgnoreCase) || n.Contains("Price", StringComparison.OrdinalIgnoreCase) || n.Contains("Custo", StringComparison.OrdinalIgnoreCase));
    }
}
