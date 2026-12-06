using System.Collections.Concurrent;
using BemAqui.BuildingBlocks.Tenancy;
using FluentAssertions;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Relógio do teste: parado numa hora redonda mais 10 s (a janela de um minuto não vira no meio do teste) e avançado só pelo teste.</summary>
internal sealed class QueueClock : TimeProvider
{
    private DateTimeOffset _now;

    public QueueClock()
    {
        var real = DateTimeOffset.UtcNow;
        _now = new DateTimeOffset(real.Year, real.Month, real.Day, real.Hour, real.Minute, 0, TimeSpan.Zero).AddSeconds(10);
    }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Conector da fila: um canal por cenário, cada um com os seus limites (o canal isola o orçamento do aplicativo e a pausa). Só responde ao vendedor.</summary>
internal sealed class QueueConnector(string channel, int perAccount, int? perApp) : IMarketplaceConnector
{
    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste da fila";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.None;

    public ConnectorLimits Limits { get; } = new(perAccount, perApp, TimeSpan.FromHours(6), TimeSpan.FromSeconds(5), TimeSpan.FromDays(2), 50, "teste: valores montados");

    public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<SellerInfo>.Ok(new SellerInfo(call.Account.SellerId, "Loja", null)));

    // A fila não autoriza conta: os três membros da MKT-00b1 não são usados por este conector.
    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();

    public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

/// <summary>Uma chamada que o executor de teste viu: conta, tipo, chave, origem e os instantes (para provar ordem e sobreposição).</summary>
internal sealed record ProbeCall(Guid AccountId, string Kind, string Key, SyncRequestOrigin Origin, long Start, long End, int Sequence);

/// <summary>Observa o que chegou ao "canal" de teste e decide a resposta de cada chamada. Um por processo de teste (estático): a classe de testes roda um teste por vez.</summary>
internal static class Probe
{
    private static readonly ConcurrentDictionary<string, int> Active = new();
    private static int _sequence;

    public static ConcurrentQueue<ProbeCall> Calls { get; } = new();

    public static bool Overlapped { get; private set; }

    public static int DelayMs { get; set; }

    /// <summary>Resposta por chamada; nulo = concluída.</summary>
    public static Func<SyncContext, ConnectorError?>? Behavior { get; set; }

    public static void Reset()
    {
        Calls.Clear();
        Active.Clear();
        Overlapped = false;
        DelayMs = 0;
        Behavior = null;
        QueueTokens.Reset();
    }

    public static async Task<SyncExecution> RunAsync(SyncContext context)
    {
        var id = context.Call.Account.AccountId + "|" + context.Kind + "|" + context.Key;
        if (Active.AddOrUpdate(id, 1, (_, n) => n + 1) > 1)
        {
            Overlapped = true;
        }

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var sequence = Interlocked.Increment(ref _sequence);
        if (DelayMs > 0)
        {
            await Task.Delay(DelayMs);
        }

        var error = Behavior?.Invoke(context);
        Calls.Enqueue(new ProbeCall(context.Call.Account.AccountId, context.Kind, context.Key, context.Origin, start, System.Diagnostics.Stopwatch.GetTimestamp(), sequence));
        Active.AddOrUpdate(id, 0, (_, n) => n - 1);
        return error is null ? SyncExecution.Ok : SyncExecution.Fail(error);
    }
}

internal sealed class ProbeExecutor(string kind, SyncPriority priority) : ISyncExecutor
{
    public string Kind { get; } = kind;

    public SyncPriority Priority { get; } = priority;

    public IReadOnlyCollection<string> PayloadKeys { get; } = ["ref"];

    public IReadOnlyCollection<string> Subjects { get; } = [kind, "orders", "items"];

    public Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken) => Probe.RunAsync(context);
}

/// <summary>Porta de tokens de teste: entrega um autenticador de mentira, ou nenhum para as contas bloqueadas; a renovação responde o que o teste mandar.</summary>
internal sealed class QueueTokens : IChannelTokens
{
    public static ConcurrentDictionary<Guid, bool> Blocked { get; } = new();

    public static TokenRenewal Renewal { get; set; } = TokenRenewal.Renewed;

    public static int Renewals => _renewals;

    private static int _renewals;

    public static void Reset()
    {
        Blocked.Clear();
        Renewal = TokenRenewal.Renewed;
        _renewals = 0;
    }

    public Task<IChannelAuthenticator?> AuthenticatorAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IChannelAuthenticator?>(Blocked.ContainsKey(accountId) ? null : new FakeAuthenticator());

    public Task<TokenRenewal> RenewAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _renewals);
        return Task.FromResult(Renewal);
    }
}

/// <summary>Despachante de teste: guarda os jobs na ordem em que entrariam na fila <c>channels</c> (FIFO), para medir o rodízio sem servidor de jobs.</summary>
internal sealed class QueueDispatcher : IChannelQueueDispatcher
{
    public ConcurrentQueue<(Guid TenantId, Guid AccountId, DateTimeOffset ReservedUntil)> Jobs { get; } = new();

    public void Dispatch(Guid tenantId, Guid accountId, DateTimeOffset reservedUntil) => Jobs.Enqueue((tenantId, accountId, reservedUntil));
}

internal sealed class QueueDenied : IDeniedResourceMemory
{
    public static ConcurrentQueue<(Guid AccountId, string Key)> Remembered { get; } = new();

    public Task RememberAsync(Guid accountId, string kind, string key, CancellationToken cancellationToken = default)
    {
        Remembered.Enqueue((accountId, key));
        return Task.CompletedTask;
    }

    public Task<bool> IsDeniedAsync(Guid accountId, string kind, string key, CancellationToken cancellationToken = default) => Task.FromResult(false);
}

/// <summary>
/// Apoio da fila de chamadas (MKT-00d1): um host derivado com cinco executores de teste (um por prioridade), o conector de cada cenário (um canal por cenário),
/// relógio controlado, porta de tokens e despachante de teste, e opções pequenas (lote 4, bloco de cota 2, teto de aviso 3, três tentativas).
/// </summary>
internal sealed class QueueHarness(TenancyFixture tenancy)
{
    public const string Order = "test.order";
    public const string Stock = "test.stock";
    public const string Price = "test.price";
    public const string Import = "test.import";

    public const string Basic = "qbasic";
    public const string PerAccount = "qacct";
    public const string PerApp = "qapp";
    public const string Notices = "qnotice";
    public const string Pause = "qpause";
    public const string AppPause = "qapppause";
    public const string AppAuth = "qauth";
    public const string Fair = "qfair";
    public const string Dead = "qdead";
    public const string Errors = "qerr";
    public const string AppEscalation = "qesc";
    public const string Capped = "qcap";

    public const int BatchSize = 4;

    public QueueClock Clock { get; } = tenancy.State<QueueClockHolder>().Clock;

    public QueueDispatcher Dispatcher { get; } = tenancy.State<QueueDispatcherHolder>().Dispatcher;

    public sealed class QueueClockHolder
    {
        public QueueClock Clock { get; } = new();
    }

    public sealed class QueueDispatcherHolder
    {
        public QueueDispatcher Dispatcher { get; } = new();
    }

    public WebApplicationFactory<Program> Factory => tenancy.Shared(nameof(QueueHarness), b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(Basic, 1000, null));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(PerAccount, 3, null));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(PerApp, 1000, 5));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(Notices, 8, null));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(Pause, 1000, 1000));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(AppPause, 1000, 1000));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(AppAuth, 1000, 1000));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(Fair, 1000, null));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(Dead, 1000, null));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(Errors, 1000, null));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(AppEscalation, 1000, 1000));
        s.AddSingleton<IMarketplaceConnector>(new QueueConnector(Capped, 1000, null));
        s.AddScoped<ISyncExecutor>(_ => new ProbeExecutor(Order, SyncPriority.ChannelOrder));
        s.AddScoped<ISyncExecutor>(_ => new ProbeExecutor(Stock, SyncPriority.Stock));
        s.AddScoped<ISyncExecutor>(_ => new ProbeExecutor(Price, SyncPriority.Price));
        s.AddScoped<ISyncExecutor>(_ => new ProbeExecutor(Import, SyncPriority.Import));
        s.AddSingleton<TimeProvider>(Clock);
        s.AddScoped<IChannelTokens, QueueTokens>();
        s.AddScoped<IDeniedResourceMemory, QueueDenied>();
        s.AddSingleton<IChannelQueueDispatcher>(Dispatcher);
        s.Configure<ChannelQueueOptions>(o =>
        {
            o.BatchSize = BatchSize;
            o.QuotaBlock = 2;
            o.NoticePendingCeiling = 3;
            o.MaxAttempts = 3;
            o.MaxRunSeconds = 20;
            // Só há dois tenants de teste: a corroboração da recusa do aplicativo vale com os dois.
            o.AppUnauthorizedMinTenants = 2;
            o.PendingCeilingPerAccount = 12;
        });
    }));

    public async Task ReadyAsync()
    {
        // O host derivado é o desta classe: os módulos são liberados nele (o do MarketplacesHarness usa outra chave).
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

    public async Task<T> WithCatalogAsync<T>(Func<CatalogDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<CatalogDbContext>());
    }

    public async Task<Guid> AccountAsync(Tenant tenant, string channel, Action<ChannelAccount>? change = null)
    {
        await ReadyAsync();
        return await WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(channel, "S" + Guid.NewGuid().ToString("N")[..12], "Loja Teste", null, Clock.GetUtcNow()).Value;
            change?.Invoke(account);
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
    }

    public async Task<Result> EnqueueAsync(Tenant tenant, Guid accountId, string kind, string key, SyncRequestOrigin origin = SyncRequestOrigin.System, string? subject = null)
    {
        await using var scope = await ScopeAsync(tenant);
        var result = await scope.ServiceProvider.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(accountId, kind, key, origin, Subject: subject));
        return new Result(result.IsSuccess, result.IsSuccess ? result.Value : null, result.Error?.Code);
    }

    public async Task<RunSummary> RunAsync(Tenant tenant, Guid accountId)
    {
        await using var scope = await ScopeAsync(tenant);
        return await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(accountId);
    }

    public async Task<List<SyncRequest>> RequestsAsync(Tenant tenant, Guid accountId) =>
        await WithDbAsync(tenant, db => db.SyncRequests.AsNoTracking().Where(r => r.AccountId == accountId).OrderBy(r => r.CreatedAt).ThenBy(r => r.Key).ToListAsync());

    public sealed record Result(bool IsSuccess, SyncEnqueueOutcome? Outcome, string? ErrorCode);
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
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp));
        return (id, client);
    }

}

