using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>EXE-03c: reabrir na máquina da etapa, eventos em ordem inversa, prazo da etapa (em risco e atrasada) e a leitura da auditoria (sem banco).</summary>
public class ServiceStageReopenRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    [Theory]
    [InlineData(ProjectStageStatus.Done, true)]
    [InlineData(ProjectStageStatus.InProgress, false)]
    [InlineData(ProjectStageStatus.AwaitingApproval, false)]
    [InlineData(ProjectStageStatus.Ready, false)]
    public void Reabre_so_a_etapa_concluida(ProjectStageStatus status, bool allowed) =>
        ServiceStageFlow.Allows(status, StageCommand.Reopen).Should().Be(allowed);

    [Fact]
    public void Eventos_saem_da_ultima_etapa_para_a_reaberta_com_a_entrega_desfeita_antes_da_etapa_de_entrega()
    {
        var project = Guid.NewGuid();
        var contract = Guid.NewGuid();
        ProjectStageService.ReopenedStage[] done =
        [
            new(1, "K", StageRole.Execution, 1, Today.AddDays(-5)),
            new(3, "G", StageRole.Delivery, 2, Today.AddDays(-2)),
            new(2, "T", StageRole.Execution, 1, Today.AddDays(-3)),
        ];

        var events = ProjectStageService.ReopenEvents(project, contract, done, Today.AddDays(-2));
        events.Select(e => e switch
        {
            ProjectStageReopened r => "reopened " + r.StageCode + " v" + r.Version,
            ProjectDeliveryReverted d => "delivery v" + d.Version,
            _ => "?",
        }).Should().Equal("delivery v2", "reopened G v2", "reopened T v1", "reopened K v1");
        events.OfType<ProjectStageReopened>().Single(e => e.StageCode == "T").OccurredOn.Should().Be(Today.AddDays(-3));

        // Sem entrega desfeita (projeto não entregue), só as etapas.
        ProjectStageService.ReopenEvents(project, contract, done, null).Should().AllBeOfType<ProjectStageReopened>();
    }

    [Theory]
    [InlineData(ProjectStageStatus.InProgress, -1, 2, StageDelay.Late)]
    [InlineData(ProjectStageStatus.Waiting, -10, 2, StageDelay.Late)]
    [InlineData(ProjectStageStatus.InProgress, 0, 2, StageDelay.AtRisk)]
    [InlineData(ProjectStageStatus.Ready, 2, 2, StageDelay.AtRisk)]
    [InlineData(ProjectStageStatus.Ready, 3, 2, StageDelay.None)]
    [InlineData(ProjectStageStatus.Ready, 0, 0, StageDelay.AtRisk)]
    [InlineData(ProjectStageStatus.Ready, 1, 0, StageDelay.None)]
    [InlineData(ProjectStageStatus.Done, -5, 2, StageDelay.None)]
    public void Prazo_da_etapa(ProjectStageStatus status, int daysToEnd, int riskDays, StageDelay expected) =>
        ServiceStageFlow.Delay(status, Today.AddDays(daysToEnd), Today, riskDays).Should().Be(expected);

    [Fact]
    public void Sem_fim_previsto_fica_no_prazo_e_o_projeto_mostra_o_pior()
    {
        ServiceStageFlow.Delay(ProjectStageStatus.InProgress, null, Today, 2).Should().Be(StageDelay.None);
        ServiceStageFlow.Worst([StageDelay.None, StageDelay.AtRisk, StageDelay.Late]).Should().Be(StageDelay.Late);
        ServiceStageFlow.Worst([]).Should().Be(StageDelay.None);
    }

    [Theory]
    [InlineData("{\"status\":{\"old\":\"Done\",\"new\":\"InProgress\"}}", true)]
    [InlineData("{\"status\":{\"old\":4,\"new\":2}}", true)]
    [InlineData("{\"plannedEnd\":{\"old\":null,\"new\":\"2026-11-30\"}}", false)]
    [InlineData("não é json", false)]
    public void Linha_do_tempo_le_a_mudanca_de_situacao_da_auditoria(string changes, bool found)
    {
        var change = ProjectService.StageStatusChange(changes);
        change.HasValue.Should().Be(found);
        if (found)
        {
            change!.Value.Should().Be((ProjectStageStatus.Done, ProjectStageStatus.InProgress));
        }
    }
}
