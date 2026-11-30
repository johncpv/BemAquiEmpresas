using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// REC-01f, regras sem banco (função única <see cref="RecurringRevenue"/>, também da EXE-07): MRR por competência com reajuste e troca de plano, carência
/// ("a começar"), suspensão e retomada, cancelamento no aviso prévio, composição que sempre fecha e churn por valor sobre o MRR do início do mês.
/// </summary>
public class RecurringRevenueTests
{
    private static DateOnly D(int y, int m, int d = 1) => new(y, m, d);

    private static RevenueSubscription Sub(decimal amount, DateOnly started, SubscriptionStatus status = SubscriptionStatus.Active, int freeMonths = 0, DateOnly? last = null,
        IReadOnlyList<SubscriptionPriceStep>? steps = null, IReadOnlyList<RevenuePause>? pauses = null, string plan = "Suporte") =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), plan, amount, status, started, freeMonths, last, steps ?? [], pauses ?? []);

    [Fact]
    public void Mrr_usa_a_mensalidade_da_competencia_com_reajuste_e_troca()
    {
        var s = Sub(500m, D(2026, 1, 15), steps: [new(D(2026, 6), 530m), new(D(2026, 9), 400m, "Básico")]);
        RecurringRevenue.AmountIn(s, D(2025, 12)).Should().Be(0m, "antes do início");
        RecurringRevenue.AmountIn(s, D(2026, 1)).Should().Be(500m, "o mês do início conta cheio no MRR");
        RecurringRevenue.AmountIn(s, D(2026, 6)).Should().Be(530m);
        RecurringRevenue.AmountIn(s, D(2026, 9)).Should().Be(400m);
        s.PlanNameFor(D(2026, 8)).Should().Be("Suporte");
        s.PlanNameFor(D(2026, 9)).Should().Be("Básico");
        RecurringRevenue.MovementOf(s, D(2026, 6)).Should().Be((RevenueMovement.Expansion, 30m));
        RecurringRevenue.MovementOf(s, D(2026, 9)).Should().Be((RevenueMovement.Contraction, 130m));
        RecurringRevenue.MovementOf(s, D(2026, 1)).Should().Be((RevenueMovement.New, 500m));
    }

    [Fact]
    public void Carencia_fica_a_comecar_e_entra_como_novo_no_fim()
    {
        var s = Sub(300m, D(2026, 3, 10), freeMonths: 2);
        s.RevenueStart.Should().Be(D(2026, 5));
        RecurringRevenue.AmountIn(s, D(2026, 4)).Should().Be(0m);
        RecurringRevenue.MovementOf(s, D(2026, 5)).Should().Be((RevenueMovement.New, 300m));
        RecurringRevenueService.SituationOf(s, D(2026, 4, 20)).Should().Be(RevenueSituation.Grace);
        RecurringRevenueService.SituationOf(Sub(300m, D(2026, 3, 10)) with { Status = SubscriptionStatus.Scheduled, StartedOn = null }, D(2026, 4, 20))
            .Should().Be(RevenueSituation.Scheduled);
    }

    [Fact]
    public void Suspensao_sai_do_mrr_e_a_retomada_volta_como_reativacao()
    {
        // Vencimento dia 10: suspensa em 20/04 (abril já venceu) para de ter receita em maio; retomada em 05/07 (antes do dia 10) volta em julho.
        var pauses = RecurringRevenue.Pauses([(D(2026, 4, 20), true), (D(2026, 7, 5), false)], 10);
        pauses.Should().ContainSingle().Which.Should().Be(new RevenuePause(D(2026, 5), D(2026, 7)));
        var s = Sub(200m, D(2026, 1, 1), pauses: pauses);
        RecurringRevenue.AmountIn(s, D(2026, 4)).Should().Be(200m);
        RecurringRevenue.MovementOf(s, D(2026, 5)).Should().Be((RevenueMovement.Paused, 200m));
        RecurringRevenue.AmountIn(s, D(2026, 6)).Should().Be(0m);
        RecurringRevenue.MovementOf(s, D(2026, 7)).Should().Be((RevenueMovement.Reactivation, 200m));

        // Suspensa e depois cancelada, sem retomada: a perda é churn no mês em que a receita parou.
        var lost = Sub(200m, D(2026, 1, 1), SubscriptionStatus.Cancelled, last: D(2026, 8), pauses: RecurringRevenue.Pauses([(D(2026, 4, 20), true)], 10));
        RecurringRevenue.MovementOf(lost, D(2026, 5)).Should().Be((RevenueMovement.Churn, 200m));
    }

    [Fact]
    public void Cancelada_no_aviso_previo_tem_receita_ate_a_ultima_competencia_e_depois_vira_churn()
    {
        var s = Sub(450m, D(2026, 1, 5), SubscriptionStatus.Cancelled, last: D(2026, 11));
        RecurringRevenue.AmountIn(s, D(2026, 11)).Should().Be(450m);
        RecurringRevenue.MovementOf(s, D(2026, 12)).Should().Be((RevenueMovement.Churn, 450m));
        RecurringRevenueService.SituationOf(s, D(2026, 11, 20)).Should().Be(RevenueSituation.Cancelling);
        RecurringRevenueService.SituationOf(s, D(2026, 12, 2)).Should().Be(RevenueSituation.Cancelled);
        RecurringRevenueService.NextCompetence(s, D(2026, 11, 20)).Should().BeNull();
    }

    [Fact]
    public void Composicao_sempre_fecha_e_churn_e_por_valor_sobre_o_inicio_do_mes()
    {
        List<RevenueSubscription> all =
        [
            Sub(1_000m, D(2026, 1, 3)),
            Sub(500m, D(2026, 1, 3), SubscriptionStatus.Cancelled, last: D(2026, 4)),
            Sub(250m, D(2026, 5, 2)),
            Sub(300m, D(2026, 1, 3), steps: [new(D(2026, 5), 360m)]),
            Sub(100m, D(2026, 1, 3), pauses: [new RevenuePause(D(2026, 5), null)]) with { Status = SubscriptionStatus.Suspended },
            Sub(800m, D(2026, 2, 3), SubscriptionStatus.Scheduled) with { StartedOn = null },
        ];
        var may = RecurringRevenue.Month(all, D(2026, 5, 20));
        may.PreviousMrr.Should().Be(1_900m);
        may.Mrr.Should().Be(1_610m);
        may.New.Should().Be(250m);
        may.NewCount.Should().Be(1);
        may.Expansion.Should().Be(60m);
        may.Churn.Should().Be(500m);
        may.ChurnCount.Should().Be(1);
        may.Paused.Should().Be(100m);
        may.ChurnPct.Should().Be(26.32m);
        (may.PreviousMrr + may.NetNew).Should().Be(may.Mrr, "a composição fecha");
        may.ActiveCount.Should().Be(3);

        var series = RecurringRevenue.Series(all, D(2026, 5), 12);
        series.Should().HaveCount(12);
        series[0].Competence.Should().Be(D(2025, 6));
        series[^1].Should().Be(may);
        series.All(m => m.PreviousMrr + m.NetNew == m.Mrr).Should().BeTrue();
        RecurringRevenue.Month([], D(2026, 5)).ChurnPct.Should().BeNull("sem MRR no início, sem churn %");
    }

    [Fact]
    public void Suspensao_e_retomada_no_mesmo_periodo_sem_competencia_perdida_nao_gera_pausa() =>
        RecurringRevenue.Pauses([(D(2026, 4, 2), true), (D(2026, 4, 5), false)], 10).Should().BeEmpty();
}
