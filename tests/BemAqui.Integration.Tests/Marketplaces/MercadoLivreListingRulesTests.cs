using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01c, unidade do conector do Mercado Livre sobre as respostas montadas (sem banco): situação (CA 4), SKU (CA 5), releitura e erros neutros (CA 6), hash pelos
/// campos que o ERP usa (CA 7), variações (CA 8), catálogo, centro do canal e estoque por origem (CA 12 a 14), anúncio malicioso (CA 15), paginação e varredura
/// (CA 2 e 3) e o orçamento de chamadas por página (CA 17).
/// </summary>
public class MercadoLivreListingRulesTests
{
    private const string Seller = "123456789";

    private static MercadoLivreConnector Connector(HttpMessageHandler handler) => new(new HandlerHttpClientFactory(handler));

    private static ChannelCall Call(string seller = Seller) => new(new ChannelAccountRef(Guid.NewGuid(), seller), new BearerCanary("APP_USR-EXEMPLO-ACESSO-ml01c"), MercadoLivreLimits.Defaults);

    private static ListingData Read(JsonNode item)
    {
        using var document = JsonDocument.Parse(item.ToJsonString());
        return MercadoLivreListings.ReadItem(document.RootElement);
    }

    private static JsonObject Sample(string file) => JsonNode.Parse(MercadoLivreSamples.Read(file))!.AsObject();

    private static readonly ListingImportOptions Options = new();

    // ---- CA 4: situação

    [Theory]
    [InlineData("active", ListingStatus.Active)]
    [InlineData("paused", ListingStatus.Paused)]
    [InlineData("closed", ListingStatus.Closed)]
    [InlineData("under_review", ListingStatus.UnderReview)]
    [InlineData("inactive", ListingStatus.UnderReview)]
    [InlineData("payment_required", ListingStatus.UnderReview)]
    public void Situacao_do_canal_vira_a_situacao_neutra(string code, ListingStatus expected)
    {
        var item = FakeMercadoLivre.Item("MLB1000000010", Seller);
        item["status"] = code;
        var data = Read(item);
        data.Status.Should().Be(expected);
        data.Notes.Should().BeNull("situação conhecida não gera aviso");
    }

    [Fact]
    public void Situacao_inventada_vira_em_revisao_com_a_observacao_e_o_codigo()
    {
        var item = FakeMercadoLivre.Item("MLB1000000011", Seller);
        item["status"] = "situacao_nova";
        var data = Read(item);
        data.Status.Should().Be(ListingStatus.UnderReview, "desconhecida não recebe nada");
        data.Notes.Should().ContainSingle().Which.Should().Be(new ListingNote(ListingNoteKinds.UnknownStatus, "situacao_nova"));
    }

    // ---- CA 5: SKU

    [Fact]
    public void SKU_vem_do_atributo_na_falta_dele_do_campo_antigo_e_sem_nenhum_e_nulo()
    {
        var both = FakeMercadoLivre.Item("MLB1000000012", Seller, sku: "ATRIBUTO-1");
        both["seller_custom_field"] = "CAMPO-ANTIGO";
        Read(both).SellerSku.Should().Be("ATRIBUTO-1", "o atributo SELLER_SKU vem primeiro");

        var legacy = FakeMercadoLivre.Item("MLB1000000013", Seller);
        legacy["attributes"] = new JsonArray();
        legacy["seller_custom_field"] = "CAMPO-ANTIGO";
        Read(legacy).SellerSku.Should().Be("CAMPO-ANTIGO");

        var none = FakeMercadoLivre.Item("MLB1000000014", Seller);
        none["attributes"] = new JsonArray();
        none["seller_custom_field"] = null;
        Read(none).SellerSku.Should().BeNull("sem SKU, o anúncio vem sem sugestão");
    }

    // ---- CA 8: variações (resposta montada da pasta de exemplos)

    [Fact]
    public void Anuncio_com_variacoes_traz_uma_variacao_por_cor_e_tamanho_com_SKU_atributos_preco_e_quantidade()
    {
        var data = Read(Sample("anuncio-variacoes.json"));
        data.ExternalId.Should().Be("MLB1000000001");
        data.SellerId.Should().Be(Seller);
        data.Variations.Should().HaveCount(6);
        var first = data.Variations[0];
        first.ExternalId.Should().Be("10000000001");
        first.SellerSku.Should().Be("CAM-AZ-P");
        first.Attributes.Should().Equal(new ListingAttributeData("Cor", "Azul"), new ListingAttributeData("Tamanho", "P"));
        first.Price.Should().Be(59.9m);
        first.Quantity.Should().Be(10m);
        data.Variations[5].SellerSku.Should().Be("CAM-VD-G-ANTIGO", "sem o atributo, a variação usa o campo antigo");
        data.Fulfillment.Should().Be(ListingFulfillment.Seller);
        data.IsCatalog.Should().BeFalse();

        var sanitized = ListingSanitizer.Sanitize(data, Seller, new MercadoLivreConnector(new HandlerHttpClientFactory(new ScriptedHandler(_ => throw new InvalidOperationException()))).ChannelHosts, Options);
        sanitized.Snapshot!.Variations.Should().HaveCount(6);
        sanitized.Snapshot.Permalink.Should().StartWith("https://produto.mercadolivre.com.br/");
    }

    [Fact]
    public void Variacao_repetida_ou_sem_id_numerico_recusa_o_anuncio()
    {
        var item = Sample("anuncio-variacoes.json");
        item["variations"]!.AsArray()[1]!["id"] = 10000000001;
        Read(item).Should().BeSameAs(MercadoLivreListings.Refused);
        var bad = Sample("anuncio-variacoes.json");
        bad["variations"]!.AsArray()[0]!["id"] = "abc";
        Read(bad).Should().BeSameAs(MercadoLivreListings.Refused);
    }

    // ---- CA 12 a 14: catálogo, centro do canal e estoque por origem

    [Fact]
    public void Anuncio_de_catalogo_no_centro_do_canal_com_estoque_por_origem()
    {
        var data = Read(Sample("anuncio-catalogo-full.json"));
        data.IsCatalog.Should().BeTrue();
        data.Fulfillment.Should().Be(ListingFulfillment.Channel);
        data.SellerSku.Should().Be("MESA-01");
        data.Barcode.Should().Be("7891234567895");
        ListingConnectorDataKeys.IsStockByOrigin(data.ConnectorData).Should().BeTrue();
        data.ConnectorData.Should().Contain("fulfillment").And.Contain("MLB20000001");

        var other = Sample("anuncio-catalogo-full.json");
        other["tags"] = new JsonArray("good_quality_thumbnail");
        other["shipping"]!["logistic_type"] = "xd_drop_off";
        var changed = Read(other);
        changed.Fulfillment.Should().Be(ListingFulfillment.Seller, "a releitura atualiza a marca quando a logística muda");
        ListingConnectorDataKeys.IsStockByOrigin(changed.ConnectorData).Should().BeFalse();
    }

    // ---- CA 7: hash pelos campos que o ERP usa, não pela resposta inteira

    [Fact]
    public void Mesma_resposta_com_campos_em_outra_ordem_e_campo_que_o_ERP_nao_usa_da_o_mesmo_hash()
    {
        var original = Sample("anuncio-catalogo-full.json");
        var reordered = new JsonObject(original.Reverse().Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
        reordered["sold_quantity"] = 99;
        reordered["shipping"] = new JsonObject { ["free_shipping"] = true, ["logistic_type"] = "fulfillment", ["mode"] = "me2" };
        var hosts = new[] { MercadoLivreConnector.ListingHost };
        var a = ListingSanitizer.Sanitize(Read(original), Seller, hosts, Options).Snapshot!.Hash();
        var b = ListingSanitizer.Sanitize(Read(reordered), Seller, hosts, Options).Snapshot!.Hash();
        b.Should().Be(a);

        original["price"] = 950.0m;
        ListingSanitizer.Sanitize(Read(original), Seller, hosts, Options).Snapshot!.Hash().Should().NotBe(a, "o preço é campo que o ERP usa");
    }

    // ---- CA 15: anúncio malicioso é saneado ou recusado, sem derrubar a página

    [Fact]
    public void Anuncio_malicioso_e_saneado_ou_recusado_um_a_um()
    {
        var hosts = new[] { MercadoLivreConnector.ListingHost };

        var html = FakeMercadoLivre.Item("MLB1000000020", Seller, title: "<script>alert(1)</script>Mesa <b>boa</b>\u0007");
        var cleaned = ListingSanitizer.Sanitize(Read(html), Seller, hosts, Options).Snapshot!;
        cleaned.Title.Should().NotContain("<").And.NotContain("\u0007").And.Contain("Mesa").And.Contain("boa");

        var outside = FakeMercadoLivre.Item("MLB1000000021", Seller);
        outside["permalink"] = "https://golpe.example.com/MLB1000000021";
        ListingSanitizer.Sanitize(Read(outside), Seller, hosts, Options).Snapshot!.Permalink.Should().BeNull("endereço fora dos hosts do canal não vira link");

        var giant = FakeMercadoLivre.Item("MLB1000000022", Seller, sku: new string('X', 50_000));
        ListingSanitizer.Sanitize(Read(giant), Seller, hosts, Options).Snapshot!.SellerSku!.Length.Should().BeLessThanOrEqualTo(ListingLimits.SkuMax);

        var dollar = FakeMercadoLivre.Item("MLB1000000023", Seller);
        dollar["currency_id"] = "USD";
        var foreignCurrency = Read(dollar);
        foreignCurrency.Price.Should().BeNull("fora do real, o anúncio vem sem preço");
        foreignCurrency.Notes.Should().ContainSingle(n => n.Kind == ListingNoteKinds.CurrencyNotSupported);

        foreach (var (field, value) in new (string, JsonNode?)[] { ("price", -1), ("price", "10"), ("available_quantity", -3), ("available_quantity", 1.5), ("id", "MLA1000000024"), ("id", "MLB1;DROP"), ("seller_id", "abc") })
        {
            var item = FakeMercadoLivre.Item("MLB1000000024", Seller);
            item[field] = value?.DeepClone();
            Read(item).Should().BeSameAs(MercadoLivreListings.Refused, field + " fora do esperado recusa o item");
        }

        var empty = FakeMercadoLivre.Item("MLB1000000025", Seller, title: "<b></b>");
        Read(empty).Should().BeSameAs(MercadoLivreListings.Refused, "título que só tinha marcação fica vazio");

        // A página com um item recusado não cai: o recusado conta como "fora do esperado" e os outros entram.
        var page = new ListingPage([Read(FakeMercadoLivre.Item("MLB1000000026", Seller)), MercadoLivreListings.Refused, Read(FakeMercadoLivre.Item("MLB1000000027", "987654321"))], null);
        var sanitizedPage = ListingSanitizer.SanitizePage(page, Seller, hosts, 20, Options);
        sanitizedPage.Accepted.Should().ContainSingle();
        sanitizedPage.Invalid.Should().Be(1);
        sanitizedPage.Foreign.Should().Be(1, "anúncio de outro vendedor nunca entra (CA 16)");
    }

    // ---- CA 2, 3 e 17: lista em páginas, lote do tamanho de Limits, varredura e duas chamadas por página

    private static ScriptedHandler Channel(int count, out List<string> calls, int maxOffset = MercadoLivreLimits.ScanThreshold)
    {
        var fake = new FakeMercadoLivre { MaxOffset = maxOffset };
        var list = Enumerable.Range(0, count).Select(i => FakeMercadoLivre.Item("MLB" + (2_000_000_000L + i).ToString(System.Globalization.CultureInfo.InvariantCulture), Seller)).ToList();
        fake.Listings[Seller] = list;
        var seen = new List<string>();
        calls = seen;
        return new ScriptedHandler(request =>
        {
            seen.Add(request.RequestUri!.PathAndQuery);
            return fake.HandleAsync(request, CancellationToken.None).GetAwaiter().GetResult();
        });
    }

    [Fact]
    public async Task Lista_em_paginas_do_tamanho_do_lote_com_busca_e_detalhe_e_termina_sem_cursor()
    {
        var connector = Connector(Channel(45, out var calls));
        var ids = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await connector.ListListingsAsync(Call(), cursor);
            page.IsSuccess.Should().BeTrue();
            page.Value.Items.Count.Should().BeLessThanOrEqualTo(MercadoLivreLimits.BatchSize);
            ids.AddRange(page.Value.Items.Select(i => i.ExternalId));
            cursor = page.Value.NextCursor;
            pages++;
        }
        while (cursor is not null && pages < 10);

        pages.Should().Be(3);
        ids.Should().HaveCount(45).And.OnlyHaveUniqueItems();
        calls.Count(c => c.Contains("/items/search", StringComparison.Ordinal)).Should().Be(3);
        calls.Count(c => c.StartsWith("/items/bulk", StringComparison.Ordinal)).Should().Be(3, "duas chamadas por página: a busca e o lote");
        calls.Should().OnlyContain(c => !c.Contains("search_type=scan", StringComparison.Ordinal));
        calls.Where(c => c.StartsWith("/items/bulk", StringComparison.Ordinal)).Should().OnlyContain(c => c.Split(',').Length <= MercadoLivreLimits.BatchSize);
    }

    [Fact]
    public async Task Conta_acima_do_limite_da_paginacao_comum_usa_a_varredura_sem_perder_nem_repetir()
    {
        var connector = Connector(Channel(MercadoLivreLimits.ScanThreshold + 5, out var calls));
        var ids = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await connector.ListListingsAsync(Call(), cursor);
            page.IsSuccess.Should().BeTrue(page.Error?.ToString());
            ids.AddRange(page.Value.Items.Select(i => i.ExternalId));
            cursor = page.Value.NextCursor;
            pages++;
        }
        while (cursor is not null && pages < 200);

        ids.Should().HaveCount(MercadoLivreLimits.ScanThreshold + 5).And.OnlyHaveUniqueItems();
        calls.Count(c => c.Contains("offset=", StringComparison.Ordinal)).Should().Be(1, "a primeira chamada só descobre o tamanho");
        calls.Count(c => c.Contains("search_type=scan", StringComparison.Ordinal)).Should().BeGreaterThan(1);
    }

    // ---- revisão de segurança M3: só 404 é scroll vencido, sem limit junto do scroll_id, e no máximo dois recomeços

    [Fact]
    public async Task Varredura_com_scroll_vencido_recomeca_do_inicio_contando_os_recomecos_e_para_depois_de_dois()
    {
        var handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(HttpStatusCode.NotFound, """{"message":"scroll expired","error":"not_found","status":404,"cause":[]}"""));
        var connector = Connector(handler);

        var first = await connector.ListListingsAsync(Call(), MercadoLivreListings.ScanCursor(7, "ESCROLL-140"));
        first.IsSuccess.Should().BeTrue();
        first.Value.Items.Should().BeEmpty();
        first.Value.NextCursor.Should().Be(MercadoLivreListings.ScanCursor(8, string.Empty, 1));
        handler.Last!.RequestUri!.Query.Should().Contain("scroll_id=").And.NotContain("limit=", "scroll_id não se mistura com limit (F5)").And.NotContain("offset=");

        var second = await connector.ListListingsAsync(Call(), MercadoLivreListings.ScanCursor(3, "ESCROLL-60", 1));
        second.Value.NextCursor.Should().Be(MercadoLivreListings.ScanCursor(4, string.Empty, 2));

        var third = await connector.ListListingsAsync(Call(), MercadoLivreListings.ScanCursor(3, "ESCROLL-60", MercadoLivreLimits.ScanMaxRestarts));
        third.IsSuccess.Should().BeFalse("depois de dois recomeços a importação falha, com evento de saúde, em vez de recomeçar sem fim");
        third.Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(ListingErrorCodes.ScanRestartsExceeded);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Varredura_recusada_com_400_ou_403_falha_e_nao_recomeca(HttpStatusCode status)
    {
        var connector = Connector(new ScriptedHandler(_ => FakeMercadoLivre.Json(status, """{"message":"refused","error":"bad_request","status":400,"cause":[]}""")));
        var page = await connector.ListListingsAsync(Call(), MercadoLivreListings.ScanCursor(7, "ESCROLL-140"));
        page.IsSuccess.Should().BeFalse("recusa de verdade não é scroll vencido");
        page.Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be("channel_request_refused");
    }

    [Theory]
    [InlineData("s:1.3:ESCROLL-1")]
    [InlineData("s:1.x:ESCROLL-1")]
    [InlineData("o:20:abc")]
    [InlineData("o:20:1:2")]
    public async Task Cursor_com_recomecos_ou_total_fora_da_forma_nem_sai(string cursor)
    {
        var handler = new ScriptedHandler(_ => throw new InvalidOperationException("não chama"));
        var page = await Connector(handler).ListListingsAsync(Call(), cursor);
        page.Error.Should().BeOfType<ConnectorError.RejectedError>();
        handler.Calls.Should().Be(0);
    }

    // ---- revisão de segurança B1: paginação por deslocamento sem ordem garantida

    [Fact]
    public async Task Total_que_muda_no_meio_da_paginacao_por_deslocamento_marca_a_pagina_como_instavel()
    {
        var total = 45;
        var handler = new ScriptedHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("/items/search", StringComparison.Ordinal))
            {
                var offset = r.RequestUri.Query.Contains("offset=0", StringComparison.Ordinal) ? 0 : 20;
                var ids = Enumerable.Range(offset, 20).Select(i => "\"MLB" + (3_000_000_000L + i).ToString(System.Globalization.CultureInfo.InvariantCulture) + "\"");
                return FakeMercadoLivre.Json(HttpStatusCode.OK, "{\"results\":[" + string.Join(',', ids) + "],\"paging\":{\"total\":" + total + ",\"offset\":" + offset + ",\"limit\":20}}");
            }

            return FakeMercadoLivre.Json(HttpStatusCode.OK, "[]");
        });
        var connector = Connector(handler);

        var first = await connector.ListListingsAsync(Call(), null);
        first.Value.Unstable.Should().BeFalse();
        first.Value.NextCursor.Should().Be(MercadoLivreListings.OffsetCursor(20, 45), "o total da primeira página vai no cursor");

        var same = await connector.ListListingsAsync(Call(), first.Value.NextCursor);
        same.Value.Unstable.Should().BeFalse("o total não mudou");

        total = 44; // um anúncio sumiu no meio: a página seguinte pode ter pulado alguém
        var changed = await connector.ListListingsAsync(Call(), first.Value.NextCursor);
        changed.Value.Unstable.Should().BeTrue("com o total diferente, nada pode ser marcado como removido nesta rodada");
    }

    // ---- revisão de segurança M4: o custo da página é declarado

    [Fact]
    public void Pagina_da_lista_declara_duas_chamadas_e_o_executor_repassa_a_fila()
    {
        var connector = Connector(new ScriptedHandler(_ => throw new InvalidOperationException("não chama")));
        connector.ListListingsCalls.Should().Be(2, "a busca e o lote");
        ((BemAqui.Marketplaces.Application.Queue.ISyncExecutor)new ImportListingsExecutor(null!, null!, null!)).CallCost(connector).Should().Be(2);
    }

    // ---- revisão de segurança B2: título cortado antes da regex e moeda ausente

    [Fact]
    public void Titulo_enorme_e_cortado_antes_de_limpar_a_marcacao()
    {
        var raw = new string('a', 100_000) + "<b>fim</b>";
        var cleaned = MercadoLivreListings.CleanTitle(raw)!;
        cleaned.Length.Should().BeLessThanOrEqualTo(MercadoLivreListings.RawTitleMax);
        MercadoLivreListings.CleanTitle("<i>Mesa</i> boa").Should().Be("Mesa boa");
    }

    [Fact]
    public void Sem_currency_id_nao_e_moeda_estrangeira_e_o_preco_fica_no_site_do_brasil()
    {
        var item = FakeMercadoLivre.Item("MLB1000000028", Seller);
        item.Remove("currency_id");
        var data = Read(item);
        data.Notes.Should().BeNull("ausência de moeda não abre evento");
        data.Price.Should().NotBeNull("anúncio do site do Brasil mantém o preço");

        var other = FakeMercadoLivre.Item("MLB1000000029", Seller);
        other.Remove("currency_id");
        other["site_id"] = "MLA";
        var unknown = Read(other);
        unknown.Notes.Should().BeNull();
        unknown.Price.Should().BeNull("site fora do Brasil sem moeda: preço desconhecido, sem alarme");
    }

    [Theory]
    [InlineData("x:1")]
    [InlineData("o:abc")]
    [InlineData("o:99999999")]
    [InlineData("s:1:com espaço")]
    public async Task Cursor_fora_da_forma_nem_sai(string cursor)
    {
        var handler = new ScriptedHandler(_ => throw new InvalidOperationException("não chama"));
        var page = await Connector(handler).ListListingsAsync(Call(), cursor);
        page.Error.Should().BeOfType<ConnectorError.RejectedError>();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Id_fora_do_formato_na_busca_vira_item_recusado_e_nao_some()
    {
        var handler = new ScriptedHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/items/search", StringComparison.Ordinal)
            ? FakeMercadoLivre.Json(HttpStatusCode.OK, """{"results":["MLB1000000030","<script>"],"paging":{"total":2,"offset":0,"limit":20}}""")
            : FakeMercadoLivre.Json(HttpStatusCode.OK, "[{\"id\":\"MLB1000000030\",\"status_code\":200,\"body\":" + FakeMercadoLivre.Item("MLB1000000030", Seller).ToJsonString() + "}]"));
        var page = await Connector(handler).ListListingsAsync(Call(), null);
        page.Value.Items.Should().HaveCount(2);
        page.Value.Items.Count(i => i.ExternalId.Length == 0).Should().Be(1);
        handler.Last!.RequestUri!.Query.Should().NotContain("script", "o id fora do formato nunca vai à chamada");
    }

    // ---- CA 6: releitura de um anúncio e os erros neutros

    [Theory]
    [InlineData(HttpStatusCode.NotFound, typeof(ConnectorError.NotFoundError))]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(ConnectorError.RateLimitedError))]
    [InlineData(HttpStatusCode.Unauthorized, typeof(ConnectorError.UnauthorizedError))]
    [InlineData(HttpStatusCode.InternalServerError, typeof(ConnectorError.TransientError))]
    public async Task Releitura_traduz_o_erro_do_canal_no_erro_neutro_da_fila(HttpStatusCode status, Type expected)
    {
        var handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(status, """{"message":"x","error":"x","status":0,"cause":[]}"""));
        var result = await Connector(handler).GetListingAsync(Call(), "MLB1000000040");
        result.Error.Should().BeOfType(expected);
        handler.Last!.RequestUri!.AbsolutePath.Should().Be("/items/MLB1000000040");
        handler.Last.Headers.Authorization!.Parameter.Should().Be("APP_USR-EXEMPLO-ACESSO-ml01c", "a leitura usa a credencial da conta dona");
    }

    [Fact]
    public async Task Releitura_le_um_anuncio_e_id_fora_do_formato_nem_sai()
    {
        var handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(HttpStatusCode.OK, MercadoLivreSamples.Read("anuncio-catalogo-full.json")));
        var result = await Connector(handler).GetListingAsync(Call(), "MLB1000000002");
        result.Value.ExternalId.Should().Be("MLB1000000002");
        result.Value.IsCatalog.Should().BeTrue();

        foreach (var bad in new[] { "../users/me", "MLB", "MLA1000000002", "MLB1000000002?x=1" })
        {
            var none = new ScriptedHandler(_ => throw new InvalidOperationException());
            (await Connector(none).GetListingAsync(Call(), bad)).Error.Should().BeOfType<ConnectorError.RejectedError>();
            none.Calls.Should().Be(0);
        }
    }

    [Fact]
    public void Lote_ilegivel_e_recusado_e_item_ausente_ou_com_erro_vira_recusado()
    {
        MercadoLivreListings.ReadBulk(Encoding.UTF8.GetBytes("não é json"), ["MLB1000000050"]).Should().BeNull();
        var body = "[{\"id\":\"MLB1000000050\",\"status_code\":404,\"body\":{}},{\"id\":\"MLB1000000051\",\"code\":200,\"body\":" + FakeMercadoLivre.Item("MLB1000000051", Seller).ToJsonString() + "}]";
        var read = MercadoLivreListings.ReadBulk(Encoding.UTF8.GetBytes(body), ["MLB1000000050", "MLB1000000051", "MLB1000000052"])!;
        read.Select(r => r.ExternalId).Should().Equal(string.Empty, "MLB1000000051", string.Empty);
    }

    [Fact]
    public void Capacidades_e_enderecos_do_canal()
    {
        var connector = Connector(new ScriptedHandler(_ => throw new InvalidOperationException()));
        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.Variations).And.HaveFlag(ConnectorCapabilities.ChannelFulfillment);
        connector.ChannelHosts.Should().Equal(MercadoLivreConnector.ListingHost);
        MercadoLivreLimits.Table.Select(l => l.Name).Should().Contain(["ListingSku", "ListingStatuses", "ListingCatalog", "ListingChannelFulfillment", "ListingStockByOrigin", nameof(MercadoLivreLimits.ScanThreshold)]);
        MercadoLivreLimits.Table.Where(l => l.Name.StartsWith("Listing", StringComparison.Ordinal) && l.Name != "ListingMaxVariations" && l.Name != nameof(MercadoLivreLimits.ListingJsonDepth))
            .Should().OnlyContain(l => l.Source.Contains(MercadoLivreLimits.ToConfirm, StringComparison.Ordinal), "formato sem fonte oficial confirmada leva a marca \"a confirmar\"");
    }
}
