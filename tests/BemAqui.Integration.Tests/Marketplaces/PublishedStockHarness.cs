using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Apoio dos testes do estoque publicado (MKT-00g1): o host dos anúncios (conector de teste que conta as chamadas, relógio controlado, fila sem servidor de jobs) com o
/// limite de lote da conta baixo (3, MKT-00g2: o limite é da conta) para o caso "acima do limite". Conta, anúncios e vínculos nascem direto no banco (nenhuma chamada ao canal); produtos pela API
/// do Catálogo; saldo e reserva pelos contratos do Estoque.
/// </summary>
internal sealed class PublishedStockHarness(TenancyFixture tenancy, int batchLimit = PublishedStockHarness.BatchLimit)
{
    public const int BatchLimit = 3;

    public QueueClock Clock { get; } = tenancy.State<QueueHarness.QueueClockHolder>().Clock;

    public WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(PublishedStockHarness), b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new ListingTestConnector(ListingHarness.Channel));
        s.AddSingleton<TimeProvider>(Clock);
        s.AddScoped<IChannelTokens, QueueTokens>();
        s.AddSingleton<IChannelQueueDispatcher>(tenancy.State<QueueHarness.QueueDispatcherHolder>().Dispatcher);
    }));

    private sealed class ReadyState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public bool Done { get; set; }
    }

    public async Task ReadyAsync()
    {
        var state = tenancy.State<ReadyState>();
        await state.Gate.WaitAsync();
        try
        {
            if (state.Done)
            {
                return;
            }

            foreach (var tenant in new[] { tenancy.TenantA, tenancy.TenantB })
            {
                await using var scope = Factory.Services.CreateAsyncScope();
                (await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>().SaveAsync(tenant.Id,
                    [new("marketplaces", true), new("partner_apps", true), new("catalog", true)], null, null)).IsSuccess.Should().BeTrue();
            }

            Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            state.Done = true;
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

    public Task<HttpClient> OwnerAsync(Tenant tenant) => UserAsync(tenant, null);

    /// <summary>Pessoa de um grupo só com as ações pedidas (<c>modulo.acao</c>); sem ações, do grupo Proprietário.</summary>
    public async Task<HttpClient> UserAsync(Tenant tenant, string[]? permissions)
    {
        await ReadyAsync();
        var host = tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "pe" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            if (permissions is null)
            {
                db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            }
            else
            {
                var group = new Group { Name = "Estoque " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(group);
                foreach (var module in permissions.Select(p => p.Split('.')[0]).Distinct())
                {
                    db.GroupModules.Add(new GroupModule { GroupId = group.Id, ModuleCode = module, Enabled = true });
                }

                db.GroupPermissions.AddRange(permissions.Select(p => new GroupGrant { GroupId = group.Id, ModuleCode = p.Split('.')[0], Action = p.Split('.')[1] }));
                db.UserGroups.Add(new UserGroup { UserId = id, GroupId = group.Id });
            }

            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp));
        return client;
    }

    public Task<Guid> LocationAsync(Tenant tenant, bool active = true) => WithDbAsync(tenant, async db =>
    {
        var location = new Location { Code = "PE-" + Guid.NewGuid().ToString("N")[..8], Name = "Local " + Guid.NewGuid().ToString("N")[..4], IsActive = active, CreatedAt = DateTimeOffset.UtcNow };
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    });

    public Task<Guid> ItemOfAsync(Tenant tenant, Guid productId) =>
        WithDbAsync(tenant, db => db.Products.AsNoTracking().Where(p => p.Id == productId).Select(p => p.ItemId).SingleAsync());

    /// <summary>Entrada de saldo do produto no local, pelo contrato do Estoque.</summary>
    public async Task ReceiveAsync(Tenant tenant, Guid productId, Guid locationId, decimal quantity)
    {
        var item = await ItemOfAsync(tenant, productId);
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await scope.ServiceProvider.GetRequiredService<IStockMovements>().PostManyAsync(
            [new StockPosting(StockMovementType.Receipt, item, locationId, null, quantity, 10m, StockSources.GoodsReceipt, Guid.NewGuid())])).IsSuccess.Should().BeTrue();
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    /// <summary>Reserva do produto no local (pedido de venda), pelo contrato do Estoque.</summary>
    public async Task ReserveAsync(Tenant tenant, Guid productId, Guid locationId, decimal quantity)
    {
        var item = await ItemOfAsync(tenant, productId);
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await scope.ServiceProvider.GetRequiredService<ISalesReservations>().ReserveAsync(
            new SourceReservationRequest("SalesOrder", Guid.NewGuid(), locationId, [new SourceReservationLine(item, quantity)], null, "Pedido do teste"))).Reserved.Should().BeTrue();
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    /// <summary>Conta conectada, com "Importar pedidos" ligada (salvo pedido), o local e a reserva de segurança.</summary>
    public async Task<Guid> AccountAsync(Tenant tenant, Guid? locationId, decimal safety = 0m, bool importOrders = true, Action<ChannelAccount>? change = null)
    {
        await ReadyAsync();
        return await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(ListingHarness.Channel, "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, DateTimeOffset.UtcNow).Value;
            if (importOrders)
            {
                account.SetImportOrders(true, Guid.NewGuid(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            }

            account.SetStockParameters(locationId, safety).IsSuccess.Should().BeTrue();
            account.SetBreakerLimits(PublishBreaker.DefaultRiseUnits, PublishBreaker.DefaultRiseFactor, batchLimit, 1000, 10m, 500).IsSuccess.Should().BeTrue();
            change?.Invoke(account);
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
    }

    /// <summary>Anúncio importado (direto no banco: nenhuma chamada ao canal), com a quantidade que o canal mostra e, opcionalmente, variações.</summary>
    public Task<Listing> ListingAsync(Tenant tenant, Guid accountId, decimal? channelQuantity, ListingFulfillment fulfillment = ListingFulfillment.Seller,
        IReadOnlyList<VariationSnapshot>? variations = null, string? title = null) => WithDbAsync(tenant, async db =>
    {
        var external = "MLX" + Guid.NewGuid().ToString("N")[..10];
        var listing = Listing.Create(accountId, new ListingSnapshot(external, title ?? "Anúncio " + external, null, null, ListingStatus.Active, fulfillment, false, 10m,
            channelQuantity, null, null, variations ?? []), "h" + external, false, DateTimeOffset.UtcNow);
        db.Listings.Add(listing);
        await db.SaveChangesAsync();
        return listing;
    });

    public Task<Guid> LinkAsync(Tenant tenant, Guid accountId, Guid listingId, Guid productId, int units = 1, Guid? variationId = null, bool publishStock = true) =>
        WithDbAsync(tenant, async db =>
        {
            var link = ListingLink.Confirm(accountId, listingId, variationId, productId, units, ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow);
            if (!publishStock)
            {
                link.SetPublishStock(false, "Tirado do envio de estoque à mão.");
            }

            db.ListingLinks.Add(link);
            await db.SaveChangesAsync();
            return link.Id;
        });

    public Task<List<PublishedState>> StatesAsync(Tenant tenant, Guid accountId) => WithDbAsync(tenant, db =>
    {
        var links = db.ListingLinks.Where(k => k.AccountId == accountId).Select(k => k.Id);
        return db.PublishedStates.AsNoTracking().Where(s => links.Contains(s.LinkId)).ToListAsync();
    });

    public Task<ChannelAccount> AccountRowAsync(Tenant tenant, Guid accountId) => WithDbAsync(tenant, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == accountId));

    /// <summary>
    /// Nenhuma chamada ao canal e nenhum pedido de chamada na fila desta conta, fora os do envio de estoque (MKT-00g2: ligar a chave ou mudar os parâmetros pede a
    /// conferência, que só roda pela fila; estes testes não rodam a fila).
    /// </summary>
    /// <summary>
    /// Nenhum pedido ao canal nasceu (revisão B1 da MKT-00g2): só a conferência da conta (<c>stock.sweep</c>, que não chama o canal ela mesma) é tolerada, e só com a
    /// chave ligada (ou em "Aguardando aprovação", quando a conferência pedida com a chave ligada ficou na fila). Um <c>stock.publish</c> enfileirado é pego.
    /// </summary>
    public async Task NoChannelCallAsync(Tenant tenant, Guid accountId) =>
        (await WithDbAsync(tenant, async db =>
        {
            var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId);
            var on = account is not null && (account.PublishStockEnabled || account.IsStockApprovalPending);
            return await db.SyncRequests.AsNoTracking().CountAsync(r => r.AccountId == accountId && !(on && r.Kind == "stock.sweep"));
        })).Should().Be(0, "esta história não chama o canal");

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    public static async Task<uint> VersionAsync(HttpClient client, Guid accountId) =>
        (await JsonAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{accountId}"))).GetProperty("version").GetUInt32();

    public static async Task<JsonElement> PreviewAsync(HttpClient client, Guid accountId, string query = "") =>
        await JsonAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{accountId}/stock-preview{query}"));

    public static int Count(JsonElement preview, string group) =>
        preview.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("key").GetString() == group).GetProperty("count").GetInt32();

    /// <summary>Liga "Enviar estoque" com a prévia atual.</summary>
    public static async Task<HttpResponseMessage> TurnOnAsync(HttpClient client, Guid accountId, string? zeroDecision = "Zero", string otherSystem = "No", bool understood = false,
        string? previewId = null)
    {
        var preview = previewId ?? (await PreviewAsync(client, accountId)).GetProperty("previewId").GetString();
        return await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{accountId}/publish-stock",
            new { enabled = true, previewId = preview, zeroDecision, otherSystem, understood, version = await VersionAsync(client, accountId) });
    }

    public static async Task<JsonElement> ListingStockAsync(HttpClient client, Guid accountId, Guid listingId) =>
        (await JsonAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{accountId}/listings/{listingId}/published-stock"))).EnumerateArray().First();
}
