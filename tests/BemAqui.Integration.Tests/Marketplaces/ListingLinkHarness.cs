using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Vendas de teste por conta (CA 17): a M1 não tem fonte de venda, então o teste monta a dele.</summary>
internal sealed class TestListingSales : IListingSalesSource
{
    public static ConcurrentDictionary<Guid, Dictionary<Guid, ListingSales>> ByAccount { get; } = new();

    public Task<IReadOnlyDictionary<Guid, ListingSales>> Last30DaysAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, ListingSales>>(ByAccount.TryGetValue(accountId, out var sales) ? sales : new Dictionary<Guid, ListingSales>());
}

/// <summary>
/// Apoio dos testes de vínculo (MKT-00e2): o mesmo host de teste dos anúncios (conector de teste, relógio controlado, fila sem servidor de jobs) com as vendas de teste,
/// e os módulos <c>marketplaces</c>, do canal de teste e <c>catalog</c> liberados nos tenants A e B. Os produtos nascem pela API do Catálogo, com código único por teste.
/// </summary>
internal sealed class ListingLinkHarness(TenancyFixture tenancy)
{
    public QueueClock Clock { get; } = tenancy.State<QueueHarness.QueueClockHolder>().Clock;

    public WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(ListingLinkHarness), b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new ListingTestConnector(ListingHarness.Channel));
        s.AddSingleton<TimeProvider>(Clock);
        s.AddScoped<IChannelTokens, QueueTokens>();
        s.AddSingleton<IChannelQueueDispatcher>(tenancy.State<QueueHarness.QueueDispatcherHolder>().Dispatcher);
        s.Configure<ChannelQueueOptions>(o => { o.BatchSize = 50; o.MaxRunSeconds = 20; o.MaxAttempts = 3; });
        s.AddScoped<IListingSalesSource, TestListingSales>();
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

    public async Task<(Guid AccountId, string SellerId, ListingScript Script)> AccountAsync(Tenant tenant, Action<ChannelAccount>? change = null)
    {
        await ReadyAsync();
        var seller = "S" + Guid.NewGuid().ToString("N")[..12];
        var script = ListingTestConnector.Scripts.GetOrAdd(seller, _ => new ListingScript());
        var id = await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(ListingHarness.Channel, seller, "Loja Teste", null, Clock.GetUtcNow()).Value;
            change?.Invoke(account);
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        return (id, seller, script);
    }

    /// <summary>Importa as páginas do roteiro pela fila (e, no fim, as sugestões são refeitas).</summary>
    public async Task ImportAsync(Tenant tenant, Guid accountId)
    {
        await using (var scope = await ScopeAsync(tenant))
        {
            (await scope.ServiceProvider.GetRequiredService<ISyncQueue>().EnqueueAsync(
                new SyncEnqueueRequest(accountId, ListingSyncKinds.Import, ListingSyncKinds.ImportKey, SyncRequestOrigin.Manual))).IsSuccess.Should().BeTrue();
        }

        await using var run = await ScopeAsync(tenant);
        await run.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(accountId);
    }

    public Task<List<ListingLink>> LinksAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId).ToListAsync());

    public Task<Listing> ListingAsync(Tenant tenant, Guid accountId, string externalId) =>
        WithDbAsync(tenant, db => db.Listings.AsNoTracking().Include(l => l.Variations).SingleAsync(l => l.AccountId == accountId && l.ExternalId == externalId));

    public async Task<HttpClient> OwnerAsync(Tenant tenant)
    {
        await ReadyAsync();
        var host = tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "v" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Identity.Application.IIdentityDb>();
            db.UserGroups.Add(new BemAqui.Identity.Domain.UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == BemAqui.Identity.Domain.Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp));
        return client;
    }

    /// <summary>Produto vendável novo pela API do Catálogo, com o código do item e, opcionalmente, o código de barras.</summary>
    public static async Task<Guid> ProductAsync(HttpClient owner, string code, string? gtin = null, string? name = null)
    {
        var units = await owner.GetFromJsonAsync<JsonElement>("/api/v1/catalog/units");
        var unit = units.EnumerateArray().First(u => u.GetProperty("code").GetString() == "UN").GetProperty("id").GetGuid();
        var response = await owner.PostAsJsonAsync("/api/v1/catalog/products", new
        {
            saleName = name ?? "Produto " + code, categoryId = (Guid?)null, itemId = (Guid?)null, newItem = new { code, unitId = unit, ncm = (string?)null }, plu = (string?)null,
            isWeighable = false, sellablePos = true, sellableOnline = false, price = 10m, barcodes = gtin is null ? Array.Empty<object>() : [new { gtin, packQuantity = 1m }],
        });
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    public static string Code(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    /// <summary>GTIN-13 válido e único (prefixo 789 + 9 dígitos + dígito verificador).</summary>
    public static string Gtin13()
    {
        var digits = "789" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var sum = digits.Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum();
        return digits + ((10 - (sum % 10)) % 10).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static ListingData Listing(string id, string seller, string? sku, string? barcode = null, string title = "Mesa de jantar", IReadOnlyList<ListingVariationData>? variations = null,
        ListingFulfillment fulfillment = ListingFulfillment.Seller) =>
        new(id, seller, title, sku, barcode, ListingStatus.Active, fulfillment, false, 100m, 3m, "https://produto.canal.example.com/" + id, variations ?? []);
}
