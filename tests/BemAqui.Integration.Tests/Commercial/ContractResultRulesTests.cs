using BemAqui.Commercial.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>EXE-07: o cálculo único do resultado do contrato (sem banco): somas por origem, título repetido, previsto e cancelado, recebido antes, vencido e margens.</summary>
public class ContractResultRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);

    private static ResultTitle T(bool subscription, ResultTitleState state, decimal amount, decimal paid, DateOnly? due = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), subscription, state, due, amount, paid);

    [Fact]
    public void Soma_por_origem_fecha_no_total_sem_previsto_nem_cancelado_na_faturada()
    {
        var shared = Guid.NewGuid();
        var figures = ContractResultCalculator.Compute(10_000m, 1_500m,
        [
            T(false, ResultTitleState.Issued, 4_000m, 4_000m, Today.AddDays(-30), shared),
            T(false, ResultTitleState.Issued, 3_000m, 1_000m, Today.AddDays(-1)),
            T(false, ResultTitleState.Planned, 1_500m, 0m),
            T(false, ResultTitleState.Cancelled, 2_000m, 0m, Today.AddDays(-60)),
            T(true, ResultTitleState.Issued, 500m, 0m, Today),
            T(true, ResultTitleState.Cancelled, 500m, 0m, Today.AddDays(-10)),
            T(true, ResultTitleState.Issued, 4_000m, 4_000m, Today.AddDays(-30), shared),
        ], Today, null);

        // Marcos: o recebido antes da implantação conta como faturado e recebido; vencido só o saldo emitido com vencimento antes de hoje.
        figures.Milestones.Should().Be(new ResultRevenue(10_000m, 8_500m, 6_500m, 2_000m, 2_000m));
        // Assinatura: o título repetido sai (conta como marco); o que vence hoje ainda não está vencido.
        figures.Subscriptions.Should().Be(new ResultRevenue(500m, 500m, 0m, 500m, 0m));
        figures.Total.Should().Be(new ResultRevenue(10_500m, 9_000m, 6_500m, 2_500m, 2_000m));
        figures.Margin.Should().BeNull("sem a permissão de ver custo não há margem");
    }

    [Fact]
    public void Margem_prevista_e_atual_sobre_a_contratada()
    {
        var m = ContractResultCalculator.Margin(100_000m, new ResultCost(60_000m, 50_000m, 70_000m, false));
        m.Should().Be(new ResultMargin(40_000m, 40m, 30_000m, 30m, -10m));

        // Sem orçamento de custo: a prevista é desconhecida (nunca 100%), o desvio também.
        var noBudget = ContractResultCalculator.Margin(100_000m, new ResultCost(0m, 10_000m, 10_000m, true));
        noBudget.Should().Be(new ResultMargin(null, null, 90_000m, 90m, null));

        // Contrato só de assinatura: custo 0, atual = contratada; contratada 0 → % nulo.
        ContractResultCalculator.Margin(3_000m, ResultCost.None).Should().Be(new ResultMargin(3_000m, 100m, 3_000m, 100m, 0m));
        ContractResultCalculator.Margin(0m, ResultCost.None).Should().Be(new ResultMargin(0m, null, 0m, null, null));
    }
}
