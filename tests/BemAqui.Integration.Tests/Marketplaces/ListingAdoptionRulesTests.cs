using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-06i: regras sem banco — quem pode ser adotado, a leitura saneada, a ficha que nasce da leitura, desfazer, o lote retido e o resumo.</summary>
public class ListingAdoptionRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static Listing Imported(ListingStatus status = ListingStatus.Active, bool catalog = false, IReadOnlyList<VariationSnapshot>? variations = null) =>
        Listing.Create(Guid.NewGuid(), new ListingSnapshot("MLB123", "Dobradiça", null, null, status, ListingFulfillment.Seller, catalog, 90m, 3m, null, null, variations ?? []),
            "h", false, Now);

    private static AdoptionRead Read(bool groupTitle = false, string? description = "Dobradiça de aço.") =>
        new("Dobradiça antiga", groupTitle, description, ListingCondition.Used, "CAT1", "gold", ["PIC-1"], [new ListingContentFeature("BRAND", null, "Marca")], []);

    [Fact]
    public void So_o_importado_vinculado_ativo_sem_variacao_e_fora_do_catalogo_e_elegivel()
    {
        ListingAdoptionRules.Refusal(Imported(), true).Should().BeNull();
        ListingAdoptionRules.Refusal(Imported(ListingStatus.Paused), true).Should().BeNull();
        ListingAdoptionRules.Refusal(Imported(), false).Should().Be(ListingAdoptionRules.NoLinkMessage);
        ListingAdoptionRules.Refusal(Imported(ListingStatus.Closed), true).Should().Contain("encerrado");
        ListingAdoptionRules.Refusal(Imported(catalog: true), true).Should().Contain("catálogo");

        var adopted = Imported();
        adopted.Adopt(Guid.NewGuid(), "hash").IsSuccess.Should().BeTrue();
        (adopted.Origin, ListingAdoptionRules.Refusal(adopted, true)).Should().Be((ListingOrigin.Adopted, "O anúncio já tem ficha no sistema."));
        adopted.Adopt(Guid.NewGuid(), "hash").Error!.Code.Should().Be(Listing.AdoptRefusedCode);
    }

    [Fact]
    public void Leitura_do_canal_e_limpa_cortada_e_sem_foto_pendente()
    {
        var raw = new ListingContentRead(
            new ListingData("MLB1", "S1", "Título do anúncio", null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 10m, 1m, null, [])
            {
                Content = new ListingContent("Dobra\u0007diça " + new string('x', 400), null, ["PIC-1", ChannelPictureIds.Pending(new string('a', 64))], "CAT1", [], "gold"),
            },
            "Descrição\u0000 do canal", ListingCondition.New, false, [AdoptionParts.Description, "outra coisa"]);

        var clean = ListingAdopter.FromRead(raw);

        clean.Title!.Should().NotContain("\u0007").And.HaveLength(ListingDraftLimits.TitleMax);
        clean.Description.Should().Be("Descrição do canal");
        clean.PictureIds.Should().Equal("PIC-1");
        clean.Unreadable.Should().Equal(AdoptionParts.Description);
        ListingAdopter.Parse(ListingAdopter.Serialize(clean, null)).Should().BeEquivalentTo(clean);
        ListingAdopter.Parse("{não é json").Should().BeNull();
    }

    [Fact]
    public void Ficha_adotada_nasce_publicada_com_fotos_do_canal_e_so_desfaz_antes_de_editar()
    {
        var draft = ListingDraft.FromAdoption(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Read(), "hash", "SKU", 12, 5, "Do produto", null, Now);
        (draft.Status, draft.Title, draft.GroupName, draft.Condition, draft.PicturesFromChannel, draft.Description, draft.DescriptionOwn).Should()
            .Be((ListingDraftStatus.Published, "Dobradiça antiga", (string?)null, ListingCondition.Used, true, "Dobradiça de aço.", true));
        draft.CanUndoAdoption.Should().BeTrue();

        var group = ListingDraft.FromAdoption(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Read(true, null), "hash", "SKU", 12, 5, "Do produto", null, Now);
        (group.Title, group.GroupName, group.Description, group.DescriptionOwn).Should().Be(((string?)null, "Dobradiça antiga", "Do produto", false));

        group.UndoAdoption(Now).IsSuccess.Should().BeTrue();
        group.IsDeleted.Should().BeTrue();
        group.UndoAdoption(Now).Error!.Code.Should().Be(ListingDraft.UndoNotAllowedCode);

        var listing = Imported();
        var id = Guid.NewGuid();
        listing.Adopt(id, "hash");
        listing.Unadopt(Guid.NewGuid()).Should().BeFalse();
        listing.Unadopt(id).Should().BeTrue();
        (listing.Origin, listing.DraftId).Should().Be((ListingOrigin.Imported, (Guid?)null));
    }

    [Fact]
    public void Lote_retido_quem_pediu_nao_aprova_e_expira_em_sete_dias()
    {
        var requester = Guid.NewGuid();
        var batch = ListingAdoptionBatch.Create(Guid.NewGuid(), [Guid.NewGuid()], false, true, "1 elegível", requester, Now);
        batch.Decide(true, requester, Now).Error!.Code.Should().Be(ListingStatusRequest.SelfApprovalCode);
        batch.Decide(true, Guid.NewGuid(), Now.AddDays(8)).Error!.Code.Should().Be(ListingStatusRequest.ExpiredCode);
        batch.State.Should().Be(ListingAdoptionBatchState.Expired);

        var other = ListingAdoptionBatch.Create(Guid.NewGuid(), [Guid.NewGuid()], false, true, "1 elegível", requester, Now);
        other.Decide(true, Guid.NewGuid(), Now.AddHours(1)).IsSuccess.Should().BeTrue();
        other.State.Should().Be(ListingAdoptionBatchState.Approved);
        other.Decide(false, Guid.NewGuid(), Now).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Resumo_do_lote()
    {
        ListingAdoptionRules.Summary(47, 2, 1).Should().Be("47 adotados · 2 não elegíveis · 1 com erro");
        ListingAdoptionRules.Summary(1, 0, 0).Should().Be("1 adotado");
        AdoptionParts.Note(AdoptionParts.Description).Should().Be("Não foi possível ler a descrição: complete na ficha.");
    }
}
