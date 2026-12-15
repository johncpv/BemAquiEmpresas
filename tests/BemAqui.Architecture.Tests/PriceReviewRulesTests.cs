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

    /// <summary>M1: aberta por "sugerido mudou", compara com o sugerido da abertura e só resolve quando a tabela alcança o sugerido.</summary>
    [Fact]
    public void Revisao_aberta_por_sugerido_mudou_compara_com_o_da_abertura()
    {
        // Recalculado de novo sem mudança (anterior = atual = 300): continua aberta, porque abriu com 200.
        var again = new PriceReviewInput(ListPrice: 400m, PreviousSuggestedPrice: 300m, SuggestedPrice: 300m, MinimumPrice: 200m, CostAlertPct: 5m);
        PriceReviewRules.ReasonOf(again).Should().BeNull("sem o sugerido da abertura, a revisão fecharia sozinha");
        PriceReviewRules.ReasonOfOpen(again, openingSuggested: 200m).Should().Be(PriceReviewReason.SuggestedChanged);
        // A tabela alcançou o sugerido (305 está a menos de 5% de 300): resolve.
        PriceReviewRules.ReasonOfOpen(again with { ListPrice = 305m }, 200m).Should().BeNull();
        // O sugerido voltou para perto do da abertura: resolve.
        PriceReviewRules.ReasonOfOpen(again with { SuggestedPrice = 204m }, 200m).Should().BeNull();
        // Abaixo do mínimo ou do sugerido continua valendo primeiro.
        PriceReviewRules.ReasonOfOpen(again with { ListPrice = 250m }, 200m).Should().Be(PriceReviewReason.BelowTarget);
    }

    /// <summary>M5: só o <c>PriceReviewService</c> injeta (ou pede ao contêiner) o contrato que grava preço na tabela padrão.</summary>
    [Fact]
    public void So_o_PriceReviewService_injeta_IItemListPrices()
    {
        var src = Path.Combine(Solution.RootDirectory, "src");
        var pattern = new System.Text.RegularExpressions.Regex(@"\bIItemListPrices\s+[a-z_]\w*|Service<IItemListPrices>");
        Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => pattern.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .Should().BeEquivalentTo(["PriceReviewService.cs"]);
        typeof(BemAqui.Pricing.Application.PriceRecalcProcessor).GetConstructors().Single().GetParameters().Select(p => p.ParameterType.Name)
            .Should().Contain("IItemListPriceReader").And.NotContain("IItemListPrices");
    }

    /// <summary>M2: a varredura da fila está registrada como recorrente (a cada 10 min).</summary>
    [Fact]
    public void Varredura_da_fila_do_recalculo_esta_registrada()
    {
        BemAqui.Pricing.Application.PriceRecalcSweepRecurringJob.Cron.Should().Be("*/10 * * * *");
        File.ReadAllText(Path.Combine(Solution.RootDirectory, "src", "Host", "BemAqui.Host", "RecurringJobsRegistrar.cs"))
            .Should().Contain("PriceRecalcSweepRecurringJob.Id").And.Contain("PriceRecalcSweepRecurringJob.Cron");
    }
}
