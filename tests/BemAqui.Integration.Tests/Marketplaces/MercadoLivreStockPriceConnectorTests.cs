using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01d, contrato do conector do Mercado Livre sobre respostas montadas (sem banco, ids fictícios): anúncio comum (CA 2), variação (CA 3), estoque por origem e
/// troca de tipo (CA 4), mais de uma origem sem escolha (CA 5), Full e anúncio sem edição (CA 6), preço pelos dois caminhos (CA 7), recusa de preço por motivo
/// (CA 8), tradução de erros (CA 10), conta dona e token fora da mensagem (CA 11) e resposta malformada (CA 12).
/// </summary>
public class MercadoLivreStockPriceConnectorTests
{
    private const string Seller = "123456789";
    private const string Listing = "MLB1000000101";
    private const string UserProduct = "MLBU2000000101";
    private const string Token = "APP_USR-EXEMPLO-ACESSO-ml01d";

    private static MercadoLivreConnector Connector(Recorder handler, string pricePath = MercadoLivrePricePaths.Item) =>
        new(new HandlerHttpClientFactory(handler), Options.Create(new MercadoLivreOptions { PricePath = pricePath }));

    private static ChannelCall Call(string seller = Seller) => new(new ChannelAccountRef(Guid.NewGuid(), seller), new BearerCanary(Token), MercadoLivreLimits.Defaults);

    private const string OriginData = "{\"stock_by_origin\":true,\"user_product_id\":\"" + UserProduct + "\"}";

    private static string Settings(string origin) => "{\"stock_origin_id\":\"" + origin + "\"}";

    private static HttpResponseMessage Ok(string json, string? version = null)
    {
        var response = FakeMercadoLivre.Json(HttpStatusCode.OK, json);
        if (version is not null)
        {
            response.Headers.TryAddWithoutValidation("x-version", version);
        }

        return response;
    }

    private static string Stock(params (string Type, string? Store)[] locations) => new JsonObject
    {
        ["user_id"] = long.Parse(Seller, System.Globalization.CultureInfo.InvariantCulture),
        ["locations"] = new JsonArray(locations.Select(l => (JsonNode)(l.Store is null
            ? new JsonObject { ["type"] = l.Type, ["quantity"] = 3 }
            : new JsonObject { ["type"] = l.Type, ["store_id"] = l.Store, ["quantity"] = 3 })).ToArray()),
    }.ToJsonString();

    private static string Refusal(string cause) =>
        "{\"message\":\"<script>alert(1)</script> " + Token + "\",\"error\":\"validation_error\",\"status\":400,\"cause\":[{\"code\":\"" + cause + "\",\"message\":\"texto do canal\"}]}";

    // ---- CA 2 e 3: anúncio comum, valor absoluto, só a variação

    [Fact]
    public async Task Anuncio_comum_envia_a_quantidade_absoluta_do_anuncio_com_o_token_da_conta_e_le_o_eco()
    {
        var handler = new Recorder(_ => Ok("{\"id\":\"" + Listing + "\",\"available_quantity\":7}"));
        var target = new ChannelWriteTarget(Listing, null, "{\"logistic_type\":\"drop_off\"}");

        var result = await Connector(handler).SetStockAsync(Call(), target, 7);

        result.IsSuccess.Should().BeTrue();
        result.Value.Quantity.Should().Be(7);
        handler.Requests.Should().ContainSingle();
        var sent = handler.Requests[0];
        sent.Method.Should().Be(HttpMethod.Put);
        sent.Uri.Should().Be("https://api.mercadolibre.com/items/" + Listing);
        JsonNode.Parse(sent.Body!)!.ToJsonString().Should().Be("{\"available_quantity\":7}", "valor absoluto, nunca diferença");
        sent.Authorization.Should().Be("Bearer " + Token);
        target.Meter.Made.Should().Be(1);
    }

    [Fact]
    public async Task Variacao_muda_so_ela_pelo_recurso_da_variacao_sem_mandar_a_lista()
    {
        var handler = new Recorder(_ => Ok("[{\"id\":222,\"available_quantity\":4}]"));

        var result = await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, "222"), 4);

        result.IsSuccess.Should().BeTrue();
        result.Value.Quantity.Should().BeNull("o eco fora de objeto não é lido");
        handler.Requests.Should().ContainSingle().Which.Uri.Should().Be("https://api.mercadolibre.com/items/" + Listing + "/variations/222");
        handler.Requests[0].Body.Should().NotContain("variations", "a lista inteira apagaria as outras variações");
    }

    // ---- CA 4 e 5: estoque por origem

    [Fact]
    public async Task Estoque_por_origem_le_a_versao_e_grava_na_origem_unica_sem_tocar_a_quantidade_do_anuncio()
    {
        var handler = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Stock(("seller_warehouse", "55501"), ("meli_facility", null)), "42") : Ok("{}"));
        var target = new ChannelWriteTarget(Listing, null, OriginData);

        var result = await Connector(handler).SetStockAsync(Call(), target, 9);

        result.IsSuccess.Should().BeTrue();
        handler.Requests.Select(r => r.Method + " " + r.Uri).Should().Equal(
            "GET https://api.mercadolibre.com/user-products/" + UserProduct + "/stock",
            "PUT https://api.mercadolibre.com/user-products/" + UserProduct + "/stock/type/seller_warehouse");
        handler.Requests[1].Version.Should().Be("42");
        JsonNode.Parse(handler.Requests[1].Body!)!.ToJsonString().Should().Be("{\"locations\":[{\"store_id\":\"55501\",\"quantity\":9}]}");
        handler.Requests.Should().NotContain(r => r.Uri.Contains("/items/", StringComparison.Ordinal), "a quantidade do anúncio é ignorada pelo canal");
        target.Meter.Made.Should().Be(2);
    }

    [Fact]
    public async Task Mais_de_uma_origem_sem_escolha_na_conta_recusa_sem_escrever_e_com_escolha_grava_nela()
    {
        var stock = Stock(("seller_warehouse", "55501"), ("seller_warehouse", "55502"));
        var handler = new Recorder(r => r.Method == HttpMethod.Get ? Ok(stock, "7") : Ok("{}"));

        var refused = await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData), 3);

        Rejected(refused.Error).Code.Should().Be(MercadoLivreWrites.StockOriginRequiredCode);
        Rejected(refused.Error).SafeMessage.Should().Be("Escolha a origem do estoque no Mercado Livre.");
        handler.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);

        handler.Requests.Clear();
        var chosen = await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData, AccountSettings: Settings("55502")), 3);
        chosen.IsSuccess.Should().BeTrue();
        handler.Requests.Last().Body.Should().Contain("\"store_id\":\"55502\"");

        handler.Requests.Clear();
        var missing = await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData, AccountSettings: Settings("99999")), 3);
        Rejected(missing.Error).Code.Should().Be(MercadoLivreWrites.StockOriginNotFoundCode);
        handler.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task Endereco_de_venda_grava_no_proprio_tipo_e_so_o_centro_do_canal_recusa_sem_escrever()
    {
        var handler = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Stock(("selling_address", null)), "3") : Ok("{}"));
        (await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData), 5)).IsSuccess.Should().BeTrue();
        handler.Requests.Last().Uri.Should().EndWith("/stock/type/selling_address");
        JsonNode.Parse(handler.Requests.Last().Body!)!.ToJsonString().Should().Be("{\"quantity\":5}");

        var full = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Stock(("meli_facility", null)), "3") : throw new InvalidOperationException("não escreve"));
        Rejected((await Connector(full).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData), 5)).Error).Code
            .Should().Be(MercadoLivreWrites.ChannelFulfillmentCode);
    }

    [Fact]
    public async Task Variacao_com_estoque_por_origem_usa_o_User_Product_da_variacao()
    {
        var handler = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Stock(("selling_address", null)), "1") : Ok("{}"));
        var target = new ChannelWriteTarget(Listing, "333", OriginData, "{\"user_product_id\":\"MLBU2000000333\"}");

        (await Connector(handler).SetStockAsync(Call(), target, 2)).IsSuccess.Should().BeTrue();

        handler.Requests.Should().OnlyContain(r => r.Uri.Contains("/user-products/MLBU2000000333/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Troca_de_tipo_o_canal_recusa_o_caminho_comum_o_conector_rele_o_anuncio_e_nao_grava_sem_a_base_comparar_a_origem()
    {
        var reread = FakeMercadoLivre.Item(Listing, Seller);
        reread["tags"] = new JsonArray("warehouse_management");
        reread["user_product_id"] = UserProduct;
        var handler = new Recorder(r => (r.Method.Method, r.RequestUri!.AbsolutePath) switch
        {
            ("PUT", var p) when p == "/items/" + Listing => FakeMercadoLivre.Json(HttpStatusCode.BadRequest, Refusal("item.available_quantity.not_modifiable")),
            ("GET", var p) when p == "/items/" + Listing => Ok(reread.ToJsonString()),
            ("GET", _) => Ok(Stock(("seller_warehouse", "55501")), "11"),
            _ => Ok("{}"),
        });
        var target = new ChannelWriteTarget(Listing, null, "{\"logistic_type\":\"drop_off\"}");

        var result = await Connector(handler).SetStockAsync(Call(), target, 6);

        // Revisão M1: a base comparou com a soma das origens; nada é gravado até a importação guardar a marca e a base ler a origem antes.
        Rejected(result.Error).Code.Should().Be(MercadoLivreWrites.StockPathChangedCode);
        handler.Requests.Select(r => r.Method.Method).Should().Equal("PUT", "GET");
        target.Meter.Made.Should().Be(2);
    }

    // ---- CA 6: Full, encerrado, pausado, em revisão

    [Fact]
    public async Task Anuncio_no_Full_nao_recebe_estoque_e_nenhuma_chamada_sai()
    {
        var handler = new Recorder(_ => throw new InvalidOperationException("não chama"));
        var target = new ChannelWriteTarget(Listing, null, "{\"logistic_type\":\"fulfillment\"}");

        var result = await Connector(handler).SetStockAsync(Call(), target, 4);

        Rejected(result.Error).Code.Should().Be(MercadoLivreWrites.ChannelFulfillmentCode);
        handler.Requests.Should().BeEmpty();
        target.Meter.Made.Should().Be(0);
    }

    [Theory]
    [InlineData("closed", MercadoLivreWrites.ListingClosedCode)]
    [InlineData("paused", MercadoLivreWrites.ListingPausedCode)]
    [InlineData("under_review", MercadoLivreWrites.ListingUnderReviewCode)]
    [InlineData("active", MercadoLivreWrites.StockRefusedCode)]
    public async Task Recusa_do_estoque_le_a_situacao_do_anuncio_e_devolve_o_codigo_neutro_com_a_mensagem_fixa(string status, string code)
    {
        var item = FakeMercadoLivre.Item(Listing, Seller);
        item["status"] = status;
        var handler = new Recorder(r => r.Method == HttpMethod.Put
            ? FakeMercadoLivre.Json(HttpStatusCode.BadRequest, Refusal("item.status.invalid"))
            : Ok(item.ToJsonString()));

        var error = Rejected((await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null), 1)).Error);

        error.Code.Should().Be(code);
        error.SafeMessage.Should().Be(MercadoLivreWrites.Messages[code]).And.NotContain("script").And.NotContain(Token).And.NotContain("texto do canal");
    }

    // ---- CA 7: preço pelos dois caminhos

    [Fact]
    public async Task Preco_vai_em_reais_com_duas_casas_no_campo_do_anuncio_ou_da_variacao()
    {
        var handler = new Recorder(_ => Ok("{\"id\":\"" + Listing + "\",\"price\":89.9}"));

        var listing = await Connector(handler).SetPriceAsync(Call(), new ChannelWriteTarget(Listing, null), 89.9m);
        listing.IsSuccess.Should().BeTrue();
        listing.Value.Price.Should().Be(89.9m);
        handler.Requests[0].Method.Should().Be(HttpMethod.Put);
        handler.Requests[0].Uri.Should().Be("https://api.mercadolibre.com/items/" + Listing);
        handler.Requests[0].Body.Should().Be("{\"price\":89.90}");

        (await Connector(handler).SetPriceAsync(Call(), new ChannelWriteTarget(Listing, "444"), 10.555m)).IsSuccess.Should().BeTrue();
        handler.Requests[1].Uri.Should().EndWith("/items/" + Listing + "/variations/444");
        handler.Requests[1].Body.Should().Be("{\"price\":10.56}");
    }

    [Fact]
    public async Task Com_a_API_de_precos_configurada_o_preco_vai_por_ela()
    {
        var handler = new Recorder(_ => Ok("{\"amount\":45.5,\"currency_id\":\"BRL\"}"));

        var result = await Connector(handler, MercadoLivrePricePaths.PricesApi).SetPriceAsync(Call(), new ChannelWriteTarget(Listing, null), 45.5m);

        result.IsSuccess.Should().BeTrue();
        result.Value.Price.Should().Be(45.5m);
        handler.Requests[0].Method.Should().Be(HttpMethod.Post);
        handler.Requests[0].Uri.Should().Be("https://api.mercadolibre.com/items/" + Listing + "/prices/standard");
        handler.Requests[0].Body.Should().Be("{\"amount\":45.50,\"currency_id\":\"BRL\"}");
    }

    // ---- CA 8: recusa de preço é estado, com o motivo

    [Theory]
    [InlineData("item.price.automatic_pricing_active", MercadoLivreWrites.PriceAutomationCode)]
    [InlineData("item.price.not_modifiable.promotion", MercadoLivreWrites.ChannelPromotionCode)]
    [InlineData("item.price.range.invalid", MercadoLivreWrites.PriceOutOfRangeCode)]
    [InlineData("item.price.invalid", MercadoLivreWrites.PriceRefusedCode)]
    [InlineData("item.status.closed", MercadoLivreWrites.PriceListingNotEditableCode)]
    [InlineData("codigo.novo", MercadoLivreWrites.PriceRefusedCode)]
    public async Task Recusa_de_preco_vira_Rejected_com_o_codigo_do_motivo_e_a_mensagem_fixa(string cause, string code)
    {
        var handler = new Recorder(_ => FakeMercadoLivre.Json(HttpStatusCode.BadRequest, Refusal(cause)));

        var error = Rejected((await Connector(handler).SetPriceAsync(Call(), new ChannelWriteTarget(Listing, null), 50m)).Error);

        error.Code.Should().Be(code);
        error.SafeMessage.Should().Be(MercadoLivreWrites.Messages[code]).And.NotContain(Token).And.NotContain("<");
        ChannelValuesOk(error);
        handler.Requests.Should().ContainSingle("recusa não se repete no conector");
    }

    [Fact]
    public void Motivo_da_automatizacao_e_a_frase_da_tela()
    {
        MercadoLivreWrites.Messages[MercadoLivreWrites.PriceAutomationCode].Should()
            .Be("O Mercado Livre controla o preço deste anúncio. Desligue a automatização de preço lá para o sistema voltar a atualizar.");
        foreach (var (code, message) in MercadoLivreWrites.Messages)
        {
            ConnectorGuard.CheckError(ConnectorError.Rejected(code, message)).Should().Be(ConnectorError.Rejected(code, message), "código e mensagem passam pela conferência do núcleo");
        }
    }

    // ---- CA 10: erros e limites

    public static TheoryData<int, string> Errors => new()
    {
        { 429, "RateLimited" },
        { 401, "Unauthorized" },
        { 404, "NotFound" },
        { 500, "Transient" },
        { 503, "Transient" },
        { 408, "Transient" },
        { 409, "Transient" },
        { 302, "Transient" },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public async Task Resposta_do_canal_vira_o_erro_neutro_no_estoque_e_no_preco(int status, string expected)
    {
        Recorder Handler() => new(_ =>
        {
            var response = FakeMercadoLivre.Json((HttpStatusCode)status, "{\"message\":\"x\",\"error\":\"e\",\"status\":" + status + ",\"cause\":[]}");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return response;
        });

        var stock = (await Connector(Handler()).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null), 1)).Error;
        var price = (await Connector(Handler()).SetPriceAsync(Call(), new ChannelWriteTarget(Listing, null), 1m)).Error;

        foreach (var error in new[] { stock, price })
        {
            error!.GetType().Name.Should().Be(expected + "Error");
            if (error is ConnectorError.RateLimitedError limited)
            {
                limited.Scope.Should().Be(ConnectorScope.App, "o limite do canal é principalmente por aplicativo (F3)");
                limited.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
            }
        }
    }

    [Fact]
    public async Task Versao_defasada_no_estoque_por_origem_e_passageira()
    {
        var handler = new Recorder(r => r.Method == HttpMethod.Get
            ? Ok(Stock(("selling_address", null)), "1")
            : FakeMercadoLivre.Json(HttpStatusCode.Conflict, "{\"message\":\"version\",\"status\":409}"));

        (await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData), 1)).Error.Should().BeOfType<ConnectorError.TransientError>();
    }

    // ---- CA 11: conta dona

    [Fact]
    public async Task Estoque_de_outro_vendedor_e_anuncio_relido_de_outro_vendedor_nunca_sao_escritos()
    {
        var other = new Recorder(r => r.Method == HttpMethod.Get ? Ok(Stock(("selling_address", null)).Replace(Seller, "987654321", StringComparison.Ordinal), "1") : throw new InvalidOperationException());
        Rejected((await Connector(other).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData), 1)).Error).Code
            .Should().Be(MercadoLivreWrites.NotAccountListingCode);

        var foreign = FakeMercadoLivre.Item(Listing, "987654321");
        var reread = new Recorder(r => r.Method == HttpMethod.Put
            ? FakeMercadoLivre.Json(HttpStatusCode.Forbidden, Refusal("forbidden"))
            : Ok(foreign.ToJsonString()));
        Rejected((await Connector(reread).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null), 1)).Error).Code
            .Should().Be(MercadoLivreWrites.NotAccountListingCode);
        reread.Requests.Count(r => r.Method == HttpMethod.Put).Should().Be(1);
    }

    [Theory]
    [InlineData("MLA1000000101", null)]
    [InlineData("MLB1000000101/../users", null)]
    [InlineData(Listing, "12a")]
    public async Task Id_fora_do_formato_nao_sai(string listingId, string? variationId)
    {
        var handler = new Recorder(_ => throw new InvalidOperationException("não chama"));

        (await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(listingId, variationId), 1)).Error.Should().BeOfType<ConnectorError.RejectedError>();
        (await Connector(handler).SetPriceAsync(Call(), new ChannelWriteTarget(listingId, variationId), 1m)).Error.Should().BeOfType<ConnectorError.RejectedError>();
        (await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null), -1)).Error.Should().BeOfType<ConnectorError.RejectedError>();
        handler.Requests.Should().BeEmpty();
    }

    // ---- CA 12: resposta não confiável

    public static TheoryData<string, string?> BadStock => new()
    {
        { "não é json", "1" },
        { "{\"locations\":\"x\"}", "1" },
        { "{\"locations\":[{\"type\":\"seller_warehouse\",\"store_id\":\"-1\"}]}", "1" },
        { "{\"locations\":[{\"type\":\"seller_warehouse\"}]}", "1" },
        { "{\"user_id\":\"abc\",\"locations\":[]}", "1" },
        { "{\"locations\":[{\"type\":\"selling_address\"}]}", null },
        { "{\"locations\":[{\"type\":\"selling_address\"}]}", "1; DROP" },
    };

    [Theory]
    [MemberData(nameof(BadStock))]
    public async Task Leitura_do_estoque_por_origem_malformada_ou_sem_versao_recusa_sem_escrever(string body, string? version)
    {
        var handler = new Recorder(r => r.Method == HttpMethod.Get ? Ok(body, version) : throw new InvalidOperationException("não escreve"));

        var error = Rejected((await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData), 1)).Error);

        error.Code.Should().Be(ConnectorGuard.InvalidValueCode);
        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Corpo_acima_do_teto_e_eco_sem_sentido_nao_derrubam_nada()
    {
        // Revisão A1: a escrita aceita (2xx) com o anúncio inteiro acima do teto vale pelo status, sem eco; nunca vira recusa.
        var pad = new string('x', MercadoLivreLimits.MaxListingResponseBytes);
        var big = new Recorder(_ => Ok("{\"price\":1,\"available_quantity\":2,\"pad\":\"" + pad + "\"}"));
        var price = await Connector(big).SetPriceAsync(Call(), new ChannelWriteTarget(Listing, null), 1m);
        price.IsSuccess.Should().BeTrue();
        price.Value.Price.Should().BeNull();
        var stock = await Connector(big).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null), 2);
        stock.IsSuccess.Should().BeTrue();
        stock.Value.Quantity.Should().BeNull();
        var bigRead = new Recorder(_ => Ok("{\"locations\":[],\"pad\":\"" + pad + "\"}", "1"));
        Rejected((await Connector(bigRead).ReadStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData)))!.Error).Code
            .Should().Be(ConnectorGuard.InvalidValueCode, "só a leitura acima do teto é recusada");

        foreach (var echo in new[] { "{\"price\":-5}", "{\"price\":\"10\"}", "{\"price\":1e30}", "[1]", "{}" })
        {
            var result = await Connector(new Recorder(_ => Ok(echo))).SetPriceAsync(Call(), new ChannelWriteTarget(Listing, null), 1m);
            result.IsSuccess.Should().BeTrue();
            result.Value.Price.Should().BeNull(echo);
        }

        var fraction = await Connector(new Recorder(_ => Ok("{\"available_quantity\":2.5}"))).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null), 2);
        fraction.Value.Quantity.Should().BeNull("quantidade fracionada não tem sentido");
    }

    // ---- revisões M1, M2 e M3: leitura da origem antes, User Product da variação, limite próprio da leitura

    [Fact]
    public async Task Leitura_antes_devolve_a_quantidade_da_origem_escolhida_e_a_gravacao_usa_a_mesma_leitura()
    {
        var stock = "{\"user_id\":" + Seller + ",\"locations\":[{\"type\":\"seller_warehouse\",\"store_id\":\"55501\",\"quantity\":0},"
            + "{\"type\":\"seller_warehouse\",\"store_id\":\"55502\",\"quantity\":30}]}";
        var handler = new Recorder(r => r.Method == HttpMethod.Get ? Ok(stock, "21") : Ok("{}"));
        var connector = (IMarketplaceConnector)Connector(handler);
        var target = new ChannelWriteTarget(Listing, null, OriginData, null, Settings("55501"));

        var read = (await connector.ReadStockAsync(Call(), target))!;
        read.Value.Quantity.Should().Be(0m, "a quantidade da origem escolhida, não a soma");
        var write = await connector.SetStockAsync(Call(), target with { Read = read.Value }, 20);

        write.IsSuccess.Should().BeTrue();
        handler.Requests.Select(r => r.Method.Method).Should().Equal("GET", "PUT");
        handler.Requests[1].Version.Should().Be("21");
        handler.Requests[1].Body.Should().Be("{\"locations\":[{\"store_id\":\"55501\",\"quantity\":20}]}");
        (await connector.ReadStockAsync(Call(), new ChannelWriteTarget(Listing, null, "{\"logistic_type\":\"drop_off\"}"))).Should().BeNull("anúncio comum não lê antes");
    }

    [Fact]
    public async Task Variacao_sem_User_Product_rele_o_anuncio_e_sem_ele_na_variacao_recusa_sem_usar_o_do_anuncio()
    {
        var reread = FakeMercadoLivre.Item(Listing, Seller);
        reread["tags"] = new JsonArray("warehouse_management");
        reread["user_product_id"] = UserProduct;
        reread["variations"] = new JsonArray(FakeMercadoLivre.Variation(333, "Azul", "M", "SKU-A"));
        var handler = new Recorder(r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath == "/items/" + Listing
            ? Ok(reread.ToJsonString())
            : throw new InvalidOperationException("não lê nem grava o estoque do anúncio"));
        var target = new ChannelWriteTarget(Listing, "333", OriginData, null);

        var result = await Connector(handler).SetStockAsync(Call(), target, 2);

        Rejected(result.Error).Code.Should().Be(MercadoLivreWrites.StockOriginUnknownCode);
        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Limite_da_leitura_do_estoque_por_origem_adia_so_o_pedido()
    {
        var handler = new Recorder(_ => FakeMercadoLivre.Json(HttpStatusCode.TooManyRequests, "{}"));

        var read = await ((IMarketplaceConnector)Connector(handler)).ReadStockAsync(Call(), new ChannelWriteTarget(Listing, null, OriginData));

        read!.Error.Should().BeOfType<ConnectorError.RateLimitedError>().Which.Scope.Should().Be(ConnectorScope.Resource);
        var common = await Connector(handler).SetStockAsync(Call(), new ChannelWriteTarget(Listing, null), 2);
        common.Error.Should().BeOfType<ConnectorError.RateLimitedError>().Which.Scope.Should().Be(ConnectorScope.App, "o resto do canal segue o escopo do aplicativo");
    }

    // ---- parâmetro da conta e importação

    [Theory]
    [InlineData("stock_origin_id", "55501", true)]
    [InlineData("stock_origin_id", "55a01", false)]
    [InlineData("stock_origin_id", "", false)]
    [InlineData("stock_origin_id", "123456789012345678901", false)]
    [InlineData("outra_chave", "55501", false)]
    public void Origem_do_estoque_e_conferida_pelo_conector(string key, string value, bool valid) =>
        Connector(new Recorder(_ => throw new InvalidOperationException())).IsValidSetting(key, value).Should().Be(valid);

    [Fact]
    public void Importacao_guarda_o_User_Product_do_anuncio_e_da_variacao_e_ignora_o_fora_do_formato()
    {
        var item = FakeMercadoLivre.Item(Listing, Seller);
        item["tags"] = new JsonArray("warehouse_management");
        item["user_product_id"] = UserProduct;
        var variation = FakeMercadoLivre.Variation(555, "Azul", "M", "SKU-A");
        variation["user_product_id"] = "MLBU2000000555";
        var bad = FakeMercadoLivre.Variation(556, "Azul", "G", "SKU-B");
        bad["user_product_id"] = "<b>MLBU1</b>";
        item["variations"] = new JsonArray(variation, bad);
        using var document = JsonDocument.Parse(item.ToJsonString());

        var data = MercadoLivreListings.ReadItem(document.RootElement);

        MercadoLivreWrites.ReadStored(data.ConnectorData).Should().Be(new MercadoLivreWrites.Stored("drop_off", true, UserProduct));
        MercadoLivreWrites.UserProductOf(data, "555").Should().Be("MLBU2000000555");
        MercadoLivreWrites.UserProductOf(data, "556").Should().BeNull("revisão M2: variação sem User Product válido nunca usa o do anúncio");
        data.Variations.Single(v => v.ExternalId == "556").ConnectorData.Should().BeNull();
    }

    [Fact]
    public void Capacidades_declaram_variacao_e_estoque_por_origem_e_o_teto_de_chamadas()
    {
        var connector = Connector(new Recorder(_ => throw new InvalidOperationException()));
        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.Variations).And.HaveFlag(ConnectorCapabilities.StockByOrigin);
        ((IMarketplaceConnector)connector).SetStockCalls.Should().Be(3);
        ((IMarketplaceConnector)connector).StockReadsPerMinutePerApp.Should().Be(90);
        ((IMarketplaceConnector)connector).SetPriceCalls.Should().Be(1);
    }

    private static ConnectorError.RejectedError Rejected(ConnectorError? error) => error.Should().BeOfType<ConnectorError.RejectedError>().Subject;

    private static void ChannelValuesOk(ConnectorError.RejectedError error) =>
        ConnectorGuard.CheckError(error).Should().Be(error, "código e mensagem passam pela conferência do núcleo");

    /// <summary>Uma requisição recebida: método, endereço, corpo, autorização e a versão do estoque.</summary>
    internal sealed record Received(HttpMethod Method, string Uri, string? Body, string? Authorization, string? Version);

    /// <summary>Handler que guarda todas as requisições (o conector nunca monta o próprio cliente).</summary>
    internal sealed class Recorder(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Received> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Received(request.Method, request.RequestUri!.AbsoluteUri, body, request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("x-version", out var v) ? v.First() : null));
            return respond(request);
        }
    }
}
