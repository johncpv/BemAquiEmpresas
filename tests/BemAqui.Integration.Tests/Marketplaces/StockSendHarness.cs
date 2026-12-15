using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>O que o "canal" de teste do estoque responde a um vendedor (MKT-00g2): a quantidade de cada anúncio, as gravações recebidas, a ordem das chamadas e as falhas.</summary>
internal sealed class StockScript
{
    /// <summary>A quantidade que o canal mostra por anúncio (id no canal); a gravação aceita muda o valor.</summary>
    public ConcurrentDictionary<string, decimal?> Quantities { get; } = new(StringComparer.Ordinal);

    /// <summary>As gravações aceitas, em ordem: (anúncio, quantidade).</summary>
    public ConcurrentQueue<(string Listing, int Quantity)> Writes { get; } = new();

    /// <summary>Toda chamada, em ordem: <c>orders</c>, <c>read:id</c> e <c>set:id</c> (também as que falharam).</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    public Func<string, ConnectorError?>? SetFail { get; set; }

    public int SetCalls;

    /// <summary>MKT-00h: os preços gravados, em ordem: (anúncio, preço).</summary>
    public ConcurrentQueue<(string Listing, decimal Price)> PriceWrites { get; } = new();

    public Func<string, ConnectorError?>? PriceFail { get; set; }

    public int PriceCalls;

    /// <summary>MKT-01d: a quantidade da origem que recebe o envio, por anúncio com estoque por origem (nula: o canal não informou).</summary>
    public ConcurrentDictionary<string, decimal?> OriginQuantities { get; } = new(StringComparer.Ordinal);
}

/// <summary>O mínimo de teste por item (MKT-00h): sem entrada, o item não tem mínimo.</summary>
internal sealed class TestMinimumPrices : BemAqui.Pricing.Contracts.IMinimumPrices
{
    public static ConcurrentDictionary<Guid, decimal> Minimums { get; } = new();

    public Task<IReadOnlyDictionary<Guid, decimal>> ForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(itemIds.Where(Minimums.ContainsKey).Distinct().ToDictionary(i => i, i => Minimums[i]));
}

/// <summary>Conector falso do estoque: lê a quantidade montada, grava no roteiro e lista pedidos vazios. Nenhum canal real, nenhuma credencial.</summary>
internal sealed class StockTestConnector(string channel) : IMarketplaceConnector
{
    public static ConcurrentDictionary<string, StockScript> Scripts { get; } = new();

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste do estoque";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.Variations;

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

    public Task<ConnectorResult<ChannelOrderPage>> ListOrdersAsync(ChannelCall call, DateTimeOffset since, string? cursor, CancellationToken cancellationToken = default)
    {
        Script(call).Calls.Enqueue("orders");
        return Task.FromResult(ConnectorResult<ChannelOrderPage>.Ok(new ChannelOrderPage([], null)));
    }

    public Task<ConnectorResult<ChannelOrderData>> GetOrderAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelOrderData>.Fail(ConnectorError.NotFound()));

    public Task<ConnectorResult<ListingData>> GetListingAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default)
    {
        var script = Script(call);
        script.Calls.Enqueue("read:" + listingId);
        if (!script.Quantities.TryGetValue(listingId, out var quantity))
        {
            return Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.NotFound()));
        }

        return Task.FromResult(ConnectorResult<ListingData>.Ok(new ListingData(listingId, call.Account.SellerId, "Anúncio " + listingId, null, null, ListingStatus.Active,
            ListingFulfillment.Seller, false, 100m, quantity, null, [])));
    }

    public Task<ConnectorResult<ChannelStockWrite>> SetStockAsync(ChannelCall call, string listingId, string? variationId, int quantity, CancellationToken cancellationToken = default)
    {
        var script = Script(call);
        script.Calls.Enqueue("set:" + listingId);
        Interlocked.Increment(ref script.SetCalls);
        if (script.SetFail?.Invoke(listingId) is { } error)
        {
            return Task.FromResult(ConnectorResult<ChannelStockWrite>.Fail(error));
        }

        script.Quantities[listingId] = quantity;
        script.Writes.Enqueue((listingId, quantity));
        return Task.FromResult(ConnectorResult<ChannelStockWrite>.Ok(new ChannelStockWrite(quantity)));
    }

    public Task<ConnectorResult<ChannelStockRead>?> ReadStockAsync(ChannelCall call, ChannelWriteTarget target, CancellationToken cancellationToken = default)
    {
        var script = Script(call);
        if (!script.OriginQuantities.TryGetValue(target.ListingId, out var quantity))
        {
            return Task.FromResult<ConnectorResult<ChannelStockRead>?>(null);
        }

        script.Calls.Enqueue("origin:" + target.ListingId);
        target.Meter.Count();
        return Task.FromResult<ConnectorResult<ChannelStockRead>?>(ConnectorResult<ChannelStockRead>.Ok(new ChannelStockRead(quantity)));
    }

    public Task<ConnectorResult<ChannelPriceWrite>> SetPriceAsync(ChannelCall call, string listingId, string? variationId, decimal price, CancellationToken cancellationToken = default)
    {
        var script = Script(call);
        script.Calls.Enqueue("price:" + listingId);
        Interlocked.Increment(ref script.PriceCalls);
        if (script.PriceFail?.Invoke(listingId) is { } error)
        {
            return Task.FromResult(ConnectorResult<ChannelPriceWrite>.Fail(error));
        }

        script.PriceWrites.Enqueue((listingId, price));
        return Task.FromResult(ConnectorResult<ChannelPriceWrite>.Ok(new ChannelPriceWrite(price)));
    }

    private static StockScript Script(ChannelCall call) => Scripts.GetOrAdd(call.Account.SellerId, _ => new StockScript());
}

/// <summary>Estado do preparo: módulos liberados uma vez e o local dos canais por empresa.</summary>
public sealed class StockSendReadyState
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public Dictionary<Guid, Guid> Locations { get; } = [];
}

/// <summary>
/// Apoio do envio de estoque (MKT-00g2): host derivado com o conector falso <c>stk</c>, relógio controlado, porta de tokens e despachante de teste; a fila roda à mão
/// (<see cref="RunAsync"/>). Conta, anúncios e vínculos nascem direto no banco; saldo e reserva pelos contratos do Estoque; o aviso de disponível chega ao consumidor
/// direto (o outbox não roda nos testes).
/// </summary>
internal sealed class StockSendHarness(TenancyFixture tenancy)
{
    public const string Channel = "stk";

    public QueueClock Clock { get; } = tenancy.State<QueueHarness.QueueClockHolder>().Clock;

    public WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(StockSendHarness), b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new StockTestConnector(Channel));
        s.AddSingleton<TimeProvider>(Clock);
        s.AddScoped<IChannelTokens, QueueTokens>();
        s.AddScoped<BemAqui.Pricing.Contracts.IMinimumPrices, TestMinimumPrices>();
        s.AddSingleton<IChannelQueueDispatcher>(tenancy.State<QueueHarness.QueueDispatcherHolder>().Dispatcher);
        s.Configure<ChannelQueueOptions>(o => { o.BatchSize = 50; o.MaxRunSeconds = 20; o.MaxAttempts = 3; });
    }));

    public async Task<Guid> ReadyAsync(Tenant tenant)
    {
        var state = tenancy.State<StockSendReadyState>();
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
                var l = new Location { Code = "ES-" + Guid.NewGuid().ToString("N")[..10], Name = "Estoque do envio", CreatedAt = DateTimeOffset.UtcNow };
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

    /// <summary>Conta conectada com "Importar pedidos" ligada há uma hora, o local, os limites do disjuntor e, por padrão, "Enviar estoque" ligada.</summary>
    public async Task<(Guid AccountId, StockScript Script)> AccountAsync(Tenant tenant, int batchLimit = 50, int riseUnits = 50, bool publish = true)
    {
        var location = await ReadyAsync(tenant);
        var seller = "S" + Guid.NewGuid().ToString("N")[..12];
        var script = StockTestConnector.Scripts.GetOrAdd(seller, _ => new StockScript());
        var now = Clock.GetUtcNow();
        var id = await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(Channel, seller, "Loja Estoque", null, now.AddDays(-1)).Value;
            account.SetImportOrders(true, Guid.NewGuid(), now.AddHours(-1)).IsSuccess.Should().BeTrue();
            account.SetStockParameters(location, 0m).IsSuccess.Should().BeTrue();
            account.SetBreakerLimits(riseUnits, PublishBreaker.DefaultRiseFactor, batchLimit, 1000, 10m, 500).IsSuccess.Should().BeTrue();
            if (publish)
            {
                account.TurnOnPublishStock(Guid.NewGuid(), now, "No").IsSuccess.Should().BeTrue();
            }

            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        return (id, script);
    }

    /// <summary>Produto com <paramref name="stock"/> no local dos canais; devolve (produto, item).</summary>
    public async Task<(Guid Product, Guid Item)> ProductAsync(Tenant tenant, decimal stock)
    {
        var location = await ReadyAsync(tenant);
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
        var item = new Item { Type = ItemType.Merchandise, Code = "ESI-" + Guid.NewGuid().ToString("N")[..10], Name = "Peça " + Guid.NewGuid().ToString("N")[..4], UnitId = unit, Ncm = "84313110", CreatedAt = DateTimeOffset.UtcNow };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        var defaults = scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.CatalogDefaults>();
        var product = new BemAqui.Catalog.Domain.Product { ItemId = item.Id, CategoryId = (await defaults.GeneralCategoryAsync()).Id, SaleName = item.Name, CreatedAt = DateTimeOffset.UtcNow };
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

        return (product.Id, item.Id);
    }

    /// <summary>Anúncio importado (o canal mostra <paramref name="channelQuantity"/>) com vínculo confirmado ao produto; devolve (anúncio, vínculo, id no canal).</summary>
    public async Task<(Guid Listing, Guid Link, string External)> LinkAsync(
        Tenant tenant, Guid accountId, StockScript script, Guid product, decimal channelQuantity, string? connectorData = null)
    {
        var external = "STK" + Guid.NewGuid().ToString("N")[..10];
        script.Quantities[external] = channelQuantity;
        var (listing, link) = await WithDbAsync(tenant, async db =>
        {
            var now = Clock.GetUtcNow();
            var l = Listing.Create(accountId, new ListingSnapshot(external, "Anúncio " + external, null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 100m,
                channelQuantity, null, connectorData, []), "h" + external, false, now);
            db.Listings.Add(l);
            var k = ListingLink.Confirm(accountId, l.Id, null, product, 1, ListingLinkSource.Manual, Guid.NewGuid(), now);
            db.ListingLinks.Add(k);
            await db.SaveChangesAsync();
            return (l.Id, k.Id);
        });
        return (listing, link, external);
    }

    /// <summary>Recompõe o índice item → vínculo da conta (o que o interesse e o consumidor leem), sem pedir conferência.</summary>
    public async Task IndexAsync(Tenant tenant, Guid accountId)
    {
        await using var scope = await ScopeAsync(tenant);
        await scope.ServiceProvider.GetRequiredService<StockSignals>().RebuildIndexAsync(accountId);
    }

    public async Task SignalAsync(Tenant tenant, Guid accountId, string cause, bool fullSweep = false)
    {
        await using var scope = await ScopeAsync(tenant);
        await scope.ServiceProvider.GetRequiredService<StockSignals>().AccountChangedAsync(accountId, cause, fullSweep);
    }

    public async Task ReceiveAsync(Tenant tenant, Guid item, decimal quantity)
    {
        var location = await ReadyAsync(tenant);
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
            .PostAsync(new StockPosting(StockMovementType.Receipt, item, location, null, quantity, 40m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task ReserveAsync(Tenant tenant, Guid item, decimal quantity)
    {
        var location = await ReadyAsync(tenant);
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await scope.ServiceProvider.GetRequiredService<ISalesReservations>().ReserveAsync(
            new SourceReservationRequest("SalesOrder", Guid.NewGuid(), location, [new SourceReservationLine(item, quantity)], null, "Pedido do teste"))).Reserved.Should().BeTrue();
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    /// <summary>O aviso "disponível mudou" do item no local dos canais chega ao consumidor (o que o outbox entregaria).</summary>
    public async Task MovedAsync(Tenant tenant, Guid item)
    {
        var location = await ReadyAsync(tenant);
        await using var scope = await ScopeAsync(tenant);
        await ActivatorUtilities.CreateInstance<StockAvailabilityConsumer>(scope.ServiceProvider).HandleAsync(new StockAvailabilityChanged(item, location), CancellationToken.None);
    }

    public async Task RunAsync(Tenant tenant, Guid accountId)
    {
        for (var round = 0; round < 3; round++)
        {
            await using var scope = await ScopeAsync(tenant);
            await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(accountId);
        }
    }

    /// <summary>A conferência inteira: enfileira, roda os pedidos, passa a espera da fase dos pedidos e roda a comparação e os envios.</summary>
    public async Task SweepAsync(Tenant tenant, Guid accountId, string cause = StockCauses.Sweep)
    {
        await using (var scope = await ScopeAsync(tenant))
        {
            await scope.ServiceProvider.GetRequiredService<StockSignals>().EnqueueSweepAsync(accountId, cause);
        }

        await RunAsync(tenant, accountId);
        Clock.Advance(TimeSpan.FromSeconds(30));
        await RunAsync(tenant, accountId);
    }

    public Task<PublishedState?> StateAsync(Tenant tenant, Guid linkId) =>
        WithDbAsync(tenant, db => db.PublishedStates.AsNoTracking().SingleOrDefaultAsync(s => s.LinkId == linkId));

    public Task<List<StockSendLog>> LogsAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.StockSendLogs.AsNoTracking().Where(l => l.AccountId == accountId).OrderBy(l => l.At).ThenBy(l => l.Id).ToListAsync());

    public Task<List<SyncRequest>> RequestsAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.SyncRequests.AsNoTracking().Where(r => r.AccountId == accountId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync());

    public Task<List<HealthEvent>> HealthAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.HealthEvents.AsNoTracking().Where(h => h.AccountId == accountId).ToListAsync());

    /// <summary>O corpo de "Aprovar"/"Descartar" com o alvo de estoque gravado de cada vínculo (revisão A1 da MKT-00h: a decisão leva o valor visto).</summary>
    public async Task<object> StockHeldAsync(Tenant tenant, params Guid[] links) =>
        new { items = await WithDbAsync(tenant, db => db.PublishedStates.AsNoTracking().Where(s => links.Contains(s.LinkId)).Select(s => new { linkId = s.LinkId, target = s.StockTarget }).ToListAsync()) };

    /// <summary>O corpo de "Aprovar"/"Descartar" preço com o alvo de preço gravado de cada vínculo.</summary>
    public async Task<object> PriceHeldAsync(Tenant tenant, params Guid[] links) =>
        new { items = await WithDbAsync(tenant, db => db.PublishedStates.AsNoTracking().Where(s => links.Contains(s.LinkId)).Select(s => new { linkId = s.LinkId, target = s.PriceTarget }).ToListAsync()) };

    public Task<HttpClient> OwnerAsync(Tenant tenant) => ClientAsync(tenant, null);

    /// <summary>Usuário num grupo só com as ações dadas (<c>modulo.acao</c>); sem ações, do grupo Proprietário.</summary>
    public async Task<HttpClient> ClientAsync(Tenant tenant, string[]? grants)
    {
        await ReadyAsync(tenant);
        var host = tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "es" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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
                var group = new BemAqui.Identity.Domain.Group { Name = "Envio " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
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
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp));
        return client;
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }
}
