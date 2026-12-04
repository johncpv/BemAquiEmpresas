using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Marketplaces.Application;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace BemAqui.Marketplaces.Infrastructure;

public static class MarketplacesInfrastructure
{
    /// <summary>
    /// Serviços do módulo: o registro de conectores (singleton, conferido na subida), o resolvedor por tenant e as contas do canal. O build desta história
    /// <b>não registra conector algum</b>: o de teste entra só nos projetos de teste e os de canal chegam com as histórias deles (MKT-01a em diante).
    /// </summary>
    public static IServiceCollection AddMarketplacesInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new ConnectorRegistry(sp.GetServices<IMarketplaceConnector>()));
        services.AddHostedService<ConnectorRegistryStartupCheck>();
        services.TryAddScoped<ConnectorResolver>();
        services.TryAddScoped<ChannelAccountService>();
        services.AddAuditableEntity<ChannelAccount>("marketplaces");
        return services;
    }
}

/// <summary>Constrói o registro na subida: conector duplicado, código inválido ou módulo do canal inválido derrubam a aplicação com o motivo (CA 10).</summary>
internal sealed class ConnectorRegistryStartupCheck(ConnectorRegistry registry) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = registry.Connectors;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
