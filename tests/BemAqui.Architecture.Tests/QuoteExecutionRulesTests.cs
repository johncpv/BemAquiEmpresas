using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>EXE-05b: regras puras do orçamento que sugere a execução (motivo do tipo, marcos sugeridos, marcos afetados e mão de obra por unidade).</summary>
public class QuoteExecutionRulesTests
{
    private static readonly Guid Analyst = Guid.NewGuid();
    private static readonly Guid Trainer = Guid.NewGuid();

    private static StageTemplateInfo Template(params StageTemplateStepInfo[] steps) => new(Guid.NewGuid(), "Implantação", null, false, true, 3, steps,
        [new SuggestedMilestone(30m, SuggestedMilestoneTrigger.Signature, null, 0), new SuggestedMilestone(40m, SuggestedMilestoneTrigger.StageCompleted, "K", 5),
            new SuggestedMilestone(20m, SuggestedMilestoneTrigger.Delivered, null, 10), new SuggestedMilestone(10m, SuggestedMilestoneTrigger.TechnicalAcceptance, null, 0)]);

    private static StageTemplateStepInfo Step(string code, string name, StageRole role, decimal hours, Guid? position) => new(code, name, role, hours, position, false, []);

    [Fact]
    public void Motivo_do_tipo_calculado()
    {
        QuoteExecutionRules.KindReason(true, [(QuoteItemKind.Service, "Implantação"), (QuoteItemKind.Service, "Treinamento")]).Should().Be("todos os itens são serviço");
        QuoteExecutionRules.KindReason(true, [(QuoteItemKind.Service, "Implantação"), (QuoteItemKind.Product, "Servidor")]).Should().Be("o item \"Servidor\" não é serviço");
        QuoteExecutionRules.KindReason(true, []).Should().Be("o orçamento ainda não tem itens");
        QuoteExecutionRules.KindReason(false, [(QuoteItemKind.Service, "Implantação")]).Should().Be("a empresa não tem o perfil Serviços");
    }

    [Fact]
    public void Marcos_sugeridos_viram_marcos_do_editor_com_a_soma_do_modelo()
    {
        var milestones = QuoteExecutionRules.Milestones(Template(Step("K", "Kickoff", StageRole.Execution, 2m, Analyst)));

        milestones.Select(m => (m.Description, m.TriggerEvent, m.TriggerStageCode, m.DaysAfterEvent)).Should().Equal(
            ("Na assinatura", TriggerEvent.Signature, null, 0), ("Ao concluir Kickoff", TriggerEvent.StageCompleted, "K", 5),
            ("Na entrega", TriggerEvent.Delivered, null, 10), ("No aceite do cliente", TriggerEvent.TechnicalAcceptance, null, 0));
        milestones.Should().OnlyContain(m => m.Trigger == MilestoneTrigger.Event && m.DueDate == null);
        milestones.Sum(m => m.Percent).Should().Be(100m);
    }

    [Fact]
    public void Afetados_sao_so_os_marcos_por_etapa_com_letra_fora_da_Execucao_do_modelo_novo()
    {
        var a = new QuoteExecutionRules.BoundMilestone(Guid.NewGuid(), 1, "Sinal", TriggerEvent.Signature, null);
        var k = new QuoteExecutionRules.BoundMilestone(Guid.NewGuid(), 2, "Kickoff", TriggerEvent.StageCompleted, "K");
        var t = new QuoteExecutionRules.BoundMilestone(Guid.NewGuid(), 3, "Treinamento", TriggerEvent.StageCompleted, "T");

        QuoteExecutionRules.Affected([t, a, k], new HashSet<string> { "K", "X" }).Should().Equal(t);
        QuoteExecutionRules.Affected([a, k, t], new HashSet<string>()).Should().Equal(k, t);
        QuoteExecutionRules.Affected([a, k, t], new HashSet<string> { "K", "T" }).Should().BeEmpty();
    }

    [Fact]
    public void Mao_de_obra_e_por_unidade_com_o_custo_hora_de_hoje_do_cargo()
    {
        var steps = new[] { Step("K", "Kickoff", StageRole.Execution, 2m, Analyst), Step("T", "Treinamento", StageRole.Execution, 1.5m, Trainer), Step("A", "Aceite", StageRole.Acceptance, 0m, null) };
        var positions = new Dictionary<Guid, LaborPosition> { [Analyst] = new("Analista", true, 80m), [Trainer] = new("Instrutor", true, 50.123456m) };

        var (lines, blockers) = QuoteExecutionRules.Labor(Guid.NewGuid(), steps, positions);

        blockers.Should().BeEmpty();
        lines.Select(l => (l.Code, l.PositionId, l.HoursPerUnit, l.HourlyCost)).Should().Equal(("K", Analyst, 2m, 80m), ("T", Trainer, 1.5m, 50.123456m));
        QuoteExecutionRules.LaborDescription(lines[0]).Should().Be("Etapa K — Kickoff");
    }

    [Fact]
    public void Mao_de_obra_trava_com_o_motivo_sem_cargo_ou_sem_custo_hora()
    {
        var templateId = Guid.NewGuid();
        var steps = new[] { Step("K", "Kickoff", StageRole.Execution, 2m, null), Step("T", "Treinamento", StageRole.Execution, 1m, Trainer), Step("U", "Suporte", StageRole.Execution, 1m, Trainer) };
        var positions = new Dictionary<Guid, LaborPosition> { [Trainer] = new("Instrutor", true, null) };

        var (lines, blockers) = QuoteExecutionRules.Labor(templateId, steps, positions);

        lines.Should().HaveCount(0);
        blockers.Should().BeEquivalentTo([
            new QuoteLaborBlocker("A etapa K não tem cargo. Defina no modelo.", "K", templateId, null),
            new QuoteLaborBlocker("O cargo Instrutor não tem custo-hora.", "T", null, Trainer),
        ], o => o.WithStrictOrdering());
    }
}
