using FluentAssertions;
using System.Net.Http.Headers;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Estado de preparo do host compartilhado da classe (um por fixture): os módulos liberados uma vez só.</summary>
public sealed class MarketplacesReadyState
{
    public SemaphoreSlim Gate { get; } = new(1, 1);

    public bool Done { get; set; }
}

/// <summary>
/// Apoio dos testes do módulo Canais de venda: um host derivado com os conectores de teste (<c>test</c>, no módulo <c>partner_apps</c>, e <c>testoff</c>, no
/// módulo <c>conecta</c>, que nenhum teste libera) e os tenants A e B com os módulos <c>marketplaces</c> e <c>partner_apps</c> liberados por exceção manual.
/// </summary>
internal sealed class MarketplacesHarness(TenancyFixture tenancy, string key, bool releaseModules)
{
    public const string TestChannel = "test";
    public const string OffChannel = "testoff";

    public WebApplicationFactory<Program> Factory => tenancy.Shared(key, b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton<IMarketplaceConnector>(new TestConnector(TestChannel, "partner_apps"));
        s.AddSingleton<IMarketplaceConnector>(new TestConnector(OffChannel, "conecta", "Canal de teste desligado"));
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

            if (releaseModules)
            {
                foreach (var tenant in new[] { tenancy.TenantA, tenancy.TenantB })
                {
                    await using var scope = Factory.Services.CreateAsyncScope();
                    (await scope.ServiceProvider.GetRequiredService<TenantModuleService>()
                        .SaveAsync(tenant.Id, [new ModuleReleaseChange("marketplaces", true), new ModuleReleaseChange("partner_apps", true)], null, null)).IsSuccess.Should().BeTrue();
                }

                Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            }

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

    /// <summary>Usuário do tenant no grupo Proprietário (todas as ações dos módulos liberados), com o cliente HTTP do host derivado.</summary>
    public async Task<(Guid UserId, HttpClient Client)> OwnerAsync(Tenant tenant)
    {
        var host = tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "m" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp));
        return (id, client);
    }
}
