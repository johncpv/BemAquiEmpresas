using BemAqui.BuildingBlocks.Modules;
using BemAqui.Configurator.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Configurator.Endpoints;

/// <summary>
/// Módulo <c>configurator</c> (ADR 0059): fora de todos os perfis e de todos os planos, liberado só por exceção manual. Por ora só tem a
/// descrição estática dos tipos de regra pronta (CFG-01c); o cadastro e as telas chegam na CFG-01b.
/// </summary>
public sealed class ConfiguratorModule : IModule
{
    public string Code => "configurator";

    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddConfiguratorInfrastructure(configuration);

    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapConfiguratorEndpoints();
}
