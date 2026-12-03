using BemAqui.BuildingBlocks.Modules;
using BemAqui.Configurator.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Configurator.Endpoints;

/// <summary>
/// Módulo <c>configurator</c> (ADR 0059): fora de todos os perfis e de todos os planos, liberado só por exceção manual. Nesta história não
/// tem rota nem tabela; as telas e o cadastro chegam na CFG-01b.
/// </summary>
public sealed class ConfiguratorModule : IModule
{
    public string Code => "configurator";

    public void AddServices(IServiceCollection services, IConfiguration configuration) => services.AddConfiguratorInfrastructure(configuration);

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // Sem endpoint até a CFG-01b.
    }
}
