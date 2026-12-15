using BemAqui.Commercial.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>EXE-04a: custo e arredondamento, datas e prazo retroativo, 24 h no dia, situações da etapa e do projeto e a razão (sem banco).</summary>
public class ProjectTimeRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    [Theory]
    [InlineData(90, 50.0, 75.00)]
    [InlineData(1, 33.333333, 0.56)]
    [InlineData(25, 47.5, 19.79)]
    [InlineData(7, 10.0, 1.17)]
    [InlineData(60, 0.0, 0.00)]
    public void Custo_e_minutos_vezes_custo_hora_sobre_60_com_2_casas(int minutes, double rate, double expected) =>
        ProjectTimeRules.Cost(minutes, (decimal)rate).Should().Be((decimal)expected);

    [Fact]
    public void Sem_custo_hora_o_custo_e_zero() => ProjectTimeRules.Cost(120, null).Should().Be(0m);

    [Fact]
    public void Prazo_retroativo_padrao_7_e_preso_de_0_a_31()
    {
        ProjectTimeRules.RetroactiveDays(null).Should().Be(7);
        ProjectTimeRules.RetroactiveDays(0m).Should().Be(0);
        ProjectTimeRules.RetroactiveDays(45m).Should().Be(31);
        ProjectTimeRules.RetroactiveDays(-3m).Should().Be(0);
    }

    [Fact]
    public void Data_ate_hoje_e_dentro_do_prazo()
    {
        ProjectTimeRules.DateError(Today, Today, 7).Should().BeNull();
        ProjectTimeRules.DateError(Today.AddDays(-7), Today, 7).Should().BeNull();
        ProjectTimeRules.DateError(Today.AddDays(1), Today, 7).Should().Be("A data não pode ser depois de hoje.");
        ProjectTimeRules.DateError(Today.AddDays(-8), Today, 7).Should().Be("Lance horas de até 7 dias atrás.");
        ProjectTimeRules.DateError(Today.AddDays(-1), Today, 0).Should().Be("Lance as horas no próprio dia.");
        ProjectTimeRules.WithinWindow(Today.AddDays(-7), Today, 7).Should().BeTrue();
        ProjectTimeRules.WithinWindow(Today.AddDays(-8), Today, 7).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(1440, true)]
    [InlineData(1441, false)]
    public void Duracao_de_1_minuto_a_24_horas(int minutes, bool valid) => (ProjectTimeRules.MinutesError(minutes) is null).Should().Be(valid);

    [Fact]
    public void Soma_do_dia_passa_de_24_horas()
    {
        ProjectTimeRules.ExceedsDay(1380, 60).Should().BeFalse();
        ProjectTimeRules.ExceedsDay(1380, 61).Should().BeTrue();
    }

    [Theory]
    [InlineData(ProjectStageStatus.Waiting, false, false)]
    [InlineData(ProjectStageStatus.Waiting, true, false)]
    [InlineData(ProjectStageStatus.Ready, false, true)]
    [InlineData(ProjectStageStatus.InProgress, false, true)]
    [InlineData(ProjectStageStatus.AwaitingApproval, false, true)]
    [InlineData(ProjectStageStatus.Done, false, false)]
    [InlineData(ProjectStageStatus.Done, true, true)]
    public void Etapa_aceita_horas(ProjectStageStatus status, bool canEdit, bool accepts) => ProjectTimeRules.AcceptsStage(status, canEdit).Should().Be(accepts);

    [Theory]
    [InlineData(ProjectStatus.Planned, false)]
    [InlineData(ProjectStatus.InProgress, true)]
    [InlineData(ProjectStatus.Delivered, true)]
    [InlineData(ProjectStatus.Closed, false)]
    [InlineData(ProjectStatus.Cancelled, false)]
    public void Projeto_aceita_horas(ProjectStatus status, bool accepts) => ProjectTimeRules.AcceptsProject(status).Should().Be(accepts);

    [Fact]
    public void Projeto_encerrado_ou_contrato_cancelado_congela()
    {
        ProjectTimeRules.IsFrozen(ProjectStatus.Closed, false).Should().BeTrue();
        ProjectTimeRules.IsFrozen(ProjectStatus.InProgress, true).Should().BeTrue();
        ProjectTimeRules.IsFrozen(ProjectStatus.Delivered, false).Should().BeFalse();
    }

    [Fact]
    public void Razao_grava_a_diferenca_e_a_fonte_pela_versao()
    {
        ProjectTimeRules.LedgerDifference(75m, 100m).Should().Be(25m);
        ProjectTimeRules.LedgerDifference(75m, 0m).Should().Be(-75m);
        ProjectTimeRules.Source(1).Should().Be(ProjectCostSource.TimeEntry);
        ProjectTimeRules.Source(2).Should().Be(ProjectCostSource.TimeEntryCorrection);
    }

    [Fact]
    public void Percentual_do_previsto()
    {
        ProjectTimeRules.Percent(8m, 7.5m).Should().Be(93.8m);
        ProjectTimeRules.Percent(0m, 3m).Should().BeNull();
    }
}
