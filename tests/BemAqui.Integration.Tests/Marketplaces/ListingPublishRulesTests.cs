using System.Text.RegularExpressions;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-06d: regras de publicar sem banco — quanto sobra, prévia vencida, máquina de estados da publicação e o link em texto (achado B5 da 06c).</summary>
public class ListingPublishRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static ListingDraft Ready()
    {
        var draft = ListingDraft.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, "Mesa", 5, "Mesa.", 12, "MESA-06", null, Now);
        draft.ApplyIssues(0, true, Now).Should().BeTrue();
        draft.Status.Should().Be(ListingDraftStatus.Ready);
        return draft;
    }

    [Fact]
    public void Quanto_sobra_e_estimativa_e_some_sem_custo_ou_sem_tarifa()
    {
        ListingPublishRules.Leftover(150m, 18m, 40m, 10.5m).Should().Be(81.5m);
        ListingPublishRules.Leftover(150m, null, 40m, null).Should().BeNull();
        ListingPublishRules.Leftover(150m, 18m, null, null).Should().BeNull();
        ListingPublishRules.Tax(150m, 7m).Should().Be(10.5m);
        ListingPublishRules.IsFeeReadable(151m, 150m).Should().BeFalse("tarifa acima do preço é resposta fora da forma");
        ListingPublishRules.IsFeeReadable(-1m, 150m).Should().BeFalse();
    }

    [Fact]
    public void Execucao_pior_que_a_previa_para()
    {
        ListingPublishRules.WorseThanPreview(150m, 10, 150m, 10).Should().BeNull();
        ListingPublishRules.WorseThanPreview(149m, 10, 150m, 10).Should().NotBeNull();
        ListingPublishRules.WorseThanPreview(150m, 9, 150m, 10).Should().NotBeNull();
        ListingPublishRules.PreviewVersion(1, 150m, 100m, 10, Now, "a").Should().NotBe(ListingPublishRules.PreviewVersion(1, 150m, 100m, 9, Now, "a"));
    }

    [Fact]
    public void Criacao_enviada_nunca_volta_a_Pronta_sozinha_e_tentar_de_novo_procura_antes()
    {
        var draft = Ready();
        draft.StartPublish(Guid.NewGuid(), "v", 150m, 10, Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
        draft.MarkCreateSent("h", Now);
        draft.MarkChecking(Now).IsSuccess.Should().BeTrue();
        draft.Status.Should().Be(ListingDraftStatus.Checking);
        draft.MarkFailed("sem achar", Now);
        draft.Status.Should().Be(ListingDraftStatus.Failed);
        draft.RetryPublish(Guid.NewGuid(), Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
        (draft.Status, draft.PublishSearchFirst, draft.CreateSentAt).Should().Be((ListingDraftStatus.Publishing, true, (DateTimeOffset?)null));
    }

    [Theory]
    [InlineData("Veja loja.xyz agora", true)]
    [InlineData("Compre em minhaloja.store", true)]
    [InlineData("site[.]com", true)]
    [InlineData("site (ponto) com", true)]
    [InlineData("site[dot]com.br", true)]
    [InlineData("https://x.io/a", true)]
    [InlineData("Mesa 1.5 m de madeira", false)]
    [InlineData("Seis lugares. Madeira maciça", false)]
    public void Link_em_texto_pega_qualquer_dominio_e_forma_ofuscada(string text, bool link)
    {
        Regex.IsMatch(text, ChannelLinks.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1)).Should().Be(link);
        (ChannelText.Clean(text, 200) != text.Trim()).Should().Be(link);
    }

    [Fact]
    public void Tentar_de_novo_conta_a_espera_da_tentativa_nova_e_mantem_o_desde_da_procura()
    {
        // M2: a primeira tentativa esperou as fotos até o teto e falhou; "Tentar de novo" ganha a espera inteira, e a procura continua desde o início do ciclo.
        var draft = Ready();
        draft.StartPublish(Guid.NewGuid(), "v", 150m, 9, null, Now).IsSuccess.Should().BeTrue();
        ListingPublishRules.AttemptWaited(draft.PublishAttemptAt, draft.PublishStartedAt, Now.AddMinutes(31), ListingPublishRules.PicturesWait).Should().BeTrue();
        draft.MarkFailed("As fotos não chegaram.", Now.AddMinutes(31)).IsSuccess.Should().BeTrue();
        var retry = Now.AddMinutes(40);
        draft.RetryPublish(Guid.NewGuid(), null, retry).IsSuccess.Should().BeTrue();
        (draft.PublishStartedAt, draft.PublishAttemptAt).Should().Be((Now, retry));
        ListingPublishRules.AttemptWaited(draft.PublishAttemptAt, draft.PublishStartedAt, retry.AddMinutes(5), ListingPublishRules.PicturesWait).Should().BeFalse();
        ListingPublishRules.AttemptWaited(null, null, retry, ListingPublishRules.PicturesWait).Should().BeFalse("sem marco, nada venceu");

        // M1 e B2: "Publicando" parado volta pela conferência diária depois de 2 h; o "em dobro" desiste depois de 3 dias.
        ListingPublishRules.AttemptWaited(retry, Now, retry.AddHours(3), ListingPublishRules.StuckPublishing).Should().BeTrue();
        ListingPublishRules.AttemptWaited(retry, Now, retry.AddDays(2), ListingPublishRules.DuplicateCeiling).Should().BeFalse();
        ListingPublishRules.AttemptWaited(retry, Now, retry.AddDays(4), ListingPublishRules.DuplicateCeiling).Should().BeTrue();
        draft.StopPublish("parou", retry).IsSuccess.Should().BeTrue();
        draft.PublishAttemptAt.Should().BeNull();
    }

    [Fact]
    public void Anuncio_adotado_grava_o_que_o_canal_mostra_e_nao_fica_em_dia_com_valor_que_o_canal_nao_tem()
    {
        // M3: achado a 90 (abaixo do mínimo 100) com 50 unidades (o disponível é 9): o alvo é o plano, o publicado é o do canal, e nada fica "Em dia".
        var state = PublishedState.For(Guid.NewGuid());
        BemAqui.Marketplaces.Application.Listings.ListingPublishAdopter.ApplyPublished(state, 90m, 50m, 150m, 100m, 9, Now);
        (state.StockTarget, state.StockPublished, state.StockStatus).Should().Be((9m, 50m, PublishedStockStatus.Pending));
        (state.PriceTarget, state.PricePublished, state.PriceMinimum, state.PriceStatus).Should().Be((150m, 90m, 100m, PublishedPriceStatus.Pending));

        // O que o canal mostra é o alvo: "Em dia". Valor fora da forma não conta como publicado; sem mínimo, o preço fica fora do envio.
        var same = PublishedState.For(Guid.NewGuid());
        BemAqui.Marketplaces.Application.Listings.ListingPublishAdopter.ApplyPublished(same, 150m, 9m, 150m, 100m, 9, Now);
        (same.StockStatus, same.PriceStatus).Should().Be((PublishedStockStatus.InSync, PublishedPriceStatus.InSync));
        var odd = PublishedState.For(Guid.NewGuid());
        BemAqui.Marketplaces.Application.Listings.ListingPublishAdopter.ApplyPublished(odd, 150.123m, 9.5m, 150m, null, 9, Now);
        (odd.StockPublished, odd.StockStatus, odd.PricePublished, odd.PriceStatus).Should().Be(((decimal?)null, PublishedStockStatus.Pending, (decimal?)null, PublishedPriceStatus.Skipped));
    }
}
