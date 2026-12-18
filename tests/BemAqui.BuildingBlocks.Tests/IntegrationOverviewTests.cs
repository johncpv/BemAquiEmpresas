using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Time;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>ITG-02: ordem dos cartões da Central (parecer de UX), o tom mais grave e a janela de dias úteis do "aviso sem chegar".</summary>
public class IntegrationOverviewTests
{
    private static IntegrationCard Card(string key, IntegrationTone tone, IntegrationCardState state = IntegrationCardState.Ready) =>
        new(key, "settings", key, "/app/x", "x", state, tone, "x", "x", null, null, [], [], []);

    [Fact]
    public void Ordem_critico_alerta_informativo_ok_nao_comecou_e_cadeado_por_ultimo()
    {
        var cards = new[]
        {
            Card(IntegrationCatalog.Events, IntegrationTone.Ok),
            Card(IntegrationCatalog.Channels, IntegrationTone.NotStarted, IntegrationCardState.Locked),
            Card(IntegrationCatalog.Conecta, IntegrationTone.NotStarted),
            Card(IntegrationCatalog.WhatsApp, IntegrationTone.Info),
            Card(IntegrationCatalog.Fiscal, IntegrationTone.Warning),
            Card(IntegrationCatalog.PartnerApps, IntegrationTone.Warning, IntegrationCardState.Failed),
            Card(IntegrationCatalog.Inter, IntegrationTone.Critical),
        };

        IntegrationOverviewRules.Sort(cards).Select(c => c.Key).Should().Equal(
            IntegrationCatalog.Inter, IntegrationCatalog.Fiscal, IntegrationCatalog.PartnerApps, IntegrationCatalog.WhatsApp, IntegrationCatalog.Events,
            IntegrationCatalog.Conecta, IntegrationCatalog.Channels);
    }

    [Fact]
    public void Tom_mais_grave_e_nao_comecou_sem_partes()
    {
        IntegrationOverviewRules.Worst([IntegrationTone.Ok, IntegrationTone.Warning, IntegrationTone.Info]).Should().Be(IntegrationTone.Warning);
        IntegrationOverviewRules.Worst([]).Should().Be(IntegrationTone.NotStarted);
    }

    [Theory]
    [InlineData("2026-12-16", "2026-12-11")] // quarta: segunda, sexta e quinta anteriores → começa na sexta 11
    [InlineData("2026-12-14", "2026-12-09")] // segunda: sexta, quinta e quarta → começa na quarta 09
    [InlineData("2026-12-13", "2026-12-09")] // domingo: o fim de semana não conta
    public void Janela_de_tres_dias_uteis_pula_o_fim_de_semana(string today, string start)
    {
        IntegrationOverviewRules.BusinessWindowStart(DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture), 3)
            .Should().Be(BusinessTime.StartOfDayUtc(DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Passo_de_fora_sem_valor_fica_nulo_e_o_anotado_traz_a_data_e_a_espera()
    {
        var on = new DateOnly(2026, 12, 1);
        var wait = new IntegrationStepWait(5, 30, false, false);
        var steps = IntegrationCatalog.Steps(IntegrationCatalog.Inter, new Dictionary<string, bool?> { ["bank_request"] = true, ["bank_approval"] = false, ["account"] = true },
            new Dictionary<string, DateOnly> { ["bank_request"] = on }, new Dictionary<string, IntegrationStepWait> { ["bank_approval"] = wait });
        steps.Single(s => s.Code == "bank_request").Should().Be(new IntegrationStepState("bank_request", IntegrationStepOrigin.Outside, true, on));
        steps.Single(s => s.Code == "bank_approval").Wait.Should().Be(wait);
        steps.Single(s => s.Code == "bank_files").Done.Should().BeNull("sem valor, o passo de fora não é anotável");
        steps.Single(s => s.Code == "account").Done.Should().BeTrue();
        IntegrationCatalog.Steps(IntegrationCatalog.Fiscal, new Dictionary<string, bool?>()).Single(s => s.Code == "accountant").Done.Should().BeNull();
    }

    /// <summary>ITG-03 CA 3: dias úteis de segunda a sexta (sem feriado) desde o pedido, e os limiares de 15 (cobrar o gerente) e 30 (prazo do Inter vencido).</summary>
    [Theory]
    [InlineData("2026-12-14", "2026-12-21", 5)] // segunda → segunda seguinte
    [InlineData("2026-12-18", "2026-12-21", 1)] // sexta → segunda: o fim de semana não conta
    [InlineData("2026-12-19", "2026-12-20", 0)] // sábado → domingo
    [InlineData("2026-12-16", "2026-12-16", 0)] // o mesmo dia
    [InlineData("2026-12-21", "2026-12-14", 0)] // data futura
    [InlineData("2026-11-02", "2026-12-14", 30)]
    public void Dias_uteis_desde_o_pedido(string from, string to, int days) =>
        IntegrationOverviewRules.BusinessDaysBetween(DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture))
            .Should().Be(days);

    [Theory]
    [InlineData(14, false, false)]
    [InlineData(15, true, false)]
    [InlineData(30, true, false)]
    [InlineData(31, true, true)]
    public void Espera_do_banco_cobra_com_15_e_vence_depois_de_30(int businessDays, bool chase, bool overdue)
    {
        var requested = new DateOnly(2026, 11, 2); // segunda
        var today = requested;
        for (var counted = 0; counted < businessDays;)
        {
            today = today.AddDays(1);
            if (today.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                counted++;
            }
        }

        IntegrationOverviewRules.Wait(requested, today, IntegrationCatalog.InterChaseBusinessDays, IntegrationCatalog.InterApprovalBusinessDays)
            .Should().Be(new IntegrationStepWait(businessDays, 30, chase, overdue));
    }
}
