using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01a, segunda revisão de segurança (M1 a M4, B1 a B4, B8): cada correção tem um teste que falharia antes.</summary>
public class SecurityReviewFixesTests
{
    private sealed class ThrowingConverter(Exception exception) : IUnitConverter
    {
        public decimal? Convert(Guid itemId, decimal quantity, Guid fromUnitId, Guid toUnitId) => throw exception;
    }

    private static CalculationResult RunRules(IUnitConverter converter, string quantity)
    {
        var rule = new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", quantity, UnitId: FakeItems.OtherUnit);
        var compiled = Lab.Compile(Lab.Base() with { Rules = [rule] });
        return ConfiguratorEngine.Calculate(compiled, Lab.Inputs(), converter).Result;
    }

    // ---- M1 ----

    [Fact]
    public void Conversao_de_unidade_que_estoura_vira_linha_pendente_de_estouro()
    {
        var result = RunRules(new FakeConverter(1000m), "1000000000000000000000000000");
        result.Status.Should().Be(CalculationStatus.Completed);
        var line = result.Lines.Should().ContainSingle().Subject;
        line.Pending.Should().Be(PendingKind.Error);
        line.PendingCode.Should().Be(EngineErrorCodes.NumericOverflow);
    }

    [Fact]
    public void Excecao_da_porta_de_conversao_vira_linha_pendente()
    {
        var result = RunRules(new ThrowingConverter(new InvalidOperationException("porta")), "1");
        result.Lines.Should().ContainSingle().Which.PendingCode.Should().Be(EngineErrorCodes.UnitConversionMissing);
    }

    // ---- M2 ----

    [Theory]
    [InlineData(0xE0041)] // etiqueta (Cf, plano 14)
    [InlineData(0xE0001)] // etiqueta de idioma (Cf)
    [InlineData(0xF0000)] // uso privado (plano 15)
    [InlineData(0x2FFFE)] // não atribuído (não caractere)
    [InlineData(0x0378)] // não atribuído no plano básico
    public void Ponto_de_codigo_proibido_fora_do_plano_basico_e_recusado(int codePoint)
    {
        var bad = "a" + char.ConvertFromUtf32(codePoint) + "b";
        TextRules.Problem(bad).Should().NotBeNull();
        FormulaParser.Parse("\"" + bad + "\"").Error.Should().NotBeNull();
        FormulaPrinter.Print(Formula.Text(bad)).Error!.Code.Should().Be(EngineErrorCodes.InvalidText);
    }

    [Fact]
    public void Texto_com_par_substituto_valido_e_aceito_e_substituto_solto_continua_recusado()
    {
        TextRules.Problem("ação " + char.ConvertFromUtf32(0x1F600)).Should().BeNull();
        TextRules.Problem("a" + (char)0xDC00).Should().NotBeNull();
        TextRules.Problem("a" + (char)0xD800).Should().NotBeNull();
        TextRules.Problem("�").Should().BeNull("o caractere de substituição escrito de verdade é texto comum");
    }

    // ---- M3 ----

    private static ConfiguratorDefinition WithTable(TableCell value, FormulaType type = FormulaType.Text)
    {
        var table = new TableDef("tab", TableKind.Exact,
            [new("k", ColumnRole.Lookup, FormulaType.Number), new("v", ColumnRole.Value, type)],
            [[TableCell.Of(1m), value]]);
        return Lab.Base() with { Tables = [table] };
    }

    [Theory]
    [InlineData("a\u0001b")]
    [InlineData("a‮b")]
    [InlineData("a\nb")]
    public void Celula_de_texto_com_controle_ou_bidi_e_recusada(string text)
    {
        ConfiguratorEngine.Check(WithTable(TableCell.Of(text)), Lab.Items).Errors.Should().Contain(e => e.Code == EngineErrorCodes.InvalidText);
        ConfiguratorEngine.Check(WithTable(TableCell.Of(text), FormulaType.Item), Lab.Items).Errors.Should().Contain(e => e.Code == EngineErrorCodes.InvalidText);
    }

    [Fact]
    public void Celula_de_texto_comum_continua_aceita() =>
        ConfiguratorEngine.Check(WithTable(TableCell.Of("ação")), Lab.Items).IsValid.Should().BeTrue();

    // ---- M4 ----

    [Fact]
    public void Limite_global_de_celulas_da_definicao()
    {
        var row = Enumerable.Range(0, 30).Select(_ => TableCell.Of(1m)).ToArray();
        IReadOnlyList<TableCell> shared = row;
        var rows = Enumerable.Repeat(shared, EngineLimits.MaxRowsPerTable).ToArray();
        var columns = Enumerable.Range(0, 30).Select(i => new ColumnDef($"c{i}", i == 0 ? ColumnRole.Lookup : ColumnRole.Value, FormulaType.Number)).ToArray();
        TableDef Table(int n) => new($"t{n}", TableKind.Exact, columns, rows);

        // 3 x 60.000 = 180.000 células cabem; 4 x 60.000 = 240.000 não.
        var ok = ConfiguratorEngine.Check(Lab.Base() with { Tables = [Table(1), Table(2), Table(3)] }, Lab.Items);
        ok.Errors.Should().NotContain(e => e.Code == EngineErrorCodes.LimitExceeded);

        var over = ConfiguratorEngine.Check(Lab.Base() with { Tables = [Table(1), Table(2), Table(3), Table(4)] }, Lab.Items);
        over.Errors.Should().Contain(e => e.Code == EngineErrorCodes.LimitExceeded && e.Message.Contains("células", StringComparison.Ordinal));
    }

    [Fact]
    public void Limite_global_de_bytes_de_texto_da_definicao()
    {
        IReadOnlyList<TableCell> shared = [TableCell.Of(1m), TableCell.Of(new string('a', EngineLimits.MaxTextValueLength))];
        var rows = Enumerable.Repeat(shared, EngineLimits.MaxRowsPerTable).ToArray();
        TableDef Table(int n) => new($"t{n}", TableKind.Exact, [new("k", ColumnRole.Lookup, FormulaType.Number), new("v", ColumnRole.Value, FormulaType.Text)], rows);

        // 2.000 linhas x 200 bytes = 400 KB por tabela: 10 tabelas cabem em 4 MB, 11 não (e as chaves repetidas não importam: o limite vem antes).
        var tables = Enumerable.Range(1, 11).Select(Table).ToArray();
        var over = ConfiguratorEngine.Check(Lab.Base() with { Tables = tables }, Lab.Items);
        over.Errors.Should().Contain(e => e.Code == EngineErrorCodes.LimitExceeded && e.Message.Contains("bytes", StringComparison.Ordinal));

        var fits = ConfiguratorEngine.Check(Lab.Base() with { Tables = tables[..9] }, Lab.Items);
        fits.Errors.Should().NotContain(e => e.Message.Contains("bytes", StringComparison.Ordinal));
    }

    // ---- B1 ----

    [Fact]
    public void Celula_de_texto_nula_e_erro_de_definicao_nao_excecao()
    {
        var cell = new TableCell(CellKind.Text, 0m, null);
        var check = ConfiguratorEngine.Check(WithTable(cell), Lab.Items);
        check.Errors.Should().ContainSingle().Which.Code.Should().Be(EngineErrorCodes.InvalidDefinition);
    }

    [Fact]
    public void Resposta_de_texto_nula_e_entrada_invalida_nao_excecao()
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "n + 1")));
        var inputs = Lab.Inputs(i => i["t"] = new InputValue(InputKind.Text, 0m, null, false));
        var result = ConfiguratorEngine.Calculate(compiled, inputs).Result;
        result.Status.Should().Be(CalculationStatus.InvalidInputs);
        result.InputIssues.Should().ContainSingle().Which.Key.Should().Be("t");
    }

    // ---- B2 ----

    [Theory]
    [InlineData("Estrutura\nFinal")]
    [InlineData("Estr‮utura")]
    [InlineData("Estr|utura")]
    public void Grupo_da_regra_com_controle_ou_barra_vertical_e_recusado(string group)
    {
        var rule = new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1", Group: group);
        ConfiguratorEngine.Check(Lab.Base() with { Rules = [rule] }, Lab.Items).Errors.Should().ContainSingle(e => e.Code == EngineErrorCodes.InvalidText);
    }

    [Fact]
    public void Grupo_da_regra_acima_de_200_caracteres_e_recusado_e_o_comum_passa()
    {
        var big = new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1", Group: new string('g', 201));
        ConfiguratorEngine.Check(Lab.Base() with { Rules = [big] }, Lab.Items).Errors.Should().Contain(e => e.Code == EngineErrorCodes.LimitExceeded);
        var ok = new MaterialRuleDef(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1", Group: "Estrutura e acabamento");
        ConfiguratorEngine.Check(Lab.Base() with { Rules = [ok] }, Lab.Items).IsValid.Should().BeTrue();
    }

    // ---- B3 ----

    [Fact]
    public void Mais_chaves_de_entrada_que_o_limite_de_perguntas_e_recusado_logo()
    {
        var compiled = Lab.Compile(Lab.Base(new CalculationDef("r", "n + 1")));
        var inputs = Lab.Inputs();
        for (var i = 0; i <= EngineLimits.MaxQuestions; i++)
        {
            inputs[$"extra{i}"] = InputValue.Of(1m);
        }

        var result = ConfiguratorEngine.Calculate(compiled, inputs).Result;
        result.Status.Should().Be(CalculationStatus.InvalidInputs);
        result.InputIssues.Should().ContainSingle();
    }

    // ---- B4 ----

    [Fact]
    public void Definicao_compilada_nao_muda_quando_o_chamador_altera_as_listas_depois()
    {
        var questions = new List<QuestionDef>(Lab.Questions);
        var calculations = new List<CalculationDef> { new("r", "a + b") };
        var rules = new List<MaterialRuleDef> { new(Guid.NewGuid(), "ITEM(\"ITEM-A\")", "1") };
        var definition = Lab.Base() with { Questions = questions, Calculations = calculations, Rules = rules };
        var compiled = Lab.Compile(definition);

        questions.Clear();
        calculations.Clear();
        rules.Clear();

        var result = ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result;
        result.Status.Should().Be(CalculationStatus.Completed);
        result.Values.Single(v => v.Key == "r").Value.Describe().Should().Be("7");
        result.Lines.Should().ContainSingle();
    }

    // ---- B8 ----

    [Theory]
    [InlineData("VERDADEIRO")]
    [InlineData("FALSO")]
    public void Chamada_com_nome_de_literal_logico_nao_e_impressa(string name) =>
        FormulaPrinter.Print(new CallNode(name, [])).Error!.Code.Should().Be(EngineErrorCodes.InvalidNode);

    [Fact]
    public void Texto_de_no_acima_de_200_caracteres_nao_e_impresso()
    {
        FormulaPrinter.Print(Formula.Text(new string('a', EngineLimits.MaxTextValueLength))).IsSuccess.Should().BeTrue();
        FormulaPrinter.Print(Formula.Text(new string('a', EngineLimits.MaxTextValueLength + 1))).Error!.Code.Should().Be(EngineErrorCodes.LimitExceeded);
    }
}
