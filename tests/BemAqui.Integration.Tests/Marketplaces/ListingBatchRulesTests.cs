using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Regras puras do lote de publicação (MKT-06g): tetos, prévia agrupada, abas, "Sugerida: confira" e a retenção de quem pede e aprova.</summary>
public class ListingBatchRulesTests
{
    [Theory]
    [InlineData(37, 50, 200, 0, 37, 0, false)]
    [InlineData(62, 50, 200, 0, 50, 12, false)]
    [InlineData(62, 50, 200, 180, 20, 42, true)]
    [InlineData(10, 50, 200, 200, 0, 10, true)]
    [InlineData(0, 50, 200, 0, 0, 0, false)]
    public void Tetos_por_envio_e_por_dia(int ready, int perSend, int perDay, int sent, int now, int later, bool dayCap)
    {
        ListingBatchRules.Split(ready, perSend, perDay, sent).Should().Be(new ListingBatchSplit(now, later, dayCap, now));
        ListingBatchRules.Split(Enumerable.Repeat(1, ready).ToList(), perSend, perDay, sent, out _).Should().Be(new ListingBatchSplit(now, later, dayCap, now));
    }

    [Fact]
    public void Ficha_de_grade_um_anuncio_por_variacao_pesa_as_variacoes_no_teto()
    {
        // Revisão M2: a família de 3 variações conta 3 anúncios; a ficha que não cabe fica inteira para o próximo envio (nunca pela metade).
        ListingBatchRules.Weight(true, VariationShape.ListingPerVariation, 3).Should().Be(3);
        ListingBatchRules.Weight(true, VariationShape.InListing, 3).Should().Be(1);
        ListingBatchRules.Weight(false, null, 0).Should().Be(1);
        ListingBatchRules.Split([1, 3, 1], 4, 200, 0, out var chosen).Should().Be(new ListingBatchSplit(2, 1, false, 4));
        chosen.Should().Equal(true, true, false);
        ListingBatchRules.Split([3], 2, 2, 0, out chosen).Should().Be(new ListingBatchSplit(0, 1, false, 0));
        ListingBatchRules.Split([1, 3], 50, 3, 1, out chosen).Should().Be(new ListingBatchSplit(1, 1, true, 1));
        chosen.Should().Equal(true, false);
    }

    [Fact]
    public void Botao_diz_quantos_vao_agora_e_quantos_ficam()
    {
        ListingBatchRules.ButtonLabel(new ListingBatchSplit(37, 0, false)).Should().Be("Publicar 37 prontos");
        ListingBatchRules.ButtonLabel(new ListingBatchSplit(50, 12, true)).Should().Be("Publicar 50 agora; 12 ficam para amanhã");
        ListingBatchRules.ButtonLabel(new ListingBatchSplit(50, 1, false)).Should().Be("Publicar 50 agora; 1 fica para o próximo envio");
        ListingBatchRules.ButtonLabel(new ListingBatchSplit(0, 5, true)).Should().Be("Teto do dia atingido: publique amanhã");
    }

    [Fact]
    public void Previa_agrupada_so_mostra_quanto_sobra_para_quem_ve_custo()
    {
        var rows = new List<(decimal, decimal?, int)> { (80m, 25m, 10), (88.6m, 8m, 2), (84.3m, null, 0) };
        var summary = ListingBatchRules.Summarize(rows, canSeeCost: true);
        summary.Should().Be(new ListingBatchSummary(3, 84.30m, 1, 12));
        ListingBatchRules.SummaryText(summary).Should().Be("3 anúncios · preço médio R$ 84,30 · 1 com quanto sobra abaixo de 10% · 12 unidades no canal");
        ListingBatchRules.Summarize(rows, canSeeCost: false).LowLeftover.Should().BeNull();
        ListingBatchRules.SummaryText(ListingBatchRules.Summarize(rows, false)).Should().NotContain("sobra");
    }

    [Fact]
    public void Versao_da_previa_muda_com_qualquer_ficha()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var v1 = ListingBatchRules.PreviewVersion([(a, "x"), (b, "y")]);
        ListingBatchRules.PreviewVersion([(b, "y"), (a, "x")]).Should().Be(v1, "a ordem não importa");
        ListingBatchRules.PreviewVersion([(a, "x"), (b, "z")]).Should().NotBe(v1);
        ListingBatchRules.PreviewVersion([(a, "x")]).Should().NotBe(v1);
    }

    [Fact]
    public void Sugerida_nao_fica_pronta_ate_aceitar_ou_trocar()
    {
        var draft = ListingDraft.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "gold", "Mesa", null, null, null, "M-1", null, DateTimeOffset.UtcNow);
        draft.SuggestCategory("MLB123", DateTimeOffset.UtcNow).Should().BeTrue();
        draft.CategorySuggested.Should().BeTrue();
        ListingBatchRules.Issues(draft.CategorySuggested).Should().ContainSingle().Which.Code.Should().Be(ListingBatchRules.SuggestedCode);
        draft.ComputedStatus(ListingBatchRules.Issues(draft.CategorySuggested).Count).Should().Be(ListingDraftStatus.Draft);
        ListingBatchRules.Tab(ListingDraftStatus.Draft, 1, true).Should().Be(ListingBatchTab.CategoryCheck);

        // Nunca troca a categoria que alguém escolheu.
        draft.SuggestCategory("MLB999", DateTimeOffset.UtcNow).Should().BeFalse();
        draft.CategoryId.Should().Be("MLB123");

        // Escolher a mesma é conferir; aceitar em lote também.
        draft.SetCategory("MLB123", DateTimeOffset.UtcNow).Value.Should().BeTrue();
        draft.CategorySuggested.Should().BeFalse();
        ListingBatchRules.Issues(draft.CategorySuggested).Should().BeEmpty();
        draft.AcceptSuggestedCategory(DateTimeOffset.UtcNow).Should().BeFalse("não há mais sugestão");
    }

    [Fact]
    public void Abas_da_grade()
    {
        ListingBatchRules.Tab(ListingDraftStatus.Ready, 0, false).Should().Be(ListingBatchTab.Ready);
        ListingBatchRules.Tab(ListingDraftStatus.Draft, 2, false).Should().Be(ListingBatchTab.Pending);
        ListingBatchRules.Tab(ListingDraftStatus.UnderReview, 0, false).Should().Be(ListingBatchTab.Published);
        ListingBatchRules.Tab(ListingDraftStatus.Rejected, 0, false).Should().Be(ListingBatchTab.Failed);
        ListingBatchRules.Tab(ListingDraftStatus.Publishing, 0, false).Should().Be(ListingBatchTab.Sending);
        ListingBatchRules.ResultText(34, 2, 1, 0).Should().Be("34 publicados · 2 em revisão no canal · 1 reprovado");
    }

    [Fact]
    public void Quem_pede_nao_aprova_o_proprio_lote_e_o_retido_expira()
    {
        var at = DateTimeOffset.UtcNow;
        var me = Guid.NewGuid();
        var send = ListingBatchSend.Create(Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()], true, "{}", "v", me, at);
        send.Decide(true, me, at).Error!.Code.Should().Be(ListingStatusRequest.SelfApprovalCode);
        send.State.Should().Be(ListingStatusRequestState.Held);
        send.Decide(false, me, at).IsSuccess.Should().BeTrue("descartar vale para qualquer um com a ação");

        var old = ListingBatchSend.Create(Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()], true, "{}", "v", me, at);
        old.Decide(true, Guid.NewGuid(), at + ListingStatusRequest.ExpiresAfter + TimeSpan.FromMinutes(1)).Error!.Code.Should().Be(ListingStatusRequest.ExpiredCode);
        old.State.Should().Be(ListingStatusRequestState.Expired);
    }

    [Fact]
    public void Tetos_da_conta_tem_limite_de_configuracao()
    {
        var account = ChannelAccount.Connect("pub", "S1", "Loja", null, DateTimeOffset.UtcNow).Value;
        (account.PublishPerSendMax, account.PublishPerDayMax).Should().Be((50, 200));
        account.SetPublishCaps(0, 200, 200, 1000).IsFailure.Should().BeTrue();
        account.SetPublishCaps(300, 1000, 200, 1000).IsFailure.Should().BeTrue();
        account.SetPublishCaps(60, 50, 200, 1000).Error!.Fields!.Should().ContainKey("publishPerSendMax");
        account.SetPublishCaps(20, 100, 200, 1000).IsSuccess.Should().BeTrue();
        (account.PublishPerSendMax, account.PublishPerDayMax).Should().Be((20, 100));
    }
}
