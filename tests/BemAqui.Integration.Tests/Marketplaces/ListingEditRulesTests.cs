using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-06f: regras sem banco — "o que muda no canal", a impressão digital do conteúdo, as ações por situação, o produto que mudou e o pedido retido.</summary>
public class ListingEditRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    private static ListingContent Content(string title = "Mesa", string? description = "Mesa de pinho.", string[]? pictures = null, string? type = "gold_special",
        params ListingContentFeature[] attributes) =>
        new(title, description, pictures ?? ["p1", "p2"], "MLB1", attributes, type);

    [Fact]
    public void O_que_muda_no_canal_campo_a_campo()
    {
        var before = Content(attributes: new ListingContentFeature("BRAND", null, "Pinho"));
        var after = Content(description: "Mesa de pinho maciço.", pictures: ["p2", "p3", "p4"], attributes: new ListingContentFeature("BRAND", null, "Cedro"));

        var diff = ListingContentRules.Diff(before, after);

        diff.Select(c => c.Text).Should().Equal(
            "Título: igual", "Descrição: alterada", "Fotos: 2 novas, 1 removida", "Categoria: igual", "Ficha técnica: 1 campo alterado", "Tipo de anúncio: igual");
        ListingContentRules.Summary(diff).Should().Be("Descrição: alterada · Fotos: 2 novas, 1 removida · Ficha técnica: 1 campo alterado");
        ListingContentRules.Summary(ListingContentRules.Diff(before, before)).Should().BeNull("nada mudou: nada a enviar");
        ListingContentRules.Diff(before, Content(pictures: ["p2", "p1"])).Single(c => c.Field == ListingContentFields.Pictures).Text.Should().Be("Fotos: ordem alterada");
    }

    [Fact]
    public void Impressao_digital_ignora_ordem_da_ficha_tecnica_e_quebra_de_linha_mas_nao_o_conteudo()
    {
        var a = Content(description: "Linha 1\r\nLinha 2", attributes: [new("A", "1", null), new("B", null, "x")]);
        var b = Content(description: "Linha 1\nLinha 2 ", attributes: [new("B", null, "x"), new("A", "1", null)]);

        ListingContentRules.Hash(a).Should().Be(ListingContentRules.Hash(b));
        ListingContentRules.Hash(a).Should().NotBe(ListingContentRules.Hash(Content(title: "Mesa nova")));
        ListingContentRules.Hash(a, includeTitle: false).Should().Be(ListingContentRules.Hash(a with { Title = "Outro" }, includeTitle: false),
            "o conector pode deixar de fora o título que o canal monta");
    }

    [Fact]
    public void Acoes_por_situacao_nunca_reativam_encerrado()
    {
        ListingStatusRules.Actions(ListingStatus.Active, false).Should().Equal(ListingStatusChange.Pause, ListingStatusChange.Close);
        ListingStatusRules.Actions(ListingStatus.Paused, false).Should().Equal(ListingStatusChange.Activate, ListingStatusChange.Close);
        ListingStatusRules.Actions(ListingStatus.Closed, false).Should().BeEmpty();
        ListingStatusRules.Actions(ListingStatus.UnderReview, false).Should().BeEmpty();
        ListingStatusRules.Actions(ListingStatus.Active, true).Should().BeEmpty("removido do canal não muda de situação");
        ListingStatusRules.Refusal(ListingStatus.Closed, false, ListingStatusChange.Activate).Should().Contain("não volta");
        ListingStatusRules.Label(ListingStatus.Paused, true).Should().Be("Pausado por você");
        ListingStatusRules.Label(ListingStatus.Paused, false).Should().Be("Pausado");
    }

    [Fact]
    public void Pausado_por_voce_some_quando_o_canal_reativa_e_encerrado_e_definitivo()
    {
        var listing = Listing.Create(Guid.NewGuid(), new ListingSnapshot("MLB1", "Mesa", null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 10m, 1m, null, null, []), "h", false, Now);
        listing.RequestStatus(ListingStatusChange.Pause, Now).IsSuccess.Should().BeTrue();
        listing.RequestedStatus.Should().Be(ListingStatusChange.Pause);
        listing.StatusAccepted(ListingStatusChange.Pause);
        listing.Status.Should().Be(ListingStatus.Paused);
        listing.PausedByUser.Should().BeTrue();
        listing.RequestedStatus.Should().BeNull();

        listing.RequestStatus(ListingStatusChange.Pause, Now).Error!.Code.Should().Be(ListingStatusRules.InvalidCode);
        listing.StatusAccepted(ListingStatusChange.Close);
        listing.RequestStatus(ListingStatusChange.Activate, Now).IsFailure.Should().BeTrue("encerrado nunca volta");
    }

    [Fact]
    public void Produto_que_mudou_lista_os_campos_da_ficha()
    {
        var before = ProductFingerprint.Of("Mesa", "Pinho", ["a", "b"], "Marca", false, "10x10");
        var after = ProductFingerprint.Of("Mesa grande", "Pinho", ["a", "c"], "Marca", false, "10x10");

        var fields = after.ChangedFrom(before);

        fields.Should().Equal(ProductFingerprint.NameField, ProductFingerprint.GalleryField);
        ProductFingerprint.Summary(fields).Should().Be("O produto mudou: nome e fotos da galeria");
        before.ChangedFrom(before).Should().BeEmpty();
    }

    [Fact]
    public void Pedido_retido_so_decide_uma_vez()
    {
        var request = ListingStatusRequest.Create(Guid.NewGuid(), ListingStatusChange.Close, [Guid.NewGuid()], true, Guid.NewGuid(), Now);
        request.State.Should().Be(ListingStatusRequestState.Held);

        request.Decide(true, Guid.NewGuid(), Now).IsSuccess.Should().BeTrue();
        request.State.Should().Be(ListingStatusRequestState.Approved);
        request.Decide(false, Guid.NewGuid(), Now).IsFailure.Should().BeTrue();
        ListingStatusRequest.Create(Guid.NewGuid(), ListingStatusChange.Pause, [Guid.NewGuid()], false, null, Now).Decide(true, null, Now).IsFailure.Should().BeTrue(
            "o pedido que não ficou retido não passa por aprovação");
    }

    [Fact]
    public void Quem_pediu_nao_aprova_e_o_retido_expira_em_7_dias()
    {
        // Revisão B3: quem pediu não aprova o próprio pedido (403), mas recusar vale.
        var by = Guid.NewGuid();
        var own = ListingStatusRequest.Create(Guid.NewGuid(), ListingStatusChange.Pause, [Guid.NewGuid()], true, by, Now);
        var refused = own.Decide(true, by, Now);
        (refused.Error!.Code, refused.Error.Type).Should().Be((ListingStatusRequest.SelfApprovalCode, BemAqui.SharedKernel.ErrorType.Forbidden));
        own.State.Should().Be(ListingStatusRequestState.Held);
        own.Decide(false, by, Now).IsSuccess.Should().BeTrue();

        // Retido há mais de 7 dias: não aprova mais e fica "Expirado" de vez.
        var old = ListingStatusRequest.Create(Guid.NewGuid(), ListingStatusChange.Close, [Guid.NewGuid()], true, by, Now);
        old.IsExpired(Now.AddDays(7)).Should().BeFalse();
        old.Decide(true, Guid.NewGuid(), Now.AddDays(7).AddMinutes(1)).Error!.Code.Should().Be(ListingStatusRequest.ExpiredCode);
        (old.State, old.IsExpired(Now)).Should().Be((ListingStatusRequestState.Expired, true));
        old.Decide(true, Guid.NewGuid(), Now).IsFailure.Should().BeTrue();
    }
}
