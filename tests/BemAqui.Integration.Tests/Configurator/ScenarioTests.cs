using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-02b: comparação "esperado × calculado" e validação dos cenários guardados na definição (sem banco).</summary>
public class ScenarioTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-7000-8000-000000000a01");
    private static readonly Guid B = Guid.Parse("00000000-0000-7000-8000-000000000a02");
    private static readonly Guid C = Guid.Parse("00000000-0000-7000-8000-000000000a03");

    private static MaterialLine Line(Guid? item, decimal? quantity, PendingKind pending = PendingKind.None) =>
        new(1, null, item, item is null ? null : "I", quantity, null, 0m, pending, null, pending == PendingKind.None ? null : "motivo", []);

    private static ExpectedLineDoc Want(Guid item, decimal quantity) => new(item, quantity);

    // ---- comparação ----

    [Fact]
    public void Igual_quando_item_e_quantidade_a_4_casas_batem_e_zero_equivale_a_nao_entra()
    {
        var result = ScenarioComparer.Compare([Want(A, 2m), Want(B, 0m)], [Line(A, 2.00004m), Line(C, 0m)]);
        result.Status.Should().Be(ScenarioStatus.Equal);
        result.Rows.Should().ContainSingle().Which.Situation.Should().Be(ComparisonSituation.Equal);
        result.EqualRows.Should().Be(1);
    }

    [Fact]
    public void Diferenca_por_item_diz_se_a_quantidade_muda_se_falta_ou_se_sobra()
    {
        var result = ScenarioComparer.Compare([Want(A, 2m), Want(B, 3m)], [Line(A, 5m), Line(C, 1m)]);
        result.Status.Should().Be(ScenarioStatus.Different);
        result.Rows.Single(r => r.ItemId == A).Should().Match<ComparisonRow>(r => r.Situation == ComparisonSituation.QuantityDifferent && r.Difference == 3m);
        result.Rows.Single(r => r.ItemId == B).Situation.Should().Be(ComparisonSituation.MissingInCalculated);
        result.Rows.Single(r => r.ItemId == C).Situation.Should().Be(ComparisonSituation.ExtraInCalculated);
        result.DifferentRows.Should().Be(3);
        result.EqualRows.Should().Be(0);
    }

    [Fact]
    public void Pendencia_com_item_conta_como_diferenca_de_pendencia_e_sem_item_fica_a_parte()
    {
        var result = ScenarioComparer.Compare([Want(A, 2m)], [Line(A, null, PendingKind.Consult)]);
        result.Rows.Should().ContainSingle().Which.Situation.Should().Be(ComparisonSituation.Pending);
        result.Status.Should().Be(ScenarioStatus.Pending);

        var unidentified = ScenarioComparer.Compare([Want(A, 2m)], [Line(A, 2m), Line(null, null, PendingKind.ToDefine)]);
        unidentified.UnidentifiedPending.Should().Be(1);
        unidentified.Status.Should().Be(ScenarioStatus.Pending);
    }

    [Fact]
    public void Soma_as_linhas_do_mesmo_item_e_sem_lista_esperada_nao_compara()
    {
        ScenarioComparer.Compare([Want(A, 3m)], [Line(A, 1m), Line(A, 2m)]).Status.Should().Be(ScenarioStatus.Equal);
        var none = ScenarioComparer.Compare(null, [Line(A, 1m)]);
        none.Status.Should().Be(ScenarioStatus.NoExpected);
        none.Rows.Should().BeEmpty();
    }

    // ---- validação ----

    private static (DefinitionDoc Doc, ValidationBag Bag) Validate(IReadOnlyList<ScenarioDoc> scenarios, DefinitionDoc? existing = null)
    {
        var bag = new ValidationBag();
        var input = RegistryLab.Doc() with { Scenarios = scenarios };
        var content = DefinitionValidator.Validate(input, [], RegistryLab.Context(existing), bag);
        return (content.Definition, bag);
    }

    private static ScenarioDoc Scenario(string name = "Obra 1", Guid? id = null) =>
        new(id, name, "obs", [new ScenarioAnswerDoc("largura_mm", "1000")], [Want(A, 1.5m)]);

    [Fact]
    public void Cenario_novo_recebe_id_estavel_e_o_que_ja_existe_mantem()
    {
        var (first, bag) = Validate([Scenario()]);
        bag.IsEmpty.Should().BeTrue();
        var id = first.Scenarios.Should().ContainSingle().Subject.Id;
        id.Should().NotBeNull();

        var (again, bagAgain) = Validate([Scenario("Renomeado", id)], first);
        bagAgain.IsEmpty.Should().BeTrue();
        again.Scenarios[0].Id.Should().Be(id);
        Validate([Scenario(id: Guid.NewGuid())]).Bag.Fields.Keys.Should().Contain("scenarios[0].id");
    }

    [Fact]
    public void Recusa_nome_vazio_limites_chave_invalida_item_repetido_e_quantidade_com_mais_de_4_casas()
    {
        Validate([Scenario(" ")]).Bag.Fields.Keys.Should().Contain("scenarios[0].name");
        Validate([Scenario(new string('a', 81))]).Bag.Fields.Keys.Should().Contain("scenarios[0].name");
        Validate([Scenario() with { Notes = new string('a', 201) }]).Bag.Fields.Keys.Should().Contain("scenarios[0].notes");
        Validate([Scenario() with { Answers = [new ScenarioAnswerDoc("Largura Ruim", "1")] }]).Bag.Fields.Keys.Should().Contain("scenarios[0].answers[0].key");
        Validate([Scenario() with { Answers = [new ScenarioAnswerDoc("a", "1"), new ScenarioAnswerDoc("a", "2")] }]).Bag.Fields.Keys.Should().Contain("scenarios[0].answers[1].key");
        Validate([Scenario() with { Expected = [Want(A, 1m), Want(A, 2m)] }]).Bag.Fields.Keys.Should().Contain("scenarios[0].expected[1].itemId");
        Validate([Scenario() with { Expected = [Want(A, 1.00001m)] }]).Bag.Fields.Keys.Should().Contain("scenarios[0].expected[0].quantity");
        Validate([Scenario() with { Expected = [Want(A, -1m)] }]).Bag.Fields.Keys.Should().Contain("scenarios[0].expected[0].quantity");
        Validate([.. Enumerable.Range(0, DefinitionValidator.MaxScenarios + 1).Select(i => Scenario("C" + i))]).Bag.Fields.Keys.Should().Contain("scenarios");
    }

    [Fact]
    public void Resposta_de_pergunta_que_nao_existe_mais_nao_e_erro_e_o_cenario_fica_fora_do_hash()
    {
        var (doc, bag) = Validate([Scenario() with { Answers = [new ScenarioAnswerDoc("pergunta_antiga", "1")] }]);
        bag.IsEmpty.Should().BeTrue();
        DefinitionHasher.Compute(doc, []).Should().Be(DefinitionHasher.Compute(doc with { Scenarios = [] }, []));
    }

    [Fact]
    public void Resumo_da_gravacao_conta_cenario_incluido_alterado_e_excluido_sem_levar_respostas()
    {
        var id = Guid.NewGuid();
        var before = RegistryLab.Doc() with { Scenarios = [Scenario("Velho", id), Scenario("Sai", Guid.NewGuid())] };
        var after = RegistryLab.Doc() with { Scenarios = [Scenario("Velho", id) with { Notes = "mudou" }, Scenario("Novo", Guid.NewGuid())] };
        var changes = ScenarioChanges.Between(before.Scenarios, after.Scenarios)!;
        changes.Counts.Should().Be(new Counts(1, 1, 1));
        changes.Items.Select(i => i.Change + ":" + i.Label).Should().BeEquivalentTo("added:Novo", "changed:Velho", "removed:Sai");
        ScenarioChanges.Between(before.Scenarios, before.Scenarios).Should().BeNull();
    }

    [Fact]
    public void Vocabulario_de_tela_troca_consultar_e_a_definir()
    {
        SimulationBuilder.Friendly("Consultar: Tabela Motores: nenhuma faixa atende 950 kg").Should().Be("Fora das regras: Tabela Motores: nenhuma faixa atende 950 kg");
        SimulationBuilder.Friendly("A definir: Tabela Trilhos, linha 4").Should().StartWith("Valor não cadastrado: ");
        SimulationBuilder.Friendly("Erro: divisão por zero").Should().Be("Erro de cálculo: divisão por zero");
    }
}
