using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00h, regras puras: o alvo vezes as unidades, o mínimo, a forma do preço lido, o disjuntor de queda, a classificação e a recusa do canal.</summary>
public class PublishedPriceRulesTests
{
    [Theory]
    [InlineData(45.50, 2, 91.00)]
    [InlineData(19.99, 1, 19.99)]
    [InlineData(10.005, 1, 10.01)]
    [InlineData(3.333, 3, 10.00)]
    public void Alvo_e_o_preco_vezes_as_unidades_com_duas_casas(decimal price, int units, decimal expected) =>
        PublishedPriceMath.Target(price, units).Should().Be(expected);

    [Fact]
    public void Minimo_vezes_as_unidades_e_mostrado_arredondado_para_cima()
    {
        PublishedPriceMath.Minimum(40.004m, 2).Should().Be(80.008m);
        PublishedPriceMath.MinimumShown(80.008m).Should().Be(80.01m, "mostrar para baixo faria o mínimo parecer menor do que é");
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("-1", false)]
    [InlineData("10.123", false)]
    [InlineData("20000000", false)]
    [InlineData("0", true)]
    [InlineData("89.90", true)]
    public void Preco_lido_do_canal_so_vale_na_forma(string? price, bool readable) =>
        PublishedPriceMath.IsReadable(price is null ? null : decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(readable);

    [Theory]
    [InlineData(100, 80, 20, false)]
    [InlineData(100, 79.99, 20, true)]
    [InlineData(100, 130, 20, false)]
    [InlineData(0, 10, 20, false)]
    public void Disjuntor_retem_so_a_queda_acima_do_limite(decimal from, decimal to, int limit, bool held) =>
        PriceBreaker.IsDropHeld(from, to, limit).Should().Be(held);

    [Fact]
    public void Classifica_sem_vinculo_sem_preco_sem_minimo_abaixo_e_igual()
    {
        PublishedPriceCalculator.Classify(true, 10m, 5m).Should().Be((PriceLineOutcome.Skipped, PriceSkipReasons.LinkIssue));
        PublishedPriceCalculator.Classify(false, null, 5m).Should().Be((PriceLineOutcome.Skipped, PriceSkipReasons.NoPrice));
        PublishedPriceCalculator.Classify(false, 10m, null).Should().Be((PriceLineOutcome.Skipped, PriceSkipReasons.NoMinimumPrice));
        PublishedPriceCalculator.Classify(false, 9.99m, 10m).Outcome.Should().Be(PriceLineOutcome.BelowMinimum);
        PublishedPriceCalculator.Classify(false, 10m, 10m).Outcome.Should().Be(PriceLineOutcome.Send, "igual ao mínimo passa");
    }

    [Fact]
    public void Recusa_vale_ate_o_alvo_ou_o_anuncio_mudar_e_aprovacao_cobre_so_ate_o_alvo_aprovado()
    {
        var now = DateTimeOffset.UtcNow;
        var state = PublishedState.For(Guid.NewGuid());
        state.PriceCalculated(50m, 10m, 1, now);
        state.PriceReject("price_rule", "Regra do canal.", "h1", now);
        state.PriceStatus.Should().Be(PublishedPriceStatus.RejectedByChannel);
        state.PriceRejectionHolds(50m, "h1", now.AddHours(1)).Should().BeTrue();
        state.PriceRejectionHolds(50m, "h1", now.AddHours(25)).Should().BeFalse("a recusa vale 24 h e depois tenta de novo");
        state.PriceRejectionHolds(51m, "h1", now).Should().BeFalse();
        state.PriceRejectionHolds(50m, "h2", now).Should().BeFalse();

        state.PriceApprove(Guid.NewGuid(), DateTimeOffset.UtcNow, 60m);
        state.PriceApprovalCovers(60m).Should().BeTrue();
        state.PriceApprovalCovers(65m).Should().BeTrue();
        state.PriceApprovalCovers(59.99m).Should().BeFalse("cair além do aprovado pede outra aprovação");
    }

    [Fact]
    public void Tabela_obrigatoria_para_ligar_e_desconectar_desliga_o_preco()
    {
        var account = ChannelAccount.Connect("stk", "S1", "Loja", null, DateTimeOffset.UtcNow).Value;
        account.CanTurnOnPublishPrice().Should().NotBeNull();
        account.SetPriceList(Guid.NewGuid()).Value.Should().BeTrue();
        account.TurnOnPublishPrice(Guid.NewGuid(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
        account.SetPriceList(null).IsFailure.Should().BeTrue("com a chave ligada, a tabela não fica vazia");
        account.SetPriceDropLimit(0, 90).IsFailure.Should().BeTrue("o limite nunca desliga");
        account.SetPriceDropLimit(91, 90).IsFailure.Should().BeTrue();
        account.SetPriceDropLimit(95, 99).IsFailure.Should().BeTrue("o teto nunca passa de 90%, qualquer que seja a configuração");
        account.SetPriceDropLimit(35, 90).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Memoria_vence_24_h_depois_da_ultima_queda_e_so_a_queda_aprovada_recomeca()
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var state = PublishedState.For(Guid.NewGuid());
        state.PricePublishedAs(100m, t0);

        // Revisão A1: preço estável há dias; a primeira queda guarda o publicado substituído, e a segunda é medida contra ele.
        state.PricePublishedAs(81m, t0.AddDays(3));
        state.PriceReference(81m, t0.AddDays(3).AddMinutes(5)).Should().Be(100m, "o 100 substituído não sai da memória");
        state.PricePublishedAs(70m, t0.AddDays(3).AddHours(20));
        state.PriceReference(70m, t0.AddDays(4).AddHours(19)).Should().Be(100m, "a memória vence 24 h depois da última queda, não do maior");
        state.PriceReference(70m, t0.AddDays(4).AddHours(21)).Should().Be(70m);

        state.PricePublishedAs(80m, t0.AddDays(3).AddHours(21));
        (state.PricePeak, state.PricePeakAt).Should().Be((100m, t0.AddDays(3).AddHours(20)), "alta abaixo do maior não renova a hora");
        state.PricePublishedAs(80m, t0.AddDays(3).AddHours(22));
        state.PricePeakAt.Should().Be(t0.AddDays(3).AddHours(20), "publicar o mesmo valor não renova a memória");

        // Revisão M1: aprovar não mexe na memória; só a queda publicada com a aprovação a recomeça.
        state.PriceApprove(Guid.NewGuid(), t0.AddDays(3).AddHours(23), 60m);
        state.PriceReference(null, t0.AddDays(3).AddHours(23)).Should().Be(100m);
        state.PricePublishedAs(60m, t0.AddDays(4), approvedDrop: true);
        state.PriceReference(60m, t0.AddDays(4).AddMinutes(1)).Should().Be(60m);

        var account = ChannelAccount.Connect("stk", "S1", "Loja", null, t0).Value;
        PublishPriceExecutor.ShouldHold(state, account, PriceCauses.Event, 100m, 72m).Should().BeTrue();
        PublishPriceExecutor.CountsForBatch(state, PriceCauses.Event, 100m, 95m).Should().BeTrue();
        PublishPriceExecutor.CountsForBatch(state, PriceCauses.Manual, 100m, 95m).Should().BeTrue("revisão M3: o reenvio pendente que absorve avisos também conta");
        PublishPriceExecutor.CountsForBatch(state, PriceCauses.Event, 100m, 120m).Should().BeFalse("alta não conta para o lote");
        PublishPriceExecutor.CountsForBatch(state, PriceCauses.Repriced, 100m, 95m).Should().BeFalse("a conferência tem o lote dela");
    }
}
