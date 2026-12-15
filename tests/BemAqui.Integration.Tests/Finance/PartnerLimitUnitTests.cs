using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application.PartnerLimits;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>INT-18, unidade: estatística e p95 (CA 4), sugestão e arredondamento, fronteira inclusiva (CA 15), afrouxar (CA 30), dia de São Paulo (CA 12) e 80% (CA 19).</summary>
public class PartnerLimitUnitTests
{
    private static readonly PartnerLimitValues Limits = new(true, 10, 20_000m, 5_000m);

    [Fact]
    public void P95_media_e_maior_dia_com_poucos_dias_dia_zero_e_dado_atipico()
    {
        PartnerLimitRules.Percentile95([]).Should().Be(0m);
        PartnerLimitRules.Percentile95([7m]).Should().Be(7m, "um dia só: o próprio valor");
        PartnerLimitRules.Percentile95([1m, 2m, 3m]).Should().Be(3m, "com poucos dias, o posto mais próximo é o maior");

        // 20 dias: 19 dias normais (0 a 18 baixas) e um atípico de 500. O p95 é o 19º valor ordenado (posto ⌈0,95 × 20⌉ = 19), não o atípico.
        var days = Enumerable.Range(0, 19).Select(i => (Count: i, Amount: i * 100m)).Append((Count: 500, Amount: 50_000m)).ToList();
        var stats = PartnerLimitRules.Stats(days, [100m, 200m, 300m]);
        stats.Days.Should().Be(20);
        stats.P95Count.Should().Be(18m);
        stats.MaxCount.Should().Be(500);
        stats.AverageCount.Should().Be(Math.Round((171m + 500m) / 20m, 2));
        stats.P95Amount.Should().Be(1_800m);
        stats.P95Single.Should().Be(300m);

        // Dia zero entra na conta: 30 dias com 1 baixa só num dia.
        var quiet = Enumerable.Range(0, 30).Select(i => i == 0 ? (Count: 1, Amount: 50m) : (Count: 0, Amount: 0m)).ToList();
        PartnerLimitRules.Stats(quiet, [50m]).P95Count.Should().Be(0m, "o dia sem baixa conta como zero");
    }

    [Fact]
    public void Sugestao_e_dobro_do_p95_arredondada_para_cima_e_o_inicial_e_o_maior_com_o_padrao()
    {
        var suggestion = PartnerLimitRules.Suggest(new PartnerLimitStats(90, 3m, 9, 4.2m, 1_000m, 3_000m, 2_340.10m, 1_234.56m));
        suggestion.Should().Be(new PartnerLimitSuggestion(9, 4_700m, 2_500m), "quantidade para cima ao inteiro; valores para cima ao múltiplo de R$ 100,00");
        PartnerLimitRules.Suggest(new PartnerLimitStats(30, 0m, 0, 0m, 0m, 0m, 0m, 0m)).Should().Be(new PartnerLimitSuggestion(1, 100m, 100m), "pisos");
        PartnerLimitRules.RoundUp100(4_600m).Should().Be(4_600m);
        PartnerLimitRules.RoundUp100(4_600.01m).Should().Be(4_700m);

        PartnerLimitRules.Initial(Limits, null).Should().Be(Limits, "sem histórico, os padrões do tenant (D8)");
        PartnerLimitRules.Initial(Limits, new PartnerLimitSuggestion(40, 8_000m, 9_000m)).Should().Be(new PartnerLimitValues(true, 40, 20_000m, 9_000m), "o maior, limite a limite (P3)");
        PartnerLimitRules.Initial(Limits, new PartnerLimitSuggestion(4_000, 900_000m, 900_000m)).Should().Be(new PartnerLimitValues(true, 50, 100_000m, 25_000m), "B2: no máximo 5 × o padrão");
    }

    [Fact]
    public void Fronteira_e_inclusiva_e_a_ordem_dos_motivos_e_baixa_contagem_e_valor()
    {
        PartnerLimitRules.Exceeds(Limits, 9, 15_000m, 5_000m).Should().BeNull("10ª baixa e exatamente R$ 20.000,00: passa (limite inclusivo)");
        PartnerLimitRules.Exceeds(Limits, 9, 15_000.02m, 4_999.99m).Should().Be(PartnerOperationReasons.DailyAmount, "um centavo a mais");
        PartnerLimitRules.Exceeds(Limits, 10, 0m, 1m).Should().Be(PartnerOperationReasons.DailyCount);
        PartnerLimitRules.Exceeds(Limits, 10, 20_000m, 5_000.01m).Should().Be(PartnerOperationReasons.SingleAmount, "o valor da própria baixa vem primeiro");
        PartnerLimitRules.Exceeds(Limits with { Enabled = false }, 1_000, 1_000_000m, 1_000_000m).Should().BeNull("teto desligado");
    }

    [Fact]
    public void Afrouxar_e_subir_qualquer_limite_ou_desligar_e_o_resumo_conta_o_antes_e_o_depois()
    {
        PartnerLimitRules.IsLoosening(Limits, Limits with { DailyCount = 9 }).Should().BeFalse("apertar");
        PartnerLimitRules.IsLoosening(Limits, Limits with { DailyCount = 11 }).Should().BeTrue();
        PartnerLimitRules.IsLoosening(Limits, Limits with { SingleAmount = 5_000.01m }).Should().BeTrue();
        PartnerLimitRules.IsLoosening(Limits, Limits with { Enabled = false }).Should().BeTrue("desligar");
        PartnerLimitRules.IsLoosening(Limits with { Enabled = false }, Limits).Should().BeFalse("ligar aperta");

        PartnerLimitRules.ChangeSummary("App X", Limits with { DailyCount = 20 }, Limits with { DailyCount = 50 })
            .Should().Be("Limite de baixa do aplicativo App X: de 20 baixas para 50 baixas por dia.");
        PartnerLimitRules.ChangeSummary("App X", Limits, Limits with { Enabled = false }).Should().Contain("teto desligado");
    }

    [Fact]
    public void Dia_do_teto_e_o_de_Sao_Paulo_e_os_80_por_cento_contam_contagem_ou_valor()
    {
        // 02:59 UTC do dia 8 ainda é 23:59 do dia 7 em São Paulo (UTC−3); 03:01 UTC já é 00:01 do dia 8.
        BusinessTime.Today(new FixedClock(new DateTimeOffset(2026, 12, 8, 2, 59, 0, TimeSpan.Zero))).Should().Be(new DateOnly(2026, 12, 7));
        BusinessTime.Today(new FixedClock(new DateTimeOffset(2026, 12, 8, 3, 1, 0, TimeSpan.Zero))).Should().Be(new DateOnly(2026, 12, 8));

        PartnerLimitRules.IsNear(Limits, 8, 0m).Should().BeTrue("8 de 10 baixas");
        PartnerLimitRules.IsNear(Limits, 1, 16_000m).Should().BeTrue("R$ 16.000,00 de R$ 20.000,00");
        PartnerLimitRules.IsNear(Limits, 7, 15_999.99m).Should().BeFalse();
        PartnerLimitRules.Trend([(new DateOnly(2026, 10, 1), 4m), (new DateOnly(2026, 11, 1), 5m), (new DateOnly(2026, 12, 1), 6m)])
            .Should().Be("Média de 5 baixas por dia nos últimos 3 meses, crescimento de 50%.");
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
