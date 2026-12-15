using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-06a: regras da ficha do anúncio sem banco — máquina de estados, pendências do núcleo, limites de texto, perfil de publicação e o contrato do conector.</summary>
public class ListingDraftRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private static ListingDraft Draft() =>
        ListingDraft.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, "Mesa de jantar", 5, "Mesa de madeira.", 12, "MESA-06", null, Now);

    private static DraftFacts Facts(
        string? title = "Mesa", string? group = null, bool assigns = false, bool active = true, bool hasList = true, bool listOk = true, decimal? price = 150m,
        decimal? minimum = 100m, bool location = true, decimal? stock = 3m, bool orders = true, bool publishStock = true) =>
        new(title, group, assigns, active, hasList, listOk, price, minimum, location, stock, orders, publishStock);

    [Fact]
    public void Ficha_nasce_em_Rascunho_Novo_sem_tipo_e_com_o_que_o_produto_sabe()
    {
        var draft = Draft();
        draft.Status.Should().Be(ListingDraftStatus.Draft);
        draft.Condition.Should().Be(ListingCondition.New);
        draft.ListingType.Should().BeNull();
        draft.Title.Should().Be("Mesa de jantar");
        draft.Sku.Should().Be("MESA-06");
        draft.WarrantyMonths.Should().Be(12);
        ListingDraft.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, "x", null, null, 0, "A", null, Now).WarrantyMonths.Should().BeNull("sem garantia no item, vazia");
    }

    [Fact]
    public void Maquina_de_estados_so_aceita_as_transicoes_do_dominio()
    {
        var draft = Draft();
        draft.TransitionTo(ListingDraftStatus.Publishing, Now).Error!.Code.Should().Be(ListingDraft.InvalidTransitionCode, "Rascunho não publica");
        draft.ApplyIssues(0, listChanged: false, Now).Should().BeTrue();
        draft.Status.Should().Be(ListingDraftStatus.Ready);
        draft.IssuesAt.Should().Be(Now);
        var later = Now.AddHours(1);
        draft.ApplyIssues(0, listChanged: false, later).Should().BeFalse();
        draft.IssuesAt.Should().Be(Now, "recálculo sem mudança não mexe na ficha");
        draft.ApplyIssues(2, listChanged: true, later).Should().BeTrue();
        draft.Status.Should().Be(ListingDraftStatus.Draft);
        draft.ApplyIssues(1, listChanged: true, later).Should().BeFalse("a lista mudou, a situação não");
        draft.IssuesAt.Should().Be(later);
        draft.ComputedStatus(0).Should().Be(ListingDraftStatus.Ready);
        draft.ApplyIssues(0, listChanged: true, Now);
        draft.TransitionTo(ListingDraftStatus.Publishing, Now).IsSuccess.Should().BeTrue();
        draft.CanDelete.Should().BeFalse("já passou por Publicando");
        draft.ApplyIssues(3, listChanged: true, Now).Should().BeFalse("fora de Rascunho e Pronta, as pendências não mudam a situação");
        draft.TransitionTo(ListingDraftStatus.Closed, Now).IsFailure.Should().BeTrue();
        draft.TransitionTo(ListingDraftStatus.UnderReview, Now).IsSuccess.Should().BeTrue();
        draft.TransitionTo(ListingDraftStatus.Rejected, Now).IsSuccess.Should().BeTrue();
        draft.Edit("x", null, ListingCondition.New, null, null, null, null, Now).Error!.Code.Should().Be(ListingDraft.InvalidTransitionCode);

        // M3: reprovada pelo canal ou com erro ao publicar tem saída: Corrigir (volta a Rascunho), Encerrar ou Excluir; senão prende o produto no índice único.
        draft.IsStuck.Should().BeTrue();
        draft.CanDelete.Should().BeTrue("reprovada: nada ficou no ar");
        draft.Reopen(Now).IsSuccess.Should().BeTrue();
        draft.Status.Should().Be(ListingDraftStatus.Draft);
        draft.Reopen(Now).Error!.Code.Should().Be(ListingDraft.InvalidTransitionCode, "só a reprovada ou com erro volta por Corrigir");
        draft.ApplyIssues(0, listChanged: true, Now);
        draft.TransitionTo(ListingDraftStatus.Publishing, Now).IsSuccess.Should().BeTrue();
        draft.TransitionTo(ListingDraftStatus.Failed, Now).IsSuccess.Should().BeTrue();
        draft.CanDelete.Should().BeTrue("não publicada por erro");
        draft.TransitionTo(ListingDraftStatus.Closed, Now).IsSuccess.Should().BeTrue();
        draft.IsOpen.Should().BeFalse();
        foreach (var stuck in new[] { ListingDraftStatus.Failed, ListingDraftStatus.Rejected })
        {
            ListingDraftTransitions.IsAllowed(stuck, ListingDraftStatus.Draft).Should().BeTrue();
            ListingDraftTransitions.IsAllowed(stuck, ListingDraftStatus.Closed).Should().BeTrue();
            ListingDraftTransitions.IsAllowed(stuck, ListingDraftStatus.Publishing).Should().Be(stuck == ListingDraftStatus.Failed, "só o erro tem Tentar de novo (MKT-06d)");
        }

        ListingDraftTransitions.IsAllowed(ListingDraftStatus.Published, ListingDraftStatus.Closed).Should().BeTrue();
        ListingDraftTransitions.IsAllowed(ListingDraftStatus.Closed, ListingDraftStatus.Draft).Should().BeFalse();
        Enum.GetValues<ListingDraftStatus>().Select(ListingDraftTransitions.Label).Should().Equal(
            "Rascunho", "Pronta para publicar", "Publicando", "Conferindo no canal", "Em revisão no canal", "Publicado", "Reprovado pelo canal", "Não publicado: erro", "Encerrado");
    }

    [Fact]
    public void Pendencias_do_nucleo_com_campo_codigo_mensagem_e_acao()
    {
        ListingDraftRules.Core(Facts()).Should().BeEmpty("tudo certo: Pronta para publicar");
        Codes(Facts(title: " ")).Should().Equal("title_missing");
        Codes(Facts(title: "Mesa", assigns: true)).Should().Equal(new[] { "group_name_missing" }, "com o canal montando o título, vale o nome do grupo");
        Codes(Facts(active: false)).Should().Equal("product_inactive");
        Codes(Facts(hasList: false, price: null)).Should().Equal("price_list_missing");
        Codes(Facts(listOk: false, price: null)).Should().Equal("price_list_missing");
        Codes(Facts(price: null)).Should().Equal("price_missing");
        Codes(Facts(minimum: null)).Should().Equal("minimum_missing");
        Codes(Facts(price: 99.99m)).Should().Equal("below_minimum");
        Codes(Facts(price: 100m)).Should().BeEmpty("igual ao mínimo publica");
        Codes(Facts(location: false, stock: null)).Should().Equal("stock_location_missing");
        Codes(Facts(stock: 0m)).Should().Equal("stock_missing");
        Codes(Facts(orders: false, publishStock: false)).Should().Equal("orders_import_off", "stock_publish_off");
        var issue = ListingDraftRules.Core(Facts(minimum: null)).Single();
        issue.Field.Should().Be("price");
        issue.Action.Should().Be(ListingDraftRules.Actions.OpenPricing);
        issue.ActionLabel.Should().Be("Definir o mínimo");
        ListingDraftRules.SectionOf("title").Should().Be("product");
        ListingDraftRules.SectionOf("price").Should().Be("preview");
    }

    [Fact]
    public void Textos_cortados_aos_limites_neutros_sem_caractere_de_controle()
    {
        var draft = Draft();
        draft.Edit(new string('a', 300) + "\u0007", "Grupo‮", ListingCondition.Used, 6, 10, "gold_pro", "Linha 1\r\n\r\n\r\nLinha 2\u0000" + new string('b', 6000), Now)
            .IsSuccess.Should().BeTrue();
        draft.Title!.Length.Should().Be(ListingDraftLimits.TitleMax);
        draft.GroupName.Should().Be("Grupo");
        draft.Description!.Length.Should().BeLessThanOrEqualTo(ListingDraftLimits.DescriptionMax);
        draft.Description.Should().StartWith("Linha 1\n\nLinha 2").And.NotContain("\u0000").And.NotContain("\r");
        ListingDraftText.Line("<b>Mesa</b>\tazul", 200).Should().Be("<b>Mesa</b> azul", "o texto é guardado como veio e sempre mostrado como texto");
        ListingDraftText.Line("   ", 10).Should().BeNull();
        draft.Edit("x", null, ListingCondition.New, 500, -1, "tipo com espaço", null, Now).Error!.Fields!.Keys.Should()
            .BeEquivalentTo(["warrantyMonths", "manufacturingDays", "listingType"]);
    }

    [Fact]
    public void Perfil_de_publicacao_gravado_conferido_e_velho_com_mais_de_24h()
    {
        var profile = new PublishProfile(VariationShape.ListingPerVariation, true, 60);
        PublishProfile.Parse(profile.ToJson()).Should().Be(profile);
        PublishProfile.Parse("{\"variationShape\":\"Outro\",\"channelAssignsTitle\":true}").Should().BeNull();
        PublishProfile.Parse("nada").Should().BeNull();
        new PublishProfile(VariationShape.InListing, false, 5000).IsValid.Should().BeFalse("teto do canal fora da forma é recusado");
        PublishProfile.IsStale(null, Now).Should().BeTrue();
        PublishProfile.IsStale(Now.AddHours(-23), Now).Should().BeFalse();
        PublishProfile.IsStale(Now.AddHours(-25), Now).Should().BeTrue();
        var account = ChannelAccount.Connect("tst", "S1", "Loja", null, Now).Value;
        account.SetPublishProfile(new PublishProfile(VariationShape.InListing, false, 0), Now).Should().BeFalse();
        account.SetPublishProfile(profile, Now).Should().BeTrue();
        account.ReadPublishProfile().Should().Be(profile);
    }

    [Fact]
    public async Task Contrato_do_conector_cresce_com_padrao_nao_suportado_e_sem_texto_na_representacao()
    {
        var flags = new[]
        {
            ConnectorCapabilities.ListingPublish, ConnectorCapabilities.ListingEdit, ConnectorCapabilities.ListingStatus, ConnectorCapabilities.PictureUpload,
            ConnectorCapabilities.CategoryPredict, ConnectorCapabilities.ListingValidate,
        };
        flags.Select(f => (int)f).Should().OnlyHaveUniqueItems().And.OnlyContain(v => v > (int)ConnectorCapabilities.StockByOrigin);

        IMarketplaceConnector connector = new TestConnector("tst", "partner_apps");
        var result = await connector.GetPublishProfileAsync(new ChannelCall(new ChannelAccountRef(Guid.NewGuid(), "S1"), new FakeAuthenticator(), connector.Limits));
        result.Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(PublishSupport.NotSupportedCode);

        var data = new ListingDraftData("Mesa secreta", null, "CAT1", [], ListingCondition.New, 12, 5, "gold_pro", [], "MESA-06", 150m, 3, []);
        data.ToString().Should().NotContain("Mesa secreta").And.Contain("MESA-06");
    }

    private static string[] Codes(DraftFacts facts) => ListingDraftRules.Core(facts).Select(i => i.Code).ToArray();
}
