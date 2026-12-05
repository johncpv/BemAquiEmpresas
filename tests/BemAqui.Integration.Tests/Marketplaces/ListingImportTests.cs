using BemAqui.Marketplaces.Application;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.ListingHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00e1: a importação de anúncios com PostgreSQL real, o conector de teste e o relógio controlado. A importação roda pela fila (<c>listings.import</c>): uma
/// página por execução, cursor em <c>sync_cursors</c>, vendedor conferido em toda leitura e dado do canal tratado como não confiável.
/// </summary>
public class ListingImportTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static ListingVariationData Variation(string id, string color) => new(id, "VSKU-" + id, null, [new ListingAttributeData("Cor", color)], 12.5m, 4m);

    // ---- CA 3 e 4: importar em páginas, um pedido por conta, retomar e não duplicar
    [Fact]
    public async Task Importa_em_paginas_com_variacoes_e_link_seguro_e_repetir_nao_duplica()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages =
        [
            [Anuncio("L1", seller, variations: [Variation("V1", "Azul"), Variation("V2", "Verde")]), Anuncio("L2", seller, link: "http://produto.canal.example.com/L2")],
            [Anuncio("L3", seller, link: "https://evil.example.org/L3")],
        ];

        (await _h.EnqueueImportAsync(A, account)).Should().Be(SyncEnqueueOutcome.Created);
        (await _h.EnqueueImportAsync(A, account)).Should().Be(SyncEnqueueOutcome.Merged, "um pedido de importação por conta");
        await _h.RunAsync(A, account);

        var listings = await _h.ListingsAsync(A, account);
        listings.Select(l => l.ExternalId).Should().Equal("L1", "L2", "L3");
        listings.Single(l => l.ExternalId == "L1").Variations.Should().HaveCount(2);
        listings.Single(l => l.ExternalId == "L1").HasVariations.Should().BeTrue();
        listings.Single(l => l.ExternalId == "L1").Permalink.Should().Be("https://produto.canal.example.com/L1");
        listings.Single(l => l.ExternalId == "L2").Permalink.Should().BeNull("http não vale");
        listings.Single(l => l.ExternalId == "L3").Permalink.Should().BeNull("fora do endereço do canal");
        listings.Should().OnlyContain(l => !l.IsNew, "a primeira importação não marca anúncio como novo");
        script.ListCalls.Should().Be(2);

        await using (var scope = await _h.ScopeAsync(A))
        {
            var cursors = await scope.ServiceProvider.GetRequiredService<IMarketplacesDb>().SyncCursors.AsNoTracking().Where(c => c.AccountId == account).ToListAsync();
            cursors.Should().ContainSingle(c => c.Kind == ListingCursorKinds.Completed && c.LastRunAt != null && c.Cursor == null);
            cursors.Should().NotContain(c => c.Kind == ListingCursorKinds.Run, "terminou: nada para retomar");
        }

        var first = listings.Single(l => l.ExternalId == "L1");
        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        await _h.ImportAsync(A, account);
        var again = await _h.ListingsAsync(A, account);
        again.Should().HaveCount(3, "repetir não duplica");
        again.Single(l => l.ExternalId == "L1").ImportedAt.Should().Be(first.ImportedAt, "igual ao guardado: nada é regravado");
        again.Single(l => l.ExternalId == "L1").LastSeenAt.Should().BeAfter(first.LastSeenAt, "mas a marca de visto anda");
        script.ListCalls.Should().Be(4);
    }

    [Fact]
    public async Task Pagina_que_falha_permite_retomar_do_cursor_guardado_sem_duplicar()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller), Anuncio("L2", seller)], [Anuncio("L3", seller)]];
        var failed = false;
        script.FailPage = index =>
        {
            if (index == 1 && !failed)
            {
                failed = true;
                return ConnectorError.Transient();
            }

            return null;
        };

        await _h.ImportAsync(A, account);
        (await _h.ListingsAsync(A, account)).Select(l => l.ExternalId).Should().Equal("L1", "L2");
        await using (var scope = await _h.ScopeAsync(A))
        {
            var run = await scope.ServiceProvider.GetRequiredService<IMarketplacesDb>().SyncCursors.AsNoTracking().SingleAsync(c => c.AccountId == account && c.Kind == ListingCursorKinds.Run);
            run.Cursor.Should().EndWith("|p1", "retoma da segunda página (o contador de páginas vem antes do cursor do canal)");
        }

        _h.Clock.Advance(TimeSpan.FromHours(1));
        await _h.RunAsync(A, account);
        (await _h.ListingsAsync(A, account)).Select(l => l.ExternalId).Should().Equal("L1", "L2", "L3");
        script.ListCalls.Should().Be(3, "a primeira página não foi lida de novo");
    }

    [Fact]
    public async Task Importacao_cede_a_vez_quando_o_lote_da_fila_acaba_e_continua_na_proxima_execucao()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = Enumerable.Range(0, 5).Select(p => new List<ListingData> { Anuncio("P" + p, seller) }).ToList();
        await using var scope = await _h.ScopeAsync(A);
        var options = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<ChannelQueueOptions>>().Value;
        var original = options.BatchSize;
        try
        {
            // Lote da fila de 2 chamadas: uma página por chamada, então cada execução lê duas páginas e devolve a conta ao fim da vez.
            options.BatchSize = 2;
            await _h.EnqueueImportAsync(A, account);
            var first = await _h.RunAsync(A, account);
            first.Executed.Should().Be(2);
            first.End.Should().Be(RunEnd.LimitReached);
            script.ListCalls.Should().Be(2);
            (await _h.ListingsAsync(A, account)).Should().HaveCount(2);
            while ((await _h.RunAsync(A, account)).End == RunEnd.LimitReached)
            {
                // próximas execuções da mesma conta
            }
        }
        finally
        {
            options.BatchSize = original;
        }

        (await _h.ListingsAsync(A, account)).Should().HaveCount(5);
        script.ListCalls.Should().Be(5, "cada página foi lida uma vez");
    }

    // ---- CA 5: anúncio que some ganha removed_at e volta
    [Fact]
    public async Task Anuncio_que_some_do_canal_ganha_removed_at_sem_ser_apagado_e_a_marca_sai_quando_volta()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller), Anuncio("L2", seller)]];
        await _h.ImportAsync(A, account);

        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.Pages = [[Anuncio("L1", seller)]];
        await _h.ImportAsync(A, account);
        var after = await _h.ListingsAsync(A, account);
        after.Should().HaveCount(2, "nada é apagado");
        after.Single(l => l.ExternalId == "L2").RemovedAt.Should().NotBeNull();
        after.Single(l => l.ExternalId == "L1").RemovedAt.Should().BeNull();

        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.Pages = [[Anuncio("L1", seller), Anuncio("L2", seller)]];
        await _h.ImportAsync(A, account);
        (await _h.ListingsAsync(A, account)).Should().OnlyContain(l => l.RemovedAt == null);
    }

    // ---- CA 6: dado do canal é entrada não confiável
    [Fact]
    public async Task Dado_malicioso_do_canal_e_limpo_cortado_ou_recusado_sem_derrubar_a_pagina()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var thousand = Enumerable.Range(0, 1000).Select(i => new ListingAttributeData("Atributo " + i, "valor " + i)).ToList();
        script.Pages =
        [
            [
                Anuncio("L1", seller, title: "<script>alert(1)</script> Mesa\n‮grande"),
                Anuncio("L2", seller, variations: [new ListingVariationData("V1", null, null, thousand, 1m, 1m)]),
                Anuncio("L3", seller, price: -10m),
                Anuncio("L4", seller, sku: new string('s', 500)),
                Anuncio("L 5", seller),
            ],
        ];
        await _h.ImportAsync(A, account);

        var listings = await _h.ListingsAsync(A, account);
        listings.Select(l => l.ExternalId).Should().Equal("L1", "L2", "L4");
        listings.Single(l => l.ExternalId == "L1").Title.Should().Be("<script>alert(1)</script> Mesa grande", "o texto fica como texto: sem controle e sem invisível");
        listings.Single(l => l.ExternalId == "L2").Variations.Single().Attributes.Should().NotBeNull();
        JsonDocument.Parse(listings.Single(l => l.ExternalId == "L2").Variations.Single().Attributes).RootElement.GetArrayLength().Should().BeLessThanOrEqualTo(30);
        listings.Single(l => l.ExternalId == "L4").SellerSku!.Length.Should().Be(ListingLimits.SkuMax);

        await using var scope = await _h.ScopeAsync(A);
        var health = await scope.ServiceProvider.GetRequiredService<IMarketplacesDb>().HealthEvents.AsNoTracking().Where(h => h.AccountId == account).ToListAsync();
        health.Should().ContainSingle(h => h.Kind == ListingSyncKinds.HealthRejected && h.ResolvedAt == null).Which.Message.Should().NotContain("script");
    }

    // ---- CA 8: vendedor diferente
    [Fact]
    public async Task Anuncio_de_outro_vendedor_nunca_entra_nem_na_lista_nem_na_releitura()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (otherAccount, otherSeller, otherScript) = await _h.AccountAsync(B);
        script.Pages = [[Anuncio("L1", seller), Anuncio("ALHEIO", otherSeller)]];
        otherScript.Pages = [[Anuncio("O1", otherSeller)]];
        await _h.ImportAsync(A, account);
        await _h.ImportAsync(B, otherAccount);
        (await _h.ListingsAsync(A, account)).Select(l => l.ExternalId).Should().Equal("L1");
        (await _h.ListingsAsync(B, otherAccount)).Select(l => l.ExternalId).Should().Equal("O1");

        // Releitura com resposta de outro vendedor (aviso forjado com id de outra conta): nada é gravado.
        script.Single["L1"] = Anuncio("L1", otherSeller, title: "Sequestrado");
        script.Single["X9"] = Anuncio("X9", otherSeller);
        await using (var scope = await _h.ScopeAsync(A))
        {
            var service = scope.ServiceProvider.GetRequiredService<ListingService>();
            (await service.RequestFetchAsync(account, "L1", SyncRequestOrigin.System)).IsSuccess.Should().BeTrue();
            (await service.RequestFetchAsync(account, "X9", SyncRequestOrigin.System)).IsSuccess.Should().BeTrue();
        }

        await _h.RunAsync(A, account);
        var listings = await _h.ListingsAsync(A, account);
        listings.Should().ContainSingle().Which.Title.Should().Be("Mesa de jantar");
        script.GetCalls.Should().Be(2);
    }

    // ---- CA 9: teto de anúncios por conta
    [Fact]
    public async Task Acima_do_teto_a_importacao_para_abre_evento_de_saude_e_nao_marca_nada_como_removido()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [Enumerable.Range(0, Cap + 5).Select(i => Anuncio("T" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), seller)).ToList()];
        await _h.ImportAsync(A, account);
        (await _h.ListingsAsync(A, account)).Should().HaveCount(Cap);
        await using var scope = await _h.ScopeAsync(A);
        var db = scope.ServiceProvider.GetRequiredService<IMarketplacesDb>();
        (await db.HealthEvents.AsNoTracking().AnyAsync(h => h.AccountId == account && h.Kind == ListingSyncKinds.HealthCap && h.ResolvedAt == null)).Should().BeTrue();
        (await db.SyncCursors.AsNoTracking().AnyAsync(c => c.AccountId == account && c.Kind == ListingCursorKinds.Run)).Should().BeFalse("a importação parou");
    }

    [Fact]
    public async Task Cursor_que_nao_anda_encerra_a_importacao_sem_marcar_anuncios_como_removidos()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller), Anuncio("L2", seller)]];
        await _h.ImportAsync(A, account);

        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.Pages = [[Anuncio("L1", seller)]];
        script.LastCursor = "p0";
        await _h.ImportAsync(A, account);
        (await _h.ListingsAsync(A, account)).Should().OnlyContain(l => l.RemovedAt == null, "importação incompleta não conclui que o anúncio sumiu");
        script.ListCalls.Should().BeLessThan(10, "o canal que não anda não prende a fila");
    }

    // ---- remoção só com importação completa
    [Fact]
    public async Task Lista_ausente_item_recusado_ou_zero_anuncios_nao_marcam_nada_como_removido()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller), Anuncio("L2", seller)]];
        await _h.ImportAsync(A, account);

        // 1) Lista ausente (nula): a página é recusada.
        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.NullItems = true;
        await _h.ImportAsync(A, account);
        (await _h.ListingsAsync(A, account)).Should().OnlyContain(l => l.RemovedAt == null);

        // 2) Um item recusado na página: a importação fica incompleta e o L2 que não veio não é removido.
        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.NullItems = false;
        script.Pages = [[Anuncio("L1", seller), Anuncio("L3", seller, price: -1m)]];
        await _h.ImportAsync(A, account);
        (await _h.ListingsAsync(A, account)).Should().OnlyContain(l => l.RemovedAt == null);

        // 3) Zero anúncios para uma conta que tinha anúncios ativos: evento de saúde e nada removido.
        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.Pages = [[]];
        await _h.ImportAsync(A, account);
        (await _h.ListingsAsync(A, account)).Should().OnlyContain(l => l.RemovedAt == null);
        await using var scope = await _h.ScopeAsync(A);
        var db = scope.ServiceProvider.GetRequiredService<IMarketplacesDb>();
        (await db.HealthEvents.AsNoTracking().AnyAsync(h => h.AccountId == account && h.Kind == ListingSyncKinds.HealthIncomplete && h.ResolvedAt == null)).Should().BeTrue();
    }

    [Fact]
    public async Task Cursor_em_ciclo_para_como_incompleto_com_evento_de_saude()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller)], [Anuncio("L2", seller)]];
        await _h.ImportAsync(A, account);

        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.Pages = [[Anuncio("L1", seller)], [Anuncio("L2", seller)]];
        script.NextOf = index => index == 0 ? "p1" : "p0";
        await _h.ImportAsync(A, account);
        script.ListCalls.Should().BeLessThan(40, "A, B, A, B... não prende a fila");
        (await _h.ListingsAsync(A, account)).Should().OnlyContain(l => l.RemovedAt == null);
        await using var scope = await _h.ScopeAsync(A);
        var db = scope.ServiceProvider.GetRequiredService<IMarketplacesDb>();
        (await db.HealthEvents.AsNoTracking().AnyAsync(h => h.AccountId == account && h.Kind == ListingSyncKinds.HealthIncomplete && h.ResolvedAt == null)).Should().BeTrue();
    }

    [Fact]
    public async Task Variacoes_acima_do_maximo_sao_cortadas_e_a_importacao_fica_incompleta()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var many = Enumerable.Range(0, 305).Select(i => new ListingVariationData("V" + i, null, null, [], 1m, 1m)).ToList();
        script.Pages = [[Anuncio("L1", seller, variations: many)]];
        await _h.ImportAsync(A, account);
        (await _h.ListingsAsync(A, account)).Single().Variations.Should().HaveCount(300);
        await using var scope = await _h.ScopeAsync(A);
        var db = scope.ServiceProvider.GetRequiredService<IMarketplacesDb>();
        (await db.HealthEvents.AsNoTracking().AnyAsync(h => h.AccountId == account && h.Kind == ListingSyncKinds.HealthIncomplete && h.ResolvedAt == null)).Should().BeTrue();
    }

    [Fact]
    public async Task Texto_com_par_substituto_solto_ou_nulo_nao_derruba_a_importacao()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller, title: "Mesa\uD800 azul", sku: "S\0K"), Anuncio("L2", seller)]];
        await _h.ImportAsync(A, account);
        var listings = await _h.ListingsAsync(A, account);
        listings.Select(l => l.ExternalId).Should().Equal("L1", "L2");
        listings.Single(l => l.ExternalId == "L1").Title.Should().Be("Mesa azul");
    }

    // ---- CA 10: releitura
    [Fact]
    public async Task Releitura_so_regrava_se_o_hash_mudou_e_nao_existe_marca_como_removido()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller), Anuncio("L2", seller)]];
        await _h.ImportAsync(A, account);
        var before = (await _h.ListingsAsync(A, account)).Single(l => l.ExternalId == "L1");

        async Task FetchAsync(string id)
        {
            await using (var scope = await _h.ScopeAsync(A))
            {
                (await scope.ServiceProvider.GetRequiredService<ListingService>().RequestFetchAsync(account, id)).IsSuccess.Should().BeTrue();
            }

            _h.Clock.Advance(TimeSpan.FromMinutes(2));
            await _h.RunAsync(A, account);
        }

        script.Single["L1"] = Anuncio("L1", seller);
        await FetchAsync("L1");
        var same = (await _h.ListingsAsync(A, account)).Single(l => l.ExternalId == "L1");
        same.ImportedAt.Should().Be(before.ImportedAt);
        same.LastSeenAt.Should().Be(before.LastSeenAt, "igual ao guardado: nada é gravado");
        script.ListCalls.Should().Be(1, "só aquele anúncio foi relido, não a lista");

        script.Single["L1"] = Anuncio("L1", seller, title: "Mesa nova", price: 120m);
        await FetchAsync("L1");
        var changed = (await _h.ListingsAsync(A, account)).Single(l => l.ExternalId == "L1");
        changed.Title.Should().Be("Mesa nova");
        changed.ChannelPrice.Should().Be(120m);
        changed.ImportedAt.Should().BeAfter(before.ImportedAt);

        script.Missing.Add("L2");
        await FetchAsync("L2");
        (await _h.ListingsAsync(A, account)).Single(l => l.ExternalId == "L2").RemovedAt.Should().NotBeNull();
        (await _h.ListingsAsync(A, account)).Should().HaveCount(2, "nada é apagado");
    }

    // ---- CA 11: anúncio novo vira um aviso agrupado
    [Fact]
    public async Task Anuncios_novos_depois_da_primeira_importacao_geram_um_aviso_agrupado_e_a_primeira_nao()
    {
        var (userId, client) = await _h.OwnerAsync(A);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller)]];
        await _h.ImportAsync(A, account);
        (await NoticesAsync(client, account)).Should().BeEmpty("a primeira importação não avisa");

        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.Pages = [[Anuncio("L1", seller), Anuncio("L2", seller)]];
        await _h.ImportAsync(A, account);
        var one = await NoticesAsync(client, account);
        one.Should().ContainSingle().Which.GetProperty("title").GetString().Should().Be("1 anúncio novo para vincular");
        one[0].GetProperty("link").GetString().Should().Be("/app/canais/anuncios?conta=" + account + "&novos=1");

        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        script.Pages = [[Anuncio("L1", seller), Anuncio("L2", seller), Anuncio("L3", seller), Anuncio("L4", seller)]];
        await _h.ImportAsync(A, account);
        (await NoticesAsync(client, account)).Select(n => n.GetProperty("title").GetString()).Should().BeEquivalentTo("1 anúncio novo para vincular", "2 anúncios novos para vincular");

        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/marketplaces/accounts/{account}/listings?new=true");
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("externalId").GetString()).Should().BeEquivalentTo("L2", "L3", "L4");
        page.GetProperty("header").GetProperty("newCount").GetInt32().Should().Be(3);
        userId.Should().NotBeEmpty();
    }

    private static async Task<List<JsonElement>> NoticesAsync(HttpClient client, Guid account)
    {
        var body = await client.GetFromJsonAsync<JsonElement>("/api/v1/notifications?pageSize=100");
        return body.GetProperty("page").GetProperty("items").EnumerateArray()
            .Where(n => n.GetProperty("link").GetString()!.Contains(account.ToString(), StringComparison.Ordinal)).Select(n => n.Clone()).ToList();
    }

    // ---- CA 3: a conta conectada e a importação diária pedem a importação
    [Fact]
    public async Task Conta_conectada_e_importacao_diaria_enfileiram_um_pedido_so_para_contas_conectadas()
    {
        var (connected, _, _) = await _h.AccountAsync(A);
        var (paused, _, _) = await _h.AccountAsync(A, a => a.Pause(Guid.NewGuid(), DateTimeOffset.UtcNow));
        await using (var scope = await _h.ScopeAsync(A))
        {
            var consumer = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<ListingImportConsumer>(scope.ServiceProvider);
            await consumer.HandleAsync(new ChannelAccountConnected(connected, ListingHarness.Channel), CancellationToken.None);
            await consumer.HandleAsync(new ChannelAccountConnected(connected, ListingHarness.Channel), CancellationToken.None);
        }

        (await _h.RequestsAsync(A, connected)).Should().ContainSingle(r => r.Kind == ListingSyncKinds.Import && r.Status == SyncRequestStatus.Pending);

        await Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<ListingImportJob>(_h.Factory.Services)
            .ExecuteAsync(A.Id, new ListingImportArgs(), CancellationToken.None);
        (await _h.RequestsAsync(A, connected)).Should().ContainSingle(r => r.Kind == ListingSyncKinds.Import, "um por conta");
        (await _h.RequestsAsync(A, paused)).Should().BeEmpty("conta pausada não importa");

        var jobs = new BemAqui.Integration.Tests.Messaging.CapturingJobClient();
        (await new ListingImportRecurringJob(
            _h.Factory.Services.GetRequiredService<BemAqui.BuildingBlocks.Tenancy.ITenantDirectory>(), jobs, _h.Factory.Services.GetRequiredService<BemAqui.BuildingBlocks.Tenancy.ITenantResolver>())
            .ExecuteAsync(CancellationToken.None)).Should().BeGreaterThanOrEqualTo(2, "os dois tenants com o módulo liberado");
    }

    // ---- CA 13 e 14, 15: rotas
    [Fact]
    public async Task Lista_detalhe_e_importar_respeitam_a_conta_a_situacao_e_o_isolamento_entre_empresas()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var (_, clientB) = await _h.OwnerAsync(B);
        var (account, seller, script) = await _h.AccountAsync(A);
        var (otherAccount, otherSeller, otherScript) = await _h.AccountAsync(A);
        var (accountB, sellerB, scriptB) = await _h.AccountAsync(B);
        script.Pages = [[Anuncio("L1", seller, title: "Cadeira azul", variations: [Variation("V1", "Azul")]), Anuncio("L2", seller, title: "Mesa grande", link: "javascript:alert(1)")]];
        otherScript.Pages = [[Anuncio("O1", otherSeller)]];
        scriptB.Pages = [[Anuncio("B1", sellerB)]];
        await _h.ImportAsync(A, account);
        await _h.ImportAsync(A, otherAccount);
        await _h.ImportAsync(B, accountB);

        var list = await client.GetFromJsonAsync<JsonElement>($"/api/v1/marketplaces/accounts/{account}/listings?q=cadeira");
        var item = list.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("externalId").GetString().Should().Be("L1");
        item.GetProperty("url").GetString().Should().Be("https://produto.canal.example.com/L1");
        item.GetProperty("variations").GetArrayLength().Should().Be(1);
        list.GetProperty("header").GetProperty("createListingUrl").GetString().Should().Be("https://canal.example.com/anunciar");
        list.GetProperty("header").GetProperty("lastImportAt").ValueKind.Should().Be(JsonValueKind.String);
        JsonSerializer.Serialize(list).ToLowerInvariant().Should().NotContainAny("\"image", "\"photo", "\"foto", "\"thumb", "\"picture");
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/marketplaces/accounts/{account}/listings?q=SKU-L2")).GetProperty("items").GetArrayLength().Should().Be(1, "busca pelo SKU do anúncio");
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/marketplaces/accounts/{account}/listings?pageSize=1&page=2")).GetProperty("items").GetArrayLength().Should().Be(1);
        var l2 = (await client.GetFromJsonAsync<JsonElement>($"/api/v1/marketplaces/accounts/{account}/listings?q=Mesa")).GetProperty("items")[0];
        (!l2.TryGetProperty("url", out var l2Url) || l2Url.ValueKind == JsonValueKind.Null).Should().BeTrue("link inválido nunca é guardado");

        // IDOR: o anúncio de uma conta pela rota de outra conta, e a conta de outra empresa, são 404.
        var listingId = Guid.Parse(item.GetProperty("id").GetString()!);
        (await client.GetAsync($"/api/v1/marketplaces/accounts/{account}/listings/{listingId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"/api/v1/marketplaces/accounts/{otherAccount}/listings/{listingId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/marketplaces/accounts/{accountB}/listings")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsync($"/api/v1/marketplaces/accounts/{accountB}/listings/import", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/v1/marketplaces/accounts/{account}/listings/{listingId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Importar: um pedido por conta.
        var first = await client.PostAsync($"/api/v1/marketplaces/accounts/{account}/listings/import", null);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString().Should().Be("Created");
        (await (await client.PostAsync($"/api/v1/marketplaces/accounts/{account}/listings/import", null)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString().Should().Be("Merged");
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/marketplaces/accounts/{account}/listings")).GetProperty("header").GetProperty("importing").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Conta_pausada_ou_desconectada_fica_em_leitura_e_importar_responde_o_motivo()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var (paused, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Anuncio("L1", seller)]];
        await _h.ImportAsync(A, paused);
        await _h.WithDbAsync(A, async db =>
        {
            var account = await db.ChannelAccounts.SingleAsync(a => a.Id == paused);
            account.Pause(Guid.NewGuid(), DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            return 0;
        });

        var response = await client.PostAsync($"/api/v1/marketplaces/accounts/{paused}/listings/import", null);
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("account_not_connected");
        var list = await client.GetFromJsonAsync<JsonElement>($"/api/v1/marketplaces/accounts/{paused}/listings");
        list.GetProperty("items").GetArrayLength().Should().Be(1, "os anúncios continuam guardados");
        list.GetProperty("header").GetProperty("importBlockedReason").GetString().Should().Contain("pausada");

        await _h.WithDbAsync(A, async db =>
        {
            var account = await db.ChannelAccounts.SingleAsync(a => a.Id == paused);
            account.Disconnect(Guid.NewGuid(), DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            return 0;
        });
        (await client.GetFromJsonAsync<JsonElement>($"/api/v1/marketplaces/accounts/{paused}/listings")).GetProperty("items").GetArrayLength().Should().Be(1);
        (await client.PostAsync($"/api/v1/marketplaces/accounts/{paused}/listings/import", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Importar_anuncios_tem_limite_de_taxa_por_usuario()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var (account, _, _) = await _h.AccountAsync(A);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 9; i++)
        {
            statuses.Add((await client.PostAsync($"/api/v1/marketplaces/accounts/{account}/listings/import", null)).StatusCode);
        }

        statuses.Take(6).Should().OnlyContain(s => s == HttpStatusCode.OK);
        statuses.Should().Contain(HttpStatusCode.TooManyRequests);
    }

    // ---- CA 2: schema
    [Fact]
    public async Task Tabelas_de_anuncio_nao_tem_coluna_de_imagem_e_o_cursor_fica_em_sync_cursors()
    {
        await _h.ReadyAsync();
        await using var conn = new Npgsql.NpgsqlConnection(tenancy.Decrypt(A));
        await conn.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = 'marketplaces' AND table_name IN ('listings', 'listing_variations')", conn);
        var columns = new List<(string Table, string Column)>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                columns.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        columns.Select(c => c.Table).Distinct().Should().BeEquivalentTo("listings", "listing_variations");
        columns.Select(c => c.Column).Should().NotContain(c => c.Contains("image", StringComparison.Ordinal) || c.Contains("photo", StringComparison.Ordinal) || c.Contains("thumb", StringComparison.Ordinal) || c.Contains("picture", StringComparison.Ordinal));
        columns.Should().NotContain(c => c.Column == "cursor", "o cursor da importação fica em sync_cursors");
    }
}
