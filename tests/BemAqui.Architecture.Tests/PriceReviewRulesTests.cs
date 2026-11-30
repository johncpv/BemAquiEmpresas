using BemAqui.Pricing.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>PRC-05 CA 7 e 8: o motivo de "Preço a revisar" (o mais grave vence) e quando um item decidido volta para a lista.</summary>
public class PriceReviewRulesTests
{
    private static PriceReviewReason? Reason(decimal? list, decimal? previous, decimal? suggested, decimal? minimum, decimal alert = 5m) =>
        PriceReviewRules.ReasonOf(new PriceReviewInput(list, previous, suggested, minimum, alert));

    [Fact]
    public void Abaixo_do_minimo_vence_os_outros_motivos()
    {
        Reason(list: 100m, previous: 120m, suggested: 200m, minimum: 150m).Should().Be(PriceReviewReason.BelowMinimum);
    }

    [Fact]
    public void Abaixo_do_sugerido_e_margem_abaixo_da_meta()
    {
        Reason(list: 180m, previous: 200m, suggested: 200m, minimum: 150m).Should().Be(PriceReviewReason.BelowTarget);
    }

    [Fact]
    public void Sugerido_que_mudou_alem_do_limite_entra_mesmo_com_o_preco_acima()
    {
        // 200 → 190 = 5% (não passa do limite de 5%); 200 → 189 = 5,5% (passa).
        Reason(list: 250m, previous: 200m, suggested: 190m, minimum: null).Should().BeNull();
        Reason(list: 250m, previous: 200m, suggested: 189m, minimum: null).Should().Be(PriceReviewReason.SuggestedChanged);
    }

    [Fact]
    public void Sem_preco_de_tabela_so_vale_a_mudanca_do_sugerido()
    {
        Reason(list: null, previous: 100m, suggested: 120m, minimum: 200m).Should().Be(PriceReviewReason.SuggestedChanged);
        Reason(list: null, previous: null, suggested: 120m, minimum: 200m).Should().BeNull();
    }

    [Fact]
    public void Preco_no_sugerido_ou_acima_sem_mudanca_nao_pede_revisao()
    {
        Reason(list: 200m, previous: 200m, suggested: 200m, minimum: 150m).Should().BeNull();
        Reason(list: 200m, previous: null, suggested: null, minimum: null).Should().BeNull();
    }

    [Fact]
    public void Manter_preco_vale_ate_o_sugerido_mudar_alem_do_limite_ou_cair_abaixo_do_minimo()
    {
        var kept = new PriceReviewDecision(200m, PriceReviewReason.BelowTarget);
        PriceReviewRules.Reopens(PriceReviewReason.BelowTarget, kept, 204m, 5m).Should().BeFalse();
        PriceReviewRules.Reopens(PriceReviewReason.BelowTarget, kept, 220m, 5m).Should().BeTrue();
        PriceReviewRules.Reopens(PriceReviewReason.BelowMinimum, kept, 201m, 5m).Should().BeTrue();
        PriceReviewRules.Reopens(PriceReviewReason.BelowMinimum, kept with { Reason = PriceReviewReason.BelowMinimum }, 201m, 5m).Should().BeFalse();
        PriceReviewRules.Reopens(PriceReviewReason.SuggestedChanged, null, 201m, 5m).Should().BeTrue();
    }
}
