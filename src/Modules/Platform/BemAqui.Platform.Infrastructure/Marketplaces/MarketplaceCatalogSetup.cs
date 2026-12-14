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
        // MKT-06b (R-07): o cache de categorias dos canais. Leitura para as empresas; a escrita só para o job de plataforma (teste de arquitetura).
        services.TryAddScoped<BemAqui.Platform.Contracts.IChannelCategoryCatalog, ChannelCategoryCatalog>();
        services.TryAddScoped<BemAqui.Platform.Contracts.IChannelCategoryCacheWriter, ChannelCategoryCacheWriter>();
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
        // MKT-00c3: origens confiáveis dos avisos por canal (lista no catálogo, leitura em memória, tela da plataforma e o "Sincronizar").
        services.TryAddSingleton<MarketplaceNoticeSourceCache>();
        services.TryAddSingleton<MarketplaceNoticeSourcePolicy>();
        services.TryAddSingleton<NoticeSourceSyncGuard>();
        services.TryAddScoped<NoticeSourceAdminService>();
        // MKT-000b1: "Criar usuário de teste" (state e cookie de início da autorização do dono do aplicativo; a lista e a auditoria no catálogo).
        services.TryAddSingleton<MarketplaceOwnerStateCodec>();
        services.TryAddScoped<MarketplaceTestUserService>();
        services.TryAddScoped<INoticeSourceFetcher, HttpNoticeSourceFetcher>();
        services.AddHttpClient(HttpNoticeSourceFetcher.HttpClientName, c =>
            {
                c.Timeout = TimeSpan.FromSeconds(10);
                c.DefaultRequestHeaders.UserAgent.ParseAdd("BemAqui-Empresas/1");
            })
            .ConfigurePrimaryHttpMessageHandler(() => BemAqui.BuildingBlocks.Webhooks.OutboundUrlGuard.CreateHandler(allowPrivate: false))
            .RedactLoggedHeaders(_ => true);
    }
}
