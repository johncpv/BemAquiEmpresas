using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Configurator.Infrastructure;

public static class ConfiguratorInfrastructure
{
    /// <summary>
    /// Serviços do módulo: a porta de concorrência do cálculo (um semáforo por tenant e um global, de vida do processo), o executor com prazo, as portas do
    /// motor sobre o Estoque (CFG-01a) e, na CFG-01b, o cadastro, as revisões, o cache das definições compiladas e a auditoria das entidades.
    /// </summary>
    public static IServiceCollection AddConfiguratorInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<ConfiguratorCalculationOptions>().Bind(configuration.GetSection(ConfiguratorCalculationOptions.Section));
        services.AddOptions<ConfiguratorCacheOptions>().Bind(configuration.GetSection(ConfiguratorCacheOptions.Section));
        services.AddOptions<ConfiguratorSaveOptions>().Bind(configuration.GetSection(ConfiguratorSaveOptions.Section));
        services.AddOptions<ConfiguratorSimulateOptions>().Bind(configuration.GetSection(ConfiguratorSimulateOptions.Section));
        services.AddOptions<ConfiguratorImportOptions>().Bind(configuration.GetSection(ConfiguratorImportOptions.Section));
        services.AddOptions<ConfiguratorExportOptions>().Bind(configuration.GetSection(ConfiguratorExportOptions.Section));
        services.AddOptions<ConfiguratorAnalyzeOptions>().Bind(configuration.GetSection(ConfiguratorAnalyzeOptions.Section));
        services.TryAddScoped<ConfiguratorAnalysisService>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ConfiguratorCalculationGate>();
        services.TryAddSingleton<ConfiguratorImportGate>();
        services.TryAddSingleton<ConfiguratorDefinitionCache>();
        services.TryAddScoped<ConfiguratorCalculator>();
        services.TryAddScoped<ConfiguratorInventoryPorts>();
        services.TryAddScoped<ConfiguratorService>();
        services.TryAddScoped<ConfiguratorRevisionService>();
        services.TryAddScoped<ConfiguratorSimulationService>();
        services.TryAddScoped<ConfiguratorTestCaseRunner>();
        services.TryAddScoped<ConfiguratorTestCaseService>();
        services.TryAddScoped<ConfiguratorEngineCheckService>();
        services.TryAddScoped<ConfiguratorDefinitionLoader>();
        services.AddOptions<ConfiguratorCalculateOptions>().Bind(configuration.GetSection(ConfiguratorCalculateOptions.Section));
        services.TryAddScoped<ConfigurationNotifier>();
        services.TryAddScoped<ConfigurationService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, ConfiguratorAgendaSource>());
        services.TryAddScoped<ProductConfigurationsContract>();
        services.TryAddScoped<IProductConfigurations>(sp => sp.GetRequiredService<ProductConfigurationsContract>());
        // M6: a exportação do titular leva a cópia do registro profissional dos memoriais que ele validou.
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider, ConfiguratorPersonalDataProvider>());

        // A revisão é auditada por resumo (ela guarda os hashes e o resumo, não o documento); a tabela técnica não é auditada por entidade.
        services.AddAuditableEntity<ProductConfigurator>("configurator");
        services.AddAuditableEntity<ConfiguratorRevision>("configurator");
        // CFG-03a: o cabeçalho do memorial é auditado; a linha só entra (como evento) no ajuste e na validação (A-5).
        services.AddAuditableEntity<Configuration>("configurator");
        // CFG-06: roteiro da OS pelo memorial validado (só leitura, para a Produção).
        services.TryAddScoped<IConfigurationRouting, ConfigurationRoutingContract>();
        return services;
    }
}
