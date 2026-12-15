using System.Reflection;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.Marketplaces.Infrastructure;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>
/// Módulo <c>marketplaces</c> ("Canais de venda", ADR 0060 §1): fora de todos os perfis e de todos os planos, liberado só por exceção manual (ADR 0046). Nesta
/// história (MKT-00a) tem as contas do canal e o contrato do conector; o primeiro conector de canal chega na MKT-01a.
/// </summary>
public sealed class MarketplacesModule : IModule
{
    public string Code => "marketplaces";

    public Assembly? PersistenceAssembly => typeof(MarketplacesInfrastructure).Assembly;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BemAqui.Marketplaces.Application.Authorization.MarketplacesOptions>()
            .Bind(configuration.GetSection(BemAqui.Marketplaces.Application.Authorization.MarketplacesOptions.Section)).ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<BemAqui.Marketplaces.Application.Authorization.MarketplacesOptions>,
            BemAqui.Marketplaces.Application.Authorization.MarketplacesOptionsValidator>();
        services.AddMarketplacesInfrastructure(configuration);
        services.Configure<RateLimiterOptions>(o => o.AddPolicy<string, MarketplacesRetryPolicy>(MarketplacesRetryPolicy.Name));
        services.Configure<RateLimiterOptions>(o => o.AddPolicy<string, MarketplacesImportPolicy>(MarketplacesImportPolicy.Name));
        services.Configure<RateLimiterOptions>(o => o.AddPolicy<string, MarketplacesSheetPolicy>(MarketplacesSheetPolicy.Name));
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapMarketplacesEndpoints();
}
