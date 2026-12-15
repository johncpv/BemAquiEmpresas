using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;
using static BemAqui.Integration.Tests.Configurator.RegistryLab;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01b CA 29 e 37: hash canônico da definição e das tabelas; resumo da auditoria no lugar do antes e do depois inteiros; NFC na comparação do motor.</summary>
public class RegistryHashAndSummaryTests
{
    private static readonly Guid QuestionId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ConstantId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid TableId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static DefinitionDoc Base(decimal constant = 2m) => Doc([Number("largura_mm", "Largura", id: QuestionId, min: 1, max: 5)], [Constant("folga", "Folga", constant, ConstantId)]);

    private static TableDoc Table(string value = "1.5") =>
        Exact("motor", ["modelo"], ["potencia"], [Row("M1", value)], TableId) with { Columns = [Column("modelo", ColumnRole.Lookup, ColumnKind.Text, Guid.Parse("44444444-4444-4444-4444-444444444444")), Column("potencia", ColumnRole.Value, id: Guid.Parse("55555555-5555-5555-5555-555555555555"))] };

    [Fact]
    public void Numeros_equivalentes_dao_o_mesmo_hash_e_o_hash_e_hex_de_64_posicoes()
    {
        var a = DefinitionHasher.Compute(Base(2m), [Table()]);
        var b = DefinitionHasher.Compute(Base(2.00m), [Table()]);
        a.Should().Be(b).And.MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public void Qualquer_mudanca_de_conteudo_muda_o_hash_mas_a_validacao_da_constante_e_a_ordem_das_tabelas_nao()
    {
        var reference = DefinitionHasher.Compute(Base(), [Table()]);
        DefinitionHasher.Compute(Base(2.5m), [Table()]).Should().NotBe(reference);
        DefinitionHasher.Compute(Base(), [Table("2")]).Should().NotBe(reference);
        DefinitionHasher.Compute(Base() with { Questions = [Number("largura_mm", "Largura útil", id: QuestionId, min: 1, max: 5)] }, [Table()]).Should().NotBe(reference);
        DefinitionHasher.Compute(Base(), []).Should().NotBe(reference);

        var validated = Base() with { Constants = [Constant("folga", "Folga", 2m, ConstantId) with { ValidationStatus = ValidationStatus.Validated, ValidatedAt = DateTimeOffset.UtcNow, ValidatedBy = Guid.NewGuid() }] };
        DefinitionHasher.Compute(validated, [Table()]).Should().Be(reference, "marcar como validado não muda o conteúdo que calcula");

        var other = Exact("outra", ["m"], ["v"], [Row("a", "1")], Guid.NewGuid());
        DefinitionHasher.Compute(Base(), [Table(), other]).Should().Be(DefinitionHasher.Compute(Base(), [other, Table()]));
    }

    [Fact]
    public void Conferir_na_qualidade_do_calculo_so_entra_no_hash_quando_marcado()
    {
        var plain = new VariableDoc { Id = Guid.Parse("66666666-6666-6666-6666-666666666666"), Key = "area", Label = "Área", RuleKind = "Free", RuleKindVersion = 1, Formula = "largura_mm * 2", InSpecification = true };
        var marked = plain with { CheckOnQuality = true };

        // Sem a marca, o texto canônico é o de antes (a marca só acrescenta um campo): o hash das revisões já liberadas não muda.
        DefinitionHasher.Canonical(marked).Should().NotBe(DefinitionHasher.Canonical(plain));
        DefinitionHasher.Canonical(marked).Replace("1:q;", string.Empty, StringComparison.Ordinal).Should().Be(DefinitionHasher.Canonical(plain));
        DefinitionHasher.Compute(Base() with { Variables = [marked] }, [Table()]).Should().NotBe(DefinitionHasher.Compute(Base() with { Variables = [plain] }, [Table()]));
    }

    [Fact]
    public void Texto_com_separador_nao_colide_com_outro_texto()
    {
        var one = Doc([Number("a", "x;y") with { HelpText = "z" }]);
        var two = Doc([Number("a", "x") with { HelpText = "y;z" }]);
        DefinitionHasher.Compute(one, []).Should().NotBe(DefinitionHasher.Compute(two, []));
    }

    [Fact]
    public void Resumo_conta_perguntas_constantes_e_linhas_incluidas_alteradas_e_excluidas_sem_o_documento()
    {
        var before = Doc([Number("a", "A", id: QuestionId), Number("b", "B", id: Guid.NewGuid())], [Constant("folga", "Folga", 2m, ConstantId)]);
        var after = Doc([Number("a", "A mudou", id: QuestionId), Number("c", "C")], [Constant("folga", "Folga", 3m, ConstantId)]);
        var oldTable = Exact("motor", ["m"], ["v"], [Row("a", "1"), Row("b", "2"), Row("c", "3")], TableId);
        var newTable = oldTable with { Rows = [Row("a", "1"), Row("b", "9"), Row("d", "4"), Row("e", "5")] };

        var summary = ChangeSummary.Between(before, [oldTable], after, [newTable], "h1", "h2");

        summary.Questions.Should().Be(new Counts(1, 1, 1));
        summary.Constants.Should().Be(new Counts(0, 1, 0));
        summary.Tables.Should().ContainSingle().Which.Rows.Should().Be(new Counts(1, 2, 0), "duas linhas trocadas (b e c por b' e d) e uma nova");
        summary.PreviousHash.Should().Be("h1");
        summary.NewHash.Should().Be("h2");
        System.Text.Json.JsonSerializer.Serialize(summary).Should().NotContain("Largura").And.NotContain("A mudou");
    }

    [Fact]
    public void Resumo_de_tabela_nova_e_de_tabela_excluida_e_vazio_sem_mudanca()
    {
        var table = Table();
        var empty = DefinitionDoc.Empty;
        ChangeSummary.Between(empty, [], empty, [table], null, "h").Tables.Single().Should().Match<TableChange>(t => t.Change == "added" && t.Rows.Added == 1);
        ChangeSummary.Between(empty, [table], empty, [], "h", "h2").Tables.Single().Should().Match<TableChange>(t => t.Change == "removed" && t.Rows.Removed == 1);
        ChangeSummary.Between(Base(), [table], Base(), [table], "h", "h").Should().Match<ChangeSummary>(s => s.Questions.IsEmpty && s.Constants.IsEmpty && s.Tables.Count == 0);
    }

    [Fact]
    public void Motor_compara_texto_pela_forma_NFC_e_sem_diferenciar_caixa_mas_diferencia_acento()
    {
        var exact = new TableDef("t", TableKind.Exact, [new ColumnDef("k", ColumnRole.Lookup, FormulaType.Text), new ColumnDef("v", ColumnRole.Value, FormulaType.Number)],
            [[TableCell.Of("Elétrico"), TableCell.Of(7m)]]);
        var definition = new ConfiguratorDefinition { Tables = [exact], Questions = [new QuestionDef("tipo", QuestionKind.Option, true, null, null, ["Elétrico", "Manual"])] };
        var check = ConfiguratorEngine.Check(definition, new NoItems());
        check.IsValid.Should().BeTrue(string.Join("; ", check.Errors.Select(e => e.Message)));

        // O motor aceita a resposta digitada com o acento combinante como a mesma opção.
        var output = ConfiguratorEngine.Calculate(check.Compiled!, new Dictionary<string, InputValue> { ["tipo"] = InputValue.Of("elétrico") });
        output.Result.InputIssues.Should().BeEmpty();

        var other = ConfiguratorEngine.Calculate(check.Compiled!, new Dictionary<string, InputValue> { ["tipo"] = InputValue.Of("Eletrico") });
        other.Result.InputIssues.Should().NotBeEmpty("sem o acento é outro texto");
    }

    private sealed class NoItems : IItemLookup
    {
        public ItemInfo? Find(string code) => null;
    }
}
