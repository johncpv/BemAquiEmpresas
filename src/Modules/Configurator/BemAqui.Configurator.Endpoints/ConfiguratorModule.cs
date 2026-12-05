using System.Reflection;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.Configurator.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Configurator.Endpoints;

/// <summary>
/// Módulo <c>configurator</c> (ADR 0059): fora de todos os perfis e de todos os planos, liberado só por exceção manual. Tem o cadastro com revisão e liberação
/// (CFG-01b), as perguntas e os dados técnicos, e a descrição estática dos tipos de regra pronta (CFG-01c).
/// </summary>
public sealed class ConfiguratorModule : IModule
{
    public string Code => "configurator";

    public Assembly? PersistenceAssembly => typeof(ConfiguratorInfrastructure).Assembly;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddConfiguratorInfrastructure(configuration);
        services.Configure<RateLimiterOptions>(o =>
        {
            o.AddPolicy<string, ConfiguratorSavePolicy>(ConfiguratorSavePolicy.Name);
            o.AddPolicy<string, ConfiguratorLookupPolicy>(ConfiguratorLookupPolicy.Name);
            o.AddPolicy<string, ConfiguratorAnalyzePolicy>(ConfiguratorAnalyzePolicy.Name);
            o.AddPolicy<string, ConfiguratorSimulatePolicy>(ConfiguratorSimulatePolicy.Name);
            o.AddPolicy<string, ConfiguratorImportPolicy>(ConfiguratorImportPolicy.Name);
            o.AddPolicy<string, ConfiguratorExportPolicy>(ConfiguratorExportPolicy.Name);
            o.AddPolicy<string, ConfiguratorCalculatePolicy>(ConfiguratorCalculatePolicy.Name);
        });
        services.AddTransient<IStartupFilter, ConfiguratorBodyLimitStartupFilter>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapConfiguratorEndpoints();
}
