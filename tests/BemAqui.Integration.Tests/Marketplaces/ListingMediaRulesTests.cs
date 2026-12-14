using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-06c: o núcleo de fotos e descrição sem banco — escolha automática, motivos de recusa local, pendências com dois perfis de limite (R-18), detector de contato e de termo proibido (R-16) e o texto que vai ao canal.</summary>
public class ListingMediaRulesTests
{
    private static readonly ListingMediaRules Strict = new(1, 6, 500, 10 * 1024 * 1024, ["image/jpeg", "image/png"], [], 5000, true, ["estoque"]);

    private static readonly ListingMediaRules Loose = new(0, 12, 300, 5 * 1024 * 1024, ["image/jpeg"], ["gold_pro"], 2000, false, []);

    private static MediaPhoto Photo(int width, int height, string type = "image/jpeg", bool pending = false, char hash = 'a') =>
        new(Guid.NewGuid(), type, width, height, new string(hash, 64), pending, type is "image/jpeg" or "image/png");

    [Fact]
    public void Escolha_automatica_vai_na_ordem_da_galeria_ate_o_teto_e_mostra_o_motivo_de_quem_nao_serve()
    {
        var gallery = new[] { Photo(420, 380, hash: '1'), Photo(800, 800, hash: '2'), Photo(600, 600, pending: true, hash: '3'), Photo(900, 700, "image/webp", hash: '4'),
            Photo(1200, 1200, "image/png", hash: '5'), Photo(700, 700, hash: '6') };

        var selection = ListingPictureChoice.Select(gallery, null, Strict, 2);

        selection.Selected.Select(p => p.Sha256[0]).Should().Equal('2', '5');
        selection.Gallery[0].Problem!.Message.Should().Be("Pequena: 420 × 380 px, o canal pede 500 px");
        selection.Gallery[2].Problem!.Message.Should().Be("Em verificação");
        selection.Gallery[3].Problem!.Message.Should().Be("Formato não aceito: reenvie pela tela do produto");
        selection.Gallery[5].SelectedPosition.Should().BeNull("passou do teto");

        // O PNG serve para um canal e não para outro: o formato vem das regras do conector.
        ListingPictureChoice.Problem(gallery[4], Loose)!.Code.Should().Be("format");
        ListingPictureChoice.Problem(gallery[0], Loose).Should().BeNull("o outro canal pede 300 px");

        // Escolha gravada: vale a ordem dela; a foto trocada (outro arquivo) e a que não serve mais ficam de fora.
        var chosen = new[] { new MediaChoice(gallery[5].AttachmentId, gallery[5].Sha256, 0), new MediaChoice(gallery[1].AttachmentId, new string('f', 64), 1),
            new MediaChoice(gallery[0].AttachmentId, gallery[0].Sha256, 2), new MediaChoice(gallery[4].AttachmentId, gallery[4].Sha256, 3) };
        ListingPictureChoice.Select(gallery, chosen, Strict, 6).Selected.Select(p => p.Sha256[0]).Should().Equal('6', '5');
        ListingPictureChoice.Select(gallery, [], Strict, 6).Selected.Should().BeEmpty("a pessoa desmarcou todas");
    }

    [Fact]
    public void Pendencias_usam_os_numeros_do_conector_e_da_categoria()
    {
        static string[] Codes(MediaFacts facts) => ListingMediaIssues.Compute(facts).Select(i => i.Code).ToArray();

        Codes(new MediaFacts(Strict, 0, Strict.MaxPicturesFor(null), null, [], false, "Texto")).Should().Equal("pictures_missing");
        ListingMediaIssues.Compute(new MediaFacts(Strict, 0, 6, null, [], false, "Texto"))[0].Message.Should().Be("Escolha pelo menos 1 foto.");
        Codes(new MediaFacts(Strict, 0, 6, null, [], false, null)).Should().Equal("pictures_missing", "description_missing");

        // O outro perfil não exige foto, só no tipo de anúncio que ele declara, e não exige descrição.
        Codes(new MediaFacts(Loose, 0, 12, "classic", [], false, null)).Should().BeEmpty();
        ListingMediaIssues.Compute(new MediaFacts(Loose, 0, 12, "gold_pro", [], false, null)).Single().Message.Should().Be("Este tipo de anúncio exige foto.");

        // Teto: o da categoria (10) manda sobre o padrão do conector; sem categoria, o padrão.
        Strict.MaxPicturesFor(10).Should().Be(10);
        Loose.MaxPicturesFor(null).Should().Be(12);
        Strict.MaxPicturesFor(500).Should().Be(ListingMediaLimits.MaxPicturesCeiling, "o núcleo tem teto de segurança");
        ListingMediaIssues.Compute(new MediaFacts(Strict, 11, 10, null, [], false, "Texto")).Single().Message.Should().Be("Esta categoria aceita até 10 fotos.");

        Codes(new MediaFacts(Strict, 2, 6, null, ["imagem com marca d'água"], true, "Texto")).Should().Equal("picture_rejected", "gallery_changed");
        Codes(new MediaFacts(Strict.WithoutPictures(), 0, 0, "gold_pro", [], true, "Texto")).Should().BeEmpty("canal sem envio de foto não ganha pendência de foto");
    }

    [Fact]
    public void Detector_avisa_contato_link_e_termo_proibido_sem_confundir_codigo_de_barras()
    {
        static string[] Codes(string? title, string? description) => ListingContentWarnings.Detect(title, description, ["estoque"]).Select(w => w.Field + ":" + w.Code).ToArray();

        Codes("Mesa de jantar", "Ligue (11) 98765-4321 ou 11 3456-7890").Should().Equal("description:phone");
        Codes("Mesa", "Fale com vendas@loja.com.br").Should().Equal("description:email");
        Codes("Mesa", "Veja www.minhaloja.com.br e https://x.io/a").Should().Equal("description:link");
        Codes("Mesa a pronta entrega em ÉSTOQUE", null).Should().Equal("title:forbidden_term");
        Codes("Mesa Estoquista", null).Should().BeEmpty("só a palavra inteira");
        Codes("Mesa", "Código de barras 7891234567895, medidas 1200 x 800 mm.").Should().BeEmpty();
        ListingContentWarnings.Detect(null, "www.loja.com.br", []).Single().Message.Should().StartWith("A descrição tem um link: o canal pode moderar o anúncio");
    }

    [Fact]
    public void Texto_da_descricao_para_o_canal_e_simples_com_quebras_sem_html_nem_link_e_cortado()
    {
        ChannelText.Multiline("<p>Mesa <b>maciça</b></p>\r\n\r\n\r\nVeja www.loja.com.br\u0007", 200).Should().Be("Mesa maciça\n\nVeja");
        ChannelText.Multiline(new string('a', 80), 50)!.Length.Should().Be(50);
        ChannelText.Multiline("   ", 50).Should().BeNull();
        Strict.DescriptionLimit.Should().Be(ListingDraftLimits.DescriptionMax);
        Loose.DescriptionLimit.Should().Be(2000);
    }
}
