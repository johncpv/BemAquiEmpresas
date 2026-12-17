using System.Net;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;
using Recorder = BemAqui.Integration.Tests.Marketplaces.MercadoLivreStockPriceConnectorTests.Recorder;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-06h2, contrato do conector do Mercado Livre na escrita da publicação, sobre respostas <b>montadas</b> a partir dos exemplos públicos (08-achados §1, §7 e
/// §8, "Validações", "Gerenciar moderações" e "Custos por vender"; sem banco, sem dado real, ids fictícios; a MKT-06z troca pelas gravadas): validar com as
/// causas (CA 1), criar nos dois modelos (CA 2 e 3), preço nunca ajustado (CA 4), criação incerta (CA 5), procura pelo SKU (CA 6), revisão por subsituação
/// (CA 7), etiquetas de qualidade (CA 8), custo de vender (CA 9), travas (CA 10), editar por campo (CA 11), situação (CA 12), respostas malformadas (CA 13) e
/// erros (CA 14). Nenhum teste fala com o canal.
/// </summary>
public class MercadoLivrePublishWriteContractTests
{
    private const string Seller = "123456789";
    private const string Other = "987654321";
    private const string Token = "APP_USR-EXEMPLO-ACESSO-ml06h2";
    private const string Leaf = "MLB1000601";
    private const string Listing = "MLB2000000601";
    private const string Picture = "123456-MLB2000000701_122026";
    private const string Picture2 = "123457-MLB2000000702_122026";
    private const string Api = "https://api.mercadolibre.com";

    private static MercadoLivreConnector Connector(Recorder handler) => new(new HandlerHttpClientFactory(handler));

    private static ChannelCall Call() => new(new ChannelAccountRef(Guid.NewGuid(), Seller), new BearerCanary(Token), MercadoLivreLimits.Defaults);

    private static HttpResponseMessage Ok(string json, HttpStatusCode status = HttpStatusCode.OK) => FakeMercadoLivre.Json(status, json);

    private static HttpResponseMessage Status(HttpStatusCode status) => FakeMercadoLivre.Json(status, "{\"message\":\"<b>texto</b>\",\"error\":\"x\",\"status\":0,\"cause\":[]}");

    private static readonly Recorder None = new(_ => throw new InvalidOperationException("não pode sair"));

    private static ConnectorError.RejectedError Rejected(ConnectorError? error) => error.Should().BeOfType<ConnectorError.RejectedError>().Subject;

    private static ListingDraftData Draft(string? title = "Furadeira de impacto", string? group = null, decimal price = 150m, IReadOnlyList<ListingDraftVariationData>? variations = null) =>
        new(title, group, Leaf, [new ListingDraftFeature("BRAND", "1000201", null), new ListingDraftFeature("SELLER_SKU", null, "SKU-DA-FICHA"),
                new ListingDraftFeature("WARRANTY_TIME", null, "12 meses"), new ListingDraftFeature("SELLER_PACKAGE_WEIGHT", null, "900 g")],
            ListingCondition.New, 12, 0, "gold_special", [Picture], "FX-200", price, 3, variations ?? [])
        {
            Package = new ListingDraftPackage(1200, 10m, 20.5m, 30m),
        };

    private static ListingDraftVariationData Variant(string sku, string color, string? picture = null) =>
        new(sku, [new ListingDraftFeature("COLOR", null, color)], picture is null ? [] : [picture], 150m, 2) { Barcode = "7890000000017" };

    private static JsonObject Item(string id = Listing, string seller = Seller, string status = "active", params string[] sub)
    {
        var item = FakeMercadoLivre.Item(id, seller, sku: "FX-200");
        item["status"] = status;
        item["sub_status"] = new JsonArray(sub.Select(s => (JsonNode)s).ToArray());
        item["category_id"] = Leaf;
        item["listing_type_id"] = "gold_special";
        item["date_created"] = "2026-12-17T10:00:00.000-03:00";
        item["pictures"] = new JsonArray(new JsonObject { ["id"] = Picture, ["url"] = "http://exemplo.invalid/foto.jpg" });
        return item;
    }

    // ---- quota declarada igual às chamadas reais

    [Fact]
    public void Capacidades_e_chamadas_declaradas_da_escrita()
    {
        IMarketplaceConnector connector = Connector(None);
        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.ListingPublish).And.HaveFlag(ConnectorCapabilities.ListingValidate)
            .And.HaveFlag(ConnectorCapabilities.ListingEdit).And.HaveFlag(ConnectorCapabilities.ListingStatus);
        connector.ValidateListingCalls.Should().Be(2);
        connector.FindListingsCalls.Should().Be(3);
        connector.GetModerationCalls.Should().Be(2);
        connector.UpdateListingCalls.Should().Be(5);
        connector.SetListingStatusCalls.Should().Be(2);
        connector.EstimateFeesCalls.Should().Be(1);
        connector.VariationRules.SamePriceInListing.Should().BeTrue();
        MercadoLivreLimits.PublishWriteTable.Should().OnlyContain(r => r.Source.Length > 0 && r.Value.Length > 0 && r.ReadOn == MercadoLivreLimits.PublishWriteReadOn);
        MercadoLivreLimits.PublishWriteTable.Select(r => r.Name).Should().OnlyHaveUniqueItems().And.Contain(["ListingValidate", "ListingCreate", "ListingFees", "ListingModeration"]);
        ConnectorRegistry.Validate([connector]).Should().BeEmpty();
    }

    // ---- CA 1: validar

    [Fact]
    public async Task Validar_traduz_cada_causa_e_204_e_sem_causa()
    {
        var causes = new JsonArray(
            Cause(101, "error", "body.invalid_field_types", "invalid property type: [BRAND] expected", "item.attributes"),
            Cause(109, "error", "item.price.invalid", "The category MLB1000601 requires a minimum price of 200.", "item.price"),
            Cause(126, "error", "item.category_id.invalid", "Is not allowed to post in category", "item.category_id"),
            Cause(147, "error", "item.attributes.missing_required", "The attributes [MODEL] are required for category MLB1000601", "item.attributes"),
            Cause(173, "error", "item.listing_type_id.requiresPictures", "Item pictures are mandatory for listing type gold_special.", "item.pictures"),
            Cause(201, "error", "item.pictures.max", "Items in category cannot exceeds 12 pictures.", "item.pictures"),
            Cause(204, "error", "item.pictures.picture_not_found", "Picture id x does not exist.", "item.pictures"),
            Cause(369, "error", "body.required_fields", "The variations[0] does not contains some or none of the following properties [attribute_combinations, SIZE].", "item.variations"),
            Cause(382, "warning", "item.category_id.migrated", "Category id migrated to: MLB1000602.", "item.category_id"),
            Cause(999, "warning", "item.unknown.thing", "<script>x</script> Texto do canal " + new string('a', 900), "item"));
        var refusal = new JsonObject { ["message"] = "Validation error", ["error"] = "validation_error", ["status"] = 400, ["cause"] = causes }.ToJsonString();
        var handler = new Recorder(r => r.RequestUri!.AbsolutePath == "/items/validate"
            ? Ok(refusal, HttpStatusCode.BadRequest)
            : Ok("{\"required_attributes\":[]}"));
        var result = (await Connector(handler).ValidateListingAsync(Call(), Draft())).Value;

        handler.Requests.Select(r => r.Uri).Should().Equal(Api + "/categories/" + Leaf + "/attributes/conditional", Api + "/items/validate");
        handler.Requests[1].Method.Should().Be(HttpMethod.Post);
        handler.Requests[1].Authorization.Should().Be("Bearer " + Token);
        JsonNode.Parse(handler.Requests[1].Body!)!["title"]!.GetValue<string>().Should().Be("Furadeira de impacto", "o corpo é o da criação");

        result.Should().HaveCount(10);
        result.Select(c => c.Code).Should().Equal("cause_101", "cause_109", "cause_126", "cause_147", "cause_173", "cause_201", "cause_204", "cause_369", "cause_382", "cause_999");
        result.Where(c => !c.Blocking).Select(c => c.Code).Should().Equal("cause_382", "cause_999");
        result.Single(c => c.Code == "cause_147").Should().Be(new ListingCheckCauseData("MODEL", "cause_147", "Falta preencher \"MODEL\": o canal exige para esta categoria.", true));
        result.Single(c => c.Code == "cause_369").AttributeId.Should().Be("SIZE");
        result.Single(c => c.Code == "cause_101").AttributeId.Should().Be("BRAND");
        result.Single(c => c.Code == "cause_109").Message.Should().Be("O preço está abaixo do mínimo que o canal aceita nesta categoria.");
        result.Single(c => c.Code == "cause_173").Message.Should().Be("Este tipo de anúncio exige pelo menos uma foto.");
        var unknown = result.Single(c => c.Code == "cause_999").Message;
        unknown.Should().NotContain("<").And.StartWith("x Texto do canal");
        unknown.Length.Should().BeLessThanOrEqualTo(500);

        var ok = new Recorder(r => r.RequestUri!.AbsolutePath == "/items/validate" ? new HttpResponseMessage(HttpStatusCode.NoContent) : Ok("{\"required_attributes\":[]}"));
        (await Connector(ok).ValidateListingAsync(Call(), Draft())).Value.Should().BeEmpty("204 é sem causa");

        // A conferência do rascunho (sem fotos ainda): a causa "exige foto" é da 06c, não vira pendência aqui.
        var semFotos = Draft() with { PictureIds = [] };
        (await Connector(handler).ValidateListingAsync(Call(), semFotos)).Value.Select(c => c.Code).Should().NotContain("cause_173").And.Contain("cause_201");

        (await Connector(new Recorder(r => r.RequestUri!.AbsolutePath == "/items/validate" ? Status(HttpStatusCode.TooManyRequests) : Ok("{\"required_attributes\":[]}")))
            .ValidateListingAsync(Call(), Draft())).Error.Should().BeOfType<ConnectorError.RateLimitedError>();
        Rejected((await Connector(new Recorder(r => r.RequestUri!.AbsolutePath == "/items/validate" ? Ok("<html>", HttpStatusCode.BadRequest) : Ok("{\"required_attributes\":[]}")))
            .ValidateListingAsync(Call(), Draft())).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
    }

    private static JsonObject Cause(int id, string type, string code, string message, string reference) => new()
    {
        ["department"] = "items", ["cause_id"] = id, ["type"] = type, ["code"] = code, ["references"] = new JsonArray(reference), ["message"] = message,
    };

    // ---- CA 2: criar no modelo antigo

    [Fact]
    public async Task Criar_no_modelo_antigo_com_variacoes_confere_o_corpo_campo_a_campo()
    {
        var created = Item();
        created["variations"] = new JsonArray(
            new JsonObject { ["id"] = 1001, ["price"] = 150, ["available_quantity"] = 2, ["attribute_combinations"] = new JsonArray() },
            new JsonObject { ["id"] = 1002, ["price"] = 150, ["available_quantity"] = 2, ["attribute_combinations"] = new JsonArray() });
        var handler = new Recorder(_ => Ok(created.ToJsonString(), HttpStatusCode.Created));
        var draft = Draft(variations: [Variant("FX-200-AZ", "Azul", Picture2), Variant("FX-200-VM", "Vermelho")]);
        var result = await Connector(handler).CreateListingAsync(Call(), draft, Guid.NewGuid());

        var sent = handler.Requests.Should().ContainSingle().Subject;
        sent.Method.Should().Be(HttpMethod.Post);
        sent.Uri.Should().Be(Api + "/items");
        sent.Authorization.Should().Be("Bearer " + Token);
        var body = JsonNode.Parse(sent.Body!)!.AsObject();
        body["title"]!.GetValue<string>().Should().Be("Furadeira de impacto");
        body.ContainsKey("family_name").Should().BeFalse();
        body["category_id"]!.GetValue<string>().Should().Be(Leaf);
        body["price"]!.GetValue<decimal>().Should().Be(150m);
        body["currency_id"]!.GetValue<string>().Should().Be("BRL");
        body["buying_mode"]!.GetValue<string>().Should().Be("buy_it_now");
        body["listing_type_id"]!.GetValue<string>().Should().Be("gold_special");
        body.ContainsKey("available_quantity").Should().BeFalse("com variações, a quantidade é de cada uma");
        body.ContainsKey("description").Should().BeFalse("a descrição vai depois");
        body["pictures"]!.ToJsonString().Should().Be("[{\"id\":\"" + Picture + "\"},{\"id\":\"" + Picture2 + "\"}]", "só por id; as da variação também na lista");
        var attributes = body["attributes"]!.AsArray().Select(a => a!["id"]!.GetValue<string>() + "=" + (a["value_id"] ?? a["value_name"])!.ToString()).ToList();
        attributes.Should().Contain(["BRAND=1000201", "SELLER_SKU=FX-200", "ITEM_CONDITION=2230284", "SELLER_PACKAGE_WEIGHT=1200", "SELLER_PACKAGE_HEIGHT=10",
            "SELLER_PACKAGE_WIDTH=20.5", "SELLER_PACKAGE_LENGTH=30"]);
        attributes.Should().NotContain("SELLER_SKU=SKU-DA-FICHA").And.NotContain(a => a.StartsWith("WARRANTY", StringComparison.Ordinal));
        body["sale_terms"]!.ToJsonString().Should().Be("[{\"id\":\"WARRANTY_TIME\",\"value_name\":\"12 meses\"},{\"id\":\"MANUFACTURING_TIME\",\"value_name\":\"0 dias\"}]");
        var variations = body["variations"]!.AsArray();
        variations.Should().HaveCount(2);
        variations[0]!.ToJsonString().Should().Be("{\"attribute_combinations\":[{\"id\":\"COLOR\",\"value_name\":\"Azul\"}],\"price\":150,\"available_quantity\":2,\"picture_ids\":[\""
            + Picture2 + "\"],\"attributes\":[{\"id\":\"SELLER_SKU\",\"value_name\":\"FX-200-AZ\"},{\"id\":\"GTIN\",\"value_name\":\"7890000000017\"}]}");

        var listing = result.Value;
        listing.ExternalId.Should().Be(Listing);
        listing.SellerId.Should().Be(Seller);
        listing.Variations.Select(v => v.ExternalId + ":" + v.SellerSku).Should().Equal("1001:FX-200-AZ", "1002:FX-200-VM");
        listing.Permalink.Should().StartWith("https://produto.mercadolivre.com.br/");

        // Sem variações, a quantidade vai no anúncio.
        var simple = new Recorder(_ => Ok(Item().ToJsonString(), HttpStatusCode.Created));
        (await Connector(simple).CreateListingAsync(Call(), Draft(), Guid.NewGuid())).IsSuccess.Should().BeTrue();
        JsonNode.Parse(simple.Requests[0].Body!)!["available_quantity"]!.GetValue<int>().Should().Be(3);
    }

    // ---- CA 3: criar no modelo novo e o formato que mudou

    [Fact]
    public async Task Criar_no_modelo_novo_manda_o_nome_do_grupo_e_o_formato_que_mudou_e_conflito()
    {
        var created = Item();
        created["family_name"] = "Furadeiras FX";
        created["user_product_id"] = "MLBU300000001";
        var handler = new Recorder(_ => Ok(created.ToJsonString(), HttpStatusCode.Created));
        var draft = Draft(title: null, group: "Furadeiras FX") with { Sku = "FX-200-AZ", Attributes = [new ListingDraftFeature("COLOR", null, "Azul")] };
        var result = await Connector(handler).CreateListingAsync(Call(), draft, Guid.NewGuid());

        var body = JsonNode.Parse(handler.Requests.Single().Body!)!.AsObject();
        body["family_name"]!.GetValue<string>().Should().Be("Furadeiras FX");
        body.ContainsKey("title").Should().BeFalse("no modelo novo o título é do canal");
        body.ContainsKey("variations").Should().BeFalse();
        body["attributes"]!.AsArray().Select(a => a!["id"]!.GetValue<string>()).Should().Contain(["COLOR", "SELLER_SKU"]);
        result.Value.ConnectorData.Should().Contain("\"user_product_id\":\"MLBU300000001\"", "guardado nos dados do conector do anúncio");

        var wrong = new Recorder(_ => Ok(new JsonObject
        {
            ["message"] = "Validation error", ["error"] = "validation_error", ["status"] = 400,
            ["cause"] = new JsonArray(Cause(4001, "error", "item.user_product.not_allowed", "Seller is user_product_seller: use family_name", "item")),
        }.ToJsonString(), HttpStatusCode.BadRequest));
        var conflict = await Connector(wrong).CreateListingAsync(Call(), Draft(), Guid.NewGuid());
        conflict.Error.Should().Be(ConnectorError.Conflict(PublishSupport.ShapeChangedCode));
        ListingVariationRules.ShapeChangedNote.Should().Be("O formato da sua conta no canal mudou: refaça a prévia.");
    }

    // ---- CA 4: preço nunca ajustado

    [Fact]
    public async Task Preco_minimo_e_automatizacao_viram_recusa_e_o_preco_nunca_muda()
    {
        var handler = new Recorder(_ => Ok(new JsonObject
        {
            ["error"] = "validation_error", ["status"] = 400,
            ["cause"] = new JsonArray(Cause(109, "error", "item.price.invalid", "The category requires a minimum price of 200.", "item.price")),
        }.ToJsonString(), HttpStatusCode.BadRequest));
        var refused = Rejected((await Connector(handler).CreateListingAsync(Call(), Draft(price: 99.9m), Guid.NewGuid())).Error);
        refused.Code.Should().Be(MercadoLivrePublishWrites.CreateRefusedCode);
        refused.SafeMessage.Should().Be("O canal recusou o anúncio: O preço está abaixo do mínimo que o canal aceita nesta categoria.");
        JsonNode.Parse(handler.Requests.Single().Body!)!["price"]!.GetValue<decimal>().Should().Be(99.9m, "o preço que o núcleo mandou");
        ChannelValues.IsSafeMessage(refused.SafeMessage).Should().BeTrue();

        var automation = new Recorder(_ => Ok("{\"error\":\"price_automation\",\"message\":\"Item has price automation active\",\"cause\":[]}", HttpStatusCode.BadRequest));
        Rejected((await Connector(automation).CreateListingAsync(Call(), Draft(), Guid.NewGuid())).Error).SafeMessage.Should().Contain("automatização de preço");

        // Mais de 2 casas ou zero: nada sai (o conector não arredonda).
        Rejected((await Connector(None).CreateListingAsync(Call(), Draft(price: 10.005m), Guid.NewGuid())).Error).SafeMessage.Should().Be(MercadoLivrePublishWrites.PriceInvalidMessage);
        Rejected((await Connector(None).CreateListingAsync(Call(), Draft(price: 0m), Guid.NewGuid())).Error).Code.Should().Be(MercadoLivrePublishWrites.DraftInvalidCode);
        None.Requests.Should().BeEmpty();
    }

    // ---- CA 5 e 14: criação incerta e erros

    [Fact]
    public async Task Criacao_sem_resposta_certa_e_passageira_e_recusa_antes_de_criar_segue_a_fila()
    {
        async Task<ConnectorError?> Create(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
            (await Connector(new Recorder(respond)).CreateListingAsync(Call(), Draft(), Guid.NewGuid())).Error;

        (await Create(_ => throw new HttpRequestException("caiu"))).Should().BeOfType<ConnectorError.TransientError>("conexão caída: pode ter criado");
        (await Create(_ => throw new TaskCanceledException("tempo"))).Should().BeOfType<ConnectorError.TransientError>("tempo esgotado depois de enviar");
        (await Create(_ => Status(HttpStatusCode.InternalServerError))).Should().BeOfType<ConnectorError.TransientError>();
        (await Create(_ => Status(HttpStatusCode.BadGateway))).Should().BeOfType<ConnectorError.TransientError>();
        (await Create(_ => Status(HttpStatusCode.Conflict))).Should().BeOfType<ConnectorError.TransientError>();
        (await Create(_ => Ok("{\"id\":\"lixo\"}", HttpStatusCode.Created))).Should().BeOfType<ConnectorError.TransientError>("resposta fora da forma: pode ter criado");
        (await Create(_ => Ok(Item(seller: Other).ToJsonString(), HttpStatusCode.Created))).Should().BeOfType<ConnectorError.TransientError>("anúncio de outro vendedor");
        (await Create(_ => Ok(Item().ToJsonString() + new string(' ', 3 * 1024 * 1024), HttpStatusCode.Created))).Should().BeOfType<ConnectorError.TransientError>("corpo acima do teto");

        (await Create(_ => Status(HttpStatusCode.TooManyRequests))).Should().BeOfType<ConnectorError.RateLimitedError>("o canal recusou antes de criar");
        (await Create(_ => Status(HttpStatusCode.Unauthorized))).Should().BeOfType<ConnectorError.UnauthorizedError>();
        Rejected(await Create(_ => Status(HttpStatusCode.Forbidden))).Code.Should().Be(MercadoLivreConnector.PublishForbiddenCode);
        Rejected(await Create(_ => Status(HttpStatusCode.BadRequest))).Code.Should().Be(MercadoLivrePublishWrites.CreateRefusedCode, "4xx de validação: recusa com as causas");
    }

    // ---- CA 6: procurar sem duplicar

    [Fact]
    public async Task Procura_pelo_sku_nos_dois_campos_le_o_lote_e_so_devolve_os_do_vendedor_criados_depois()
    {
        var since = DateTimeOffset.Parse("2026-12-17T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        HttpResponseMessage Respond(HttpRequestMessage r, string[] bySellerSku, string[] bySku, JsonObject[] items)
        {
            var uri = r.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/items/search", StringComparison.Ordinal))
            {
                var ids = uri.Query.Contains("seller_sku=", StringComparison.Ordinal) ? bySellerSku : bySku;
                return Ok(new JsonObject { ["results"] = new JsonArray(ids.Select(i => (JsonNode)i).ToArray()), ["paging"] = new JsonObject { ["total"] = ids.Length } }.ToJsonString());
            }

            return Ok(new JsonArray(items.Select(i => (JsonNode)new JsonObject { ["code"] = 200, ["body"] = i }).ToArray()).ToJsonString());
        }

        var none = new Recorder(r => Respond(r, [], [], []));
        (await Connector(none).FindListingsBySkuAsync(Call(), "FX 200/A", since)).Value.Should().BeEmpty();
        none.Requests.Select(r => r.Uri).Should().Equal(Api + "/users/" + Seller + "/items/search?seller_sku=FX%20200%2FA&limit=50",
            Api + "/users/" + Seller + "/items/search?sku=FX%20200%2FA&limit=50");

        JsonObject Created(string id, string seller, string date) { var i = Item(id, seller); i["date_created"] = date; return i; }
        var one = new Recorder(r => Respond(r, ["MLB2000000601"], ["MLB2000000601"], [Created("MLB2000000601", Seller, "2026-12-17T12:05:00.000Z")]));
        var found = (await Connector(one).FindListingsBySkuAsync(Call(), "FX-200", since)).Value;
        found.Should().ContainSingle().Which.Should().Match<ChannelListingMatch>(m => m.Listing.ExternalId == "MLB2000000601" && m.ListingType == "gold_special"
            && m.AttemptKey == null && m.CreatedAt == DateTimeOffset.Parse("2026-12-17T12:05:00Z", System.Globalization.CultureInfo.InvariantCulture));
        one.Requests.Should().HaveCount(3);
        one.Requests[2].Uri.Should().Be(Api + "/items/bulk?ids=MLB2000000601");

        var two = new Recorder(r => Respond(r, ["MLB2000000601", "MLB2000000602"], ["MLB2000000603", "MLB2000000604"],
        [
            Created("MLB2000000601", Seller, "2026-12-17T12:05:00.000Z"),
            Created("MLB2000000602", Seller, "2026-12-17T12:06:00.000Z"),
            Created("MLB2000000603", Other, "2026-12-17T12:06:00.000Z"),
            Created("MLB2000000604", Seller, "2026-12-16T09:00:00.000Z"),
        ]));
        (await Connector(two).FindListingsBySkuAsync(Call(), "FX-200", since)).Value.Select(m => m.Listing.ExternalId).Should().Equal(
            ["MLB2000000601", "MLB2000000602"], "o de outro vendedor e o criado antes da tentativa ficam fora");

        Rejected((await Connector(None).FindListingsBySkuAsync(Call(), "FX\n200", since)).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
    }

    // ---- CA 7 e 8: revisão por subsituação e etiquetas de qualidade

    [Theory]
    [InlineData("under_review", "warning", ChannelModerationState.NeedsChange, ListingStatus.Active)]
    [InlineData("under_review", "waiting_for_patch", ChannelModerationState.Hidden, ListingStatus.UnderReview)]
    [InlineData("under_review", "held", ChannelModerationState.Pending, ListingStatus.UnderReview)]
    [InlineData("under_review", "pending_documentation", ChannelModerationState.NeedsChange, ListingStatus.UnderReview)]
    [InlineData("under_review", "forbidden", ChannelModerationState.Cancelled, ListingStatus.Closed)]
    [InlineData("paused", "picture_downloading_pending", ChannelModerationState.Pending, ListingStatus.UnderReview)]
    [InlineData("paused", "moderation_penalty", ChannelModerationState.NeedsChange, ListingStatus.Paused)]
    [InlineData("closed", "moderation_penalty", ChannelModerationState.Cancelled, ListingStatus.Closed)]
    [InlineData("active", "", ChannelModerationState.Approved, ListingStatus.Active)]
    [InlineData("paused", "out_of_stock", ChannelModerationState.Approved, ListingStatus.Paused)]
    public async Task Revisao_por_subsituacao_com_motivo_e_como_corrigir(string status, string sub, ChannelModerationState expected, ListingStatus neutral)
    {
        var item = sub.Length == 0 ? Item(status: status) : Item(status: status, sub: sub);
        const string moderation = "[{\"name\":\"POOR_QUALITY_THUMBNAIL\",\"id\":\"7123400815\",\"evidences\":[{\"text_matched\":\"x\",\"section_name\":\"pictures\"}],"
            + "\"wordings\":[{\"type\":\"REMEDY\",\"value\":\"Corrija <b>a foto</b>.\"},{\"type\":\"REASON\",\"value\":\"Foto com fundo fora da regra. https://exemplo.invalid/x\"}]}]";
        var handler = new Recorder(r => r.RequestUri!.AbsolutePath.StartsWith("/moderations/", StringComparison.Ordinal) ? Ok(moderation) : Ok(item.ToJsonString()));
        var result = (await Connector(handler).GetModerationAsync(Call(), Listing)).Value;

        result.State.Should().Be(expected);
        (await Connector(new Recorder(_ => Ok(item.ToJsonString()))).GetListingAsync(Call(), Listing)).Value.Status.Should().Be(neutral);
        if (MercadoLivrePublishWrites.NeedsReason(expected))
        {
            handler.Requests.Select(r => r.Uri).Should().Equal(Api + "/items/" + Listing, Api + "/moderations/last_moderation/" + Listing + "-ITM");
            result.Reason.Should().Be("Foto com fundo fora da regra.", "texto limpo, sem link");
            result.Remedy.Should().Be("Corrija a foto .");
            result.Section.Should().Be(ListingModerationSection.Pictures);
        }
        else
        {
            handler.Requests.Should().ContainSingle("sem correção pedida, o motivo não é lido");
            result.Reason.Should().BeNull();
        }
    }

    [Fact]
    public async Task Revisao_sem_motivo_usa_o_padrao_e_a_documentacao_pedida_e_os_erros()
    {
        var docs = Item(status: "under_review", sub: "pending_documentation");
        var handler = new Recorder(r => r.RequestUri!.AbsolutePath.StartsWith("/moderations/", StringComparison.Ordinal) ? Status(HttpStatusCode.NotFound) : Ok(docs.ToJsonString()));
        var result = (await Connector(handler).GetModerationAsync(Call(), Listing)).Value;
        result.Should().Be(new ChannelModerationData(ChannelModerationState.NeedsChange, "Documentação pedida pelo canal.", null, null));
        var read = (await Connector(new Recorder(_ => Ok(docs.ToJsonString()))).GetListingAsync(Call(), Listing)).Value;
        read.Notes.Should().ContainSingle().Which.Kind.Should().Be(ListingNoteKinds.DocumentationRequested);
        ListingNoteKinds.Message(ListingNoteKinds.DocumentationRequested).Should().Be("Documentação pedida pelo canal.");

        var closed = Item(status: "closed");
        (await Connector(new Recorder(r => r.RequestUri!.AbsolutePath.StartsWith("/moderations/", StringComparison.Ordinal) ? Ok("[]") : Ok(closed.ToJsonString())))
            .GetModerationAsync(Call(), Listing)).Value.Should().Be(new ChannelModerationData(ChannelModerationState.Cancelled, MercadoLivrePublishWrites.ClosedByChannelReason, null, null));

        (await Connector(new Recorder(_ => Status(HttpStatusCode.NotFound))).GetModerationAsync(Call(), Listing)).Error.Should().BeOfType<ConnectorError.NotFoundError>();
        Rejected((await Connector(new Recorder(_ => Ok(Item(seller: Other).ToJsonString()))).GetModerationAsync(Call(), Listing)).Error).Code
            .Should().Be(ConnectorGuard.InvalidValueCode, "anúncio de outro vendedor é falha de integração");
        (await Connector(new Recorder(_ => Status(HttpStatusCode.ServiceUnavailable))).GetModerationAsync(Call(), Listing)).Error.Should().BeOfType<ConnectorError.TransientError>();
    }

    [Fact]
    public async Task Etiquetas_de_qualidade_viram_observacao_sem_mudar_a_situacao()
    {
        var item = Item();
        item["tags"] = new JsonArray("good_quality_thumbnail", "poor_quality_picture", "poor_quality_thumbnail", "incomplete_technical_specs");
        var read = (await Connector(new Recorder(_ => Ok(item.ToJsonString()))).GetListingAsync(Call(), Listing)).Value;
        read.Status.Should().Be(ListingStatus.Active);
        read.Notes!.Select(n => n.Kind).Should().Equal(ListingNoteKinds.PoorPictures, ListingNoteKinds.IncompleteSpecs);
        ListingNoteKinds.Message(ListingNoteKinds.PoorPictures).Should().Be("Fotos de baixa qualidade: o anúncio perde exposição.");
        ListingNoteKinds.Message(ListingNoteKinds.IncompleteSpecs).Should().StartWith("Ficha técnica incompleta");

        var warning = (await Connector(new Recorder(_ => Ok(Item(status: "under_review", sub: "warning").ToJsonString()))).GetListingAsync(Call(), Listing)).Value;
        warning.Status.Should().Be(ListingStatus.Active, "ativo com correção pendente");
        warning.Notes!.Single().Kind.Should().Be(ListingNoteKinds.CorrectionPending);
    }

    // ---- CA 9: custo de vender

    [Fact]
    public async Task Custo_de_vender_por_tipo_em_reais_com_duas_casas()
    {
        const string fees = "[[{\"currency_id\":\"BRL\",\"listing_type_id\":\"gold_pro\",\"sale_fee_amount\":25.456,\"sale_fee_details\":{\"percentage_fee\":17}}],"
            + "{\"currency_id\":\"BRL\",\"listing_type_id\":\"gold_special\",\"sale_fee_amount\":19.5},"
            + "{\"currency_id\":\"ARS\",\"listing_type_id\":\"free\",\"sale_fee_amount\":0},"
            + "{\"currency_id\":\"BRL\",\"listing_type_id\":\"gold_premium\",\"sale_fee_amount\":30}]";
        var handler = new Recorder(_ => Ok(fees));
        var result = (await Connector(handler).EstimateFeesAsync(Call(), Leaf, ["gold_special", "gold_pro", "free"], 150m)).Value;
        handler.Requests.Single().Uri.Should().Be(Api + "/sites/MLB/listing_prices?price=150.00&currency_id=BRL&category_id=" + Leaf);
        handler.Requests.Single().Authorization.Should().Be("Bearer " + Token);
        result.Should().BeEquivalentTo([new ChannelFeeEstimate("gold_pro", 25.46m, "BRL"), new ChannelFeeEstimate("gold_special", 19.5m, "BRL")],
            "só os tipos pedidos, só em real, arredondado a 2 casas");

        Rejected((await Connector(new Recorder(_ => Ok("{\"x\":1}"))).EstimateFeesAsync(Call(), Leaf, ["gold_pro"], 150m)).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        Rejected((await Connector(None).EstimateFeesAsync(Call(), "mlb-ruim", ["gold_pro"], 150m)).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        FeeEstimateSupport.NotSupportedMessage.Should().Be("O canal não informa a tarifa antes da venda.");
    }

    // ---- CA 10: travas

    [Fact]
    public async Task Travas_com_vendas_e_no_modelo_novo_e_o_conteudo_lido()
    {
        var sold = Item();
        sold["sold_quantity"] = 3;
        var withSales = (await Connector(new Recorder(_ => Ok(sold.ToJsonString()))).GetListingAsync(Call(), Listing)).Value;
        withSales.EditRules!.TitleLockedReason.Should().Be(MercadoLivrePublishWrites.TitleLockedMessage);
        withSales.Content!.Title.Should().Be("Mesa de exemplo");
        withSales.Content.PictureIds.Should().Equal(Picture);
        withSales.Content.CategoryId.Should().Be(Leaf);
        withSales.Content.ListingType.Should().Be("gold_special");
        withSales.Content.Description.Should().BeNull("a leitura do anúncio não traz a descrição");

        var family = Item();
        family["sold_quantity"] = 3;
        family["family_name"] = "Mesas FX";
        var newModel = (await Connector(new Recorder(_ => Ok(family.ToJsonString()))).GetListingAsync(Call(), Listing)).Value;
        newModel.EditRules!.TitleLockedReason.Should().BeNull("no modelo novo o título do canal não é enviado; o editável é o nome do grupo");
        newModel.Content!.Title.Should().Be("Mesas FX");

        var fresh = (await Connector(new Recorder(_ => Ok(Item().ToJsonString()))).GetListingAsync(Call(), Listing)).Value;
        fresh.EditRules!.TitleLockedReason.Should().BeNull();

        IMarketplaceConnector connector = Connector(None);
        connector.ContentHash(withSales.Content).Should().Be(connector.ContentHash(withSales.Content with { Description = "outra", Attributes = [] }),
            "descrição e ficha técnica ficam fora da impressão digital do canal");
        connector.ContentHash(withSales.Content).Should().NotBe(connector.ContentHash(withSales.Content with { Title = "Outro" }));
    }

    // ---- CA 11: editar

    [Fact]
    public async Task Editar_manda_so_o_que_mudou_sem_preco_e_na_ordem_nova()
    {
        var handler = new Recorder(r => r.Method == HttpMethod.Get || r.RequestUri!.AbsolutePath == "/items/" + Listing ? Ok(Item().ToJsonString()) : Ok("{}"));
        var meter = new ChannelCallMeter();
        var changes = new ListingChanges("Furadeira nova", "Linha 1\r\nLinha 2", [Picture2, Picture], [new ListingDraftFeature("BRAND", "1000202", null)], "gold_pro");
        var result = await Connector(handler).UpdateListingAsync(Call(), Listing, changes, meter);

        result.IsSuccess.Should().BeTrue();
        handler.Requests.Select(r => r.Method + " " + r.Uri).Should().Equal(
            "GET " + Api + "/items/" + Listing,
            "PUT " + Api + "/items/" + Listing,
            "POST " + Api + "/items/" + Listing + "/listing_type",
            "PUT " + Api + "/items/" + Listing + "/description");
        meter.Made.Should().Be(4);
        var body = JsonNode.Parse(handler.Requests[1].Body!)!.AsObject();
        body.Select(p => p.Key).Should().BeEquivalentTo(["title", "pictures", "attributes"]);
        body.ContainsKey("price").Should().BeFalse("o preço vai pela API de preços (MKT-01d)");
        body["pictures"]!.ToJsonString().Should().Be("[{\"id\":\"" + Picture2 + "\"},{\"id\":\"" + Picture + "\"}]");
        handler.Requests[2].Body.Should().Be("{\"id\":\"gold_pro\"}");
        handler.Requests[3].Body.Should().Be("{\"plain_text\":\"Linha 1\\nLinha 2\"}");

        // Só a descrição: sem PUT do anúncio; sem descrição ainda (404), POST.
        var onlyDescription = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item().ToJsonString())
            : r.Method == HttpMethod.Put ? Status(HttpStatusCode.NotFound) : Ok("{}", HttpStatusCode.Created));
        (await Connector(onlyDescription).UpdateListingAsync(Call(), Listing, new ListingChanges(null, "Texto", null, null, null))).IsSuccess.Should().BeTrue();
        onlyDescription.Requests.Select(r => r.Method.Method).Should().Equal("GET", "PUT", "POST");

        // O tipo que já é o do anúncio não vai.
        var sameType = new Recorder(_ => Ok(Item().ToJsonString()));
        (await Connector(sameType).UpdateListingAsync(Call(), Listing, new ListingChanges(null, null, null, null, "gold_special"))).IsSuccess.Should().BeTrue();
        sameType.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Editar_no_modelo_novo_avisa_a_replicacao_e_titulo_com_vendas_e_campo_ignorado_sao_recusas()
    {
        var family = Item();
        family["family_name"] = "Mesas FX";
        family["sold_quantity"] = 2;
        family["user_product_id"] = "MLBU300000001";
        var handler = new Recorder(_ => Ok(family.ToJsonString()));
        var result = (await Connector(handler).UpdateListingAsync(Call(), Listing, new ListingChanges("Mesas FX nova", null, null, null, null))).Value;
        JsonNode.Parse(handler.Requests[1].Body!)!.ToJsonString().Should().Be("{\"family_name\":\"Mesas FX nova\"}", "no modelo novo vai o nome do grupo, nunca o título");
        result.Notes!.Select(n => n.Kind).Should().Contain(ListingNoteKinds.SharedProductEdit);

        var sold = Item();
        sold["sold_quantity"] = 2;
        var locked = new Recorder(_ => Ok(sold.ToJsonString()));
        Rejected((await Connector(locked).UpdateListingAsync(Call(), Listing, new ListingChanges("Outro título", null, null, null, null))).Error).Code
            .Should().Be(MercadoLivrePublishWrites.TitleLockedCode);
        locked.Requests.Should().ContainSingle("a trava vale antes do envio");

        var ignored = Item();
        ignored["warnings"] = new JsonArray(new JsonObject { ["code"] = "item.title.ignored", ["message"] = "Field title was ignored", ["references"] = new JsonArray("item.title") });
        var warn = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item().ToJsonString()) : Ok(ignored.ToJsonString()));
        var refusal = Rejected((await Connector(warn).UpdateListingAsync(Call(), Listing, new ListingChanges("Novo", null, [Picture], null, null))).Error);
        refusal.Code.Should().Be(MercadoLivrePublishWrites.FieldIgnoredCode);
        refusal.SafeMessage.Should().Be("O canal ignorou a alteração de título.");

        var bad = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item().ToJsonString()) : Ok(new JsonObject
        {
            ["error"] = "validation_error", ["cause"] = new JsonArray(Cause(201, "error", "item.pictures.max", "too many", "item.pictures")),
        }.ToJsonString(), HttpStatusCode.BadRequest));
        Rejected((await Connector(bad).UpdateListingAsync(Call(), Listing, new ListingChanges(null, null, [Picture], null, null))).Error).SafeMessage
            .Should().Be("O canal recusou a alteração: As fotos passam da quantidade que o canal aceita nesta categoria.");

        var typeOnce = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item().ToJsonString()) : Status(HttpStatusCode.BadRequest));
        Rejected((await Connector(typeOnce).UpdateListingAsync(Call(), Listing, new ListingChanges(null, null, null, null, "gold_pro"))).Error).SafeMessage
            .Should().Be(MercadoLivrePublishWrites.ListingTypeRefusedMessage);

        Rejected((await Connector(new Recorder(_ => Ok(Item(seller: Other).ToJsonString()))).UpdateListingAsync(Call(), Listing, new ListingChanges("x", null, null, null, null))).Error)
            .Code.Should().Be(ConnectorGuard.InvalidValueCode, "anúncio de outro vendedor: nada é escrito");
        (await Connector(new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item().ToJsonString()) : Status(HttpStatusCode.TooManyRequests)))
            .UpdateListingAsync(Call(), Listing, new ListingChanges("x", null, null, null, null))).Error.Should().BeOfType<ConnectorError.RateLimitedError>();
        // Revisão M1: 403 no PUT é recusa (conta com restrição, anúncio bloqueado), nunca anúncio removido.
        var forbidden = Rejected((await Connector(new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item().ToJsonString()) : Status(HttpStatusCode.Forbidden)))
            .UpdateListingAsync(Call(), Listing, new ListingChanges("x", null, null, null, null))).Error);
        forbidden.Code.Should().Be(MercadoLivreConnector.PublishForbiddenCode);
        forbidden.SafeMessage.Should().Be("O canal recusou a alteração: " + MercadoLivreConnector.WriteForbiddenMessage);
    }

    [Fact]
    public async Task Editar_anuncio_sem_sku_no_canal_nao_manda_sku_vazio()
    {
        // Revisão B5: o anúncio do canal sem SELLER_SKU; a ficha técnica muda e o SKU não vai (vazio apagaria o do canal).
        var noSku = Item();
        noSku["attributes"] = new JsonArray();
        var handler = new Recorder(_ => Ok(noSku.ToJsonString()));
        (await Connector(handler).UpdateListingAsync(Call(), Listing, new ListingChanges(null, null, null,
            [new ListingDraftFeature("BRAND", "1000202", null), new ListingDraftFeature("SELLER_SKU", null, "")], null))).IsSuccess.Should().BeTrue();
        var attributes = JsonNode.Parse(handler.Requests[1].Body!)!["attributes"]!.AsArray().Select(a => a!["id"]!.GetValue<string>()).ToList();
        attributes.Should().Equal("BRAND");
    }

    // ---- CA 12: pausar, reativar e encerrar

    [Fact]
    public async Task Pausar_reativar_e_encerrar_pelo_status_e_encerrado_nao_volta()
    {
        var paused = new Recorder(_ => Ok(Item(status: "paused", sub: "paused_by_seller").ToJsonString()));
        (await Connector(paused).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Pause)).Value.Status.Should().Be(ListingStatus.Paused);
        paused.Requests.Single().Should().Match<MercadoLivreStockPriceConnectorTests.Received>(r => r.Method == HttpMethod.Put && r.Uri == Api + "/items/" + Listing
            && r.Body == "{\"status\":\"paused\"}");

        var closing = new Recorder(_ => Ok(Item(status: "closed").ToJsonString()));
        (await Connector(closing).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Close)).Value.Status.Should().Be(ListingStatus.Closed);
        closing.Requests.Single().Body.Should().Be("{\"status\":\"closed\"}");

        // Reativar sem estoque: o canal deixa pausado sem estoque, sem erro.
        var noStock = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item(status: "paused", sub: "paused_by_seller").ToJsonString())
            : Ok(Item(status: "paused", sub: "out_of_stock").ToJsonString()));
        (await Connector(noStock).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Activate)).Value.Status.Should().Be(ListingStatus.Paused);
        noStock.Requests.Select(r => r.Method.Method).Should().Equal("GET", "PUT");
        noStock.Requests[1].Body.Should().Be("{\"status\":\"active\"}");

        var ended = new Recorder(_ => Ok(Item(status: "closed").ToJsonString()));
        Rejected((await Connector(ended).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Activate)).Error).SafeMessage.Should().Be(MercadoLivrePublishWrites.ClosedMessage);
        ended.Requests.Should().ContainSingle("encerrado é recusado antes da escrita");

        // Revisão B7: 200 com resposta fora da forma (de outro vendedor, sem corpo de anúncio) não é recusa: passageira, a fila repete.
        (await Connector(new Recorder(_ => Ok(Item(seller: Other).ToJsonString()))).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Pause)).Error
            .Should().BeOfType<ConnectorError.TransientError>();
        (await Connector(new Recorder(_ => Ok("{\"x\":1}"))).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Close)).Error
            .Should().BeOfType<ConnectorError.TransientError>("200 fora da forma: a gravação pode ter valido");
        Rejected((await Connector(new Recorder(_ => Status(HttpStatusCode.BadRequest))).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Pause)).Error)
            .Code.Should().Be(MercadoLivrePublishWrites.StatusRefusedCode);
        (await Connector(new Recorder(_ => Status(HttpStatusCode.NotFound))).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Pause)).Error
            .Should().BeOfType<ConnectorError.NotFoundError>();
        (await Connector(new Recorder(_ => Status(HttpStatusCode.Unauthorized))).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Pause)).Error
            .Should().BeOfType<ConnectorError.UnauthorizedError>();
        (await Connector(new Recorder(_ => Status(HttpStatusCode.ServiceUnavailable))).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Close)).Error
            .Should().BeOfType<ConnectorError.TransientError>();
    }

    [Theory]
    [InlineData(ListingStatusChange.Pause, "pausar")]
    [InlineData(ListingStatusChange.Close, "encerrar")]
    [InlineData(ListingStatusChange.Activate, "reativar")]
    public async Task Situacao_com_403_e_recusa_e_nunca_anuncio_removido(ListingStatusChange change, string verb)
    {
        // Revisão M1: conta com restrição, sem permissão ou anúncio bloqueado. A leitura antes de reativar vale; o PUT é negado.
        var handler = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item(status: "paused", sub: "paused_by_seller").ToJsonString()) : Status(HttpStatusCode.Forbidden));
        var error = (await Connector(handler).SetListingStatusAsync(Call(), Listing, change)).Error;
        error.Should().NotBeOfType<ConnectorError.NotFoundError>("o executor marcaria o anúncio como removido e soltaria os vínculos de estoque (" + verb + ")");
        var refused = Rejected(error);
        refused.Code.Should().Be(MercadoLivreConnector.PublishForbiddenCode);
        refused.SafeMessage.Should().Be("O canal recusou a mudança de situação: " + MercadoLivreConnector.WriteForbiddenMessage);
        ChannelValues.IsSafeMessage(refused.SafeMessage).Should().BeTrue();
        handler.Requests.Last().Method.Should().Be(HttpMethod.Put);
    }

    // ---- revisão M2: procura com mais de 20 anúncios do mesmo SKU e anúncio de grade sem SKU no pai

    [Fact]
    public async Task Procura_com_mais_de_20_anuncios_do_sku_acha_o_recem_criado()
    {
        var since = DateTimeOffset.Parse("2026-12-17T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var ids = Enumerable.Range(601, 25).Select(n => "MLB2000000" + n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        const string newest = "MLB2000000625";
        var handler = new Recorder(r =>
        {
            var uri = r.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/items/search", StringComparison.Ordinal))
            {
                // O canal devolve do mais antigo ao mais novo (ordem não garantida): o recém-criado é o último.
                var found = uri.Query.Contains("seller_sku=", StringComparison.Ordinal) ? ids : [];
                return Ok(new JsonObject { ["results"] = new JsonArray(found.Select(i => (JsonNode)i).ToArray()), ["paging"] = new JsonObject { ["total"] = found.Length } }.ToJsonString());
            }

            var asked = Uri.UnescapeDataString(uri.Query).Split("ids=")[1].Split(',');
            return Ok(new JsonArray(asked.Select(id =>
            {
                var item = Item(id);
                item["date_created"] = id == newest ? "2026-12-17T12:05:00.000Z" : "2026-12-01T09:00:00.000Z";
                return (JsonNode)new JsonObject { ["code"] = 200, ["body"] = item };
            }).ToArray()).ToJsonString());
        });

        var result = (await Connector(handler).FindListingsBySkuAsync(Call(), "FX-200", since)).Value;
        result.Should().ContainSingle().Which.Listing.ExternalId.Should().Be(newest);
        var bulk = handler.Requests.Last().Uri;
        bulk.Should().StartWith(Api + "/items/bulk?ids=" + newest + ",", "do mais novo ao mais antigo antes do corte");
        bulk.Split("ids=")[1].Split(',').Should().HaveCount(MercadoLivreLimits.SearchMatchesMax);
        handler.Requests.Should().HaveCount(MercadoLivreLimits.FindListingsCalls);
    }

    [Fact]
    public async Task Procura_acha_anuncio_de_grade_sem_sku_no_pai_pelo_sku_da_variacao()
    {
        var since = DateTimeOffset.Parse("2026-12-17T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var grade = Item();
        grade["attributes"] = new JsonArray();
        grade["date_created"] = "2026-12-17T12:05:00.000Z";
        grade["variations"] = new JsonArray(FakeMercadoLivre.Variation(1001, "Azul", "M", "FX-200-AZ"), FakeMercadoLivre.Variation(1002, "Preto", "M", "FX-200-PT"));
        HttpResponseMessage Respond(HttpRequestMessage r) => r.RequestUri!.AbsolutePath.EndsWith("/items/search", StringComparison.Ordinal)
            ? Ok("{\"results\":[\"" + Listing + "\"],\"paging\":{\"total\":1}}")
            : Ok(new JsonArray(new JsonObject { ["code"] = 200, ["body"] = grade.DeepClone() }).ToJsonString());

        (await Connector(new Recorder(Respond)).FindListingsBySkuAsync(Call(), "FX-200-PT", since)).Value.Should().ContainSingle()
            .Which.Listing.SellerSku.Should().Be("FX-200-PT", "o SKU da variação vale quando o pai não tem SELLER_SKU");
        (await Connector(new Recorder(Respond)).FindListingsBySkuAsync(Call(), "FX-999", since)).Value.Should().ContainSingle()
            .Which.Listing.SellerSku.Should().BeNull("nenhuma variação tem o SKU procurado: o núcleo não aceita o achado");
    }

    // ---- revisão M4: só os códigos de formato viram "o formato da sua conta mudou"

    [Fact]
    public async Task Causa_que_cita_family_name_sem_ser_de_formato_segue_a_mensagem_da_causa()
    {
        var handler = new Recorder(_ => Ok(new JsonObject
        {
            ["error"] = "validation_error", ["status"] = 400,
            ["cause"] = new JsonArray(Cause(4002, "error", "item.family_name.invalid_length", "family_name too long", "item.family_name")),
        }.ToJsonString(), HttpStatusCode.BadRequest));
        var error = (await Connector(handler).CreateListingAsync(Call(), Draft(title: null, group: "Furadeiras FX"), Guid.NewGuid())).Error;
        error.Should().NotBe(ConnectorError.Conflict(PublishSupport.ShapeChangedCode));
        var refused = Rejected(error);
        refused.Code.Should().Be(MercadoLivrePublishWrites.CreateRefusedCode);
        refused.SafeMessage.Should().Be("O canal recusou o anúncio: family_name too long");

        var userProduct = new Recorder(_ => Ok(new JsonObject
        {
            ["error"] = "validation_error", ["status"] = 400,
            ["cause"] = new JsonArray(Cause(4003, "error", "item.attributes.invalid", "Attribute conflicts with user_product of the item", "item.attributes")),
        }.ToJsonString(), HttpStatusCode.BadRequest));
        Rejected((await Connector(userProduct).CreateListingAsync(Call(), Draft(), Guid.NewGuid())).Error).Code.Should().Be(MercadoLivrePublishWrites.CreateRefusedCode,
            "citar user_product na mensagem não basta");
        MercadoLivrePublishWrites.ShapeCauseCodes.Should().Contain("item.user_product.not_allowed");
    }

    // ---- revisão M3: custo declarado pelos executores igual às chamadas reais

    [Fact]
    public async Task Custo_declarado_pelos_executores_igual_as_chamadas_reais()
    {
        IMarketplaceConnector connector;

        // Validação: obrigatórios condicionais e a ficha inteira.
        var validate = new Recorder(r => r.RequestUri!.AbsolutePath == "/items/validate" ? new HttpResponseMessage(HttpStatusCode.NoContent) : Ok("{\"required_attributes\":[]}"));
        connector = Connector(validate);
        (await connector.ValidateListingAsync(Call(), Draft())).IsSuccess.Should().BeTrue();
        new BemAqui.Marketplaces.Application.Listings.ListingValidateExecutor(null!, null!, null!, TimeProvider.System).CallCost(connector)
            .Should().Be(validate.Requests.Count).And.Be(2);

        // Reativar: a leitura e o PUT.
        var activate = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item(status: "paused", sub: "paused_by_seller").ToJsonString()) : Ok(Item().ToJsonString()));
        connector = Connector(activate);
        (await connector.SetListingStatusAsync(Call(), Listing, ListingStatusChange.Activate)).IsSuccess.Should().BeTrue();
        new BemAqui.Marketplaces.Application.Listings.ListingStatusExecutor(null!, null!, TimeProvider.System).CallCost(connector).Should().Be(activate.Requests.Count);

        // Revisão: a situação e o motivo.
        var moderation = new Recorder(r => r.RequestUri!.AbsolutePath.StartsWith("/moderations/", StringComparison.Ordinal) ? Ok("[]")
            : Ok(Item(status: "under_review", sub: "warning").ToJsonString()));
        connector = Connector(moderation);
        (await connector.GetModerationAsync(Call(), Listing)).IsSuccess.Should().BeTrue();
        new BemAqui.Marketplaces.Application.Listings.ListingModerationExecutor(null!, null!, TimeProvider.System).CallCost(connector).Should().Be(moderation.Requests.Count);

        // Edição no pior caso, pelo medidor: leitura, PUT, tipo e a descrição (PUT 404 e POST).
        var edit = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Item().ToJsonString())
            : r.RequestUri!.AbsolutePath.EndsWith("/description", StringComparison.Ordinal) && r.Method == HttpMethod.Put ? Status(HttpStatusCode.NotFound)
            : r.RequestUri!.AbsolutePath == "/items/" + Listing ? Ok(Item().ToJsonString()) : Ok("{}"));
        var meter = new ChannelCallMeter();
        (await Connector(edit).UpdateListingAsync(Call(), Listing, new ListingChanges("Novo", "Texto", [Picture], null, "gold_pro"), meter)).IsSuccess.Should().BeTrue();
        meter.Made.Should().Be(edit.Requests.Count).And.Be(Connector(None).UpdateListingCalls);
    }

    // ---- CA 13: respostas malformadas

    [Fact]
    public async Task Respostas_malformadas_e_links_fora_do_dominio_sao_descartados()
    {
        var item = Item();
        item["permalink"] = "http://produto.mercadolivre.com.br/MLB-2000000601";
        (await Connector(new Recorder(_ => Ok(item.ToJsonString(), HttpStatusCode.Created))).CreateListingAsync(Call(), Draft(), Guid.NewGuid())).Value.Permalink
            .Should().BeNull("só https");
        MercadoLivrePublishWrites.SafeLink("https://exemplo.invalid/MLB-1").Should().BeNull();
        MercadoLivrePublishWrites.SafeLink("https://user@produto.mercadolivre.com.br/x").Should().BeNull();
        MercadoLivrePublishWrites.SafeLink("https://produto.mercadolivre.com.br/MLB-1").Should().NotBeNull();

        Rejected((await Connector(new Recorder(_ => Ok("[]"))).GetModerationAsync(Call(), Listing)).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        (await Connector(new Recorder(_ => Ok(Item(id: "MLB2000000999").ToJsonString()))).SetListingStatusAsync(Call(), Listing, ListingStatusChange.Pause)).Error
            .Should().BeOfType<ConnectorError.TransientError>("id diferente do pedido depois de 200: relê, nunca recusa");
        Rejected((await Connector(None).SetListingStatusAsync(Call(), "MLA1", ListingStatusChange.Pause)).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        Rejected((await Connector(None).GetModerationAsync(Call(), Listing + "\n")).Error).Code.Should().Be(ConnectorGuard.InvalidValueCode);
        None.Requests.Should().BeEmpty();
    }
}
