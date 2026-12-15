using System.Collections.Concurrent;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Messaging;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Domain;
using Hangfire;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>Banco Central falso (REC-01d): variação mensal fixa por índice; índice "fora do ar" devolve nulo, como o provedor real em falha ou tempo esgotado.</summary>
public sealed class FakeIndexProvider : IIndexProvider
{
    private readonly ConcurrentDictionary<AdjustmentIndex, decimal> _monthly = new() { [AdjustmentIndex.Ipca] = 0.5m, [AdjustmentIndex.IgpM] = 0.4m };

    public ConcurrentDictionary<AdjustmentIndex, bool> Down { get; } = new();

    public int Calls => _calls;

    private int _calls;

    public Task<IReadOnlyList<IndexMonth>?> MonthlyAsync(AdjustmentIndex index, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        if (Down.GetValueOrDefault(index))
        {
            return Task.FromResult<IReadOnlyList<IndexMonth>?>(null);
        }

        var months = new List<IndexMonth>();
        for (var m = from; m <= to; m = m.AddMonths(1))
        {
            months.Add(new IndexMonth(m, _monthly[index]));
        }

        return Task.FromResult<IReadOnlyList<IndexMonth>?>(months);
    }
}

/// <summary>Relógio deslocado: roda o job da cobrança ou o do reajuste "no futuro", sem mexer no relógio do host (tokens e o resto seguem no agora).</summary>
public sealed class AdjustmentClock(TimeSpan offset) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + offset;
}

/// <summary>
/// REC-01d: dois tenants reais (Testcontainers) com o Commercial e o Finance de verdade (a cobrança lê o reajuste pelo <c>SubscriptionReader</c>), o Banco
/// Central falso e os jobs do Hangfire capturados.
/// </summary>
public sealed class SubscriptionAdjustmentFixture : IAsyncLifetime
{
    public const string HostA = "a.localhost";
    public const string HostB = "b.localhost";

    public TenancyFixture Tenancy { get; } = new();

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public CapturingJobClient Jobs { get; } = new();

    public FakeIndexProvider Bcb { get; } = new();

    public Tenant TenantA => Tenancy.TenantA;

    public Tenant TenantB => Tenancy.TenantB;

    public async ValueTask InitializeAsync()
    {
        await Tenancy.InitializeAsync();
        // Sem o cache de 60 s do painel de receita (REC-01f M2): cada teste semeia e lê na hora.
        Factory = Tenancy.Factory.WithWebHostBuilder(b => b.UseSetting("Commercial:RecurringRevenueCache:Seconds", "0").ConfigureTestServices(s =>
        {
            s.RemoveAll<IBackgroundJobClient>();
            s.AddSingleton<IBackgroundJobClient>(Jobs);
            s.RemoveAll<IIndexProvider>();
            s.AddSingleton<IIndexProvider>(Bcb);
        }));
        _ = Factory.Server;
    }

    public async ValueTask DisposeAsync()
    {
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        await Tenancy.DisposeAsync();
    }

    public async Task<AsyncServiceScope> ScopeAsync(Tenant tenant)
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    public async Task<T> QueryAsync<T>(Tenant tenant, Func<TenantDbContext, Task<T>> query)
    {
        await using var scope = await ScopeAsync(tenant);
        return await query(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    /// <summary>Um serviço do escopo do tenant; com <paramref name="clock"/>, montado com o relógio deslocado (os outros serviços seguem os do escopo).</summary>
    public async Task<T> RunAsync<TService, T>(Tenant tenant, Func<TService, Task<T>> run, TimeProvider? clock = null)
        where TService : notnull
    {
        await using var scope = await ScopeAsync(tenant);
        var service = clock is null ? scope.ServiceProvider.GetRequiredService<TService>() : ActivatorUtilities.CreateInstance<TService>(scope.ServiceProvider, clock);
        return await run(service);
    }

    /// <summary>Usuário com um grupo próprio (ou o Proprietário) e, se pedido, a prova recente do 2FA no token.</summary>
    public async Task<(Guid Id, HttpClient Client)> ActorAsync(Tenant tenant, bool owner, bool recentTwoFactor, params string[] grants)
    {
        var host = tenant.Id == TenantA.Id ? HostA : HostB;
        var (id, stamp) = await Tenancy.SeedUserAsync(tenant, "r" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Identity.Application.IIdentityDb>();
            Guid groupId;
            if (owner)
            {
                groupId = await db.Groups.Where(g => g.SeedKey == BemAqui.Identity.Domain.Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var group = new BemAqui.Identity.Domain.Group { Name = "Reajuste " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(group);
                foreach (var module in grants.Select(g => g.Split('.')[0]).Distinct(StringComparer.Ordinal))
                {
                    db.GroupModules.Add(new BemAqui.Identity.Domain.GroupModule { GroupId = group.Id, ModuleCode = module, Enabled = true });
                }

                db.GroupPermissions.AddRange(grants.Select(g => new BemAqui.Identity.Domain.GroupGrant { GroupId = group.Id, ModuleCode = g.Split('.')[0], Action = g.Split('.')[1] }));
                groupId = group.Id;
            }

            db.UserGroups.Add(new BemAqui.Identity.Domain.UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
            TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp, otpAt: recentTwoFactor ? DateTimeOffset.UtcNow : null));
        return (id, client);
    }
}
