using BemAqui.Configurator.Contracts;
using BemAqui.Production.Application;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Production;

/// <summary>CFG-06 CA 6, 8 e 10: a Produção aplica a decisão do Configurador às etapas copiadas do roteiro, sem banco.</summary>
public class MemorialRoutingRulesTests
{
    private static FabricationStepDraft Step(int sequence, string code, decimal hours, bool quality = false) =>
        new(null, sequence, $"Etapa {code}", code, null, hours, quality, false, []);

    private static ConfiguredRouting Routing(IReadOnlyList<RoutingStepDecision> steps, params string[] missing) =>
        new(Guid.NewGuid(), "CFG-2026-0001", 2, Guid.NewGuid(), "Modelo", steps, missing, []);

    [Fact]
    public void Tira_a_etapa_troca_as_horas_e_renumera()
    {
        var steps = new[] { Step(1, "A", 2m), Step(2, "B", 3m), Step(3, "C", 1m) };
        var (applied, changes) = MemorialRoutingRules.Apply(steps, Routing([new("A", false, 2m), new("B", true, 5m), new("C", true, 1m)]), "Roteiro");

        applied.Select(s => (s.Sequence, s.Code, s.StandardHours)).Should().Equal((1, "B", 5m), (2, "C", 1m));
        changes.Removed.Should().Equal(new MemorialRoutingRemoved("A", "Etapa A"));
        changes.Changed.Should().Equal(new MemorialRoutingHours("B", "Etapa B", 3m, 5m));
        changes.Number.Should().Be("CFG-2026-0001");
        changes.Revision.Should().Be(2);
    }

    [Fact]
    public void Etapa_de_qualidade_nao_sai_e_horas_fora_da_faixa_ficam_com_as_do_roteiro()
    {
        var steps = new[] { Step(1, "A", 2m), Step(2, "Q", 1m, quality: true) };
        var (applied, changes) = MemorialRoutingRules.Apply(steps, Routing([new("A", true, -3m), new("Q", false, 1m)]), "Roteiro");

        applied.Select(s => (s.Code, s.StandardHours)).Should().Equal(("A", 2m), ("Q", 1m));
        changes.Removed.Should().BeEmpty();
        changes.Changed.Should().BeEmpty();
    }

    [Fact]
    public void Sem_etapa_sobrando_segue_o_roteiro_inteiro_e_avisa_a_letra_que_falta()
    {
        var steps = new[] { Step(1, "A", 2m) };
        var (applied, changes) = MemorialRoutingRules.Apply(steps, Routing([new("A", false, 2m)], "Z"), "Roteiro");

        applied.Should().ContainSingle().Which.Code.Should().Be("A");
        changes.Removed.Should().BeEmpty();
        changes.Warnings.Should().HaveCount(2).And.Contain("O roteiro Roteiro não tem a etapa Z: revise as regras de roteiro do configurador Modelo.");
    }

    [Fact]
    public void Mudancas_vao_e_voltam_em_JSON()
    {
        var (_, changes) = MemorialRoutingRules.Apply([Step(1, "A", 2m), Step(2, "B", 1m)], Routing([new("A", false, 2m)]), "Roteiro");
        var back = MemorialRoutingRules.Deserialize(MemorialRoutingRules.Serialize(changes));

        back!.Removed.Should().Equal(changes.Removed);
        MemorialRoutingRules.Deserialize("{quebrado").Should().BeNull();
    }
}
