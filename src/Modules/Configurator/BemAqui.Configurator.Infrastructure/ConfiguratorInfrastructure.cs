using BemAqui.Configurator.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Configurator.Infrastructure;

public static class ConfiguratorInfrastructure
{
    /// <summary>
    /// Serviços do módulo: a porta de concorrência do cálculo (um semáforo por tenant e um global, de vida do processo), o executor com prazo
    /// e as portas do motor sobre o Estoque. Sem tabela, sem migration e sem seeder nesta história (CFG-01b).
    /// </summary>
    public static IServiceCollection AddConfiguratorInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<ConfiguratorCalculationOptions>().Bind(configuration.GetSection(ConfiguratorCalculationOptions.Section));
        services.TryAddSingleton<ConfiguratorCalculationGate>();
        services.TryAddScoped<ConfiguratorCalculator>();
        services.TryAddScoped<ConfiguratorInventoryPorts>();
        return services;
    }
}
