using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>EXE-04b: duração do cronômetro, teto de 24 h, aviso de 12 h, semana de Minhas horas e os textos da pauta (sem banco).</summary>
public class ProjectTimerRulesTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, TimerStopOutcome.TooShort)]
    [InlineData(29, TimerStopOutcome.TooShort)]
    [InlineData(30, TimerStopOutcome.Recorded)]
    [InlineData(24 * 3600, TimerStopOutcome.Recorded)]
    [InlineData(24 * 3600 + 1, TimerStopOutcome.TooLong)]
    public void Parar_decide_pela_duracao_do_servidor(int seconds, TimerStopOutcome expected) =>
        ProjectTimerRules.ByDuration(Start, Start.AddSeconds(seconds)).Should().Be(expected);

    [Fact]
    public void Minutos_arredondam_ao_mais_proximo_e_fim_antes_do_inicio_da_zero()
    {
        ProjectTimerRules.Minutes(Start, Start.AddMinutes(90).AddSeconds(29)).Should().Be(90);
        ProjectTimerRules.Minutes(Start, Start.AddMinutes(90).AddSeconds(30)).Should().Be(91);
        ProjectTimerRules.Minutes(Start, Start.AddMinutes(-5)).Should().Be(0);
    }

    [Fact]
    public void Aberto_ha_mais_de_12_h_avisa_com_as_horas_inteiras()
    {
        ProjectTimerRules.IsStale(Start, Start.AddHours(12)).Should().BeFalse();
        ProjectTimerRules.IsStale(Start, Start.AddHours(12).AddMinutes(1)).Should().BeTrue();
        ProjectTimerRules.OpenHours(Start, Start.AddHours(13).AddMinutes(59)).Should().Be(13);
    }

    [Theory]
    [InlineData("2026-11-23", "2026-11-23")]
    [InlineData("2026-11-28", "2026-11-23")]
    [InlineData("2026-11-29", "2026-11-23")]
    [InlineData("2026-11-30", "2026-11-30")]
    public void Semana_vai_de_segunda_a_domingo(string day, string monday) =>
        ProjectTimerRules.WeekStart(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture))
            .Should().Be(DateOnly.Parse(monday, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void Textos_do_aviso_e_da_pauta()
    {
        ProjectTimerRules.Message(TimerStopOutcome.TooLong).Should().Be(ProjectTimerRules.TooLongMessage);
        ProjectTimerRules.Message(TimerStopOutcome.Recorded).Should().BeNull();
        ProjectTimeTimers.StoppedMessage("PRJ-2026-0001", ProjectTimeTimers.ReasonTerminated).Should().Be("Seu cronômetro em PRJ-2026-0001 foi parado: funcionário desligado.");
        ProjectTimeAgendaSource.OverMessage("K", "Kickoff", "PRJ-2026-0001", 10.5m, 8m).Should().Be("Etapa K Kickoff de PRJ-2026-0001 passou do previsto (10,5 de 8 h).");
        ProjectTimeAgendaSource.PositionMessage("Consultor", 3).Should().StartWith("Cargo Consultor sem custo-hora: 3 lançamentos sem custo");
    }
}
