using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Platform.Infrastructure.Marketplaces;

/// <summary>Catálogo de canais de venda (MKT-00b1): aplicativo do canal, índice de vendedores e o painel da plataforma.</summary>
internal static class MarketplaceCatalogSetup
{
    public static void AddMarketplaceCatalog(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<MarketplacePlatformOptions>(configuration.GetSection(MarketplacePlatformOptions.Section));
        services.TryAddScoped<IMarketplaceCatalogDb>(sp => sp.GetRequiredService<CatalogDbContext>());
        services.TryAddScoped<BemAqui.Platform.Contracts.IMarketplaceDirectory, MarketplaceDirectory>();
        services.TryAddScoped<BemAqui.Platform.Contracts.IMarketplaceAppCredentials, MarketplaceAppCredentialReader>();
        services.TryAddScoped<MarketplaceAppAdminService>();
        services.TryAddTransient<MarketplaceSellerReleasedJob>();
        // MKT-00b2: saída da empresa (varredura diária da plataforma e o job por conta, com o tenantId).
        services.TryAddScoped<MarketplaceExitService>();
        services.TryAddTransient<MarketplaceExitSweepJob>();
        services.TryAddTransient<MarketplaceSellerExitJob>();
        // MKT-00c2: avisos dos canais — monitor de descartes, entrega da caixa de entrada às empresas e expurgo diário.
        services.TryAddSingleton<MarketplaceNoticeMonitor>();
        services.TryAddScoped<MarketplaceNoticeDelivery>();
        services.TryAddTransient<MarketplaceNoticeDeliveryJob>();
        services.TryAddTransient<MarketplaceNoticePurgeJob>();
    }
}
