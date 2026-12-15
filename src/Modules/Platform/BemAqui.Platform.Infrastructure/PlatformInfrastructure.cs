using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.Platform.Application.Auth;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Alerts;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.Platform.Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Platform.Infrastructure;

public static class PlatformInfrastructure
{
    /// <summary>Catálogo (banco <c>catalog</c>), resolução de tenant com cache e invalidação por LISTEN/NOTIFY.</summary>
    public static IServiceCollection AddPlatformInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var catalog = configuration.GetConnectionString("Catalog")
            ?? throw new InvalidOperationException("ConnectionStrings:Catalog não configurada.");

        services.AddDbContext<CatalogDbContext>((sp, o) =>
            CatalogOptions.Configure((DbContextOptionsBuilder<CatalogDbContext>)o, catalog)
                .AddInterceptors(sp.GetRequiredService<BuildingBlocks.Persistence.Auditing.AuditSaveChangesInterceptor>()));
        services.AddBemAquiPersistenceCore();

        services.TryAddSingleton<CatalogTenantResolver>();
        services.TryAddSingleton<ITenantResolver>(sp => sp.GetRequiredService<CatalogTenantResolver>());
        services.TryAddSingleton<ITenantDirectory>(sp => sp.GetRequiredService<CatalogTenantResolver>());
        services.TryAddScoped<TenantContextHolder>();
        services.TryAddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContextHolder>());
        services.TryAddSingleton<ITenantScopeFactory, TenantScopeFactory>();
        // FND-16 CA 2: o tenantKey opaco dos webhooks, só para a rota /webhooks/*.
        services.TryAddSingleton<BemAqui.BuildingBlocks.Webhooks.IWebhookTenantKeys, CatalogWebhookTenantKeys>();

        services.TryAddScoped<IProvisioningCatalog, EfProvisioningCatalog>();
        services.TryAddSingleton<ITenantDatabaseAdmin, PostgresTenantDatabaseAdmin>();
        services.TryAddScoped<ProvisioningService>();
        services.TryAddScoped<BemAqui.Platform.Contracts.ITenantProfile, Catalog.CatalogTenantProfile>();
        services.TryAddScoped<BemAqui.Platform.Application.Modules.ITenantModulesDb>(sp => sp.GetRequiredService<CatalogDbContext>());
        services.TryAddScoped<BemAqui.Platform.Application.Modules.TenantModuleService>();
        // PERF-04: os pacotes de dados iniciais do perfil rodam com os seeders (provisionamento e migrate) e ao adicionar perfil na aba Perfis.
        services.TryAddScoped<ProfileSeedRunner>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, ProfileSeedRunner>(sp => sp.GetRequiredService<ProfileSeedRunner>()));
        services.TryAddScoped<BemAqui.Platform.Application.Modules.TenantProfileSeeding>();
        services.TryAddScoped<BemAqui.Platform.Application.Tenants.IPlatformTenantsDb>(sp => sp.GetRequiredService<CatalogDbContext>());
        services.TryAddScoped<BemAqui.Platform.Application.Tenants.TenantAdminService>();
        // LIB-01 (ADR 0064): pedido de liberação da cobrança real e da emissão fiscal, no tenant e no painel.
        services.TryAddScoped<BemAqui.Platform.Application.Releases.IProductionReleasesDb>(sp => sp.GetRequiredService<CatalogDbContext>());
        services.TryAddScoped<BemAqui.Platform.Application.Releases.ProductionReleaseRequests>();
        services.TryAddScoped<BemAqui.Platform.Application.Releases.ProductionReleaseAdmin>();
        // ITG-02: a liberação para a Central de integrações (Financeiro e Fiscal leem pelo contrato) e o item "Integrações paradas" da pauta.
        services.TryAddScoped<BemAqui.BuildingBlocks.Integration.Overview.IProductionReleaseSnapshots, BemAqui.Platform.Application.Releases.ProductionReleaseSnapshots>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, BemAqui.Platform.Application.Releases.IntegrationsAgendaSource>());
        services.TryAddTransient<Provisioning.ProvisionTenantJob>();

        // Login do super admin (FND-13).
        services.Configure<PlatformAuthOptions>(configuration.GetSection(PlatformAuthOptions.Section));
        services.TryAddScoped<IPlatformAuthDb>(sp => sp.GetRequiredService<CatalogDbContext>());
        services.TryAddSingleton<Microsoft.AspNetCore.Identity.IPasswordHasher<PlatformAdmin>, Microsoft.AspNetCore.Identity.PasswordHasher<PlatformAdmin>>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<PlatformAuthService>();

        services.Configure<AlertOptions>(configuration.GetSection(AlertOptions.Section));
        services.AddSingleton<IAlertSink, CatalogAlertSink>(); // substitui o LogOnlyAlertSink padrão
        services.TryAddSingleton<IntegrationHealthTracker>();

        services.AddHostedService<CatalogMigrationService>();
        services.AddHostedService<CatalogChangeListener>();
        // INT-05: registro deste ambiente no Conecta (depois da migração do catálogo).
        Conecta.ConectaRegistrationSetup.AddConectaRegistration(services, configuration);
        // INT-06a-2: foto dos aplicativos parceiros do catálogo (recarga por NOTIFY e a cada 30 s).
        PartnerApps.PartnerAppSetup.AddPartnerApps(services, configuration);
        // MKT-00b1: aplicativo do canal de venda e índice de vendedores.
        Marketplaces.MarketplaceCatalogSetup.AddMarketplaceCatalog(services, configuration);
        // INT-12a: ambiente de teste (desligado por padrão; só o SaaS liga).
        services.Configure<BemAqui.BuildingBlocks.Sandbox.SandboxOptions>(configuration.GetSection(BemAqui.BuildingBlocks.Sandbox.SandboxOptions.Section));
        services.TryAddSingleton<BemAqui.BuildingBlocks.Sandbox.ISandboxDirectory, Sandbox.CatalogSandboxDirectory>();
        services.AddHostedService<Sandbox.SandboxStartupCheck>();
        // DEMO-02: ambientes de demonstração (desligados por padrão; só o SaaS liga).
        services.Configure<BemAqui.BuildingBlocks.Demo.DemoOptions>(configuration.GetSection(BemAqui.BuildingBlocks.Demo.DemoOptions.Section));
        services.AddHostedService<Demo.DemoStartupCheck>();
        services.TryAddScoped<BemAqui.Platform.Application.Demo.IDemoCatalog, Demo.EfDemoCatalog>(); // DEMO-03: motor de demonstração
        services.TryAddSingleton<BemAqui.Platform.Application.Demo.IDemoDatabaseAdmin, Demo.PostgresDemoDatabaseAdmin>();
        services.TryAddSingleton<BemAqui.Platform.Application.Demo.IDemoBranchLock, Demo.PostgresDemoBranchLock>();
        return services;
    }
}
