using BemAqui.SharedKernel;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>O que o "canal" de teste responde para um vendedor: páginas da lista (cursor <c>p0</c>, <c>p1</c>...), anúncios soltos e falhas montadas.</summary>
internal sealed class ListingScript
{
    public List<List<ListingData>> Pages { get; set; } = [];

    /// <summary>Resposta de erro por índice de página; nulo = a página sai.</summary>
    public Func<int, ConnectorError?>? FailPage { get; set; }

    public Dictionary<string, ListingData> Single { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Missing { get; } = new(StringComparer.Ordinal);

    public int ListCalls { get; set; }

    public int GetCalls { get; set; }

    /// <summary>Cursor devolvido na última página em vez de nulo (o canal que "não anda").</summary>
    public string? LastCursor { get; set; }

    /// <summary>Próximo cursor por índice da página (o canal que volta a uma página já vista).</summary>
    public Func<int, string?>? NextOf { get; set; }

    /// <summary>A resposta vem sem a lista de itens (nulo), como um canal com defeito.</summary>
    public bool NullItems { get; set; }
}

/// <summary>Conector de teste dos anúncios (MKT-00e1): responde o que o roteiro do vendedor manda; só lê, nunca altera.</summary>
internal sealed class ListingTestConnector(string channel) : IMarketplaceConnector
{
    public static ConcurrentDictionary<string, ListingScript> Scripts { get; } = new();

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste de anúncios";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.Variations;

    public ConnectorLimits Limits { get; } = new(1000, null, TimeSpan.FromHours(6), TimeSpan.FromSeconds(5), TimeSpan.FromDays(2), 50, "teste: valores montados");

    public IReadOnlyCollection<string> ChannelHosts => ["canal.example.com"];

    public Uri? CreateListingUrl => new("https://canal.example.com/anunciar");
    // A fila não autoriza conta: os três membros da MKT-00b1 não são usados por este conector.
    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();

    public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<SellerInfo>.Ok(new SellerInfo(call.Account.SellerId, "Loja", null)));

    public async Task<ConnectorResult<ListingPage>> ListListingsAsync(ChannelCall call, string? cursor, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        var script = Scripts[call.Account.SellerId];
        script.ListCalls++;
        var index = cursor is null ? 0 : int.Parse(cursor[1..], System.Globalization.CultureInfo.InvariantCulture);
        if (script.FailPage?.Invoke(index) is { } error)
        {
            return ConnectorResult<ListingPage>.Fail(error);
        }

        var next = script.NextOf is { } nextOf ? nextOf(index) : index + 1 < script.Pages.Count ? "p" + (index + 1) : script.LastCursor;
        return ConnectorResult<ListingPage>.Ok(new ListingPage(script.NullItems ? null! : script.Pages.Count == 0 ? [] : script.Pages[index], next));
    }

    public async Task<ConnectorResult<ListingData>> GetListingAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        var script = Scripts[call.Account.SellerId];
        script.GetCalls++;
        if (script.Missing.Contains(listingId))
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.NotFound());
        }

        return script.Single.TryGetValue(listingId, out var data) ? ConnectorResult<ListingData>.Ok(data) : ConnectorResult<ListingData>.Fail(ConnectorError.NotFound());
    }
}

/// <summary>
/// Apoio dos testes de importação de anúncios (MKT-00e1): um host derivado com o conector de teste (um canal só), relógio controlado, porta de tokens e despachante de
/// teste (a fila roda sem servidor de jobs), e os módulos liberados nos tenants A e B. Cada teste cria a sua conta, com vendedor próprio.
/// </summary>
internal sealed class ListingHarness(TenancyFixture tenancy)
{
    public const string Channel = "lst";
    public const int Cap = 20;

    public QueueClock Clock { get; } = tenancy.State<QueueHarness.QueueClockHolder>().Clock;

    public WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(ListingHarness), b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new ListingTestConnector(Channel));
        s.AddSingleton<TimeProvider>(Clock);
        s.AddScoped<IChannelTokens, QueueTokens>();
        s.AddSingleton<IChannelQueueDispatcher>(tenancy.State<QueueHarness.QueueDispatcherHolder>().Dispatcher);
        s.Configure<ChannelQueueOptions>(o => { o.BatchSize = 50; o.MaxRunSeconds = 20; o.MaxAttempts = 3; });
        s.Configure<ListingImportOptions>(o => o.MaxListingsPerAccount = Cap);
    }));

    public async Task ReadyAsync()
    {
        var state = tenancy.State<MarketplacesReadyState>();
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
                (await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>()
                    .SaveAsync(tenant.Id, [new BemAqui.Platform.Application.Modules.ModuleReleaseChange("marketplaces", true), new BemAqui.Platform.Application.Modules.ModuleReleaseChange("partner_apps", true)], null, null))
                    .IsSuccess.Should().BeTrue();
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

    /// <summary>Conta nova com vendedor próprio e o roteiro vazio do canal para ele.</summary>
    public async Task<(Guid AccountId, string SellerId, ListingScript Script)> AccountAsync(Tenant tenant, Action<ChannelAccount>? change = null)
    {
        await ReadyAsync();
        var seller = "S" + Guid.NewGuid().ToString("N")[..12];
        var script = ListingTestConnector.Scripts.GetOrAdd(seller, _ => new ListingScript());
        var id = await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(Channel, seller, "Loja Teste", null, Clock.GetUtcNow()).Value;
            change?.Invoke(account);
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        return (id, seller, script);
    }

    public async Task<SyncEnqueueOutcome> EnqueueImportAsync(Tenant tenant, Guid accountId)
    {
        await using var scope = await ScopeAsync(tenant);
        var result = await scope.ServiceProvider.GetRequiredService<ISyncQueue>().EnqueueAsync(
            new SyncEnqueueRequest(accountId, ListingSyncKinds.Import, ListingSyncKinds.ImportKey, SyncRequestOrigin.Manual));
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    public async Task<RunSummary> RunAsync(Tenant tenant, Guid accountId)
    {
        await using var scope = await ScopeAsync(tenant);
        return await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(accountId);
    }

    /// <summary>Enfileira a importação e roda a fila da conta até não haver mais nada vencido.</summary>
    public async Task ImportAsync(Tenant tenant, Guid accountId)
    {
        await EnqueueImportAsync(tenant, accountId);
        await RunAsync(tenant, accountId);
    }

    public Task<List<Listing>> ListingsAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.Listings.AsNoTracking().Include(l => l.Variations).Where(l => l.AccountId == accountId).OrderBy(l => l.ExternalId).ToListAsync());

    public Task<List<SyncRequest>> RequestsAsync(Tenant tenant, Guid accountId) =>
        WithDbAsync(tenant, db => db.SyncRequests.AsNoTracking().Where(r => r.AccountId == accountId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync());

    /// <summary>Usuário do tenant no grupo Proprietário (todas as ações dos módulos liberados), com o cliente HTTP do host derivado.</summary>
    public async Task<(Guid UserId, HttpClient Client)> OwnerAsync(Tenant tenant)
    {
        await ReadyAsync();
        var host = tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "m" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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
        return (id, client);
    }

    public static ListingData Anuncio(
        string id, string seller, string title = "Mesa de jantar", decimal? price = 100m, decimal? quantity = 3m, string? link = null, IReadOnlyList<ListingVariationData>? variations = null, string? sku = null) =>
        new(id, seller, title, sku ?? "SKU-" + id, null, ListingStatus.Active, ListingFulfillment.Seller, false, price, quantity, link ?? "https://produto.canal.example.com/" + id, variations ?? []);
}
