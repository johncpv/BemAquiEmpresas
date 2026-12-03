using System.Diagnostics;
using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a CA 31 a 35: um teste por limite do 03 §9, custo da busca, prazo cooperativo e entradas hostis (tempo limitado, sem estouro de pilha).</summary>
public class EngineLimitsTests
{
    private static void ShouldExceed(ConfiguratorDefinition definition) =>
        ConfiguratorEngine.Check(definition, Lab.Items).Errors.Should().Contain(e => e.Code == EngineErrorCodes.LimitExceeded);

    private static void ShouldFit(ConfiguratorDefinition definition) =>
        ConfiguratorEngine.Check(definition, Lab.Items).Errors.Should().NotContain(e => e.Code == EngineErrorCodes.LimitExceeded);

    private static void ShouldExceedOrReject(ConfiguratorDefinition definition) =>
        ConfiguratorEngine.Check(definition, Lab.Items).IsValid.Should().BeFalse();

    private static string Sum(int terms) => string.Join("+", Enumerable.Repeat("a", terms));

    private static string Nested(int depth) => string.Concat(Enumerable.Repeat("NAO(", depth)) + "f" + new string(')', depth);

    // ---- limites de fórmula ----

    [Fact]
    public void Tamanho_da_formula_1000_cabe_e_1001_nao()
    {
        FormulaParser.Parse(new string(' ', 990) + "a + b").Error.Should().BeNull();
        FormulaParser.Parse(new string(' ', 1001)).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        ShouldExceed(Lab.Base(new CalculationDef("r", "a" + new string(' ', 1000))));
    }

    [Fact]
    public void Numero_de_nos_300_cabe_e_acima_nao()
    {
        FormulaParser.Parse(Sum(299)).Error.Should().BeNull();
        FormulaParser.Parse(Sum(301)).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Fact]
    public void Profundidade_da_arvore_e_aninhamento_de_32()
    {
        FormulaParser.Parse(Nested(30)).Error.Should().BeNull();
        FormulaParser.Parse(Nested(33)).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        FormulaParser.Parse(new string('(', 33) + "a" + new string(')', 33)).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Fact]
    public void Nome_de_ate_40_caracteres_numero_de_ate_30_e_argumentos_ate_8()
    {
        FormulaParser.Parse(new string('a', 40)).Error.Should().BeNull();
        FormulaParser.Parse(new string('a', 41)).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        FormulaParser.Parse(new string('1', 29)).Error.Should().BeNull();
        FormulaParser.Parse(new string('1', 31)).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        FormulaParser.Parse("MAXIMO(" + string.Join(";", Enumerable.Repeat("a", 8)) + ")").Error.Should().BeNull();
        ShouldExceedOrReject(Lab.Base(new CalculationDef("r", "MAXIMO(" + string.Join(";", Enumerable.Repeat("a", 9)) + ")")));
    }

    // ---- limites da definição (CA 31) ----

    [Fact]
    public void Perguntas_100_cabem_e_101_nao()
    {
        ConfiguratorDefinition With(int n) => new() { Questions = [.. Enumerable.Range(0, n).Select(i => new QuestionDef("p" + i, QuestionKind.Decimal))] };
        ShouldFit(With(100));
        ShouldExceed(With(101));
    }

    [Fact]
    public void Constantes_200_cabem_e_201_nao()
    {
        ConfiguratorDefinition With(int n) => new() { Constants = [.. Enumerable.Range(0, n).Select(i => new ConstantDef("k" + i, 1m))] };
        ShouldFit(With(200));
        ShouldExceed(With(201));
    }

    [Fact]
    public void Calculos_300_cabem_e_301_nao()
    {
        ConfiguratorDefinition With(int n) => new() { Calculations = [.. Enumerable.Range(0, n).Select(i => new CalculationDef("c" + i, "1"))] };
        ShouldFit(With(300));
        ShouldExceed(With(301));
    }

    [Fact]
    public void Regras_de_material_500_cabem_e_501_nao()
    {
        ConfiguratorDefinition With(int n) => Lab.Base() with { Rules = [.. Enumerable.Range(0, n).Select(_ => new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1"))] };
        ShouldFit(With(500));
        ShouldExceed(With(501));
    }

    [Fact]
    public void Verificacoes_100_cabem_e_101_nao()
    {
        ConfiguratorDefinition With(int n) => Lab.Base() with { Checks = [.. Enumerable.Range(0, n).Select(_ => new CheckDef(Guid.NewGuid(), "VERDADEIRO", CheckSeverity.Warn, "m"))] };
        ShouldFit(With(100));
        ShouldExceed(With(101));
    }

    private static TableDef SmallTable(string key) => new(key, TableKind.Exact,
        [new("k", ColumnRole.Lookup, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Number)],
        [[TableCell.Of(1m), TableCell.Of(1m)]]);

    [Fact]
    public void Tabelas_50_cabem_e_51_nao()
    {
        ConfiguratorDefinition With(int n) => new() { Tables = [.. Enumerable.Range(0, n).Select(i => SmallTable("t" + i))] };
        ShouldFit(With(50));
        ShouldExceed(With(51));
    }

    [Fact]
    public void Colunas_30_cabem_e_31_nao()
    {
        ConfiguratorDefinition With(int n) => new()
        {
            Tables =
            [
                new TableDef("t", TableKind.Exact,
                    [new("k", ColumnRole.Lookup, FormulaType.Number), .. Enumerable.Range(1, n - 1).Select(i => new ColumnDef("v" + i, ColumnRole.Value, FormulaType.Number))],
                    [[.. Enumerable.Range(0, n).Select(i => TableCell.Of(i))]]),
            ],
        };
        ShouldFit(With(30));
        ShouldExceed(With(31));
    }

    [Fact]
    public void Linhas_2000_cabem_e_2001_nao()
    {
        ConfiguratorDefinition With(int n) => new()
        {
            Tables = [new TableDef("t", TableKind.Exact, [new("k", ColumnRole.Lookup, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Number)],
                [.. Enumerable.Range(1, n).Select(i => (IReadOnlyList<TableCell>)[TableCell.Of(i), TableCell.Of(i)])])],
        };
        ShouldFit(With(2000));
        ShouldExceed(With(2001));
    }

    [Fact]
    public void Opcoes_50_cabem_e_51_nao()
    {
        ConfiguratorDefinition With(int n) => new() { Questions = [new("o", QuestionKind.Option, Options: [.. Enumerable.Range(0, n).Select(i => "op" + i)])] };
        ShouldFit(With(50));
        ConfiguratorEngine.Check(With(51), Lab.Items).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Texto_de_ate_200_caracteres_em_opcao_e_celula()
    {
        ConfiguratorEngine.Check(new ConfiguratorDefinition { Questions = [new("o", QuestionKind.Option, Options: [new string('x', 200)])] }, Lab.Items).IsValid.Should().BeTrue();
        ConfiguratorEngine.Check(new ConfiguratorDefinition { Questions = [new("o", QuestionKind.Option, Options: [new string('x', 201)])] }, Lab.Items).IsValid.Should().BeFalse();
        var table = new TableDef("t", TableKind.Exact, [new("k", ColumnRole.Lookup, FormulaType.Text), new("v", ColumnRole.Value, FormulaType.Number)],
            [[TableCell.Of(new string('x', 201)), TableCell.Of(1m)]]);
        ShouldExceed(new ConfiguratorDefinition { Tables = [table] });
    }

    // ---- limite de passos e custo da busca (CA 32) ----

    private static ConfiguratorDefinition BigTableChain(int calculations)
    {
        var table = new TableDef("grande", TableKind.Exact,
            [new("k", ColumnRole.Lookup, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Number)],
            [.. Enumerable.Range(1, 2000).Select(i => (IReadOnlyList<TableCell>)[TableCell.Of(i), TableCell.Of(i)])]);
        return new ConfiguratorDefinition
        {
            Tables = [table],
            Calculations = [.. Enumerable.Range(0, calculations).Select(i => new CalculationDef("c" + i, "BUSCAR(grande; v; 2000)"))],
        };
    }

    [Fact]
    public void Sem_indice_a_busca_cobra_um_passo_por_linha_lida_e_a_cadeia_no_limite_aborta()
    {
        var compiled = Lab.Compile(BigTableChain(150));
        var aborted = ConfiguratorEngine.Calculate(compiled, new Dictionary<string, InputValue>(), options: new CalculationOptions { UseIndexes = false });
        aborted.Result.Status.Should().Be(CalculationStatus.Aborted);
        aborted.Result.Aborted!.Code.Should().Be(EngineErrorCodes.CalculationLimitExceeded);
        aborted.Result.Values.Should().BeEmpty();
        aborted.Result.ResultHash.Should().BeNull();
    }

    [Fact]
    public void Com_indice_a_mesma_cadeia_tem_custo_fixo_por_busca()
    {
        var compiled = Lab.Compile(BigTableChain(150));
        var result = ConfiguratorEngine.Calculate(compiled, new Dictionary<string, InputValue>()).Result;
        result.Status.Should().Be(CalculationStatus.Completed);
        result.Values.Should().HaveCount(150).And.OnlyContain(v => v.Value.Number == 2000m);
        result.Steps.Should().BeLessThan(150 * 10);
    }

    [Fact]
    public void Um_so_BUSCAR_sem_indice_cobra_cerca_de_2000_passos()
    {
        var compiled = Lab.Compile(BigTableChain(1));
        var plain = ConfiguratorEngine.Calculate(compiled, new Dictionary<string, InputValue>(), options: new CalculationOptions { UseIndexes = false }).Result;
        var indexed = ConfiguratorEngine.Calculate(compiled, new Dictionary<string, InputValue>()).Result;
        plain.Steps.Should().BeGreaterThanOrEqualTo(2000);
        indexed.Steps.Should().BeLessThan(20);
        plain.Values.Single().Value.Number.Should().Be(indexed.Values.Single().Value.Number);
    }

    [Fact]
    public void Busca_em_faixa_com_indice_e_sem_indice_dao_o_mesmo_resultado()
    {
        var rows = Enumerable.Range(1, 2000).Select(i => (IReadOnlyList<TableCell>)[TableCell.Of(i * 10), TableCell.Of(i)]).ToList();
        var table = new TableDef("f", TableKind.Range, [new("ate", ColumnRole.Upto, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Number)], rows);
        var definition = new ConfiguratorDefinition { Tables = [table], Questions = [new("x", QuestionKind.Decimal)], Calculations = [new CalculationDef("r", "BUSCAR_FAIXA(f; v; x)")] };
        var compiled = Lab.Compile(definition);
        foreach (var x in new[] { 0m, 1m, 10m, 10.0000000000001m, 10.1m, 9999m, 20000m, 20000.1m, -5m })
        {
            var inputs = new Dictionary<string, InputValue> { ["x"] = InputValue.Of(x) };
            var a = ConfiguratorEngine.Calculate(compiled, inputs).Result.Values.Single().Value.Describe();
            var b = ConfiguratorEngine.Calculate(compiled, inputs, options: new CalculationOptions { UseIndexes = false }).Result.Values.Single().Value.Describe();
            a.Should().Be(b, $"x = {x}");
        }
    }

    [Fact]
    public void Teto_de_passos_de_200000_e_o_maximo_mesmo_que_se_peca_mais()
    {
        new CalculationOptions().MaxSteps.Should().Be(EngineLimits.MaxCalculationSteps);
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "a + b + n")));
        var tiny = ConfiguratorEngine.Calculate(compiled, Lab.Inputs(), options: new CalculationOptions { MaxSteps = 3 });
        tiny.Result.Status.Should().Be(CalculationStatus.Aborted);
        tiny.Result.Aborted!.Code.Should().Be(EngineErrorCodes.CalculationLimitExceeded);
        var generous = ConfiguratorEngine.Calculate(compiled, Lab.Inputs(), options: new CalculationOptions { MaxSteps = int.MaxValue });
        generous.Result.Status.Should().Be(CalculationStatus.Completed);
    }

    // ---- prazo cooperativo (CA 33) ----

    [Fact]
    public void Token_ja_cancelado_aborta_no_primeiro_ponto_de_conferencia()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var output = ConfiguratorEngine.Calculate(Lab.Compile(Lab.Base(new CalculationDef("r", "a"))), Lab.Inputs(), cancellationToken: cts.Token);
        output.Result.Status.Should().Be(CalculationStatus.Aborted);
        output.Result.Aborted!.Code.Should().Be(EngineErrorCodes.CalculationLimitExceeded);
        output.Result.Steps.Should().Be(0);
    }

    private sealed class CancellingConverter(CancellationTokenSource cts) : IUnitConverter
    {
        public decimal? Convert(Guid itemId, decimal quantity, Guid fromUnitId, Guid toUnitId)
        {
            cts.Cancel();
            return quantity;
        }
    }

    [Fact]
    public void Token_cancelado_no_meio_do_calculo_aborta_na_proxima_conferencia()
    {
        using var cts = new CancellationTokenSource();
        var definition = Lab.Base() with
        {
            Rules = [new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1", UnitId: FakeItems.OtherUnit)],
            // Depois das regras, a verificação gasta mais de 256 passos: o token cancelado tem de ser visto.
            Checks = [new CheckDef(Guid.NewGuid(), Sum(297) + " > 0", CheckSeverity.Warn, "m")],
        };
        var output = ConfiguratorEngine.Calculate(Lab.Compile(definition), Lab.Inputs(), new CancellingConverter(cts), cancellationToken: cts.Token);
        output.Result.Status.Should().Be(CalculationStatus.Aborted);
        output.Result.Aborted!.Code.Should().Be(EngineErrorCodes.CalculationLimitExceeded);
    }

    [Fact]
    public void Prazo_curto_aborta_um_calculo_artificialmente_longo_sem_derrubar()
    {
        // 300 cálculos com buscas em tabela de 2000 linhas, sem índice: muito mais que 200 mil passos, então o teto de passos também protege.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1));
        var compiled = Lab.Compile(BigTableChain(300));
        Thread.Sleep(20);
        var output = ConfiguratorEngine.Calculate(compiled, new Dictionary<string, InputValue>(), options: new CalculationOptions { UseIndexes = false }, cancellationToken: cts.Token);
        output.Result.Status.Should().Be(CalculationStatus.Aborted);
    }

    // ---- entradas montadas para esgotar recurso (CA 35 e 38) ----

    [Fact]
    public void Dez_mil_parenteses_aninhados_dao_erro_rapido_sem_estourar_a_pilha()
    {
        var text = new string('(', 10_000) + "a" + new string(')', 10_000);
        var watch = Stopwatch.StartNew();
        FormulaParser.Parse(text).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Texto_de_1_MB_e_recusado_pelo_tamanho_sem_alocar_a_arvore()
    {
        var text = new string('a', 1_000_000);
        var watch = Stopwatch.StartNew();
        FormulaParser.Parse(text).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        FormulaParser.Parse("\"" + new string('x', 1_000_000) + "\"").Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Soma_de_100000_termos_e_recusada_pelo_tamanho_ou_pelos_nos()
    {
        var text = Sum(100_000);
        var watch = Stopwatch.StartNew();
        FormulaParser.Parse(text).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Arvore_montada_a_mao_com_100000_nos_e_100000_niveis_e_recusada_sem_recursar()
    {
        Node deep = Formula.Name("a");
        for (var i = 0; i < 100_000; i++)
        {
            deep = Formula.Neg(deep);
        }

        var definitionCheck = ConfiguratorEngine.Check(Lab.Base(), Lab.Items);
        definitionCheck.IsValid.Should().BeTrue();
        TreeMetrics.Measure(deep).Exceeded.Should().BeTrue();
        NodeEquality.Equal(deep, deep).Should().BeFalse("a comparação é limitada e não recursa");
        FormulaPrinter.Print(deep).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }

    [Theory]
    [InlineData(',')]
    [InlineData('"')]
    [InlineData('9')]
    [InlineData('.')]
    [InlineData('_')]
    [InlineData(';')]
    public void Tokenizador_e_linear_com_sequencias_longas_do_mesmo_caractere(char c)
    {
        var watch = Stopwatch.StartNew();
        foreach (var size in new[] { 900, 1_000, 5_000, 200_000 })
        {
            var result = FormulaParser.Parse(new string(c, size));
            result.Error.Should().NotBeNull($"'{c}' x {size}");
        }

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Aspas_abertas_e_virgulas_em_sequencia_dentro_do_limite_respondem_em_tempo_linear()
    {
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 2_000; i++)
        {
            FormulaParser.Parse(string.Concat(Enumerable.Repeat("\"a,", 300))).Error.Should().NotBeNull();
            FormulaParser.Parse(string.Concat(Enumerable.Repeat("1,", 450))).Error.Should().NotBeNull();
        }

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Calculo_dentro_do_limite_de_nos_termina_em_poucos_passos()
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", Sum(299))));
        var result = ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result;
        result.Status.Should().Be(CalculationStatus.Completed);
        result.Values.Single().Value.Number.Should().Be(5m * 299m);
        result.Steps.Should().BeLessThanOrEqualTo(EngineLimits.MaxNodes + 1);
    }
}
