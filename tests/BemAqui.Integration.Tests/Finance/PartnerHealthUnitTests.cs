using BemAqui.Finance.Application.PartnerHealth;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>INT-15, unidade: o lote que falta depois do prazo (CA 2) e a competência aberta (CA 1).</summary>
public class PartnerHealthUnitTests
{
    // Segunda 02/11/2026 a sexta 13/11/2026, sem o fim de semana.
    private static readonly DateOnly[] Working =
    [
        new(2026, 11, 2), new(2026, 11, 3), new(2026, 11, 4), new(2026, 11, 5), new(2026, 11, 6),
        new(2026, 11, 9), new(2026, 11, 10), new(2026, 11, 11), new(2026, 11, 12), new(2026, 11, 13),
    ];

    private static HashSet<DateOnly> Set(params DateOnly[] days) => days.ToHashSet();

    [Fact]
    public void Dia_com_extrato_e_sem_lote_falta_so_depois_do_prazo()
    {
        var monday = new DateOnly(2026, 11, 9);
        var statement = Set(monday);
        var batches = Set(new DateOnly(2026, 11, 6));
        var first = new DateOnly(2026, 11, 2);

        // Terça e quarta: dentro do prazo de 2 dias úteis.
        PartnerHealthRules.MissingDates(Working, statement, batches, first, new DateOnly(2026, 11, 11), 2).Should().BeEmpty();
        // Quinta: passou do prazo.
        PartnerHealthRules.MissingDates(Working, statement, batches, first, new DateOnly(2026, 11, 12), 2).Should().Equal(monday);
        // Prazo de 3: só na sexta.
        PartnerHealthRules.MissingDates(Working, statement, batches, first, new DateOnly(2026, 11, 12), 3).Should().BeEmpty();
        PartnerHealthRules.MissingDates(Working, statement, batches, first, new DateOnly(2026, 11, 13), 3).Should().Equal(monday);
    }

    [Fact]
    public void Sem_extrato_com_lote_ou_antes_do_primeiro_lote_nao_falta()
    {
        var today = new DateOnly(2026, 11, 13);
        PartnerHealthRules.MissingDates(Working, Set(), Set(), Working[0], today, 2).Should().BeEmpty("dia sem extrato não cobra lote");
        PartnerHealthRules.MissingDates(Working, Set(Working[1]), Set(Working[1]), Working[0], today, 2).Should().BeEmpty("o lote chegou");
        PartnerHealthRules.MissingDates(Working, Set(Working[1]), Set(), Working[3], today, 2).Should().BeEmpty("antes do primeiro lote do aplicativo na conta");
    }

    [Fact]
    public void Prazo_fora_da_faixa_volta_para_a_faixa_e_nulo_e_o_padrao()
    {
        PartnerHealthRules.DeadlineOf(null).Should().Be(2);
        PartnerHealthRules.DeadlineOf(0).Should().Be(1);
        PartnerHealthRules.DeadlineOf(99).Should().Be(10);
        PartnerHealthRules.BusinessDaysSince(Working, new DateOnly(2026, 11, 9), new DateOnly(2026, 11, 13)).Should().Be(4);
        PartnerHealthRules.BusinessDaysSince(Working, null, new DateOnly(2026, 11, 13)).Should().Be(0);
    }

    [Fact]
    public void Competencia_aberta_e_o_mes_seguinte_ao_ultimo_aceito()
    {
        var today = new DateOnly(2026, 12, 6);
        PartnerHealthRules.OpenCompetence([], today).Should().Be(((DateOnly?)null, false));

        var accepted = new List<(DateOnly, PartnerClosingStatus)> { (new DateOnly(2026, 10, 1), PartnerClosingStatus.Accepted) };
        PartnerHealthRules.OpenCompetence(accepted, today).Should().Be(((DateOnly?)new DateOnly(2026, 11, 1), true), "novembro acabou e não chegou");

        accepted.Add((new DateOnly(2026, 11, 1), PartnerClosingStatus.AwaitingAcceptance));
        PartnerHealthRules.OpenCompetence(accepted, today).Should().Be(((DateOnly?)new DateOnly(2026, 11, 1), false), "chegou e aguarda aceite");

        accepted[1] = (new DateOnly(2026, 11, 1), PartnerClosingStatus.Accepted);
        PartnerHealthRules.OpenCompetence(accepted, today).Should().Be(((DateOnly?)new DateOnly(2026, 12, 1), false), "dezembro ainda não acabou");
    }
}
