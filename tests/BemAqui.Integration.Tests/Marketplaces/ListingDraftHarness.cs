using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Conector de teste da ficha do anúncio (MKT-06a): declara <see cref="ConnectorCapabilities.ListingPublish"/> e responde o perfil de publicação montado por
/// vendedor (padrão: variações no anúncio, título do vendedor). Só lê; nenhum canal real.
/// </summary>
internal sealed class DraftTestConnector(string channel) : IMarketplaceConnector
{
    public static ConcurrentDictionary<string, PublishProfile> Profiles { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, int> ProfileCalls { get; } = new(StringComparer.Ordinal);

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste da ficha";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.Variations | ConnectorCapabilities.ListingPublish;

    public ConnectorLimits Limits { get; } = new(1000, null, TimeSpan.FromHours(6), TimeSpan.FromSeconds(5), TimeSpan.FromDays(2), 50, "teste: valores montados");

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();

    public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<SellerInfo>.Ok(new SellerInfo(call.Account.SellerId, "Loja", null)));

    public async Task<ConnectorResult<PublishProfile>> GetPublishProfileAsync(ChannelCall call, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        ProfileCalls.AddOrUpdate(call.Account.SellerId, 1, (_, n) => n + 1);
        return ConnectorResult<PublishProfile>.Ok(Profiles.GetValueOrDefault(call.Account.SellerId) ?? new PublishProfile(VariationShape.InListing, false, 60));
    }
}

/// <summary>Despachante de teste do job do lote (MKT-06g): anota (tenant, lote); o teste chama o job à mão.</summary>
public sealed class RecordingBatchDispatcher : BemAqui.Marketplaces.Application.Listings.IListingBatchDispatcher
{
    public ConcurrentQueue<(Guid TenantId, Guid BatchId)> Dispatched { get; } = new();

    public void Dispatch(Guid tenantId, Guid batchId) => Dispatched.Enqueue((tenantId, batchId));
}

public sealed class ListingDraftReadyState
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public Dictionary<Guid, Guid> Locations { get; } = [];
}

/// <summary>
/// Apoio da ficha do anúncio (MKT-06a): host derivado com o conector <c>drf</c>, relógio controlado, porta de tokens e despachante de teste (a fila roda à mão), o
/// mínimo montado (<see cref="TestMinimumPrices"/>) e os módulos liberados. Conta, produto, tabela e saldo nascem direto no banco ou pelos contratos.
/// </summary>
internal sealed class ListingDraftHarness(TenancyFixture tenancy)
{
    public const string Channel = "drf";

    public QueueClock Clock { get; } = tenancy.State<QueueHarness.QueueClockHolder>().Clock;

    /// <summary>MKT-06g: os lotes postos na fila de jobs (tenant, lote).</summary>
    public RecordingBatchDispatcher BatchDispatcher { get; } = tenancy.State<RecordingBatchDispatcher>();

    public WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(ListingDraftHarness), b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new DraftTestConnector(Channel));
        // MKT-06b: o conector de teste com categorias, ficha técnica, tipos de anúncio e conferência (árvore pequena montada por teste).
        s.AddSingleton<IMarketplaceConnector>(new SpecTestConnector(SpecTestConnector.ChannelCode));
        // MKT-06c: o conector de teste de fotos e descrição (envio pelos bytes, contado) e o armazenamento numa pasta temporária.
        s.AddSingleton<IMarketplaceConnector>(new PictureTestConnector(PictureTestConnector.ChannelCode));
        // MKT-06d: o conector de teste de publicar (criação com roteiro, procura, revisão e tarifas).
        s.AddSingleton<IMarketplaceConnector>(new PublishTestConnector(PublishTestConnector.ChannelCode));
        // MKT-06e: o conector de teste de variações (os dois formatos, formato trocável por vendedor, roteiro de criação por SKU).
        s.AddSingleton<IMarketplaceConnector>(new VariationTestConnector(VariationTestConnector.ChannelCode));
        // MKT-06f: o conector de teste de editar e mudar a situação (publicar como o "pub", conteúdo e travas montados por teste).
        s.AddSingleton<IMarketplaceConnector>(new EditTestConnector(EditTestConnector.ChannelCode));
        // MKT-06i: o conector de teste da adoção (leitura montada pelo teste, toda escrita registrada).
        s.AddSingleton<IMarketplaceConnector>(new AdoptTestConnector(AdoptTestConnector.ChannelCode));
        s.Configure<BemAqui.BuildingBlocks.Attachments.FileStorageOptions>(o => o.Root = PictureTestConnector.Storage);
        s.AddSingleton<TimeProvider>(Clock);
        s.AddScoped<IChannelTokens, QueueTokens>();
        s.AddScoped<BemAqui.Pricing.Contracts.IMinimumPrices, TestMinimumPrices>();
        s.AddSingleton<IChannelQueueDispatcher>(tenancy.State<QueueHarness.QueueDispatcherHolder>().Dispatcher);
        // MKT-06g: o job do lote roda à mão no teste (o despachante só anota).
        s.AddSingleton<BemAqui.Marketplaces.Application.Listings.IListingBatchDispatcher>(BatchDispatcher);
        s.Configure<ChannelQueueOptions>(o => { o.BatchSize = 50; o.MaxRunSeconds = 20; o.MaxAttempts = 3; });
    }));

    public async Task<Guid> ReadyAsync(Tenant tenant)
    {
        var state = tenancy.State<ListingDraftReadyState>();
        await state.Gate.WaitAsync();
        try
        {
            if (state.Locations.TryGetValue(tenant.Id, out var ready))
            {
                return ready;
            }

            await using (var scope = Factory.Services.CreateAsyncScope())
            {
                (await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>().SaveAsync(tenant.Id,
                    [new("marketplaces", true), new("partner_apps", true), new("catalog", true)], null, null)).IsSuccess.Should().BeTrue();
            }

            Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            var location = await WithDbAsync(tenant, async db =>
            {
                var l = new Location { Code = "FA-" + Guid.NewGuid().ToString("N")[..10], Name = "Estoque da ficha", CreatedAt = DateTimeOffset.UtcNow };
                db.Locations.Add(l);
                await db.SaveChangesAsync();
                return l.Id;
            });
            state.Locations[tenant.Id] = location;
            return location;
        }
        finally
        {
            state.Gate.Release();
        }
    }

    public async Task<AsyncServiceScope> ScopeAsync(Tenant tenant)
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    public async Task<T> WithDbAsync<T>(Tenant tenant, Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync(tenant);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    /// <summary>Conta conectada, com o local e, por padrão, "Importar pedidos" e "Enviar estoque" ligadas e a tabela dada. Devolve (conta, vendedor).</summary>
    public async Task<(Guid AccountId, string Seller)> AccountAsync(
        Tenant tenant, Guid? priceList = null, bool switches = true, PublishProfile? profile = null, string channel = Channel)
    {
        var location = await ReadyAsync(tenant);
        var seller = "S" + Guid.NewGuid().ToString("N")[..12];
        if (profile is not null)
        {
            DraftTestConnector.Profiles[seller] = profile;
        }

        var now = Clock.GetUtcNow();
        var id = await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(channel, seller, "Loja Ficha", null, now.AddDays(-1)).Value;
            account.SetStockParameters(location, 1m).IsSuccess.Should().BeTrue();
            if (switches)
            {
                account.SetImportOrders(true, Guid.NewGuid(), now.AddHours(-1)).IsSuccess.Should().BeTrue();
                account.TurnOnPublishStock(Guid.NewGuid(), now, "No").IsSuccess.Should().BeTrue();
            }

            if (priceList is { } list)
            {
                account.SetPriceList(list).IsSuccess.Should().BeTrue();
            }

            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        return (id, seller);
    }

    /// <summary>Produto (nome de venda, prazo e descrição; garantia no item) com <paramref name="stock"/> no local da conta; devolve (produto, item, código).</summary>
    public async Task<(Guid Product, Guid Item, string Code)> ProductAsync(Tenant tenant, decimal stock, int? warranty = 12)
    {
        var location = await ReadyAsync(tenant);
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
        var code = "FA-" + Guid.NewGuid().ToString("N")[..10];
        var item = new Item
        {
            Type = ItemType.Merchandise, Code = code, Name = "Mesa " + code, UnitId = unit, Ncm = "94036000", WarrantyMonths = warranty, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        var defaults = scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.CatalogDefaults>();
        var product = new Product
        {
            ItemId = item.Id, CategoryId = (await defaults.GeneralCategoryAsync()).Id, SaleName = "Mesa de jantar " + code, ManufacturingDays = 5,
            SaleDescription = "Mesa de madeira maciça.\nSeis lugares.", CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        if (stock > 0)
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
                .PostAsync(new StockPosting(StockMovementType.Receipt, item.Id, location, null, stock, 40m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        return (product.Id, item.Id, code);
    }

    /// <summary>Tabela do canal Marketplace com os preços dados.</summary>
    public Task<Guid> PriceListAsync(Tenant tenant, IReadOnlyDictionary<Guid, decimal> prices) => WithDbAsync(tenant, async db =>
    {
        var list = new PriceList
        {
            Name = "Canal " + Guid.NewGuid().ToString("N")[..8], Kind = PriceListKind.Channel, Channel = PriceChannel.Marketplace, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.PriceLists.Add(list);
        db.PriceListItems.AddRange(prices.Select(p => new PriceListItem { PriceListId = list.Id, ProductId = p.Key, Price = p.Value, UpdatedAt = DateTimeOffset.UtcNow }));
        await db.SaveChangesAsync();
        return list.Id;
    });

    public Task SetPriceAsync(Tenant tenant, Guid listId, Guid product, decimal price) => WithDbAsync(tenant, async db =>
    {
        var item = await db.PriceListItems.SingleAsync(i => i.PriceListId == listId && i.ProductId == product);
        item.Price = price;
        await db.SaveChangesAsync();
        return 0;
    });

    /// <summary>Anúncio importado com vínculo confirmado ao produto.</summary>
    public Task<Guid> LinkedListingAsync(Tenant tenant, Guid accountId, Guid product, string title) => WithDbAsync(tenant, async db =>
    {
        var external = "DRF" + Guid.NewGuid().ToString("N")[..10];
        var now = Clock.GetUtcNow();
        var listing = Listing.Create(accountId, new ListingSnapshot(external, title, null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 100m, 5m, null, null, []),
            "h" + external, false, now);
        db.Listings.Add(listing);
        db.ListingLinks.Add(ListingLink.Confirm(accountId, listing.Id, null, product, 1, ListingLinkSource.Manual, Guid.NewGuid(), now));
        await db.SaveChangesAsync();
        return listing.Id;
    });

    public async Task RunAsync(Tenant tenant, Guid accountId)
    {
        await using var scope = await ScopeAsync(tenant);
        await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(accountId);
    }

    public Task<List<SyncRequest>> RequestsAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.SyncRequests.AsNoTracking().Where(r => r.AccountId == accountId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync());

    public Task<ListingDraft> DraftAsync(Tenant tenant, Guid draftId) =>
        WithDbAsync(tenant, db => db.ListingDrafts.IgnoreQueryFilters().AsNoTracking().SingleAsync(d => d.Id == draftId));

    /// <summary>Usuário num grupo só com as ações dadas; sem ações, do grupo Proprietário. <paramref name="otpAt"/>: a prova recente de 2FA no token.</summary>
    public async Task<HttpClient> ClientAsync(Tenant tenant, string[]? grants = null, DateTimeOffset? otpAt = null) => (await ClientAndIdAsync(tenant, grants, otpAt)).Client;

    /// <summary>O mesmo de <see cref="ClientAsync"/>, com o id do usuário (MKT-06g: quem pediu não aprova o próprio lote).</summary>
    public async Task<(HttpClient Client, Guid UserId)> ClientAndIdAsync(Tenant tenant, string[]? grants = null, DateTimeOffset? otpAt = null)
    {
        await ReadyAsync(tenant);
        var host = tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "fa" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Identity.Application.IIdentityDb>();
            if (grants is null)
            {
                db.UserGroups.Add(new BemAqui.Identity.Domain.UserGroup
                {
                    UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == BemAqui.Identity.Domain.Group.OwnerSeedKey).Select(g => g.Id).SingleAsync(),
                });
            }
            else
            {
                var group = new BemAqui.Identity.Domain.Group { Name = "Ficha " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(group);
                var pairs = grants.Select(g => g.Split('.')).ToList();
                db.GroupModules.AddRange(pairs.Select(p => p[0]).Distinct().Select(m => new BemAqui.Identity.Domain.GroupModule { GroupId = group.Id, ModuleCode = m, Enabled = true }));
                db.GroupPermissions.AddRange(pairs.Select(p => new BemAqui.Identity.Domain.GroupGrant { GroupId = group.Id, ModuleCode = p[0], Action = p[1] }));
                db.UserGroups.Add(new BemAqui.Identity.Domain.UserGroup { UserId = id, GroupId = group.Id });
            }

            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp, otpAt: otpAt));
        return (client, id);
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
}
