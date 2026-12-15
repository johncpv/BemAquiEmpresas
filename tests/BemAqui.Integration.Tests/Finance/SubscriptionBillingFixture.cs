using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Infrastructure.Inter;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Messaging;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Hangfire;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>Assinaturas ativas por tenant, no lugar do Commercial (o Finance só conhece o <see cref="ISubscriptionReader"/>).</summary>
public sealed class FakeSubscriptions
{
    private readonly ConcurrentDictionary<Guid, ConcurrentBag<BillableSubscription>> _byTenant = new();

    public BillableSubscription Add(Guid tenantId, Guid partyId, DateOnly startedOn, decimal monthly = 450m, int dueDay = 10, int freeMonths = 0, bool prorated = false, string plan = "Suporte mensal")
    {
        var subscription = new BillableSubscription(Guid.CreateVersion7(), Guid.CreateVersion7(), partyId, plan, monthly, dueDay, startedOn, freeMonths, prorated);
        _byTenant.GetOrAdd(tenantId, _ => []).Add(subscription);
        return subscription;
    }

    /// <summary>Assinatura montada pelo teste (por exemplo, o mesmo id com condições diferentes, como dois jobs que leram versões diferentes).</summary>
    public void Add(Guid tenantId, BillableSubscription subscription) => _byTenant.GetOrAdd(tenantId, _ => []).Add(subscription);

    public IReadOnlyList<BillableSubscription> For(Guid tenantId) => _byTenant.TryGetValue(tenantId, out var list) ? list.ToList() : [];
}

internal sealed class FakeSubscriptionReader(FakeSubscriptions store, TenantContextHolder tenant) : ISubscriptionReader
{
    public Task<IReadOnlyList<BillableSubscription>> ListDueAsync(DateOnly until, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<BillableSubscription>>(store.For(tenant.Tenant!.Id).Where(s => s.StartedOn <= until).ToList());

    public Task<BillableSubscription?> FindActiveAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult(store.For(tenant.Tenant!.Id).FirstOrDefault(s => s.Id == id));

    /// <summary>REC-01e: a releitura do job dentro da trava devolve a mesma assinatura falsa.</summary>
    public Task<BillableSubscription?> FindBillableAsync(Guid id, CancellationToken cancellationToken = default) => FindActiveAsync(id, cancellationToken);
}

/// <summary>
/// REC-01b: dois tenants reais (Testcontainers), o Host com o fake do Inter, as assinaturas falsas por tenant e os jobs do Hangfire capturados. O outbox
/// roda de verdade (o consumidor do <c>SubscriptionInvoiceIssued</c> pede o boleto); o teste executa o job do boleto à mão.
/// </summary>
public sealed class SubscriptionBillingFixture : IAsyncLifetime
{
    public const string HostA = "a.localhost";
    public const string HostB = "b.localhost";

    public TenancyFixture Tenancy { get; } = new();

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public FakeInter Inter { get; } = new();

    public CapturingJobClient Jobs { get; } = new();

    public FakeSubscriptions Subscriptions { get; } = new();

    public Tenant TenantA => Tenancy.TenantA;

    public Tenant TenantB => Tenancy.TenantB;

    public async ValueTask InitializeAsync()
    {
        await Tenancy.InitializeAsync();
        Factory = Tenancy.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Inter:HandlerDisposeDelay", "00:00:00");
            b.UseSetting("Inter:BillingPollDelay", "00:00:00");
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<IInterHandlerFactory>();
                s.AddSingleton<IInterHandlerFactory>(Inter);
                s.RemoveAll<IBackgroundJobClient>();
                s.AddSingleton<IBackgroundJobClient>(Jobs);
                s.AddSingleton(Subscriptions);
                s.RemoveAll<ISubscriptionReader>();
                s.AddScoped<ISubscriptionReader, FakeSubscriptionReader>();
            });
        });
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

    public async Task<T> RunAsync<TService, T>(Tenant tenant, Func<TService, Task<T>> run)
        where TService : notnull
    {
        await using var scope = await ScopeAsync(tenant);
        return await run(scope.ServiceProvider.GetRequiredService<TService>());
    }

    /// <summary>Espera o outbox (consumidores reais) chegar ao estado esperado.</summary>
    public static async Task WaitAsync(Func<Task<bool>> condition, string because)
    {
        var until = DateTime.UtcNow.AddSeconds(45);
        while (!await condition())
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException(because);
            }

            await Task.Delay(200);
        }
    }

    public async Task<(Guid Id, HttpClient Client)> ActorAsync(Tenant tenant, bool owner, params string[] grants)
    {
        var host = tenant.Id == TenantA.Id ? HostA : HostB;
        var (id, stamp) = await Tenancy.SeedUserAsync(tenant, "s" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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
                var group = new BemAqui.Identity.Domain.Group { Name = "Assinatura " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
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
            TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp, otpAt: owner ? DateTimeOffset.UtcNow : null));
        return (id, client);
    }

    private readonly ConcurrentDictionary<Guid, Guid> _accounts = new();

    /// <summary>Conta 077 com a integração Inter (Sandbox) salva e testada no tenant (uma por tenant).</summary>
    public async Task<Guid> IntegrationAsync(Tenant tenant, HttpClient owner)
    {
        if (_accounts.TryGetValue(tenant.Id, out var ready))
        {
            return ready;
        }

        var account = await BankIntegrationFixture.BankAccountAsync(owner);
        var clientId = "sub-" + Guid.NewGuid().ToString("N")[..12];
        Inter.Account(clientId).ClientSecret = "segredo-assinatura";
        var saved = await owner.PutAsync($"{BankIntegrationFixture.Base}/{account}", BankIntegrationFixture.Form(clientId, "segredo-assinatura", TestInterCertificate.Create()));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        _accounts[tenant.Id] = account;
        return account;
    }

    public async Task SetModuleAsync(Tenant tenant, string module, bool released)
    {
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().TenantModules.Where(m => m.TenantId == tenant.Id && m.ModuleCode == module)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Enabled, released));
        }

        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    public static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body) => client.PostAsJsonAsync(url, body);
}
