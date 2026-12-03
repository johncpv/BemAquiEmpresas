using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>Configurador fictício "Portão sob medida" (sem dado de cliente, 03 §10), usado como fixture de ponta a ponta do motor.</summary>
internal static class PortaoSobMedida
{
    public static readonly Guid RuleChapa = Guid.Parse("00000000-0000-7000-8000-000000000101");
    public static readonly Guid RulePerfil = Guid.Parse("00000000-0000-7000-8000-000000000102");
    public static readonly Guid RuleMotor = Guid.Parse("00000000-0000-7000-8000-000000000103");
    public static readonly Guid RuleFechadura = Guid.Parse("00000000-0000-7000-8000-000000000104");
    public static readonly Guid RuleParafuso = Guid.Parse("00000000-0000-7000-8000-000000000105");
    public static readonly Guid CheckFolhas = Guid.Parse("00000000-0000-7000-8000-000000000201");
    public static readonly Guid CheckAltura = Guid.Parse("00000000-0000-7000-8000-000000000202");

    public static readonly FakeItems Items = new FakeItems(
        "PORTAO-PAD", "PORTAO-REF", "CHAPA-GALV", "CHAPA-PINT", "CHAPA-INOX", "PERFIL-30", "PERFIL-40", "PERFIL-50", "MOTOR-300", "MOTOR-500", "FECHADURA", "PARAFUSO");

    public static ConfiguratorDefinition Definition() => new()
    {
        Questions =
        [
            new("largura", QuestionKind.Decimal, Min: 0.5m, Max: 6m),
            new("altura", QuestionKind.Decimal, Min: 0.5m, Max: 3m),
            new("folhas", QuestionKind.Integer, Min: 1, Max: 2),
            new("acabamento", QuestionKind.Option, Options: ["Galvanizado", "Pintado", "Inox"]),
            new("motorizado", QuestionKind.Boolean),
            new("reforcado", QuestionKind.Boolean, IsRequired: false),
        ],
        Constants =
        [
            new("perda_chapa", 5m),
            new("fixadores_por_m", 6m),
            new("peso_motor_300", null),
        ],
        Tables =
        [
            new TableDef("perfis", TableKind.Range,
                [new("ate", ColumnRole.Upto, FormulaType.Number), new("item", ColumnRole.Value, FormulaType.Item), new("metros_por_m2", ColumnRole.Value, FormulaType.Number)],
                [
                    [TableCell.Of(2m), TableCell.Of("PERFIL-30"), TableCell.Of(1.2m)],
                    [TableCell.Of(4m), TableCell.Of("PERFIL-40"), TableCell.Of(1.5m)],
                    [TableCell.Of(6m), TableCell.Of("PERFIL-50"), TableCell.Empty],
                ]),
            new TableDef("chapas", TableKind.Exact,
                [new("acabamento", ColumnRole.Lookup, FormulaType.Text), new("item", ColumnRole.Value, FormulaType.Item)],
                [
                    [TableCell.Of("Galvanizado"), TableCell.Of("CHAPA-GALV")],
                    [TableCell.Of("Pintado"), TableCell.Of("CHAPA-PINT")],
                    [TableCell.Of("Inox"), TableCell.Of("CHAPA-INOX")],
                ]),
        ],
        Calculations =
        [
            new CalculationDef("area", "ARREDONDAR(largura * altura; 4)"),
            new CalculationDef("area_chapa", "area * (1 + perda_chapa / 100)"),
            new CalculationDef("largura_folha", "largura / folhas"),
            new CalculationDef("fixadores", "ARREDONDAR_PARA_CIMA(largura * fixadores_por_m; 0)"),
            new CalculationDef("pesada", "E(reforcado_ou_grande; area > 6)"),
            new CalculationDef("reforcado_ou_grande", "OU(PADRAO(reforcado; FALSO); largura > 4)"),
        ],
        Product = new ProductRuleDef("SE(PADRAO(reforcado; FALSO); ITEM(\"PORTAO-REF\"); ITEM(\"PORTAO-PAD\"))"),
        Rules =
        [
            new MaterialRuleDef(RuleChapa, "BUSCAR(chapas; item; acabamento)", "area_chapa", Scrap: "perda_chapa", Group: "Folha"),
            new MaterialRuleDef(RulePerfil, "BUSCAR_FAIXA(perfis; item; largura_folha)", "area * BUSCAR_FAIXA(perfis; metros_por_m2; largura_folha)", Group: "Estrutura"),
            new MaterialRuleDef(RuleMotor, "SE(largura > 4; ITEM(\"MOTOR-500\"); ITEM(\"MOTOR-300\"))", "folhas", Condition: "motorizado", Group: "Automação"),
            new MaterialRuleDef(RuleFechadura, "ITEM(\"FECHADURA\")", "folhas", Group: "Acessórios"),
            new MaterialRuleDef(RuleParafuso, "ITEM(\"PARAFUSO\")", "fixadores", Group: "Acessórios"),
        ],
        Checks =
        [
            new CheckDef(CheckFolhas, "NAO(E(largura > 4; folhas = 1))", CheckSeverity.Block, "Portão de {largura} m precisa de 2 folhas."),
            new CheckDef(CheckAltura, "altura <= 2.5", CheckSeverity.Warn, "Altura de {altura} m pede reforço."),
        ],
    };

    public static CompiledDefinition Compile() => Lab.Compile(Definition(), Items);

    public static Dictionary<string, InputValue> Inputs(decimal largura, decimal altura, int folhas, string acabamento, bool motorizado) => new()
    {
        ["largura"] = InputValue.Of(largura),
        ["altura"] = InputValue.Of(altura),
        ["folhas"] = InputValue.Of(folhas),
        ["acabamento"] = InputValue.Of(acabamento),
        ["motorizado"] = InputValue.Of(motorizado),
    };
}

/// <summary>CFG-01a CA 30: o teste-contrato da versão 1 do motor. Só muda junto com a subida da <see cref="EngineLimits.EngineVersion"/>.</summary>
public class EngineV1SemanticsTests
{
    // ---- contrato: a semântica congelada da versão 1 (tabela de formula, resultado) ----

    public static TheoryData<string, string> Semantics => new()
    {
        // aritmética decimal, esquerda para a direita
        { "10 - 3 - 2", "5" },
        { "100 / 4 / 5", "5" },
        { "0.1 + 0.2 = 0.3", "VERDADEIRO" },
        // arredondamento: meio para longe do zero
        { "ARREDONDAR(0.5; 0)", "1" },
        { "ARREDONDAR(2.5; 0)", "3" },
        { "ARREDONDAR(-0.5; 0)", "-1" },
        { "ARREDONDAR(-2.5; 0)", "-3" },
        // teto sempre para longe do zero, piso sempre para perto, com negativos
        { "ARREDONDAR_PARA_CIMA(2.1; 0)", "3" },
        { "ARREDONDAR_PARA_CIMA(-2.1; 0)", "-3" },
        { "ARREDONDAR_PARA_BAIXO(2.9; 0)", "2" },
        { "ARREDONDAR_PARA_BAIXO(-2.9; 0)", "-2" },
        // normalização de 12 casas antes de teto, piso e comparação
        { "ARREDONDAR_PARA_CIMA(55 / 5; 0)", "11" },
        { "ARREDONDAR_PARA_CIMA((50 * 1.1) / 5; 0)", "11" },
        { "ARREDONDAR_PARA_BAIXO(2 / 3 * 3; 0)", "2" },
        { "1 / 3 * 3 = 1", "VERDADEIRO" },
        { "1 / 3 * 3 >= 1", "VERDADEIRO" },
        { "0.0000000000004 = 0", "VERDADEIRO" },
        { "0.0000000000006 = 0", "FALSO" },
        // texto: sem diferenciar maiúsculas, com diferença de acento
        { "\"Ação\" = \"AÇÃO\"", "VERDADEIRO" },
        { "\"acao\" = \"ação\"", "FALSO" },
        // SE preguiçoso; E e OU avaliam todos
        { "SE(VERDADEIRO; 1; 1 / 0.0000000000001 * 0)", "1" },
        { "MAXIMO(1; 2; 3)", "3" },
        { "MINIMO(1; 2; 3)", "1" },
        { "ABS(-4.5)", "4.5" },
    };

    [Theory]
    [MemberData(nameof(Semantics))]
    public void Semantica_da_versao_1_esta_congelada(string formula, string expected) => Lab.Text(formula).Should().Be(expected);

    [Fact]
    public void Estados_e_erros_da_versao_1()
    {
        // E e OU avaliam todos os argumentos: o estado especial do segundo contamina mesmo que o primeiro decida.
        Lab.Eval("OU(VERDADEIRO; CONSULTAR(\"x\") > 1)").Kind.Should().Be(ValueKind.Consult);
        Lab.Eval("E(FALSO; CONSULTAR(\"x\") > 1)").Kind.Should().Be(ValueKind.Consult);
        // SE avalia só o ramo escolhido.
        Lab.Text("SE(VERDADEIRO; 1; CONSULTAR(\"x\"))").Should().Be("1");
        // Estado especial: o primeiro na ordem de avaliação.
        Lab.Eval("CONSULTAR(\"um\") + CONSULTAR(\"dois\")").Reason.Should().Be("um");
        // Pergunta opcional sem resposta só é tratada sem propagar por PADRAO e INFORMADO.
        Lab.Eval("o + 1").Kind.Should().Be(ValueKind.ToDefine);
        Lab.Text("PADRAO(o; 3) + 1").Should().Be("4");
        // Divisão por zero é erro do ponto, e os dependentes herdam o erro.
        Lab.Eval("1 / (a - 5)").Error!.Code.Should().Be(EngineErrorCodes.DivisionByZero);
    }

    [Fact]
    public void Regras_de_material_da_versao_1()
    {
        var rules = new[]
        {
            new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1 / 3"),
            new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1 / 3"),
            new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-B\")", "0"),
            new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-C\")", "1", Condition: "FALSO"),
        };
        var result = ConfiguratorEngine.Calculate(Lab.Compile(Lab.Base() with { Rules = rules }), Lab.Inputs()).Result;
        // Soma antes de arredondar: 1/3 + 1/3 = 0,6667 (e não 0,3333 + 0,3333 = 0,6666).
        result.Lines.Should().ContainSingle().Which.Quantity.Should().Be(0.6667m);
        result.EngineVersion.Should().Be(1);
    }

    [Fact]
    public void Limites_da_versao_1()
    {
        EngineLimits.EngineVersion.Should().Be(1);
        EngineLimits.MaxFormulaLength.Should().Be(1_000);
        EngineLimits.MaxTreeDepth.Should().Be(32);
        EngineLimits.MaxNodes.Should().Be(300);
        EngineLimits.MaxNameLength.Should().Be(40);
        EngineLimits.MaxQuestions.Should().Be(100);
        EngineLimits.MaxConstants.Should().Be(200);
        EngineLimits.MaxCalculations.Should().Be(300);
        EngineLimits.MaxMaterialRules.Should().Be(500);
        EngineLimits.MaxChecks.Should().Be(100);
        EngineLimits.MaxTables.Should().Be(50);
        EngineLimits.MaxColumnsPerTable.Should().Be(30);
        EngineLimits.MaxRowsPerTable.Should().Be(2_000);
        EngineLimits.MaxCalculationSteps.Should().Be(200_000);
        EngineLimits.NormalizationDecimals.Should().Be(12);
    }
}

public class PortaoSobMedidaTests
{
    [Fact]
    public void Definicao_do_portao_passa_na_conferencia_inclusive_para_liberacao()
    {
        var check = ConfiguratorEngine.Check(PortaoSobMedida.Definition(), PortaoSobMedida.Items, new CheckOptions(ForRelease: true));
        check.IsValid.Should().BeTrue(string.Join(" | ", check.Errors.Select(e => e.Message)));
        check.Compiled!.Calculations.Select(c => c.Key).ToList().IndexOf("reforcado_ou_grande")
            .Should().BeLessThan(check.Compiled.Calculations.Select(c => c.Key).ToList().IndexOf("pesada"));
    }

    [Fact]
    public void Portao_de_3_por_2_metros_de_duas_folhas_galvanizado_e_motorizado()
    {
        var output = ConfiguratorEngine.Calculate(PortaoSobMedida.Compile(), PortaoSobMedida.Inputs(3m, 2m, 2, "galvanizado", true),
            options: new CalculationOptions { IncludeExplanation = true });
        var result = output.Result;
        result.Status.Should().Be(CalculationStatus.Completed);
        var values = result.Values.ToDictionary(v => v.Key, v => v.Value);
        values["area"].Number.Should().Be(6m);
        values["area_chapa"].Number.Should().Be(6.3m);
        values["largura_folha"].Number.Should().Be(1.5m);
        values["fixadores"].Number.Should().Be(18m);
        values["pesada"].Flag.Should().BeFalse();

        result.Product!.ItemCode.Should().Be("PORTAO-PAD");
        result.Lines.Select(l => (l.ItemCode, l.Quantity)).Should().Equal(
            ("CHAPA-GALV", 6.3m), ("PERFIL-30", 7.2m), ("MOTOR-300", 2m), ("FECHADURA", 2m), ("PARAFUSO", 18m));
        result.Lines.Single(l => l.ItemCode == "CHAPA-GALV").ScrapPct.Should().Be(5m);
        result.Lines.Should().OnlyContain(l => l.Pending == PendingKind.None);
        result.Checks.Should().OnlyContain(c => c.State == CheckState.Passed);
        output.Explanation!.Rules.Should().HaveCount(5).And.OnlyContain(r => r.Included);
        output.Explanation.Rules[0].Item!.Lookups.Single().Row.Should().Be(1);
    }

    [Fact]
    public void Portao_largo_de_uma_folha_nao_pode_seguir_e_cai_na_faixa_sem_valor_cadastrado()
    {
        var result = ConfiguratorEngine.Calculate(PortaoSobMedida.Compile(), PortaoSobMedida.Inputs(5.5m, 2.8m, 1, "Inox", false)).Result;
        result.Checks.Single(c => c.Id == PortaoSobMedida.CheckFolhas).State.Should().Be(CheckState.Failed);
        result.Checks.Single(c => c.Id == PortaoSobMedida.CheckFolhas).Message.Should().Be("Portão de 5.5 m precisa de 2 folhas.");
        result.Checks.Single(c => c.Id == PortaoSobMedida.CheckAltura).State.Should().Be(CheckState.Failed);
        // largura_folha = 5.5 cai na faixa de PERFIL-50, cujo "metros por m²" não está cadastrado: pendência "A definir".
        var perfil = result.Lines.Single(l => l.RuleIds.Contains(PortaoSobMedida.RulePerfil));
        perfil.Pending.Should().Be(PendingKind.ToDefine);
        perfil.ItemCode.Should().Be("PERFIL-50");
        perfil.PendingReason.Should().Contain("perfis").And.Contain("linha 3");
        result.Lines.Should().NotContain(l => l.RuleIds.Contains(PortaoSobMedida.RuleMotor));
        result.HasPending.Should().BeTrue();
    }

    [Fact]
    public void Constante_tecnica_sem_valor_nao_atrapalha_quem_nao_a_usa()
    {
        var result = ConfiguratorEngine.Calculate(PortaoSobMedida.Compile(), PortaoSobMedida.Inputs(1m, 1m, 1, "Pintado", false)).Result;
        result.Status.Should().Be(CalculationStatus.Completed);
        result.Lines[0].ItemCode.Should().Be("CHAPA-PINT");
    }

    [Fact]
    public void Respostas_fora_dos_limites_do_configurador_sao_recusadas_por_chave()
    {
        var result = ConfiguratorEngine.Calculate(PortaoSobMedida.Compile(), PortaoSobMedida.Inputs(9m, 0.1m, 3, "Ouro", true)).Result;
        result.Status.Should().Be(CalculationStatus.InvalidInputs);
        result.InputIssues.Select(i => i.Key).Should().BeEquivalentTo(["largura", "altura", "folhas", "acabamento"]);
    }

    [Fact]
    public void Resultado_do_portao_e_estavel_o_hash_so_muda_com_o_motor_ou_a_definicao()
    {
        var inputs = PortaoSobMedida.Inputs(3m, 2m, 2, "Galvanizado", true);
        var hash = ConfiguratorEngine.Calculate(PortaoSobMedida.Compile(), inputs).Result.ResultHash;
        // Valor fixado da versão 1 do motor: se mudar, a semântica mudou e a versão do motor precisa subir (CA 30).
        hash.Should().Be("cfb8f5e7940e2f0301abb0b2379f94ce6af8235ee7c91387f49d7b33eb498698");
    }
}
