using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;
using Recorder = BemAqui.Integration.Tests.Marketplaces.MercadoLivreStockPriceConnectorTests.Recorder;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-06h1, contrato do conector do Mercado Livre na leitura e no preparo da publicação, sobre respostas <b>montadas</b> a partir dos exemplos públicos (sem
/// banco, sem dado real, ids fictícios; a MKT-06z troca pelas gravadas): limites com fonte (CA 1), perfil nos dois modelos (CA 2), categoria e atributos só com o
/// acesso do aplicativo e com as formas de id (CA 3), preditor (CA 4), obrigatórios condicionais (CA 5), tipos de anúncio da conta (CA 6), mapa dos atributos
/// neutros e conversões (CA 7), foto por bytes (CA 8), descrição (CA 9), respostas malformadas e enormes (CA 10) e erros neutros (CA 11).
/// </summary>
public class MercadoLivrePublishContractTests
{
    private const string Seller = "123456789";
    private const string Token = "APP_USR-EXEMPLO-ACESSO-ml06h1";
    private const string AppToken = "APP_USR-EXEMPLO-APLICATIVO-ml06h1";
    private const string Leaf = "MLB1000601";
    private const string Branch = "MLB1000600";
    private const string Listing = "MLB1000000601";

    private static MercadoLivreConnector Connector(Recorder handler) => new(new HandlerHttpClientFactory(handler));

    private static ChannelCall Call(string seller = Seller) => new(new ChannelAccountRef(Guid.NewGuid(), seller), new BearerCanary(Token), MercadoLivreLimits.Defaults);

    /// <summary>A chamada do job de plataforma: sem conta, com o acesso do aplicativo (como monta o <c>ChannelCategoryRefresh</c>).</summary>
    private static ChannelCall AppCall() => new(new ChannelAccountRef(Guid.Empty, string.Empty), new BearerCanary(AppToken), MercadoLivreLimits.Defaults);

    private static HttpResponseMessage Ok(string json) => FakeMercadoLivre.Json(HttpStatusCode.OK, json);

    private static HttpResponseMessage Status(HttpStatusCode status, string json = "{\"message\":\"<b>texto do canal</b>\",\"error\":\"x\",\"status\":0,\"cause\":[]}") =>
        FakeMercadoLivre.Json(status, json);

    // ---- CA 1: números com fonte

    [Fact]
    public void Numeros_da_publicacao_estao_na_tabela_com_fonte_e_data_e_o_que_falta_leva_a_marca()
    {
        var names = new[]
        {
            nameof(MercadoLivreLimits.PictureContentTypes), nameof(MercadoLivreLimits.PictureMaxBytes), nameof(MercadoLivreLimits.PictureMinSidePx),
            nameof(MercadoLivreLimits.PictureRecommendedSidePx), nameof(MercadoLivreLimits.PredictSuggestions), nameof(MercadoLivreLimits.ManufacturingDaysMax),
            nameof(MercadoLivreLimits.RefurbishedMinWarrantyDays), "PackageUnits", nameof(MercadoLivreLimits.TitleForbiddenTerms), nameof(MercadoLivreLimits.DescriptionMax),
            nameof(MercadoLivreLimits.PublicationsPerDay),
        };
        var rows = MercadoLivreLimits.Table.Where(l => l.ReadOn == MercadoLivreLimits.PublishReadOn).ToList();
        rows.Select(r => r.Name).Should().Contain(names).And.OnlyHaveUniqueItems();
        rows.Should().OnlyContain(r => r.Source.Length > 0 && r.Value.Length > 0);
        rows.Where(r => r.Documented).Should().OnlyContain(r => r.Source.Contains("P1") || r.Source.Contains("P2") || r.Source.Contains("P3") || r.Source.Contains("P4")
            || r.Source.Contains("P5") || r.Source.Contains("P6") || r.Source.Contains("P10") || r.Source.Contains("P12") || r.Source.Contains("P13")
            || r.Source.Contains("regra do ERP"), "todo número documentado aponta a página do 08");
        rows.Where(r => !r.Documented).Select(r => r.Name).Should().BeEquivalentTo([nameof(MercadoLivreLimits.DescriptionMax), nameof(MercadoLivreLimits.PublicationsPerDay)]);

        MercadoLivreLimits.PictureMaxBytes.Should().Be(10L * 1024 * 1024);
        MercadoLivreLimits.PictureMinSidePx.Should().Be(500);
        MercadoLivreLimits.PictureRecommendedSidePx.Should().Be(1200);
        MercadoLivreLimits.PredictSuggestions.Should().Be(3);
        MercadoLivreLimits.ManufacturingDaysMax.Should().Be(60);
        MercadoLivreLimits.RefurbishedMinWarrantyDays.Should().Be(90);
        MercadoLivreLimits.DescriptionMax.Should().Be(5000);
        MercadoLivreLimits.PictureContentTypes.Should().Equal("image/jpeg", "image/png");
        MercadoLivreLimits.TitleForbiddenTerms.Should().Equal("estoque");

        IMarketplaceConnector connector = Connector(new Recorder(_ => throw new InvalidOperationException()));
        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.CategoryPredict).And.HaveFlag(ConnectorCapabilities.ListingValidate)
            .And.HaveFlag(ConnectorCapabilities.PictureUpload);
        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.ListingPublish, "publicar entrou na MKT-06h2");
        connector.CategorySite.Should().Be("MLB");
        connector.CategoryAttributesCalls.Should().Be(2, "atributos e condições de venda: duas chamadas");
        connector.SetDescriptionCalls.Should().Be(2, "POST e, se já existe, PUT");
        connector.SpecRules.MaxSuggestions.Should().Be(3);
        connector.SpecRules.ConditionalNeedsChannelCheck.Should().BeTrue();
        connector.MediaRules.UsesPictures.Should().BeTrue();
        connector.MediaRules.DescriptionMax.Should().Be(5000);
        ConnectorRegistry.Validate([connector]).Should().BeEmpty();
    }

    // ---- CA 2: perfil da conta

    [Fact]
    public async Task Perfil_pela_etiqueta_da_conta_nos_dois_modelos_com_o_token_da_conta()
    {
        var handler = new Recorder(_ => Ok("{\"id\":" + Seller + ",\"nickname\":\"LOJAEXEMPLO\",\"site_id\":\"MLB\",\"tags\":[\"normal\",\"user_product_seller\"]}"));
        var novo = await Connector(handler).GetPublishProfileAsync(Call());
        novo.Value.Should().Be(new PublishProfile(VariationShape.ListingPerVariation, true, null));
        handler.Requests.Should().ContainSingle().Which.Uri.Should().Be("https://api.mercadolibre.com/users/" + Seller);
        handler.Requests[0].Authorization.Should().Be("Bearer " + Token);

        var antigo = await Connector(new Recorder(_ => Ok("{\"id\":" + Seller + ",\"tags\":[\"normal\",\"credits_profile\"]}"))).GetPublishProfileAsync(Call());
        antigo.Value.Should().Be(new PublishProfile(VariationShape.InListing, false, null));

        var semEtiquetas = await Connector(new Recorder(_ => Ok("{\"id\":" + Seller + "}"))).GetPublishProfileAsync(Call());
        semEtiquetas.Value.VariationShape.Should().Be(VariationShape.InListing, "sem a lista, modelo antigo; a recusa por formato fica na 06h2");

        var outro = await Connector(new Recorder(_ => Ok("{\"id\":987654321,\"tags\":[\"user_product_seller\"]}"))).GetPublishProfileAsync(Call());
        Rejected(outro.Error).Code.Should().Be(ConnectorGuard.InvalidValueCode, "resposta de outro vendedor é fora do esperado");

        (await Connector(new Recorder(_ => Status(HttpStatusCode.Forbidden))).GetPublishProfileAsync(Call())).Error.Should().BeOfType<ConnectorError.NotFoundError>(
            "403 no recurso principal vira não encontrado");
    }

    // ---- CA 3: categoria e atributos

    private static string CategoryJson(string id, bool leaf = true, string status = "enabled", bool listingAllowed = true, string[]? tags = null) => new JsonObject
    {
        ["id"] = id,
        ["name"] = "<b>Furadeiras</b> e parafusadeiras",
        ["path_from_root"] = new JsonArray(new JsonObject { ["id"] = "MLB1000000", ["name"] = "Casa" }, new JsonObject { ["id"] = Branch, ["name"] = "Ferramentas" },
            new JsonObject { ["id"] = id, ["name"] = "Furadeiras" }),
        ["children_categories"] = leaf ? new JsonArray()
            : new JsonArray(new JsonObject { ["id"] = Leaf, ["name"] = "Furadeiras" }, new JsonObject { ["id"] = "mlb-ruim", ["name"] = "Fora da forma" }),
        ["tags"] = new JsonArray((tags ?? []).Select(t => (JsonNode)t).ToArray()),
        ["settings"] = new JsonObject
        {
            ["listing_allowed"] = listingAllowed,
            ["status"] = status,
            ["max_title_length"] = 60,
            ["max_pictures_per_item"] = 12,
            ["max_pictures_per_item_var"] = 10,
            ["max_variations_allowed"] = 100,
            ["item_conditions"] = new JsonArray("new", "used", "not_specified"),
        },
    }.ToJsonString();

    [Fact]
    public async Task Categoria_folha_galho_desativada_e_so_de_catalogo_com_o_acesso_do_aplicativo()
    {
        var handler = new Recorder(_ => Ok(CategoryJson(Leaf)));
        var folha = await Connector(handler).GetCategoryAsync(AppCall(), Leaf);
        folha.IsSuccess.Should().BeTrue();
        var category = folha.Value;
        category.Name.Should().Be("Furadeiras e parafusadeiras", "sem HTML");
        category.ListingAllowed.Should().BeTrue();
        category.Enabled.Should().BeTrue();
        category.CatalogOnly.Should().BeFalse();
        category.Children.Should().BeEmpty();
        category.Path.Select(p => p.Id).Should().Equal("MLB1000000", Branch, Leaf);
        (category.MaxTitleLength, category.MaxPictures, category.MaxPicturesPerVariation, category.MaxVariations).Should().Be((60, 12, 10, 100));
        category.Conditions.Should().Equal(ListingCondition.New, ListingCondition.Used);
        category.Site.Should().Be("MLB");
        handler.Requests.Should().ContainSingle().Which.Uri.Should().Be("https://api.mercadolibre.com/categories/" + Leaf);
        handler.Requests[0].Authorization.Should().Be("Bearer " + AppToken, "o cache comum só com o acesso do aplicativo (R-07)");

        var galho = (await Connector(new Recorder(_ => Ok(CategoryJson(Branch, leaf: false)))).GetCategoryAsync(AppCall(), Branch)).Value;
        galho.Children.Select(c => c.Id).Should().Equal(Leaf, string.Empty); // id fora da forma vai vazio: o núcleo descarta e conta

        var desativada = (await Connector(new Recorder(_ => Ok(CategoryJson(Leaf, status: "disabled")))).GetCategoryAsync(AppCall(), Leaf)).Value;
        (desativada.Enabled, desativada.ListingAllowed).Should().Be((false, false), "publicação permitida = listing_allowed e status enabled");

        var catalogo = (await Connector(new Recorder(_ => Ok(CategoryJson(Leaf, tags: ["catalog_only_restricted"])))).GetCategoryAsync(AppCall(), Leaf)).Value;
        catalogo.CatalogOnly.Should().BeTrue();

        // Outra categoria na resposta, id fora da forma e chamada com o token de uma conta: nada sai ou nada vale.
        Rejected((await Connector(new Recorder(_ => Ok(CategoryJson("MLB999")))).GetCategoryAsync(AppCall(), Leaf)).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        var none = new Recorder(_ => throw new InvalidOperationException("não pode sair"));
        Rejected((await Connector(none).GetCategoryAsync(AppCall(), "MLA123")).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        Rejected((await Connector(none).GetCategoryAsync(Call(), Leaf)).Error).Code.Should().Be(MercadoLivreConnector.AppAccessRequiredCode);
        Rejected((await Connector(none).GetCategoryAttributesAsync(Call(), Leaf)).Error).Code.Should().Be(MercadoLivreConnector.AppAccessRequiredCode);
        Rejected((await Connector(none).ListRootCategoriesAsync(Call())).Error).Code.Should().Be(MercadoLivreConnector.AppAccessRequiredCode);
        none.Requests.Should().BeEmpty();

        // 404: a categoria sumiu; 401 e 403 no acesso do aplicativo: do aplicativo.
        (await Connector(new Recorder(_ => Status(HttpStatusCode.NotFound))).GetCategoryAsync(AppCall(), Leaf)).Error.Should().BeOfType<ConnectorError.NotFoundError>();
        (await Connector(new Recorder(_ => Status(HttpStatusCode.Unauthorized))).GetCategoryAsync(AppCall(), Leaf)).Error.Should().BeOfType<ConnectorError.AppUnauthorizedError>();
        (await Connector(new Recorder(_ => Status(HttpStatusCode.Forbidden))).GetCategoryAsync(AppCall(), Leaf)).Error.Should().BeOfType<ConnectorError.AppUnauthorizedError>();
        (await Connector(new Recorder(_ => Status(HttpStatusCode.TooManyRequests))).GetCategoryAsync(AppCall(), Leaf)).Error
            .Should().BeOfType<ConnectorError.RateLimitedError>().Which.Scope.Should().Be(ConnectorScope.App);
    }

    [Fact]
    public async Task Raiz_da_arvore_do_Brasil()
    {
        var handler = new Recorder(_ => Ok("[{\"id\":\"MLB1000000\",\"name\":\"Casa\"},{\"id\":\"MLB1000001\",\"name\":\"<i>Ferramentas</i>\"},{\"id\":\"XYZ\",\"name\":\"Outro\"}]"));
        var roots = await Connector(handler).ListRootCategoriesAsync(AppCall());
        roots.Value.Select(r => (r.Id, r.Name)).Should().Equal(("MLB1000000", "Casa"), ("MLB1000001", "Ferramentas"), (string.Empty, "Outro"));
        handler.Requests.Should().ContainSingle().Which.Uri.Should().Be("https://api.mercadolibre.com/sites/MLB/categories");
    }

    private static JsonObject Attribute(string id, string type, object? tags = null, JsonArray? values = null, JsonArray? units = null, int? maxLength = null)
    {
        var attribute = new JsonObject { ["id"] = id, ["name"] = "Nome de " + id, ["value_type"] = type };
        if (tags is not null)
        {
            attribute["tags"] = JsonSerializer.SerializeToNode(tags);
        }

        if (values is not null)
        {
            attribute["values"] = values;
        }

        if (units is not null)
        {
            attribute["allowed_units"] = units;
        }

        if (maxLength is not null)
        {
            attribute["value_max_length"] = maxLength;
        }

        return attribute;
    }

    private static JsonArray Values(params (string Id, string Name)[] values) =>
        new(values.Select(v => (JsonNode)new JsonObject { ["id"] = v.Id, ["name"] = v.Name }).ToArray());

    private static JsonArray Units(params string[] units) => new(units.Select(u => (JsonNode)new JsonObject { ["id"] = u, ["name"] = u }).ToArray());

    private static string AttributesJson() => new JsonArray(
        Attribute("BRAND", "string", new { required = true }, Values(("1000201", "Ferrax"), ("1000202", "<script>x</script>Bosch"))),
        Attribute("MODEL", "string", new { required = true }, maxLength: 60),
        Attribute("GTIN", "string", new { conditional_required = true, variation_attribute = true }),
        Attribute("SELLER_SKU", "string", new { variation_attribute = true }),
        Attribute("ITEM_CONDITION", "list", new { required = true }, Values(("2230284", "Novo"), ("2230581", "Usado"), ("2230582", "Recondicionado"))),
        Attribute("VOLTAGE", "list", new[] { "allow_variations", "catalog_required" }, Values(("1000301", "110V"), ("1000302", "220V"))),
        Attribute("POWER", "number_unit", null, units: Units("W", "kW")),
        Attribute("IS_KIT", "boolean", new { hidden = true }, Values(("242085", "Sim"), ("242084", "Não"))),
        Attribute("WEIGHT_INFO", "number", new { inferred = true }),
        Attribute("SELLER_PACKAGE_WEIGHT", "number_unit", null, units: Units("g", "kg")),
        Attribute("SELLER_PACKAGE_HEIGHT", "number_unit", null, units: Units("cm")),
        Attribute("SELLER_PACKAGE_WIDTH", "number_unit", null, units: Units("cm")),
        Attribute("SELLER_PACKAGE_LENGTH", "number_unit", null, units: Units("cm")),
        Attribute("ITEM_ID", "string", new { read_only = true }),
        Attribute("bad-id", "string"),
        Attribute("GRID", "grid_id"),
        "não é objeto").ToJsonString();

    private static string SaleTermsJson() => new JsonArray(
        Attribute("WARRANTY_TYPE", "list", null, Values(("2230280", "Garantia do vendedor"), ("6150835", "Sem garantia"))),
        Attribute("WARRANTY_TIME", "number_unit", null, units: Units("dias", "meses", "anos")),
        Attribute("MANUFACTURING_TIME", "number_unit", null, units: Units("dias")),
        Attribute("INVOICE", "list", null, Values(("6891885", "Fatura A")))).ToJsonString();

    [Fact]
    public async Task Atributos_e_condicoes_de_venda_em_duas_chamadas_com_tipos_etiquetas_e_formas()
    {
        var handler = new Recorder(r => r.RequestUri!.AbsolutePath.EndsWith("/sale_terms", StringComparison.Ordinal) ? Ok(SaleTermsJson()) : Ok(AttributesJson()));
        var read = await Connector(handler).GetCategoryAttributesAsync(AppCall(), Leaf);
        read.IsSuccess.Should().BeTrue();
        handler.Requests.Select(r => r.Uri).Should().Equal("https://api.mercadolibre.com/categories/" + Leaf + "/attributes",
            "https://api.mercadolibre.com/categories/" + Leaf + "/sale_terms");
        handler.Requests.Should().OnlyContain(r => r.Authorization == "Bearer " + AppToken);
        var byId = read.Value.Where(a => a.Id.Length > 0).ToDictionary(a => a.Id);

        byId.Keys.Should().NotContain("ITEM_ID", "read_only não se envia").And.NotContain("INVOICE", "só garantia e prazo das condições de venda");
        read.Value.Count(a => a.Id.Length == 0).Should().Be(3, "id fora da forma, tipo desconhecido e item que não é objeto: o núcleo descarta e conta");
        byId["BRAND"].Type.Should().Be(ChannelAttributeType.Text);
        byId["BRAND"].Tags.Should().Equal(ChannelAttributeTags.Required);
        byId["BRAND"].Values.Select(v => v.Name).Should().Equal("Ferrax", "x Bosch"); // sem HTML: a marca vira texto
        byId["MODEL"].MaxLength.Should().Be(60);
        byId["MODEL"].Tags.Should().Contain(ChannelAttributeTags.Identifier);
        byId["GTIN"].Tags.Should().BeEquivalentTo([ChannelAttributeTags.ConditionalRequired, ChannelAttributeTags.VariationAttribute, ChannelAttributeTags.Identifier]);
        byId["VOLTAGE"].Tags.Should().Equal(ChannelAttributeTags.AllowVariations); // lista de textos também vale; catalog_required fica fora da lista fechada
        byId["POWER"].Type.Should().Be(ChannelAttributeType.NumberUnit);
        byId["POWER"].Units.Should().Equal("W", "kW");
        byId["IS_KIT"].Type.Should().Be(ChannelAttributeType.Boolean);
        byId["IS_KIT"].Tags.Should().Equal(ChannelAttributeTags.Hidden);
        byId["WEIGHT_INFO"].Tags.Should().Equal(ChannelAttributeTags.Inferred);
        byId["SELLER_PACKAGE_WEIGHT"].Type.Should().Be(ChannelAttributeType.Number, "a embalagem vai como texto numérico sem unidade");
        byId["SELLER_PACKAGE_WEIGHT"].Units.Should().BeEmpty();
        byId["WARRANTY_TIME"].Units.Should().Equal("dias", "meses", "anos");
        byId["MANUFACTURING_TIME"].Type.Should().Be(ChannelAttributeType.NumberUnit);

        // O núcleo (CA 1 e 13 da 06b) aceita o que o conector devolveu e conta os descartados.
        var (kept, truncated, discarded) = ChannelCategoryRefresh.Attributes(read.Value);
        truncated.Should().BeFalse();
        discarded.Should().Be(3);
        kept.Should().HaveCount(byId.Count);

        // Sem condições de venda (404 na segunda chamada): só os atributos. Falha na primeira: a segunda nem sai.
        var noTerms = new Recorder(r => r.RequestUri!.AbsolutePath.EndsWith("/sale_terms", StringComparison.Ordinal) ? Status(HttpStatusCode.NotFound) : Ok(AttributesJson()));
        (await Connector(noTerms).GetCategoryAttributesAsync(AppCall(), Leaf)).Value.Should().NotContain(a => a.Id == "WARRANTY_TIME");
        var failing = new Recorder(_ => Status(HttpStatusCode.InternalServerError));
        (await Connector(failing).GetCategoryAttributesAsync(AppCall(), Leaf)).Error.Should().BeOfType<ConnectorError.TransientError>();
        failing.Requests.Should().ContainSingle();
    }

    // ---- CA 7: mapa dos atributos neutros e conversões

    [Fact]
    public async Task Mapa_dos_atributos_neutros_preenche_do_produto_com_as_unidades_do_canal()
    {
        var handler = new Recorder(r => r.RequestUri!.AbsolutePath.EndsWith("/sale_terms", StringComparison.Ordinal) ? Ok(SaleTermsJson()) : Ok(AttributesJson()));
        var attributes = (await Connector(handler).GetCategoryAttributesAsync(AppCall(), Leaf)).Value.Where(a => a.Id.Length > 0)
            .Select(a => new SpecFeature(a.Id, a.Name, a.Type, a.Units, a.MaxLength, a.Tags, a.Values.Select(v => new SpecValue(v.Id, v.Name)).ToList())).ToList();
        var category = new SpecCategory(Leaf, "Furadeiras", "Casa > Ferramentas > Furadeiras", true, true, false, ChannelCategoryState.Active, null, 60,
            [ListingCondition.New, ListingCondition.Used], true, DateTimeOffset.UnixEpoch, attributes);
        var rules = MercadoLivrePublish.Rules;
        var product = new SpecProduct("Ferrax", "7891234567895", "FX-200", 1235, 12.5m, 30m, 45m, ListingCondition.New, 12, 0);

        var sheet = ListingSpecSheet.Build(category, rules, product, []);
        var field = sheet.Fields.ToDictionary(f => f.Attribute.Id);
        field["BRAND"].ValueId.Should().Be("1000201", "a marca casa pelo nome da lista");
        field["GTIN"].Value.Should().Be("7891234567895");
        field["SELLER_SKU"].Value.Should().Be("FX-200", "SKU no SELLER_SKU, nunca em seller_custom_field");
        field["SELLER_PACKAGE_WEIGHT"].Should().Match<SpecField>(f => f.Value == "1235" && f.Unit == null && f.Required, "gramas inteiros, sem unidade, exigido pelo envio");
        field["SELLER_PACKAGE_HEIGHT"].Should().Match<SpecField>(f => f.Value == "12.5" && f.Unit == null && f.Required);
        field["SELLER_PACKAGE_LENGTH"].Value.Should().Be("45");
        field["ITEM_CONDITION"].ValueId.Should().Be("2230284", "novo pelo id da categoria");
        field["WARRANTY_TIME"].Should().Match<SpecField>(f => f.Value == "12" && f.Unit == "meses");
        field["MANUFACTURING_TIME"].Should().Match<SpecField>(f => f.Value == "0" && f.Unit == "dias" && f.Required, "o prazo vai sempre; 0 = pronto para despachar");
        field.Should().NotContainKey("IS_KIT", "escondido não aparece");
        field["WEIGHT_INFO"].Locked.Should().BeTrue("inferido aparece travado");
        ListingSpecSheet.IsRememberable(field["GTIN"].Attribute, rules).Should().BeFalse("código de barras identifica o produto");
        ListingSpecSheet.IsRememberable(field["WARRANTY_TYPE"].Attribute, rules).Should().BeTrue("o tipo de garantia vem lembrado da última ficha da categoria");

        // Arredondamento do peso (08 §3: gramas inteiros) e prazo sem dado do produto: falta, com o caminho para o produto.
        SpecConversions.Convert(NeutralField.WeightG, 1234.5m, SpecUnit.Grams).Should().Be(1235m);
        SpecConversions.Convert(NeutralField.WeightG, 1234.4m, SpecUnit.Grams).Should().Be(1234m);
        var semPrazo = ListingSpecSheet.Build(category, rules, product with { ManufacturingDays = null }, []);
        var facts = new SpecIssueFacts(rules, "Mercado Livre", Leaf, category, semPrazo, "Furadeira", false, "gold_special", null, ListingCondition.New, 12, null, []);
        ListingSpecIssues.Compute(facts).Should().Contain(i => i.Code == "product_data_missing" && i.Message == "Falta o prazo de fabricação do produto.");
        ListingSpecIssues.Compute(facts with { ManufacturingDays = 61 }).Should().Contain(i => i.Code == "manufacturing_too_long");
        ListingSpecIssues.Compute(facts with { Condition = ListingCondition.Refurbished, WarrantyMonths = 2 }).Should().Contain(i => i.Code == "warranty_too_short");
    }

    // ---- CA 5: obrigatórios condicionais

    [Fact]
    public async Task Condicionais_viram_pendencia_e_sem_conferencia_a_ficha_nao_fica_pronta()
    {
        var handler = new Recorder(_ => Ok("{\"required_attributes\":[{\"id\":\"GTIN\",\"name\":\"<b>Código universal</b>\"},{\"id\":\"BRAND\",\"name\":\"Marca\"},\"bad id\"]}"));
        var draft = new ListingDraftData("Furadeira", null, Leaf, [new ListingDraftFeature("BRAND", "1000201", null), new ListingDraftFeature("bad-id", null, "x")],
            ListingCondition.New, 12, 0, "gold_special", [], "FX-200", 150m, 3, []);
        var result = await Connector(handler).ValidateListingAsync(Call(), draft);
        // B6: o nome que veio na resposta não vai à pendência (o núcleo troca pelo nome do cache).
        result.Value.Should().ContainSingle().Which.Should().Be(new ListingCheckCauseData("GTIN", ListingSpecIssues.ConditionalRequiredCode,
            "Falta preencher \"GTIN\": o canal exige para este produto.", true));
        // MKT-06h2: depois dos condicionais, a ficha inteira vai a POST /items/validate (2xx sem causa aqui).
        handler.Requests.Select(r => r.Uri).Should().Equal("https://api.mercadolibre.com/categories/" + Leaf + "/attributes/conditional",
            "https://api.mercadolibre.com/items/validate");
        var sent = handler.Requests[0];
        sent.Method.Should().Be(HttpMethod.Post);
        sent.Authorization.Should().Be("Bearer " + Token, "o que é por conta vai com o token da conta, nunca ao cache");
        JsonNode.Parse(sent.Body!)!.ToJsonString().Should().Be("{\"attributes\":[{\"id\":\"BRAND\",\"value_id\":\"1000201\"}]}", "sem preço, SKU nem id fora da forma");

        (await Connector(new Recorder(_ => Ok("{\"required_attributes\":[]}"))).ValidateListingAsync(Call(), draft)).Value.Should().BeEmpty();
        (await Connector(new Recorder(_ => Status(HttpStatusCode.ServiceUnavailable))).ValidateListingAsync(Call(), draft)).Error.Should().BeOfType<ConnectorError.TransientError>();
        Rejected((await Connector(new Recorder(_ => Ok("[]"))).ValidateListingAsync(Call(), draft)).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);

        // Sem a resposta do canal para o conteúdo de agora, a ficha tem a pendência e não fica "Pronta"; com ela, a pendência sai.
        var gtin = new SpecFeature("GTIN", "Código universal", ChannelAttributeType.Text, [], null, [ChannelAttributeTags.ConditionalRequired], []);
        var category = new SpecCategory(Leaf, "Furadeiras", "Casa > Furadeiras", true, true, false, ChannelCategoryState.Active, null, 60, [], true, DateTimeOffset.UnixEpoch, [gtin]);
        var sheet = ListingSpecSheet.Build(category, MercadoLivrePublish.Rules, new SpecProduct(null, null, null, null, null, null, null, ListingCondition.New, null, 0), []);
        var facts = new SpecIssueFacts(MercadoLivrePublish.Rules, "Mercado Livre", Leaf, category, sheet, "Furadeira", false, "gold_special", null, ListingCondition.New, null, 0, []);
        ListingSpecIssues.Compute(facts).Should().ContainSingle().Which.Should().Match<DraftIssue>(i => i.Code == ListingSpecIssues.ConditionalCheckCode
            && i.Message == "Não deu para conferir os obrigatórios condicionais: tente de novo." && i.Action == ListingSpecIssues.Actions.CheckChannel);
        ListingSpecIssues.Compute(facts with { ChannelChecked = true }).Should().BeEmpty();
        ListingSpecIssues.Compute(facts with { Rules = MercadoLivrePublish.Rules with { ConditionalNeedsChannelCheck = false } }).Should().BeEmpty("só quando o conector declara");

        // A causa do canal vira pendência com o nome do cache da categoria; sem o atributo no cache, o id. Nunca o nome da resposta.
        var causes = new List<SpecCheckCause>
        {
            new("GTIN", ListingSpecIssues.ConditionalRequiredCode, "Falta preencher \"<b>nome do canal</b>\"", true),
            new("OTHER_X", ListingSpecIssues.ConditionalRequiredCode, "Falta preencher \"nome do canal\"", true),
        };
        ListingSpecIssues.Compute(facts with { ChannelChecked = true, Causes = causes }).Select(i => i.Message).Should().BeEquivalentTo(
            "Falta preencher \"Código universal\": o canal exige para este produto.", "Falta preencher \"OTHER_X\": o canal exige para este produto.");
    }

    // ---- revisão de segurança: B1 (fim de texto), B3 (medidor) e B5 (o que é por conta não sai com o acesso do aplicativo)

    [Fact]
    public async Task Id_com_quebra_de_linha_no_fim_nao_passa_pela_forma()
    {
        var none = new Recorder(_ => throw new InvalidOperationException("não pode sair"));
        Rejected((await Connector(none).GetCategoryAsync(AppCall(), Leaf + "\n")).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        Rejected((await Connector(none).GetCategoryAttributesAsync(AppCall(), Leaf + "\n")).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        Rejected((await Connector(none).ListListingTypesAsync(Call(), Leaf + "\n")).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        none.Requests.Should().BeEmpty();
        MercadoLivrePublish.IsCategoryId(Leaf + "\n").Should().BeFalse();
        Rejected((await Connector(new Recorder(_ => Ok("{\"id\":\"123456-MLB1000000701_122026\\n\"}"))).UploadPictureAsync(Call(), Jpeg, "image/jpeg")).Error).Code
            .Should().Be(ConnectorGuard.InvalidValueCode);
    }

    [Fact]
    public async Task Medidor_conta_so_as_chamadas_que_sairam_nas_leituras_de_categoria()
    {
        IMarketplaceConnector ok = Connector(new Recorder(r => r.RequestUri!.AbsolutePath.EndsWith("/sale_terms", StringComparison.Ordinal) ? Ok(SaleTermsJson()) : Ok(AttributesJson())));
        var both = new ChannelCallMeter();
        (await ok.GetCategoryAttributesAsync(AppCall(), Leaf, both)).IsSuccess.Should().BeTrue();
        both.Made.Should().Be(2);

        IMarketplaceConnector failing = Connector(new Recorder(_ => Status(HttpStatusCode.InternalServerError)));
        var first = new ChannelCallMeter();
        (await failing.GetCategoryAttributesAsync(AppCall(), Leaf, first)).IsSuccess.Should().BeFalse();
        first.Made.Should().Be(1, "a segunda nem sai: o job devolve uma à cota");

        IMarketplaceConnector none = Connector(new Recorder(_ => throw new InvalidOperationException("não pode sair")));
        var refused = new ChannelCallMeter();
        (await none.GetCategoryAsync(Call(), Leaf, refused)).IsSuccess.Should().BeFalse();
        (await none.GetCategoryAttributesAsync(Call(), Leaf, refused)).IsSuccess.Should().BeFalse();
        (await none.ListRootCategoriesAsync(Call(), refused)).IsSuccess.Should().BeFalse();
        (await none.GetCategoryAsync(AppCall(), "MLA1", refused)).IsSuccess.Should().BeFalse();
        refused.Made.Should().Be(0, "recusa antes da chamada não gasta cota");

        var category = new ChannelCallMeter();
        (await Connector(new Recorder(_ => Ok(CategoryJson(Leaf)))).GetCategoryAsync(AppCall(), Leaf, category)).IsSuccess.Should().BeTrue();
        category.Made.Should().Be(1);
    }

    [Fact]
    public async Task O_que_e_por_conta_nao_sai_com_o_acesso_do_aplicativo()
    {
        var none = new Recorder(_ => throw new InvalidOperationException("não pode sair"));
        var draft = new ListingDraftData("Furadeira", null, Leaf, [], ListingCondition.New, 12, 0, "gold_special", [], "FX-200", 150m, 3, []);
        var meter = new ChannelCallMeter();
        var errors = new ConnectorError?[]
        {
            (await Connector(none).PredictCategoryAsync(AppCall(), "Furadeira", 3)).Error,
            (await Connector(none).ListListingTypesAsync(AppCall(), Leaf)).Error,
            (await Connector(none).ValidateListingAsync(AppCall(), draft)).Error,
            (await Connector(none).UploadPictureAsync(AppCall(), Jpeg, "image/jpeg")).Error,
            (await Connector(none).SetDescriptionAsync(AppCall(), Listing, "Texto")).Error,
            (await Connector(none).SetDescriptionAsync(AppCall(), Listing, "Texto", meter)).Error,
        };
        errors.Should().OnlyContain(e => e is ConnectorError.RejectedError && ((ConnectorError.RejectedError)e).Code == MercadoLivreConnector.AccountAccessRequiredCode);
        none.Requests.Should().BeEmpty();
        meter.Made.Should().Be(0);
    }

    // ---- CA 4 e 6: preditor e tipos de anúncio, por conta

    [Fact]
    public async Task Preditor_com_titulo_limpo_e_cortado_tres_sugestoes_e_o_token_da_conta()
    {
        var handler = new Recorder(_ => Ok("[{\"domain_id\":\"MLB-DRILLS\",\"domain_name\":\"Furadeiras\",\"category_id\":\"" + Leaf + "\",\"category_name\":\"<b>Furadeiras</b>\"},"
            + "{\"domain_id\":\"MLB-X\",\"category_id\":\"mlb1\",\"category_name\":\"Ruim\"},{\"category_id\":\"" + Branch + "\",\"category_name\":\"Ferramentas\"}]"));
        var title = "Furadeira\u0007 de impacto " + new string('x', 300);
        var result = await Connector(handler).PredictCategoryAsync(Call(), title, 3);
        result.Value.Should().Equal(new CategoryPredictionData(Leaf, "Furadeiras", null), new CategoryPredictionData(Branch, "Ferramentas", null));
        var uri = new Uri(handler.Requests.Should().ContainSingle().Subject.Uri);
        uri.AbsolutePath.Should().Be("/sites/MLB/domain_discovery/search");
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        query["limit"].Should().Be("3");
        query["q"].Should().HaveLength(200).And.StartWith("Furadeira de impacto").And.NotContain("\u0007");
        handler.Requests[0].Authorization.Should().Be("Bearer " + Token);

        (await Connector(new Recorder(_ => Ok("[]"))).PredictCategoryAsync(Call(), "Furadeira", 3)).Value.Should().BeEmpty("nenhuma sugestão: escolha na árvore");
        new Uri((await RequestOf(c => c.PredictCategoryAsync(Call(), "Furadeira", 50))).Uri).Query.Should().Contain("limit=8", "o canal aceita de 1 a 8");
        (await Connector(new Recorder(_ => Status(HttpStatusCode.Unauthorized))).PredictCategoryAsync(Call(), "Furadeira", 3)).Error.Should().BeOfType<ConnectorError.UnauthorizedError>();
        Rejected((await Connector(new Recorder(_ => Status(HttpStatusCode.Forbidden))).PredictCategoryAsync(Call(), "Furadeira", 3)).Error).Code
            .Should().Be(MercadoLivreConnector.PublishForbiddenCode, "403 fora do recurso principal é recusa, não 'não existe'");
        (await Connector(new Recorder(_ => Status(HttpStatusCode.TooManyRequests))).PredictCategoryAsync(Call(), "Furadeira", 3)).Error.Should().BeOfType<ConnectorError.RateLimitedError>();
    }

    [Fact]
    public async Task Tipos_de_anuncio_da_conta_e_da_categoria_com_o_nome_de_tela()
    {
        var handler = new Recorder(_ => Ok("[{\"site_id\":\"MLB\",\"id\":\"gold_special\",\"name\":\"<b>Clásica</b>\"},{\"id\":\"gold_pro\",\"name\":\"Premium\"},"
            + "{\"id\":\"free\",\"name\":\"Gratuita\"},{\"id\":\"silver\",\"name\":\"Prata\"},{\"id\":\"<x>\"}]"));
        var result = await Connector(handler).ListListingTypesAsync(Call(), Leaf);
        result.Value.Should().Equal(new ListingTypeData("gold_special", "Clássico", null), new ListingTypeData("gold_pro", "Premium", null), new ListingTypeData("free", "Grátis", null));
        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Uri.Should().Be("https://api.mercadolibre.com/users/" + Seller + "/available_listing_types?category_id=" + Leaf);
        sent.Authorization.Should().Be("Bearer " + Token, "por conta, nunca pelo cache comum (R-07)");
        (await Connector(new Recorder(_ => Ok("{\"available\":[{\"id\":\"gold_pro\"}]}"))).ListListingTypesAsync(Call(), Leaf)).Value.Should().ContainSingle()
            .Which.Name.Should().Be("Premium");
        Rejected((await Connector(new Recorder(_ => throw new InvalidOperationException())).ListListingTypesAsync(Call(), "MLB1&x=1")).Error).Code
            .Should().Be(ConnectorGuard.InvalidValueCode);
    }

    // ---- CA 8: foto pelos bytes

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46];

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00];

    [Fact]
    public async Task Foto_vai_pelos_bytes_e_so_o_id_volta_sem_as_urls_do_canal()
    {
        var handler = new Recorder(_ => Ok("{\"id\":\"123456-MLB1000000701_122026\",\"max_size\":\"1200x1200\",\"variations\":[{\"size\":\"500x500\","
            + "\"url\":\"http://http2.mlstatic.com/D_123456-MLB1000000701_122026-O.jpg\",\"secure_url\":\"https://http2.mlstatic.com/D_123456-MLB1000000701_122026-O.jpg\"}]}"));
        var result = await Connector(handler).UploadPictureAsync(Call(), Jpeg, "image/jpeg");
        result.Value.Should().Be(new ChannelPictureData("123456-MLB1000000701_122026"));
        typeof(ChannelPictureData).GetProperties().Select(p => p.Name).Should().Equal(nameof(ChannelPictureData.PictureId)); // nenhuma URL do canal chega ao núcleo
        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Post);
        sent.Uri.Should().Be("https://api.mercadolibre.com/pictures/items/upload");
        sent.Authorization.Should().Be("Bearer " + Token);
        sent.Body.Should().Contain("name=file").And.Contain("Content-Type: image/jpeg").And.NotContain("source");

        (await Connector(new Recorder(_ => Ok("{\"id\":\"999-MLB1_1\"}"))).UploadPictureAsync(Call(), Png, "image/png")).IsSuccess.Should().BeTrue();

        // Fora do formato: recusada antes da chamada (outro tipo, assinatura que não bate, vazia, acima de 10 MB).
        var none = new Recorder(_ => throw new InvalidOperationException("não pode sair"));
        foreach (var (bytes, type) in new (byte[], string)[]
                 {
                     (Jpeg, "image/webp"), (Png, "image/jpeg"), ([], "image/png"), ("GIF89a"u8.ToArray(), "image/gif"),
                     (Jpeg.Concat(new byte[MercadoLivreLimits.PictureMaxBytes]).ToArray(), "image/jpeg"),
                 })
        {
            var refused = Rejected((await Connector(none).UploadPictureAsync(Call(), bytes, type)).Error);
            refused.Code.Should().Be("format");
            ConnectorGuard.CheckError(refused).Should().Be(refused, "código e mensagem passam pela conferência do núcleo");
        }

        none.Requests.Should().BeEmpty();

        // Id fora da forma e recusa do canal: nada do corpo vai à mensagem.
        Rejected((await Connector(new Recorder(_ => Ok("{\"id\":\"https://exemplo/x.jpg\"}"))).UploadPictureAsync(Call(), Jpeg, "image/jpeg")).Error).Code
            .Should().Be(ConnectorGuard.InvalidValueCode);
        var refusedByChannel = Rejected((await Connector(new Recorder(_ => Status(HttpStatusCode.BadRequest))).UploadPictureAsync(Call(), Jpeg, "image/jpeg")).Error);
        refusedByChannel.Code.Should().Be(MercadoLivreConnector.PictureRefusedCode);
        refusedByChannel.SafeMessage.Should().NotContain("texto do canal");
    }

    // ---- CA 9: descrição

    [Fact]
    public async Task Descricao_em_texto_simples_cria_e_troca_quando_ja_existe_contando_as_chamadas()
    {
        var handler = new Recorder(_ => FakeMercadoLivre.Json(HttpStatusCode.Created, "{\"text\":\"\",\"plain_text\":\"eco\"}"));
        var meter = new ChannelCallMeter();
        var ok = await Connector(handler).SetDescriptionAsync(Call(), Listing, "Linha 1\r\nLinha 2\u0000 fim", meter);
        ok.Value.Accepted.Should().BeTrue();
        meter.Made.Should().Be(1);
        var post = handler.Requests.Should().ContainSingle().Subject;
        post.Method.Should().Be(HttpMethod.Post);
        post.Uri.Should().Be("https://api.mercadolibre.com/items/" + Listing + "/description");
        JsonNode.Parse(post.Body!)!["plain_text"]!.GetValue<string>().Should().Be("Linha 1\nLinha 2 fim");

        var both = new Recorder(r => r.Method == HttpMethod.Post
            ? Status(HttpStatusCode.BadRequest, "{\"message\":\"x\",\"error\":\"item.description.already_exists\",\"status\":400,\"cause\":[]}")
            : Ok("{\"plain_text\":\"eco\"}"));
        var twice = new ChannelCallMeter();
        (await Connector(both).SetDescriptionAsync(Call(), Listing, "Texto", twice)).Value.Accepted.Should().BeTrue();
        both.Requests.Select(r => r.Method).Should().Equal(HttpMethod.Post, HttpMethod.Put);
        twice.Made.Should().Be(2);

        var refusing = new Recorder(_ => Status(HttpStatusCode.BadRequest, "{\"message\":\"<b>texto do canal</b>\",\"error\":\"validation_error\",\"status\":400,\"cause\":[]}"));
        var refused = Rejected((await Connector(refusing).SetDescriptionAsync(Call(), Listing, "Texto")).Error);
        refused.Code.Should().Be(MercadoLivreConnector.DescriptionRefusedCode);
        refused.SafeMessage.Should().NotContain("texto do canal");
        refusing.Requests.Should().ContainSingle("recusa comum não tenta o PUT");

        (await Connector(new Recorder(_ => Status(HttpStatusCode.Forbidden))).SetDescriptionAsync(Call(), Listing, "Texto")).Error.Should().BeOfType<ConnectorError.NotFoundError>(
            "o anúncio é o recurso principal");
        (await Connector(new Recorder(_ => Status(HttpStatusCode.Unauthorized))).SetDescriptionAsync(Call(), Listing, "Texto")).Error.Should().BeOfType<ConnectorError.UnauthorizedError>();
        Rejected((await Connector(new Recorder(_ => throw new InvalidOperationException())).SetDescriptionAsync(Call(), "MLB1/../x", "Texto")).Error).Code
            .Should().Be(ConnectorGuard.InvalidValueCode);
    }

    // ---- CA 10: respostas malformadas e enormes

    [Fact]
    public async Task Resposta_enorme_ou_malformada_e_recusada_sem_repassar_o_corpo()
    {
        var huge = "[" + string.Join(',', Enumerable.Repeat("{\"category_id\":\"" + Leaf + "\",\"category_name\":\"" + new string('a', 200) + "\"}", 400)) + "]";
        Rejected((await Connector(new Recorder(_ => Ok(huge))).PredictCategoryAsync(Call(), "Furadeira", 3)).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode,
            "acima do teto do corpo, nada é lido");
        foreach (var body in new[] { "<html>oi</html>", "{\"id\":", "\"texto\"", "{\"id\":" + Seller + ",\"tags\":\"user_product_seller\"}" })
        {
            var profile = await Connector(new Recorder(_ => Ok(body))).GetPublishProfileAsync(Call());
            if (profile.IsSuccess)
            {
                profile.Value.VariationShape.Should().Be(VariationShape.InListing, "etiquetas fora de lista não valem");
            }
            else
            {
                Rejected(profile.Error).SafeMessage.Should().Be(ConnectorGuard.InvalidValueMessage);
            }
        }

        var longName = (await Connector(new Recorder(_ => Ok("[{\"id\":\"MLB1\",\"name\":\"" + new string('n', 5000) + " https://exemplo.com.br/x\"}]")))
            .ListRootCategoriesAsync(AppCall())).Value.Single().Name;
        longName.Length.Should().BeLessThanOrEqualTo(ListingSpecLimits.NameMax);
        longName.Should().NotContain("https");
    }

    // ---- arquitetura: sem foto por endereço no conector (R-02)

    [Fact]
    public void Conector_nao_tem_caminho_de_foto_por_source()
    {
        var folder = Path.Combine(MercadoLivreSamples.RepositoryRoot(), "src", "Modules", "Marketplaces", "BemAqui.Marketplaces.Infrastructure", "Connectors", "MercadoLivre");
        foreach (var file in Directory.EnumerateFiles(folder, "*.cs"))
        {
            File.ReadAllText(file).Should().NotContain("\"source\"", Path.GetFileName(file) + ": foto só pelos bytes (R-02)");
        }
    }

    private static async Task<MercadoLivreStockPriceConnectorTests.Received> RequestOf(Func<MercadoLivreConnector, Task> act)
    {
        var handler = new Recorder(_ => Ok("[]"));
        await act(Connector(handler));
        return handler.Requests.Single();
    }

    private static ConnectorError.RejectedError Rejected(ConnectorError? error) => error.Should().BeOfType<ConnectorError.RejectedError>().Subject;
}
