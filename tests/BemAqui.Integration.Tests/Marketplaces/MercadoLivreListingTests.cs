using System.Text.Json.Nodes;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Canal falso do Mercado Livre da classe de anúncios (um por fixture).</summary>
public sealed class MercadoLivreListingHostState
{
    internal FakeMercadoLivre Channel { get; } = new();

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public bool Ready { get; set; }
}

/// <summary>
/// MKT-01c com o conector real do Mercado Livre sobre o servidor HTTP falso e respostas montadas (ids fictícios): a fila importa a conta em páginas (CA 2), relê um
/// anúncio (CA 6 e 7), grava as variações (CA 8) e confere os vínculos quando o anúncio muda no canal (CA 9 a 11), marca catálogo, centro do canal e estoque por
/// origem (CA 12 a 14), descarta o anúncio de outro vendedor (CA 16) e não roda nada com o canal desligado (CA 1). O módulo do canal fica liberado só na empresa A.
/// </summary>
public class MercadoLivreListingTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Channel = MercadoLivreConnector.ChannelCode;

    private MercadoLivreListingHostState State => tenancy.State<MercadoLivreListingHostState>();

    private FakeMercadoLivre Fake => State.Channel;

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(MercadoLivreListingTests), b => b.ConfigureTestServices(s =>
    {
        s.AddHttpClient(ChannelConnectors.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => tenancy.State<MercadoLivreListingHostState>().Channel.Handler());
        s.AddScoped<IChannelTokens, QueueTokens>();
        s.AddSingleton<IChannelQueueDispatcher>(tenancy.State<QueueHarness.QueueDispatcherHolder>().Dispatcher);
        s.Configure<ChannelQueueOptions>(o => { o.BatchSize = 50; o.MaxRunSeconds = 30; o.MaxAttempts = 3; });
    }));

    /// <summary><c>marketplaces</c> nas duas empresas; o módulo do canal só na A.</summary>
    private async Task ReadyAsync()
    {
        await State.Gate.WaitAsync();
        try
        {
            if (State.Ready)
            {
                return;
            }

            foreach (var (tenant, channel) in new[] { (A, true), (B, false) })
            {
                await using var scope = Factory.Services.CreateAsyncScope();
                (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(
                    tenant.Id, [new ModuleReleaseChange("marketplaces", true), new ModuleReleaseChange(ModuleCatalog.MercadoLivreCode, channel)], null, null)).IsSuccess.Should().BeTrue();
            }

            Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            State.Ready = true;
        }
        finally
        {
            State.Gate.Release();
        }
    }

    private async Task<AsyncServiceScope> ScopeAsync(Tenant tenant)
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> WithDbAsync<T>(Tenant tenant, Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync(tenant);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    /// <summary>Conta conectada com vendedor fictício novo e a lista de anúncios dele no canal falso.</summary>
    private async Task<(Guid Id, string Seller, List<JsonObject> Items)> AccountAsync(Tenant tenant)
    {
        await ReadyAsync();
        var seller = FakeMercadoLivre.NewSeller();
        var items = Fake.Listings.GetOrAdd(seller, _ => []);
        var id = await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(Channel, seller, "Loja Teste", null, DateTimeOffset.UtcNow).Value;
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        return (id, seller, items);
    }

    private async Task<RunSummary> RunAsync(Tenant tenant, Guid accountId)
    {
        await using var scope = await ScopeAsync(tenant);
        return await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(accountId);
    }

    private async Task EnqueueAsync(Tenant tenant, Guid accountId, string kind, string key)
    {
        await using var scope = await ScopeAsync(tenant);
        var result = await scope.ServiceProvider.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(accountId, kind, key, SyncRequestOrigin.Manual));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
    }

    /// <summary>Importa a conta pela fila, até não sobrar pedido de importação.</summary>
    private async Task ImportAsync(Tenant tenant, Guid accountId)
    {
        await EnqueueAsync(tenant, accountId, ListingSyncKinds.Import, ListingSyncKinds.ImportKey);
        for (var round = 0; round < 10; round++)
        {
            await RunAsync(tenant, accountId);
            var pending = await WithDbAsync(tenant, db => db.SyncRequests.AsNoTracking()
                .AnyAsync(r => r.AccountId == accountId && r.Kind == ListingSyncKinds.Import && r.Status == SyncRequestStatus.Pending));
            if (!pending)
            {
                return;
            }
        }
    }

    /// <summary>Relê um anúncio pela fila (o pedido que o aviso da MKT-01b cria).</summary>
    private async Task FetchAsync(Tenant tenant, Guid accountId, string listingId)
    {
        await EnqueueAsync(tenant, accountId, ListingSyncKinds.Fetch, listingId);
        await RunAsync(tenant, accountId);
    }

    private Task<List<Listing>> ListingsAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.Listings.AsNoTracking().Include(l => l.Variations).Where(l => l.AccountId == accountId).OrderBy(l => l.ExternalId).ToListAsync());

    private Task<Listing> ListingAsync(Tenant tenant, Guid accountId, string externalId) =>
        WithDbAsync(tenant, db => db.Listings.AsNoTracking().Include(l => l.Variations).SingleAsync(l => l.AccountId == accountId && l.ExternalId == externalId));

    private Task<Guid> ConfirmAsync(Tenant tenant, Guid accountId, Guid listingId, Guid? variationId) => WithDbAsync(tenant, async db =>
    {
        var link = ListingLink.Confirm(accountId, listingId, variationId, Guid.NewGuid(), 1, ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow);
        db.ListingLinks.Add(link);
        await db.SaveChangesAsync();
        return link.Id;
    });

    private Task<List<string>> OpenIssuesAsync(Tenant tenant, Guid linkId) =>
        WithDbAsync(tenant, db => db.ListingLinkIssues.AsNoTracking().Where(i => i.LinkId == linkId && i.ResolvedAt == null).Select(i => i.Kind).ToListAsync());


    private static JsonObject WithVariations(string id, string seller, params JsonObject[] variations)
    {
        var item = FakeMercadoLivre.Item(id, seller);
        item["attributes"] = new JsonArray();
        item["variations"] = new JsonArray(variations.Cast<JsonNode>().ToArray());
        return item;
    }

    // ---- CA 2: três páginas pela fila, com a credencial da conta dona

    [Fact]
    public async Task Importa_a_conta_em_paginas_do_tamanho_do_lote_e_grava_tudo()
    {
        var (account, seller, items) = await AccountAsync(A);
        lock (items)
        {
            items.AddRange(Enumerable.Range(0, 45).Select(_ => FakeMercadoLivre.Item(FakeMercadoLivre.NewListingId(), seller)));
        }

        await ImportAsync(A, account);

        var saved = await ListingsAsync(A, account);
        saved.Should().HaveCount(45);
        saved.Should().OnlyContain(l => l.Status == ListingStatus.Active && l.SellerSku!.StartsWith("SKU-MLB", StringComparison.Ordinal) && l.Permalink!.StartsWith("https://produto.mercadolivre.com.br/", StringComparison.Ordinal));
        Fake.Calls.Count(c => c.Uri.AbsolutePath == "/users/" + seller + "/items/search").Should().Be(3, "45 anúncios em páginas de " + MercadoLivreLimits.BatchSize);
        (await WithDbAsync(A, db => db.SyncCursors.AsNoTracking().AnyAsync(c => c.AccountId == account && c.Kind == ListingCursorKinds.Completed && c.LastRunAt != null))).Should().BeTrue();
    }

    // ---- CA 7 e 8: variações e reimportação sem mudança

    [Fact]
    public async Task Anuncio_de_duas_cores_e_tres_tamanhos_vira_seis_variacoes_e_a_releitura_igual_nao_grava_nada()
    {
        var (account, seller, items) = await AccountAsync(A);
        var id = FakeMercadoLivre.NewListingId();
        var colors = new[] { "Azul", "Verde" };
        var sizes = new[] { "P", "M", "G" };
        var variations = colors.SelectMany((c, ci) => sizes.Select((s, si) => FakeMercadoLivre.Variation(30_000_000_000L + (ci * 10) + si, c, s, "CAM-" + c[..2].ToUpperInvariant() + "-" + s))).ToArray();
        lock (items)
        {
            items.Add(WithVariations(id, seller, variations));
        }

        await ImportAsync(A, account);
        var listing = await ListingAsync(A, account, id);
        listing.HasVariations.Should().BeTrue();
        listing.Variations.Should().HaveCount(6);
        listing.Variations.Select(v => v.SellerSku).Should().Contain(["CAM-AZ-P", "CAM-VE-G"]);
        listing.Variations.Should().OnlyContain(v => v.Attributes.Contains("Cor") && v.Attributes.Contains("Tamanho") && v.ChannelPrice == 59.9m && v.ChannelQuantity == 10m);
        await using (var scope = await ScopeAsync(A))
        {
            (await LinkSuggester.TargetsAsync(scope.ServiceProvider.GetRequiredService<BemAqui.Marketplaces.Application.IMarketplacesDb>(), account, [listing.Id], default))
                .Should().HaveCount(6, "a sugestão por SKU é por variação");
        }

        // A mesma resposta com os campos em outra ordem: o hash é dos campos que o ERP usa, nada é gravado.
        lock (items)
        {
            var index = items.FindIndex(i => (string?)i["id"] == id);
            items[index] = new JsonObject(items[index].Reverse().Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
        }

        await FetchAsync(A, account, id);
        var again = await ListingAsync(A, account, id);
        again.RawHash.Should().Be(listing.RawHash);
        again.ImportedAt.Should().Be(listing.ImportedAt, "mesma resposta, nada gravado");
    }

    // ---- CA 9 e 10: variação removida e variação nova

    [Fact]
    public async Task Variacao_removida_leva_o_vinculo_para_com_erro_e_a_nova_fica_sem_vinculo()
    {
        var (account, seller, items) = await AccountAsync(A);
        var id = FakeMercadoLivre.NewListingId();
        lock (items)
        {
            items.Add(WithVariations(id, seller, FakeMercadoLivre.Variation(40_000_000_001, "Azul", "P", "V-AZ-P"), FakeMercadoLivre.Variation(40_000_000_002, "Azul", "M", "V-AZ-M")));
        }

        await ImportAsync(A, account);
        var listing = await ListingAsync(A, account, id);
        var removedLink = await ConfirmAsync(A, account, listing.Id, listing.Variations.Single(v => v.ExternalId == "40000000001").Id);
        var keptLink = await ConfirmAsync(A, account, listing.Id, listing.Variations.Single(v => v.ExternalId == "40000000002").Id);

        lock (items)
        {
            items[items.FindIndex(i => (string?)i["id"] == id)] = WithVariations(id, seller, FakeMercadoLivre.Variation(40_000_000_002, "Azul", "M", "V-AZ-M"), FakeMercadoLivre.Variation(40_000_000_003, "Azul", "G", "V-AZ-G"));
        }

        await FetchAsync(A, account, id);
        var reread = await ListingAsync(A, account, id);
        reread.Variations.Single(v => v.ExternalId == "40000000001").RemovedAt.Should().NotBeNull();
        reread.Variations.Single(v => v.ExternalId == "40000000003").RemovedAt.Should().BeNull();
        (await OpenIssuesAsync(A, removedLink)).Should().Equal(ListingLinkIssueKinds.ListingChanged);
        (await OpenIssuesAsync(A, keptLink)).Should().BeEmpty("as outras variações não mudam");
        (await WithDbAsync(A, db => ListingLinkQueries.Effective(db).Select(k => k.Id).Where(k => k == removedLink || k == keptLink).ToListAsync())).Should().Equal(keptLink);
        (await WithDbAsync(A, db => db.Listings.AsNoTracking().Where(l => l.Id == listing.Id).InTab(db, LinkTabs.Unlinked).AnyAsync())).Should().BeTrue("a variação nova aparece em Sem vínculo");
        ListingLinkIssueKinds.Describe(ListingLinkIssueKinds.ListingChanged).Should().Be("O anúncio mudou no canal e não bate com o vínculo");

        // "Trocar vínculo" não reaproveita o vínculo antigo: só desvinculando.
        await using var scope = await ScopeAsync(A);
        var link = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().ListingLinks.AsNoTracking().SingleAsync(k => k.Id == removedLink);
        var change = await scope.ServiceProvider.GetRequiredService<ListingLinkService>().ChangeAsync(account, removedLink, Guid.NewGuid(), "1", link.Version);
        change.IsFailure.Should().BeTrue();
        change.Error!.Code.Should().Be(ListingLinkService.ListingChangedCode);
    }

    // ---- CA 11: anúncio que ganha e que perde variações

    [Fact]
    public async Task Anuncio_que_ganha_ou_perde_variacoes_nao_reaproveita_o_vinculo_antigo()
    {
        var (account, seller, items) = await AccountAsync(A);
        var gains = FakeMercadoLivre.NewListingId();
        var loses = FakeMercadoLivre.NewListingId();
        lock (items)
        {
            items.Add(FakeMercadoLivre.Item(gains, seller));
            items.Add(WithVariations(loses, seller, FakeMercadoLivre.Variation(50_000_000_001, "Preto", "U", "V-PR-U")));
        }

        await ImportAsync(A, account);
        var gainsListing = await ListingAsync(A, account, gains);
        var losesListing = await ListingAsync(A, account, loses);
        var wholeLink = await ConfirmAsync(A, account, gainsListing.Id, null);
        var variationLink = await ConfirmAsync(A, account, losesListing.Id, losesListing.Variations.Single().Id);

        lock (items)
        {
            items[items.FindIndex(i => (string?)i["id"] == gains)] = WithVariations(gains, seller, FakeMercadoLivre.Variation(50_000_000_010, "Azul", "P", "V-AZ-P"));
            items[items.FindIndex(i => (string?)i["id"] == loses)] = FakeMercadoLivre.Item(loses, seller);
        }

        await ImportAsync(A, account);
        (await OpenIssuesAsync(A, wholeLink)).Should().Equal(ListingLinkIssueKinds.ListingChanged);
        (await OpenIssuesAsync(A, variationLink)).Should().Equal(ListingLinkIssueKinds.ListingChanged);
        (await WithDbAsync(A, db => ListingLinkQueries.Effective(db).AnyAsync(k => k.Id == wholeLink || k.Id == variationLink))).Should().BeFalse("nada é publicado por eles");
        (await WithDbAsync(A, db => db.Listings.AsNoTracking().Where(l => l.AccountId == account).InTab(db, LinkTabs.WithIssue).CountAsync())).Should().Be(2);

        // A repetição da releitura não abre outra pendência.
        await FetchAsync(A, account, gains);
        (await OpenIssuesAsync(A, wholeLink)).Should().HaveCount(1);
    }

    // ---- revisão de segurança M1: a conferência dos vínculos roda de novo mesmo com o hash igual

    [Fact]
    public async Task Pendencia_perdida_depois_da_gravacao_abre_na_repeticao_mesmo_com_o_hash_igual()
    {
        var (account, seller, items) = await AccountAsync(A);
        var id = FakeMercadoLivre.NewListingId();
        lock (items)
        {
            items.Add(WithVariations(id, seller, FakeMercadoLivre.Variation(60_000_000_001, "Azul", "P", "M1-AZ-P"), FakeMercadoLivre.Variation(60_000_000_002, "Azul", "M", "M1-AZ-M")));
        }

        await ImportAsync(A, account);
        var listing = await ListingAsync(A, account, id);
        var link = await ConfirmAsync(A, account, listing.Id, listing.Variations.Single(v => v.ExternalId == "60000000001").Id);
        lock (items)
        {
            items[items.FindIndex(i => (string?)i["id"] == id)] = WithVariations(id, seller, FakeMercadoLivre.Variation(60_000_000_002, "Azul", "M", "M1-AZ-M"));
        }

        await FetchAsync(A, account, id);
        (await OpenIssuesAsync(A, link)).Should().Equal(ListingLinkIssueKinds.ListingChanged);

        // Simula a conferência que falhou depois de gravar o anúncio: o anúncio já está no hash novo e a pendência não existe.
        await WithDbAsync(A, db => db.ListingLinkIssues.Where(i => i.LinkId == link).ExecuteDeleteAsync());
        await FetchAsync(A, account, id);
        (await OpenIssuesAsync(A, link)).Should().Equal([ListingLinkIssueKinds.ListingChanged], "a releitura repetida confere de novo");

        await WithDbAsync(A, db => db.ListingLinkIssues.Where(i => i.LinkId == link).ExecuteDeleteAsync());
        await ImportAsync(A, account);
        (await OpenIssuesAsync(A, link)).Should().Equal([ListingLinkIssueKinds.ListingChanged], "a importação confere todos os anúncios aceitos da página");
    }

    // ---- revisão de segurança M2: "Trocar vínculo" confere o vínculo contra o anúncio atual

    [Fact]
    public async Task Trocar_vinculo_de_variacao_que_sumiu_sem_pendencia_ainda_e_recusado()
    {
        var (account, seller, items) = await AccountAsync(A);
        var id = FakeMercadoLivre.NewListingId();
        lock (items)
        {
            items.Add(WithVariations(id, seller, FakeMercadoLivre.Variation(61_000_000_001, "Azul", "P", "M2-AZ-P"), FakeMercadoLivre.Variation(61_000_000_002, "Azul", "M", "M2-AZ-M")));
        }

        await ImportAsync(A, account);
        var listing = await ListingAsync(A, account, id);
        var variationId = listing.Variations.Single(v => v.ExternalId == "61000000001").Id;
        var linkId = await ConfirmAsync(A, account, listing.Id, variationId);

        // A importação gravou a variação como removida, mas a pendência ainda não foi aberta (corrida).
        await WithDbAsync(A, async db =>
        {
            var variation = await db.Set<ListingVariation>().SingleAsync(v => v.Id == variationId);
            variation.MarkRemoved(DateTimeOffset.UtcNow);
            return await db.SaveChangesAsync();
        });

        await using var scope = await ScopeAsync(A);
        var link = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().ListingLinks.AsNoTracking().SingleAsync(k => k.Id == linkId);
        var change = await scope.ServiceProvider.GetRequiredService<ListingLinkService>().ChangeAsync(account, linkId, Guid.NewGuid(), "1", link.Version);
        change.IsFailure.Should().BeTrue();
        change.Error!.Code.Should().Be(ListingLinkService.ListingChangedCode);
    }

    // ---- revisão de segurança M4: a página gasta do orçamento o que ela chama

    [Fact]
    public async Task Cada_pagina_desconta_as_duas_chamadas_do_orcamento_da_conta()
    {
        var (account, seller, items) = await AccountAsync(A);
        lock (items)
        {
            items.AddRange(Enumerable.Range(0, 45).Select(_ => FakeMercadoLivre.Item(FakeMercadoLivre.NewListingId(), seller)));
        }

        await ImportAsync(A, account);
        var searches = Fake.Calls.Count(c => c.Uri.AbsolutePath == "/users/" + seller + "/items/search");
        searches.Should().Be(3);
        var used = await WithDbAsync(A, db => db.ChannelThrottles.AsNoTracking().Where(t => t.AccountId == account).Select(t => t.CallsUsed).SingleAsync());
        used.Should().BePositive();
        (used % MercadoLivreLimits.ListPageCalls).Should().Be(0, "cada página desconta a busca e o lote juntos (a janela pode virar no meio)");
    }

    // ---- CA 12 a 14: catálogo, centro do canal e estoque por origem

    [Fact]
    public async Task Catalogo_centro_do_canal_e_estoque_por_origem_ficam_marcados_e_a_logistica_nova_atualiza()
    {
        var (account, seller, items) = await AccountAsync(A);
        var common = FakeMercadoLivre.NewListingId();
        var catalog = FakeMercadoLivre.NewListingId();
        lock (items)
        {
            items.Add(FakeMercadoLivre.Item(common, seller, sku: "MESA-01"));
            var full = FakeMercadoLivre.Item(catalog, seller, sku: "MESA-01");
            full["catalog_listing"] = true;
            full["catalog_product_id"] = "MLB20000001";
            full["shipping"] = new JsonObject { ["mode"] = "me2", ["logistic_type"] = "fulfillment" };
            full["tags"] = new JsonArray("warehouse_management");
            items.Add(full);
        }

        await ImportAsync(A, account);
        var fullListing = await ListingAsync(A, account, catalog);
        fullListing.IsCatalog.Should().BeTrue();
        fullListing.Fulfillment.Should().Be(ListingFulfillment.Channel);
        ListingConnectorDataKeys.IsStockByOrigin(fullListing.ConnectorData).Should().BeTrue();
        var commonListing = await ListingAsync(A, account, common);
        commonListing.IsCatalog.Should().BeFalse();
        commonListing.Fulfillment.Should().Be(ListingFulfillment.Seller);

        // Os dois ligados ao mesmo produto: aceito.
        var product = Guid.NewGuid();
        await WithDbAsync(A, async db =>
        {
            db.ListingLinks.Add(ListingLink.Confirm(account, commonListing.Id, null, product, 1, ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow));
            db.ListingLinks.Add(ListingLink.Confirm(account, fullListing.Id, null, product, 1, ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow));
            return await db.SaveChangesAsync();
        });

        await using (var scope = await ScopeAsync(A))
        {
            var dto = (await scope.ServiceProvider.GetRequiredService<ListingService>().GetAsync(account, fullListing.Id)).Value;
            dto.IsCatalog.Should().BeTrue();
            dto.Fulfillment.Should().Be("Channel");
            dto.StockByOrigin.Should().BeTrue("o detalhe mostra \"Estoque controlado por origem no canal\"");
            dto.Url.Should().StartWith("https://produto.mercadolivre.com.br/");
        }

        lock (items)
        {
            var index = items.FindIndex(i => (string?)i["id"] == catalog);
            items[index]["shipping"] = new JsonObject { ["mode"] = "me2", ["logistic_type"] = "xd_drop_off" };
        }

        await FetchAsync(A, account, catalog);
        (await ListingAsync(A, account, catalog)).Fulfillment.Should().Be(ListingFulfillment.Seller, "a releitura atualiza a marca");
    }

    // ---- CA 6: releitura de anúncio que não existe mais

    [Fact]
    public async Task Releitura_de_anuncio_que_sumiu_marca_como_removido()
    {
        var (account, seller, items) = await AccountAsync(A);
        var id = FakeMercadoLivre.NewListingId();
        lock (items)
        {
            items.Add(FakeMercadoLivre.Item(id, seller));
        }

        await ImportAsync(A, account);
        lock (items)
        {
            items.RemoveAll(i => (string?)i["id"] == id);
        }

        await FetchAsync(A, account, id);
        (await ListingAsync(A, account, id)).RemovedAt.Should().NotBeNull();
    }

    // ---- CA 16: anúncio de outro vendedor (outra conta da mesma empresa e outra empresa)

    [Fact]
    public async Task Releitura_de_anuncio_de_outro_vendedor_e_descartada_e_nada_e_gravado()
    {
        var (accountA, _, _) = await AccountAsync(A);
        var (_, otherSeller, otherItems) = await AccountAsync(A);
        var (_, sellerB, itemsB) = await AccountAsync(B);
        var sameCompany = FakeMercadoLivre.NewListingId();
        var otherCompany = FakeMercadoLivre.NewListingId();
        lock (otherItems)
        {
            otherItems.Add(FakeMercadoLivre.Item(sameCompany, otherSeller));
        }

        lock (itemsB)
        {
            itemsB.Add(FakeMercadoLivre.Item(otherCompany, sellerB));
        }

        await FetchAsync(A, accountA, sameCompany);
        await FetchAsync(A, accountA, otherCompany);

        (await ListingsAsync(A, accountA)).Should().BeEmpty("a conta só enxerga o que é dela");
        (await WithDbAsync(A, db => db.Listings.AsNoTracking().AnyAsync(l => l.ExternalId == sameCompany || l.ExternalId == otherCompany))).Should().BeFalse();
        (await WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(e => e.AccountId == accountA && e.Kind == ListingSyncKinds.HealthForeign))).Should().BeTrue();
    }

    // ---- CA 4: situação desconhecida abre evento informativo

    [Fact]
    public async Task Situacao_desconhecida_fica_em_revisao_e_abre_evento_informativo_com_o_codigo()
    {
        var (account, seller, items) = await AccountAsync(A);
        var id = FakeMercadoLivre.NewListingId();
        lock (items)
        {
            var item = FakeMercadoLivre.Item(id, seller);
            item["status"] = "situacao_nova";
            items.Add(item);
        }

        await ImportAsync(A, account);
        (await ListingAsync(A, account, id)).Status.Should().Be(ListingStatus.UnderReview);
        var health = await WithDbAsync(A, db => db.HealthEvents.AsNoTracking().SingleAsync(e => e.AccountId == account && e.Kind == ListingSyncKinds.HealthUnknownStatus));
        health.Severity.Should().Be(HealthSeverity.Info);
        health.Reference.Should().Be("situacao_nova");
        health.Message.Should().Contain("situacao_nova");
    }

    // ---- CA 1: canal desligado, nada roda

    [Fact]
    public async Task Com_o_modulo_do_canal_desligado_a_importacao_nao_chama_o_canal()
    {
        var (account, seller, items) = await AccountAsync(B);
        lock (items)
        {
            items.Add(FakeMercadoLivre.Item(FakeMercadoLivre.NewListingId(), seller));
        }

        await using (var scope = await ScopeAsync(B))
        {
            await scope.ServiceProvider.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(account, ListingSyncKinds.Import, ListingSyncKinds.ImportKey, SyncRequestOrigin.Manual));
        }

        (await RunAsync(B, account)).Executed.Should().Be(0);
        Fake.Calls.Should().NotContain(c => c.Uri.AbsolutePath.Contains(seller, StringComparison.Ordinal));
        (await ListingsAsync(B, account)).Should().BeEmpty();
    }
}
