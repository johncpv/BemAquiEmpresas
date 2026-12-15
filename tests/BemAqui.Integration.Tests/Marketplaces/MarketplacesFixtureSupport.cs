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
internal sealed class MarketplacesHarness(TenancyFixture tenancy, string key, bool releaseModules, Action<IWebHostBuilder>? configure = null)
{
    public const string TestChannel = "test";
    public const string OffChannel = "testoff";

    /// <summary>Canal de teste cujo conector não declara PKCE (MKT-00b1 CA 10), no mesmo módulo do <c>test</c>.</summary>
    public const string NoPkceChannel = "testnopkce";

    /// <summary>Segredo do aplicativo do canal de teste (canário: nunca pode aparecer fora do corpo da troca do código).</summary>
    public const string AppSecretCanary = "SEGREDO-APP-CANARIO-91f3";

    /// <summary>Os conectores e o log em memória do host da classe (um por fixture).</summary>
    public MarketplacesHostState Host => tenancy.State<MarketplacesHostState>();

    public TestConnector Connector => Host.Connectors[TestChannel];

    public WebApplicationFactory<Program> Factory => tenancy.Shared(key, b =>
    {
        b.ConfigureTestServices(s =>
        {
            var host = tenancy.State<MarketplacesHostState>();
            foreach (var connector in host.Connectors.Values)
            {
                s.AddSingleton<IMarketplaceConnector>(connector);
            }

            s.AddSingleton<Serilog.Core.ILogEventSink>(host.Logs);
        });
        // MKT-00c1: a classe pode ligar configuração própria (o roteador da volta, por exemplo).
        configure?.Invoke(b);
    });

    /// <summary>Cadastra (ou atualiza) o aplicativo do canal no catálogo, com o segredo canário cifrado como a plataforma cifra.</summary>
    public async Task AppAsync(string channel, MarketplaceAppStatus status, string? pkceException = null)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>();
        var app = await db.MarketplaceApps.FirstOrDefaultAsync(a => a.Channel == channel);
        if (app is null)
        {
            app = new MarketplaceApp { Channel = channel, CreatedAt = DateTimeOffset.UtcNow };
            db.MarketplaceApps.Add(app);
        }

        app.ClientId = "cliente-" + channel;
        app.RedirectUri = "https://integracoes.bemaquiapp.com.br/oauth/" + channel + "/callback";
        app.Status = status;
        app.PkceExceptionReason = pkceException;
        app.CredentialsCipher = scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Security.ISecretProtector>()
            .Protect(BemAqui.BuildingBlocks.Security.SecretScope.Platform, BemAqui.BuildingBlocks.Security.SecretKind.MarketplaceAppCredentials, app.Id, new BemAqui.SharedKernel.Secret(AppSecretCanary));
        app.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }

    /// <summary>Muda o aplicativo do canal de teste no catálogo; com <paramref name="newSecret"/>, cifra o segredo atual como a plataforma cifra (MKT-00b2).</summary>
    public async Task WithCatalogAppAsync(Action<MarketplaceApp> change, string? newSecret = null)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>();
        var app = await db.MarketplaceApps.SingleAsync(a => a.Channel == TestChannel);
        change(app);
        if (newSecret is not null)
        {
            app.CredentialsCipher = scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Security.ISecretProtector>()
                .Protect(BemAqui.BuildingBlocks.Security.SecretScope.Platform, BemAqui.BuildingBlocks.Security.SecretKind.MarketplaceAppCredentials, app.Id, new BemAqui.SharedKernel.Secret(newSecret));
        }

        await db.SaveChangesAsync();
    }

    public async Task<T> WithCatalogAsync<T>(Func<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext, Task<T>> action)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>());
    }

    /// <summary>Tudo o que o log da aplicação gravou, renderizado (para o canário).</summary>
    public string RenderedLogs()
    {
        lock (Host.Logs.Events)
        {
            return string.Join('\n', Host.Logs.Events.Select(e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture) + " "
                + string.Join(';', e.Properties.Select(p => p.Key + "=" + p.Value)) + " " + e.Exception));
        }
    }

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

    /// <summary>O host da empresa sob o domínio da plataforma (onde a conexão começa e termina, S-5).</summary>
    public static string PlatformHostOf(Tenant tenant) => tenant.Key + ".bemaquiapp.com.br";

    /// <summary>Dá à empresa de teste um host sob o domínio da plataforma (a conexão recusa empresa sem ele, achado M-4). Idempotente.</summary>
    public async Task EnsurePlatformHostAsync(Tenant tenant)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>();
        var host = PlatformHostOf(tenant);
        if (await db.TenantDomains.AnyAsync(d => d.Host == host))
        {
            return;
        }

        db.TenantDomains.Add(new TenantDomain { TenantId = tenant.Id, Host = host, IsPrimary = false });
        await db.SaveChangesAsync();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    /// <summary>Libera os módulos de canais de venda na empresa (exceção manual).</summary>
    public async Task ReleaseModulesAsync(Tenant tenant)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>()
            .SaveAsync(tenant.Id, [new ModuleReleaseChange("marketplaces", true), new ModuleReleaseChange("partner_apps", true)], null, null)).IsSuccess.Should().BeTrue();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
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
    public async Task<(Guid UserId, HttpClient Client)> OwnerAsync(Tenant tenant, bool recentTwoFactor = false, bool owner = true, string? host = null, bool platformHost = true)
    {
        if (platformHost)
        {
            await EnsurePlatformHostAsync(tenant);
        }

        host ??= platformHost ? PlatformHostOf(tenant) : tenant.Domains.First().Host;
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "m" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(tenant))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            if (owner)
            {
                db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
                await db.SaveChangesAsync();
            }

            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp, otpAt: recentTwoFactor ? DateTimeOffset.UtcNow : null));
        return (id, client);
    }
}

/// <summary>Conectores de teste e log em memória do host da classe (MKT-00b1): o teste confere o que o conector viu e que o canário não foi ao log.</summary>
public sealed class MarketplacesHostState
{
    internal IReadOnlyDictionary<string, TestConnector> Connectors { get; } = new Dictionary<string, TestConnector>(StringComparer.Ordinal)
    {
        [MarketplacesHarness.TestChannel] = new(MarketplacesHarness.TestChannel, "partner_apps"),
        [MarketplacesHarness.OffChannel] = new(MarketplacesHarness.OffChannel, "conecta", "Canal de teste desligado"),
        [MarketplacesHarness.NoPkceChannel] = new(MarketplacesHarness.NoPkceChannel, "partner_apps", "Canal de teste sem PKCE", pkce: false),
    };

    public BemAqui.Integration.Tests.Observability.MemorySink Logs { get; } = new();
}
