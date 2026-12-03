using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.RuleKinds;
using FluentAssertions;
using static BemAqui.Integration.Tests.Configurator.RuleLab;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-01c CA 32 (meta do produto): o exemplo fictício "Portão sob medida", com perguntas, constantes, tabelas, cálculos, regra do
/// produto, regras de material e verificações, é montado inteiro com as regras prontas, sem nenhuma fórmula livre, e calcula o esperado.
/// </summary>
public class ReadyRulesCoverTheSampleTests
{
    private static Guid P(int n) => Guid.Parse($"00000000-0000-7000-8000-0000000005{n:00}");

    private static readonly Guid Largura = P(1), Altura = P(2), Folhas = P(3), Acabamento = P(4), Abertura = P(5), Motorizado = P(6), FolgaInformada = P(7);
    private static readonly Guid PerdaChapa = P(10), FolgaPadrao = P(11), MargemCabo = P(12), BarraM = P(13), LarguraMinima = P(14);
    private static readonly Guid LarguraFolha = P(20), AreaCalc = P(21), FolgaAdotada = P(22), Cabo = P(23), Barras = P(24), Peso = P(25), MaiorLargura = P(26),
        Fixadores = P(27), QtdMotores = P(28), MetrosPerfil = P(29), KgTrilho = P(30), Rotulo = P(31);
    private static readonly Guid TPerfis = P(40), TChapas = P(41), TTrilhos = P(42);

    private static readonly string[] ItemCodes =
        ["PORTAO-PAD", "PORTAO-AUTO", "CHAPA-GALV", "CHAPA-PINT", "CHAPA-INOX", "PERFIL-30", "PERFIL-40", "PERFIL-50", "MOTOR-300", "MOTOR-500", "FECHADURA", "TRAVA", "TRILHO-M", "TRILHO-A"];

    private static readonly QuestionDef[] Questions =
    [
        new("largura", QuestionKind.Decimal, Min: 0.5m, Max: 6m),
        new("altura", QuestionKind.Decimal, Min: 0.5m, Max: 3m),
        new("folhas", QuestionKind.Integer, Min: 1, Max: 2),
        new("acabamento", QuestionKind.Option, Options: ["Galvanizado", "Pintado", "Inox"]),
        new("abertura", QuestionKind.Option, Options: ["Manual", "Automática"]),
        new("motorizado", QuestionKind.Boolean),
        new("folga_informada", QuestionKind.Decimal, IsRequired: false),
    ];

    private static readonly ConstantDef[] Constants =
        [new("perda_chapa", 5m), new("folga_padrao", 0.2m), new("margem_cabo", 10m), new("barra_m", 6m), new("largura_minima", 1m)];

    private static readonly TableDef[] Tables =
    [
        new("perfis", TableKind.Range,
            [new("ate", ColumnRole.Upto, FormulaType.Number), new("item", ColumnRole.Value, FormulaType.Item), new("metros_m2", ColumnRole.Value, FormulaType.Number)],
            [
                [TableCell.Of(2m), TableCell.Of("PERFIL-30"), TableCell.Of(1.2m)],
                [TableCell.Of(4m), TableCell.Of("PERFIL-40"), TableCell.Of(1.5m)],
                [TableCell.Of(6m), TableCell.Of("PERFIL-50"), TableCell.Of(2m)],
            ]),
        new("chapas", TableKind.Exact,
            [new("acabamento", ColumnRole.Lookup, FormulaType.Text), new("item", ColumnRole.Value, FormulaType.Item)],
            [
                [TableCell.Of("Galvanizado"), TableCell.Of("CHAPA-GALV")],
                [TableCell.Of("Pintado"), TableCell.Of("CHAPA-PINT")],
                [TableCell.Of("Inox"), TableCell.Of("CHAPA-INOX")],
            ]),
        new("trilhos", TableKind.Exact,
            [new("abertura", ColumnRole.Lookup, FormulaType.Text), new("acabamento", ColumnRole.Lookup, FormulaType.Text), new("item", ColumnRole.Value, FormulaType.Item), new("kg_m", ColumnRole.Value, FormulaType.Number)],
            [
                [TableCell.Of("Manual"), TableCell.Of("Galvanizado"), TableCell.Of("TRILHO-M"), TableCell.Of(1.5m)],
                [TableCell.Of("Manual"), TableCell.Of("Pintado"), TableCell.Of("TRILHO-M"), TableCell.Of(1.5m)],
                [TableCell.Of("Manual"), TableCell.Of("Inox"), TableCell.Of("TRILHO-M"), TableCell.Of(1.8m)],
                [TableCell.Of("Automática"), TableCell.Of("Galvanizado"), TableCell.Of("TRILHO-A"), TableCell.Of(2m)],
                [TableCell.Of("Automática"), TableCell.Of("Pintado"), TableCell.Of("TRILHO-A"), TableCell.Of(2m)],
                [TableCell.Of("Automática"), TableCell.Of("Inox"), TableCell.Of("TRILHO-A"), TableCell.Of(2.3m)],
            ]),
    ];

    private static readonly (Guid Id, string Key, string Label, FormulaType Type)[] CalcDefs =
    [
        (LarguraFolha, "largura_folha", "largura de cada folha", FormulaType.Number),
        (AreaCalc, "area", "área", FormulaType.Number),
        (FolgaAdotada, "folga_adotada", "folga adotada", FormulaType.Number),
        (Cabo, "cabo", "cabo", FormulaType.Number),
        (Barras, "barras", "barras", FormulaType.Number),
        (Peso, "peso", "peso", FormulaType.Number),
        (MaiorLargura, "maior_largura", "maior largura", FormulaType.Number),
        (Fixadores, "fixadores", "fixadores", FormulaType.Number),
        (QtdMotores, "qtd_motores", "motores", FormulaType.Number),
        (MetrosPerfil, "metros_perfil", "metros de perfil por m²", FormulaType.Number),
        (KgTrilho, "kg_trilho", "peso do trilho", FormulaType.Number),
        (Rotulo, "rotulo", "rótulo", FormulaType.Text),
    ];

    private static readonly Guid[] QuestionIds = [Largura, Altura, Folhas, Acabamento, Abertura, Motorizado, FolgaInformada];
    private static readonly Guid[] ConstantIds = [PerdaChapa, FolgaPadrao, MargemCabo, BarraM, LarguraMinima];

    private static RuleScope SampleScope() => new(
        [
            .. Questions.Select((q, i) => ScopeValue.ForQuestion(QuestionIds[i], q.Key.Replace('_', ' '), q)),
            .. Constants.Select((c, i) => ScopeValue.ForConstant(ConstantIds[i], c.Key.Replace('_', ' '), c)),
            .. CalcDefs.Select(c => ScopeValue.ForCalculation(c.Id, c.Key, c.Label, c.Type)),
        ],
        [new ScopeTable(TPerfis, "Perfis", Tables[0]), new ScopeTable(TChapas, "Chapas", Tables[1]), new ScopeTable(TTrilhos, "Trilhos", Tables[2])],
        new RuleItems(ItemCodes));

    private static readonly HashSet<string> Used = [];

    private static string Gen(RuleSite site, string kind, string json)
    {
        var result = Generate(site, kind, json, SampleScope());
        result.Errors.Should().BeEmpty($"{kind}: " + string.Join(" | ", result.Errors.Select(e => $"{e.Code}@{e.Field}: {e.Message}")));
        kind.Should().NotBe("Free", "o exemplo inteiro se monta sem fórmula livre (CA 32)");
        lock (Used)
        {
            Used.Add(kind);
        }

        return result.Formula ?? string.Empty;
    }

    private static readonly Guid RuleChapa = P(60), RulePerfil = P(61), RuleMotor = P(62), RuleFechadura = P(63), RuleTrava = P(64), RuleTrilho = P(65);
    private static readonly Guid CheckProporcao = P(70), CheckFaixa = P(71), CheckCombinacao = P(72);

    private static ConfiguratorDefinition BuildSample()
    {
        string Calc(string kind, string json) => Gen(RuleSite.Calculation, kind, json);
        string Qty(string kind, string json) => Gen(RuleSite.Quantity, kind, json);

        var calculations = new[]
        {
            new CalculationDef("largura_folha", Calc("SimpleMath", "{\"terms\":[" + Ref(Largura) + "," + Ref(Folhas) + "],\"operators\":[\"divide\"]}")),
            new CalculationDef("area", Calc("Area", "{\"width\":" + Ref(Largura) + ",\"height\":" + Ref(Altura) + "}")),
            new CalculationDef("folga_adotada", Calc("InformedOrSuggested", "{\"question\":" + Ref(FolgaInformada) + ",\"suggestion\":" + Ref(FolgaPadrao) + "}")),
            new CalculationDef("cabo", Calc("LengthWithAllowance",
                "{\"measure\":" + Ref(Largura) + ",\"allowance\":" + Ref(FolgaAdotada) + ",\"multiplier\":" + Ref(Folhas) + ",\"margin\":" + Ref(MargemCabo) + "}")),
            new CalculationDef("barras", Calc("PiecesPerLength",
                "{\"length\":" + Ref(Largura) + ",\"size\":" + Ref(BarraM) + ",\"lines\":" + Num(2) + ",\"extras\":" + Num(1) + "}")),
            new CalculationDef("peso", Calc("BasePlusFactor", "{\"fixed\":" + Num(20) + ",\"factor\":" + Num(0.5m) + ",\"measure\":" + Ref(AreaCalc) + "}")),
            new CalculationDef("maior_largura", Calc("MaxMin", "{\"mode\":\"max\",\"values\":[" + Ref(Largura) + "," + Ref(LarguraMinima) + "]}")),
            new CalculationDef("fixadores", Calc("PerUnit", "{\"base\":" + Ref(Largura) + ",\"multiplier\":6}")),
            new CalculationDef("qtd_motores", Calc("ValueByCondition",
                "{\"cases\":[{\"conditions\":[" + Cond(Largura, "gt", Num(4)) + "," + Cond(Motorizado, "eq", Flag(true)) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Num(1) + "}")),
            new CalculationDef("metros_perfil", Calc("PickByRange", "{\"table\":" + Id(TPerfis) + ",\"column\":\"metros_m2\",\"value\":" + Ref(LarguraFolha) + "}")),
            new CalculationDef("kg_trilho", Calc("PickByCombination", "{\"table\":" + Id(TTrilhos) + ",\"column\":\"kg_m\",\"keys\":[" + Ref(Abertura) + "," + Ref(Acabamento) + "]}")),
            new CalculationDef("rotulo", Calc("ValueByCondition",
                "{\"cases\":[{\"conditions\":[" + Cond(Largura, "gt", Num(4)) + "],\"value\":" + Txt("Pesado") + "}],\"otherwise\":" + Txt("Leve") + "}")),
        };

        var product = Gen(RuleSite.Product, "ItemByCondition",
            "{\"cases\":[{\"conditions\":[" + Cond(Abertura, "eq", Txt("Automática")) + "],\"value\":" + ItemRef("PORTAO-AUTO") + "}],\"otherwise\":" + ItemRef("PORTAO-PAD") + "}");

        var alwaysResult = Generate(RuleSite.Condition, "Always", "{}", SampleScope());
        alwaysResult.IsSuccess.Should().BeTrue();
        Used.Add("Always");

        var rules = new[]
        {
            new MaterialRuleDef(RuleChapa,
                Gen(RuleSite.Item, "PickByCombination", "{\"table\":" + Id(TChapas) + ",\"column\":\"item\",\"keys\":[" + Ref(Acabamento) + "]}"),
                Qty("Area", "{\"width\":" + Ref(Largura) + ",\"height\":" + Ref(Altura) + ",\"loss\":" + Ref(PerdaChapa) + "}"), Group: "Folha"),
            new MaterialRuleDef(RulePerfil,
                Gen(RuleSite.Item, "PickByRange", "{\"table\":" + Id(TPerfis) + ",\"column\":\"item\",\"value\":" + Ref(LarguraFolha) + "}"),
                Qty("SimpleMath", "{\"terms\":[" + Ref(AreaCalc) + "," + Ref(MetrosPerfil) + "],\"operators\":[\"multiply\"]}"), Group: "Estrutura"),
            new MaterialRuleDef(RuleMotor,
                Gen(RuleSite.Item, "ItemByCondition",
                    "{\"cases\":[{\"conditions\":[" + Cond(Largura, "gt", Num(4)) + "],\"value\":" + ItemRef("MOTOR-500") + "}],\"otherwise\":" + ItemRef("MOTOR-300") + "}"),
                Qty("PerUnit", "{\"base\":" + Ref(QtdMotores) + "}"),
                Condition: Gen(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(Motorizado, "eq", Flag(true)) + "]}"), Group: "Automação"),
            new MaterialRuleDef(RuleFechadura,
                Gen(RuleSite.Item, "FixedItem", "{\"item\":" + ItemRef("FECHADURA") + "}"),
                Qty("PerUnit", "{\"base\":" + Ref(Folhas) + "}"), Group: "Acessórios"),
            new MaterialRuleDef(RuleTrava,
                Gen(RuleSite.Item, "FixedItem", "{\"item\":" + ItemRef("TRAVA") + "}"),
                Qty("Fixed", "{\"quantity\":4}"), Group: "Acessórios"),
            new MaterialRuleDef(RuleTrilho,
                Gen(RuleSite.Item, "PickByCombination", "{\"table\":" + Id(TTrilhos) + ",\"column\":\"item\",\"keys\":[" + Ref(Abertura) + "," + Ref(Acabamento) + "]}"),
                Qty("PerUnit", "{\"base\":" + Ref(Cabo) + "}"),
                Condition: Gen(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(Abertura, "eq", Txt("Automática")) + "]}"), Group: "Estrutura"),
        };

        var checks = new[]
        {
            new CheckDef(CheckProporcao, Gen(RuleSite.Check, "AtLeastTimes", "{\"a\":" + Ref(Largura) + ",\"times\":" + Num(0.5m) + ",\"b\":" + Ref(Altura) + "}"),
                CheckSeverity.Warn, "A largura de {largura} m é pequena para a altura de {altura} m."),
            new CheckDef(CheckFaixa, Gen(RuleSite.Check, "WithinRange", "{\"value\":" + Ref(Largura) + ",\"min\":" + Num(1) + ",\"max\":" + Num(6) + "}"),
                CheckSeverity.Block, "A largura precisa ficar entre 1 e 6 m."),
            new CheckDef(CheckCombinacao,
                Gen(RuleSite.Check, "ForbiddenCombination",
                    "{\"pairs\":[{\"question\":" + Ref(Abertura) + ",\"value\":" + Txt("Manual") + "},{\"question\":" + Ref(Acabamento) + ",\"value\":" + Txt("Inox") + "}]}"),
                CheckSeverity.Block, "Portão manual em inox não é fabricado."),
        };

        return new ConfiguratorDefinition
        {
            Questions = Questions,
            Constants = Constants,
            Tables = Tables,
            Calculations = calculations,
            Product = new ProductRuleDef(product),
            Rules = rules,
            Checks = checks,
        };
    }

    private static CompiledDefinition Compile()
    {
        var check = ConfiguratorEngine.Check(BuildSample(), new FakeItems(ItemCodes));
        check.IsValid.Should().BeTrue(string.Join(" | ", check.Errors.Select(e => $"{e.Code}: {e.Message} @{e.Location}")));
        return check.Compiled!;
    }

    private static Dictionary<string, InputValue> Inputs(decimal largura, int folhas, string acabamento, string abertura, bool motorizado) => new()
    {
        ["largura"] = InputValue.Of(largura),
        ["altura"] = InputValue.Of(2m),
        ["folhas"] = InputValue.Of(folhas),
        ["acabamento"] = InputValue.Of(acabamento),
        ["abertura"] = InputValue.Of(abertura),
        ["motorizado"] = InputValue.Of(motorizado),
    };

    [Fact]
    public void O_exemplo_inteiro_se_monta_com_regras_prontas_e_usa_todos_os_tipos_menos_a_formula_livre()
    {
        Used.Clear();
        _ = Compile();
        var all = RuleKindDefinitions.All.Select(k => k.Kind).Where(k => k != "Free").ToList();
        Used.Should().BeEquivalentTo(all, "cada tipo do produto aparece ao menos uma vez no exemplo, e a fórmula livre nenhuma");
    }

    [Fact]
    public void Calcula_o_esperado_pela_porta_aberta_automatica_em_inox()
    {
        var compiled = Compile();
        var result = ConfiguratorEngine.Calculate(compiled, Inputs(3m, 2, "Inox", "Automática", true)).Result;
        result.Status.Should().Be(CalculationStatus.Completed);

        string V(string key) => result.Values.Single(v => v.Key == key).Value.Describe();
        V("largura_folha").Should().Be("1.5");
        V("area").Should().Be("6");
        V("folga_adotada").Should().Be("0.2");
        V("cabo").Should().Be("7.04");
        V("barras").Should().Be("3");
        V("peso").Should().Be("23");
        V("maior_largura").Should().Be("3");
        V("fixadores").Should().Be("18");
        V("qtd_motores").Should().Be("1");
        V("metros_perfil").Should().Be("1.2");
        V("kg_trilho").Should().Be("2.3");
        V("rotulo").Should().Be("Leve");

        result.Product!.ItemCode.Should().Be("PORTAO-AUTO");
        result.Lines.Select(l => (l.ItemCode, l.Quantity)).Should().Equal(
            ("CHAPA-INOX", 6.3m), ("PERFIL-30", 7.2m), ("MOTOR-300", 1m), ("FECHADURA", 2m), ("TRAVA", 4m), ("TRILHO-A", 7.04m));
        result.Lines.Should().OnlyContain(l => l.Pending == PendingKind.None);
        result.Checks.Should().OnlyContain(c => c.State == CheckState.Passed);
    }

    [Fact]
    public void Calcula_o_esperado_pela_porta_manual_motorizada_e_barra_a_combinacao_proibida()
    {
        var compiled = Compile();
        var heavy = ConfiguratorEngine.Calculate(compiled, Inputs(5m, 2, "Galvanizado", "Manual", false)).Result;
        heavy.Status.Should().Be(CalculationStatus.Completed);
        heavy.Values.Single(v => v.Key == "rotulo").Value.Describe().Should().Be("Pesado");
        heavy.Product!.ItemCode.Should().Be("PORTAO-PAD");
        heavy.Lines.Select(l => l.ItemCode).Should().Equal("CHAPA-GALV", "PERFIL-40", "FECHADURA", "TRAVA");
        heavy.Lines.Single(l => l.ItemCode == "PERFIL-40").Quantity.Should().Be(15m);

        var forbidden = ConfiguratorEngine.Calculate(compiled, Inputs(3m, 2, "Inox", "Manual", false)).Result;
        forbidden.Checks.Single(c => c.Id == CheckCombinacao).State.Should().Be(CheckState.Failed);
        forbidden.Checks.Single(c => c.Id == CheckFaixa).State.Should().Be(CheckState.Passed);
    }

    [Fact]
    public void Rodar_de_novo_gera_exatamente_o_mesmo_exemplo()
    {
        var first = BuildSample();
        var second = BuildSample();
        second.Calculations.Select(c => c.Formula).Should().Equal(first.Calculations.Select(c => c.Formula));
        second.Rules.Select(r => (r.Item, r.Quantity, r.Condition)).Should().Equal(first.Rules.Select(r => (r.Item, r.Quantity, r.Condition)));
        second.Checks.Select(c => c.Formula).Should().Equal(first.Checks.Select(c => c.Formula));
    }
}
