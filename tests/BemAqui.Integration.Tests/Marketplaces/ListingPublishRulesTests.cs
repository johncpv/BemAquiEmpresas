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
}
