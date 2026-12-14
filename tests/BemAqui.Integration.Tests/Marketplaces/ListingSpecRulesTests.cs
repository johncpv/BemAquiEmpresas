using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-06b: o núcleo da ficha técnica sem banco — montador, "Do produto" com conversão e casamento de lista, "Lembrado", pendências com dois perfis de regra (R-18) e a limpeza do que vem do canal.</summary>
public class ListingSpecRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static SpecFeature Feature(string id, ChannelAttributeType type, string[]? tags = null, SpecValue[]? values = null, string[]? units = null, int? max = null) =>
        new(id, id.ToLowerInvariant(), type, units ?? [], max, tags ?? [], values ?? []);

    private static SpecCategory Category(params SpecFeature[] attributes) =>
        new("C1", "Furadeiras", "Casa > Ferramentas > Furadeiras", true, true, false, ChannelCategoryState.Active, null, 60,
            [ListingCondition.New, ListingCondition.Used, ListingCondition.Refurbished], true, Now, attributes);

    private static SpecProduct Product(string? brand = "Férrax", int? weight = 1250, decimal? height = 12.5m, ListingCondition condition = ListingCondition.New,
        int? warranty = 12, int? days = 5) => new(brand, "7891234567895", "FUR-01", weight, height, 20m, 30m, condition, warranty, days);

    private static readonly ListingSpecRules Rules = SpecTestConnector.Rules;

    private static SpecFeature[] Standard() =>
    [
        Feature("COLOR", ChannelAttributeType.List, values: [new("red", "Vermelho")]),
        Feature("BRAND", ChannelAttributeType.List, [ChannelAttributeTags.Required], [new("b-ferrax", "Ferrax"), new("b-bosch", "Bosch")]),
        Feature("PKG_WEIGHT", ChannelAttributeType.Number),
        Feature("PKG_HEIGHT", ChannelAttributeType.NumberUnit, units: ["cm", "mm"]),
        Feature("ITEM_CONDITION", ChannelAttributeType.List, [ChannelAttributeTags.Required], [new("c-new", "Novo"), new("c-used", "Usado")]),
        Feature("VOLTAGE", ChannelAttributeType.List, [ChannelAttributeTags.NewRequired], [new("v110", "110 V")]),
        Feature("HIDDEN_X", ChannelAttributeType.Text, [ChannelAttributeTags.Hidden]),
        Feature("RO_X", ChannelAttributeType.Text, [ChannelAttributeTags.ReadOnly]),
        Feature("INF_X", ChannelAttributeType.Text, [ChannelAttributeTags.Inferred, ChannelAttributeTags.Required]),
    ];

    [Fact]
    public void Montador_poe_obrigatorios_primeiro_preenche_do_produto_convertendo_e_casando_por_nome()
    {
        var sheet = ListingSpecSheet.Build(Category(Standard()), Rules, Product(), []);

        sheet.Fields.Select(f => f.Attribute.Id).Should().NotContain(["HIDDEN_X", "RO_X"], "escondido e só leitura não aparecem");
        sheet.Fields.TakeWhile(f => f.Required).Select(f => f.Attribute.Id).Should().BeEquivalentTo(["BRAND", "PKG_WEIGHT", "PKG_HEIGHT", "ITEM_CONDITION", "VOLTAGE", "INF_X"],
            "obrigatórios (inclusive os de envio e o 'só para novo') vêm antes");
        var brand = sheet.Fields.Single(f => f.Attribute.Id == "BRAND");
        brand.ValueId.Should().Be("b-ferrax", "'Férrax' casa com 'Ferrax' sem acento e sem caixa");
        brand.Origin.Should().Be(AttributeValueOrigin.Product);
        sheet.Fields.Single(f => f.Attribute.Id == "PKG_WEIGHT").Value.Should().Be("1250");
        var height = sheet.Fields.Single(f => f.Attribute.Id == "PKG_HEIGHT");
        (height.Value, height.Unit).Should().Be(("12.5", "cm"));
        sheet.Fields.Single(f => f.Attribute.Id == "ITEM_CONDITION").ValueId.Should().Be("c-new");
        var inferred = sheet.Fields.Single(f => f.Attribute.Id == "INF_X");
        (inferred.Locked, inferred.Value).Should().Be((true, null), "o canal infere: travado e sem valor");
        sheet.RequiredCount.Should().Be(5, "o inferido não conta");
        sheet.RequiredFilled.Should().Be(4, "falta só a voltagem");

        ListingSpecSheet.Build(Category(Standard()), Rules, Product(condition: ListingCondition.Used), []).Fields.Single(f => f.Attribute.Id == "VOLTAGE").Required
            .Should().BeFalse("'só para novo' não obriga o usado");
    }

    [Fact]
    public void Valor_de_lista_sem_casamento_fica_vazio_com_o_problema_e_vira_pendencia_de_escolha()
    {
        var sheet = ListingSpecSheet.Build(Category(Standard()), Rules, Product(brand: "Ferrax Pro"), []);
        var brand = sheet.Fields.Single(f => f.Attribute.Id == "BRAND");
        brand.ValueId.Should().BeNull("só igualdade de nome normalizado casa");
        brand.Problem.Should().Be("O canal não tem 'Ferrax Pro' na lista: escolha um valor");

        var issues = Issues(sheet, Category(Standard()));
        issues.Should().Contain(i => i.Code == "attribute_unmatched" && i.Message == brand.Problem);
    }

    [Fact]
    public void Valor_gravado_vence_o_do_produto_e_e_conferido_pelo_tipo()
    {
        var stored = new List<SpecStoredValue>
        {
            new("BRAND", "b-bosch", null, null, AttributeValueOrigin.Typed),
            new("PKG_WEIGHT", null, "pesado", null, AttributeValueOrigin.Typed),
            new("PKG_HEIGHT", null, "10", "pol", AttributeValueOrigin.Typed),
            new("COLOR", "green", null, null, AttributeValueOrigin.Remembered),
        };
        var fields = ListingSpecSheet.Build(Category(Standard()), Rules, Product(), stored).Fields.ToDictionary(f => f.Attribute.Id);

        (fields["BRAND"].ValueId, fields["BRAND"].Origin, fields["BRAND"].Problem).Should().Be(("b-bosch", AttributeValueOrigin.Typed, null));
        fields["PKG_WEIGHT"].Problem.Should().Be("Informe um número.");
        fields["PKG_HEIGHT"].Problem.Should().Be("Escolha a unidade entre as permitidas.");
        fields["COLOR"].Problem.Should().Be("Escolha um valor da lista.");
        ListingSpecSheet.Check(Feature("T", ChannelAttributeType.Text, max: 5), null, "123456", null, Rules).Should().Be("Use até 5 caracteres.");
        ListingSpecSheet.Check(Feature("B", ChannelAttributeType.Boolean), null, "talvez", null, Rules).Should().Be("Escolha Sim ou Não.");
    }

    [Fact]
    public void Conversoes_de_unidade_e_normalizacao()
    {
        SpecConversions.Convert(NeutralField.WeightG, 1250m, SpecUnit.Kilograms).Should().Be(1.25m);
        SpecConversions.Convert(NeutralField.HeightCm, 12.5m, SpecUnit.Millimeters).Should().Be(125m);
        SpecConversions.Convert(NeutralField.LengthCm, 150m, SpecUnit.Meters).Should().Be(1.5m);
        SpecConversions.Convert(NeutralField.WarrantyMonths, 3m, SpecUnit.Days).Should().Be(90m);
        SpecConversions.Convert(NeutralField.WeightG, 1m, SpecUnit.Centimeters).Should().BeNull("unidade que não serve: preencher à mão");
        SpecConversions.Format(1.2500m).Should().Be("1.25");
        SpecConversions.Normalize("  Aço   INOX ").Should().Be("aco inox");
        SpecConversions.Fingerprint("a").Should().HaveLength(32).And.Be(SpecConversions.Fingerprint("a"));
        (Rules with { CategoryIdsIgnoreCase = true }).CategoryKey("mlb1234").Should().Be("MLB1234", "canal que não distingue caixa: um id só (B4)");
        Rules.CategoryKey("mlb1234").Should().Be("mlb1234");
    }

    [Fact]
    public void Lembrado_so_vale_para_atributo_que_nao_vem_do_produto_nem_identifica()
    {
        ListingSpecSheet.IsRememberable(Feature("COLOR", ChannelAttributeType.List), Rules).Should().BeTrue();
        ListingSpecSheet.IsRememberable(Feature("BRAND", ChannelAttributeType.List), Rules).Should().BeFalse("vem do produto");
        ListingSpecSheet.IsRememberable(Feature("MODEL", ChannelAttributeType.Text, [ChannelAttributeTags.Identifier]), Rules).Should().BeFalse("identifica o produto");
        ListingSpecSheet.IsRememberable(Feature("INF_X", ChannelAttributeType.Text, [ChannelAttributeTags.Inferred]), Rules).Should().BeFalse();
    }

    [Fact]
    public void Pendencias_seguem_as_regras_do_conector_e_somem_quando_o_canal_nao_usa_categoria()
    {
        var category = Category(Standard());
        var missingProduct = ListingSpecSheet.Build(category, Rules, Product(weight: null, height: null), []);
        var issues = Issues(missingProduct, category, condition: ListingCondition.Refurbished, warranty: 2, days: 90, title: new string('x', 61), type: null);
        issues.Select(i => i.Code).Should().Contain(["product_data_missing", "title_too_long", "listing_type_missing", "warranty_too_short", "manufacturing_too_long"]);
        issues.Should().Contain(i => i.Message == "Falta o peso da embalagem." && i.Action == ListingDraftRules.Actions.OpenProduct && i.ActionLabel == "Completar no produto");
        issues.Should().Contain(i => i.Message == "Recondicionado exige garantia de 90 dias ou mais.");

        // R-18: outro perfil de regra (sem tipo de anúncio, sem garantia mínima, prazo maior) muda as pendências sem tocar no núcleo.
        var other = Rules with { ListingTypeRequired = false, RefurbishedMinWarrantyDays = null, ManufacturingDaysMax = 120 };
        Issues(missingProduct, category, other, ListingCondition.Refurbished, 2, 90, type: null).Select(i => i.Code)
            .Should().NotContain(["listing_type_missing", "warranty_too_short", "manufacturing_too_long"]);

        Issues(missingProduct, category, ListingSpecRules.None, ListingCondition.Refurbished, 2, 90, type: null).Should().BeEmpty("canal sem categoria: nada");
    }

    [Fact]
    public void Categoria_mudou_so_de_catalogo_e_tipo_indisponivel_viram_pendencias_com_o_texto_da_story()
    {
        var migrated = Category(Standard()) with { State = ChannelCategoryState.Migrated, MigratedTo = "C9" };
        Issues(null, migrated).Should().Contain(i => i.Message == "A categoria mudou no canal (Migrada para C9): escolha de novo.");
        var disabled = Category(Standard()) with { State = ChannelCategoryState.Disabled };
        Issues(null, disabled).Should().Contain(i => i.Message == "A categoria mudou no canal (Não aceita mais anúncios): escolha de novo.");
        var catalog = Category(Standard()) with { CatalogOnly = true, ListingAllowed = false };
        catalog.Choosable.Should().BeTrue("a só de catálogo pode ser escolhida, com a pendência que aponta o canal");
        Issues(null, catalog).Should().Contain(i => i.Code == "category_catalog_only" && i.Message.Contains("publique pelo Canal de teste") && i.Action == "open_channel");
        Issues(null, Category(Standard()) with { DetailLoaded = false }).Should().Contain(i => i.Code == "category_loading");

        var sheet = ListingSpecSheet.Build(Category(Standard()), Rules, Product(), []);
        Issues(sheet, Category(Standard()), type: "gold", types: [new("classic", "Clássico", null)]).Should().Contain(i => i.Code == "listing_type_unavailable");
        Issues(sheet, Category(Standard()), causes: [new("COLOR", "x", "Cor inválida", true), new(null, "y", "Aviso", false)])
            .Where(i => i.Code == "channel_check").Select(i => i.Message).Should().Equal("Cor inválida");
    }

    [Fact]
    public void Texto_do_canal_sai_sem_html_sem_link_e_cortado()
    {
        ChannelText.Clean("<b>Furadeira</b> <script>x</script> veja https://golpe.example/x e www.site.com", 120).Should().Be("Furadeira x veja e");
        ChannelText.Clean("compre em loja.com.br agora", 120).Should().Be("compre em agora");
        ChannelText.Clean(new string('a', 500), 10).Should().HaveLength(10);
        ChannelText.Clean("   ", 10).Should().BeNull();
    }

    [Fact]
    public void Atributos_lidos_do_canal_sao_limpos_cortados_nos_tetos_e_descartados_quando_malformados()
    {
        var many = Enumerable.Range(0, 450).Select(i => new ChannelAttributeData("A" + i, "Atributo " + i, ChannelAttributeType.Text, [], null, ["required", "desconhecida"], []))
            .ToList();
        many.InsertRange(0, [new ChannelAttributeData("bad id!", "Ruim", ChannelAttributeType.Text, [], null, [], []), new ChannelAttributeData("NONAME", "<b></b>", ChannelAttributeType.Text, [], null, [], [])]);
        many.Insert(2, new ChannelAttributeData("LST", "Lista", ChannelAttributeType.List, ["cm"], null, [],
            Enumerable.Range(0, 600).Select(i => new ChannelAttributeValueData("v" + i, "<i>Valor</i> " + i)).ToList()));

        var (attributes, truncated, discarded) = ChannelCategoryRefresh.Attributes(many);

        attributes.Should().HaveCount(ListingSpecLimits.MaxAttributes);
        truncated.Should().BeTrue();
        attributes[0].Values.Should().HaveCount(ListingSpecLimits.MaxValues);
        attributes[0].Values[0].Name.Should().Be("Valor 0");
        attributes[1].Tags.Should().Equal("required");
        discarded.Should().BeGreaterThan(0);
        attributes.Should().NotContain(a => a.Id == "bad id!" || a.Id == "NONAME");
    }

    private static IReadOnlyList<DraftIssue> Issues(
        SpecSheet? sheet, SpecCategory category, ListingSpecRules? rules = null, ListingCondition condition = ListingCondition.New, int? warranty = 12, int? days = 5,
        string? title = "Furadeira", string? type = "classic", IReadOnlyList<SpecListingType>? types = null, IReadOnlyList<SpecCheckCause>? causes = null) =>
        ListingSpecIssues.Compute(new SpecIssueFacts(rules ?? Rules, "Canal de teste", category.Id, category, sheet, title, false, type, types, condition, warranty, days,
            causes ?? []));
}
