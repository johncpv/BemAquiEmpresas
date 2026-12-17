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
    public void Passo_de_fora_nunca_vem_marcado()
    {
        var steps = IntegrationCatalog.Steps(IntegrationCatalog.Inter, new Dictionary<string, bool?> { ["bank_request"] = true, ["account"] = true });
        steps.Single(s => s.Code == "bank_request").Done.Should().BeNull("passo de fora é anotação da ITG-03, não estado derivado");
        steps.Single(s => s.Code == "account").Done.Should().BeTrue();
    }
}
