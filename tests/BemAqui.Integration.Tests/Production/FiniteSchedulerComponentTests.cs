using BemAqui.Production.Application;
using BemAqui.Production.Contracts;
using BemAqui.Production.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Production;

/// <summary>
/// CFG-05b sem banco (ADR 0061 §3): a OS de origem só começa no dia seguinte ao fim previsto das OS dos conjuntos; conjunto sem etapa deixa a origem
/// sem previsão com o motivo; e as regras da quantidade (sugerida, limite de 20%, complemento e parte do custo ainda não baixada).
/// </summary>
public class FiniteSchedulerComponentTests
{
    private static readonly Weekday[] MonToFri = [Weekday.Monday, Weekday.Tuesday, Weekday.Wednesday, Weekday.Thursday, Weekday.Friday];
    private static readonly DateOnly Today = new(2026, 10, 30);
    private static readonly Guid Cut = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid Assembly = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private static ScheduleCenterInput Center(Guid id, string name, decimal hours) =>
        new(id, name, CapacityCalculator.Days(true, new DateOnly(2026, 1, 1), hours, MonToFri, new Dictionary<DateOnly, decimal>(), Today,
            Today.AddDays(FiniteScheduler.HorizonDays - 1)));

    private static ScheduleStepInput Step(string name, Guid center, decimal hours, int sequence) =>
        new(Guid.NewGuid(), sequence, name, center, hours, 0m, ProductionStepStatus.Ready);

    private static ScheduleInput Input(ScheduleProjectInput project, params ScheduleOrderInput[] orders) =>
        new(Today, [project], orders, [Center(Cut, "Corte", 8m), Center(Assembly, "Montagem", 8m)]);

    [Fact]
    public void Origem_comeca_depois_do_fim_dos_conjuntos()
    {
        var project = new ScheduleProjectInput(Guid.NewGuid(), "PRJ-1", new DateOnly(2026, 12, 1), new DateOnly(2026, 1, 10));
        var origin = new ScheduleOrderInput(Guid.NewGuid(), "OS-1", project.ProjectId, 1, [Step("Montagem", Assembly, 8m, 1)]);
        var cabin = new ScheduleOrderInput(Guid.NewGuid(), "OS-2", project.ProjectId, 1, [Step("Corte", Cut, 16m, 1)], origin.OrderId, 1);

        // Sem a precedência, a montagem (outro centro) começaria hoje; com ela, só depois dos dois dias de corte da cabine (sexta e segunda).
        var result = FiniteScheduler.Run(Input(project, origin, cabin));

        var byOrder = result.Orders.ToDictionary(o => o.OrderId);
        byOrder[cabin.OrderId].End.Should().Be(new DateOnly(2026, 11, 2));
        byOrder[origin.OrderId].Start.Should().Be(new DateOnly(2026, 11, 3));
        byOrder[origin.OrderId].NoForecastReason.Should().BeNull();
    }

    [Fact]
    public void Conjunto_sem_etapa_deixa_a_origem_sem_previsao()
    {
        var project = new ScheduleProjectInput(Guid.NewGuid(), "PRJ-2", new DateOnly(2026, 12, 1), new DateOnly(2026, 1, 10));
        var origin = new ScheduleOrderInput(Guid.NewGuid(), "OS-10", project.ProjectId, 1, [Step("Montagem", Assembly, 8m, 1)]);
        var door = new ScheduleOrderInput(Guid.NewGuid(), "OS-11", project.ProjectId, 1, [], origin.OrderId, 1);

        var result = FiniteScheduler.Run(Input(project, origin, door));

        var planned = result.Orders.Single(o => o.OrderId == origin.OrderId);
        planned.Start.Should().BeNull();
        planned.NoForecastReason.Should().Be(FiniteScheduler.WaitsComponent("OS-11"));
    }

    [Fact]
    public void Sem_conjunto_o_plano_e_o_de_antes()
    {
        var project = new ScheduleProjectInput(Guid.NewGuid(), "PRJ-3", new DateOnly(2026, 12, 1), new DateOnly(2026, 1, 10));
        var order = new ScheduleOrderInput(Guid.NewGuid(), "OS-20", project.ProjectId, 1, [Step("Montagem", Assembly, 8m, 1)]);

        FiniteScheduler.Run(Input(project, order)).Orders.Single().Start.Should().Be(Today);
    }

    [Theory]
    [InlineData(10, 2, 3, 5)]
    [InlineData(10, 0, 20, 0)]
    [InlineData(4, -1, -1, 4)]
    public void Falta_e_necessidade_menos_coberto_e_disponivel(decimal required, decimal covered, decimal available, decimal expected) =>
        ComponentOrderRules.Shortage(required, covered, available).Should().Be(expected);

    [Fact]
    public void Sugerida_desconta_as_OS_abertas_e_o_limite_e_a_necessidade_mais_20_por_cento()
    {
        ComponentOrderRules.Suggested(5m, 2m).Should().Be(3m);
        ComponentOrderRules.Suggested(2m, 5m).Should().Be(0m);
        ComponentOrderRules.MaxQuantity(10m, 0m).Should().Be(12m);
        ComponentOrderRules.MaxQuantity(10m, 10m).Should().Be(2m, "o complemento só completa até a necessidade mais 20%");
        ComponentOrderRules.MaxQuantity(10m, 15m).Should().Be(0m);
        ComponentOrderRules.TooMuch(0m, "UN").Should().Contain("já cobrem");
        ComponentOrderRules.TooMuch(12m, "UN").Should().Be("Informe até 12 UN (a necessidade da OS mais 20%).");
    }

    [Fact]
    public void Complemento_numera_depois_da_maior_geracao_e_parte_pendente_fica_entre_0_e_1()
    {
        ComponentOrderRules.NextSeq([]).Should().Be(1);
        ComponentOrderRules.NextSeq([1, 3, 2]).Should().Be(4);
        ComponentOrderRules.PendingShare(4m, 1m).Should().Be(0.75m);
        ComponentOrderRules.PendingShare(4m, 6m).Should().Be(0m);
        ComponentOrderRules.PendingShare(0m, 0m).Should().Be(0m);
        ComponentOrderRules.ParentLabel("OS-2026-0001").Should().Be("Conjunto da OS-2026-0001");
    }
}
