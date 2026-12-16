using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-06e: regras das variações sem banco — casamento de atributos e valores, o que impede de publicar, tetos com dois perfis, mesmo preço e fotos.</summary>
public class ListingVariationRulesTests
{
    private static readonly SpecFeature Color = new("COLOR", "Cor", ChannelAttributeType.List, [], null, [ChannelAttributeTags.AllowVariations],
        [new SpecValue("52049", "Azul"), new SpecValue("52055", "Preto")]);

    private static readonly SpecFeature Size = new("SIZE", "Tamanho", ChannelAttributeType.Text, [], 20, [ChannelAttributeTags.VariationAttribute], []);

    private static readonly SpecFeature Brand = new("BRAND", "Marca", ChannelAttributeType.Text, [], null, [], []);

    [Fact]
    public void Atributos_ligam_pela_memoria_depois_pelo_nome_e_um_atributo_do_canal_so_uma_vez()
    {
        var byName = ListingVariationRules.LinkAttributes(["Cor", "Tamanho", "Marca"], [Color, Size, Brand], new Dictionary<string, string>());
        byName["Cor"]!.Id.Should().Be("COLOR");
        byName["Tamanho"]!.Id.Should().Be("SIZE");
        byName["Marca"].Should().BeNull("atributo que não varia no canal não liga");

        var remembered = ListingVariationRules.LinkAttributes(["Tonalidade", "Cor"], [Color, Size], new Dictionary<string, string> { ["tonalidade"] = "COLOR" });
        remembered["Tonalidade"]!.Id.Should().Be("COLOR", "a memória da conta vem primeiro");
        remembered["Cor"].Should().BeNull("o atributo do canal já foi usado");
    }

    [Fact]
    public void Valor_casa_pela_lista_pelo_texto_ou_vira_pendencia()
    {
        ListingVariationRules.MatchValue("azul", Color, null, 120).Should().Be(("52049", "Azul", (string?)null));
        ListingVariationRules.MatchValue("Grafite", Color, null, 120).Problem.Should().Be("\"Grafite\" não está na lista de \"Cor\" do canal: escolha um valor.");
        ListingVariationRules.MatchValue("Grafite", Color, new VariationValueChoice("Cor", "Grafite", "52055", null), 120).Should().Be(("52055", "Preto", (string?)null));
        ListingVariationRules.MatchValue("Grafite", Color, new VariationValueChoice("Cor", "Grafite", null, "Grafite"), 120).Problem.Should().NotBeNull();
        ListingVariationRules.MatchValue("GG", Size, null, 20).Should().Be(((string?)null, "GG", (string?)null));
    }

    [Fact]
    public void Variacao_sem_minimo_abaixo_do_minimo_ou_sem_estoque_nao_publica()
    {
        ListingVariationRules.Unpublishable(new VariantFacts(true, 90m, 50m, 3m)).Should().BeNull();
        ListingVariationRules.Unpublishable(new VariantFacts(false, 90m, 50m, 3m)).Should().Be("Variação inativa no produto.");
        ListingVariationRules.Unpublishable(new VariantFacts(true, 90m, null, 3m)).Should().Be("Sem preço mínimo: nada é publicado sem mínimo.");
        ListingVariationRules.Unpublishable(new VariantFacts(true, 40m, 50m, 3m)).Should().Be("Preço abaixo do mínimo.");
        ListingVariationRules.Unpublishable(new VariantFacts(true, 90m, 50m, 0m)).Should().Be("Sem estoque para publicar.");
    }

    [Fact]
    public void Teto_vem_da_categoria_ou_do_conector_conforme_o_formato()
    {
        var rules = new VariationPublishRules(100, 30, true, 6);
        var lines = Enumerable.Range(1, 40).Select(i => new VariationLine("V" + i, true, null, [], 90m, "S" + i)).ToList();
        Codes(new VariationIssueFacts(VariationShape.InListing, rules, 250, false, [], lines, 40)).Should().NotContain("variations_over_limit");
        Codes(new VariationIssueFacts(VariationShape.InListing, rules, 20, false, [], lines, 40)).Should().Contain("variations_over_limit");
        var family = ListingVariationRules.Issues(new VariationIssueFacts(VariationShape.ListingPerVariation, rules, 250, false, [], lines, 40));
        family.Single(i => i.Code == "variations_over_limit").Message.Should().StartWith("O canal aceita até 30 anúncios por produto");
    }

    [Fact]
    public void Mesmo_preco_vale_so_no_anuncio_com_variacoes_e_propoe_o_preco_mais_comum()
    {
        var rules = new VariationPublishRules(null, null, true, null);
        List<VariationLine> lines = [new("Azul", true, null, [], 89.90m, "A"), new("Preto", true, null, [], 89.90m, "P"), new("Verde", true, null, [], 99.90m, "V")];
        var issue = ListingVariationRules.Issues(new VariationIssueFacts(VariationShape.InListing, rules, null, false, [], lines, 3)).Single();
        issue.Code.Should().Be("variations_price_differs");
        issue.ActionLabel.Should().Be("Publicar só as de R$ 89,90");
        Codes(new VariationIssueFacts(VariationShape.ListingPerVariation, rules, null, false, [], lines, 3)).Should().BeEmpty();
        Codes(new VariationIssueFacts(VariationShape.InListing, rules, null, false, [], [.. lines.Select(l => l with { Selected = false })], 3))
            .Should().Equal("variations_none");

        // Revisão M2: SKU repetido (sem diferença de caixa) ou vazio entre as marcadas não acha a variação no canal.
        Codes(new VariationIssueFacts(VariationShape.ListingPerVariation, rules, null, false, [], [lines[0], lines[1] with { Sku = "a" }], 3))
            .Should().Equal("variations_sku_clash");
        Codes(new VariationIssueFacts(VariationShape.ListingPerVariation, rules, null, false, [], [lines[0] with { Sku = " " }], 3))
            .Should().Equal("variations_sku_clash");
    }

    [Fact]
    public void Fotos_da_variacao_seguem_a_ordem_dela_so_as_escolhidas_e_ate_o_teto()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid();
        var chosen = new Dictionary<Guid, string> { [a] = "sa", [b] = "sb", [c] = "sc" };
        ListingVariationRules.Pictures([c, d, a, b], chosen, 2).Should().Equal("sc", "sa");
        ListingVariationRules.Pictures([c, d, a, b], chosen, null).Should().Equal("sc", "sa", "sb");
    }

    private static List<string> Codes(VariationIssueFacts facts) => ListingVariationRules.Issues(facts).Select(i => i.Code).ToList();
}
