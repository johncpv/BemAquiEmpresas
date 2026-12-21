using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.DemoScripts;

public static class DemoScriptsServiceCollectionExtensions
{
    /// <summary>Motor e roteiros dos ambientes de demonstração (DEMO-03). Os roteiros de ramo entram aqui, um por ramo.</summary>
    public static IServiceCollection AddBemAquiDemoScripts(this IServiceCollection services)
    {
        services.TryAddScoped<DemoEngine>();
        services.TryAddScoped<DemoRestore>();
        services.TryAddTransient<DemoModelBuildJob>();
        services.TryAddTransient<DemoModelAdvanceJob>();
        services.TryAddTransient<DemoShowcaseRestoreJob>();
        services.TryAddTransient<DemoLabReloadJob>();
        services.TryAddTransient<DemoNightlyJob>();
        services.TryAddScoped<BemAqui.Platform.Application.Demo.IDemoActions, DemoActions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDemoScript, Industria.IndustriaScript>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDemoScript, Oficina.OficinaScript>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDemoScript, Supermercado.SupermercadoScript>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDemoScript, Lanchonete.LanchoneteScript>());
        return services;
    }
}
