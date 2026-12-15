using BemAqui.BuildingBlocks.Tenancy;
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

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// REC-01c: dois tenants reais (Testcontainers) com o Commercial e o Finance de verdade (o job lê a assinatura pelo <c>SubscriptionReader</c> real) e os
/// jobs do Hangfire capturados (o boleto não sai: a cobrança automática fica desligada nos testes).
/// </summary>
public sealed class SubscriptionMigrationFixture : IAsyncLifetime
{
    public const string HostA = "a.localhost";
    public const string HostB = "b.localhost";

    public TenancyFixture Tenancy { get; } = new();

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public CapturingJobClient Jobs { get; } = new();

    public Tenant TenantA => Tenancy.TenantA;

    public Tenant TenantB => Tenancy.TenantB;

    public async ValueTask InitializeAsync()
    {
        await Tenancy.InitializeAsync();
        Factory = Tenancy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IBackgroundJobClient>();
            s.AddSingleton<IBackgroundJobClient>(Jobs);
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

    public async Task<T> RunAsync<TService, T>(Tenant tenant, Func<TService, Task<T>> run)
        where TService : notnull
    {
        await using var scope = await ScopeAsync(tenant);
        return await run(scope.ServiceProvider.GetRequiredService<TService>());
    }

    /// <summary>Usuário com um grupo próprio (ou o Proprietário) e, se pedido, a prova recente do 2FA no token.</summary>
    public async Task<(Guid Id, HttpClient Client)> ActorAsync(Tenant tenant, bool owner, bool recentTwoFactor, params string[] grants)
    {
        var host = tenant.Id == TenantA.Id ? HostA : HostB;
        var (id, stamp) = await Tenancy.SeedUserAsync(tenant, "m" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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
                var group = new BemAqui.Identity.Domain.Group { Name = "Migração " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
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
