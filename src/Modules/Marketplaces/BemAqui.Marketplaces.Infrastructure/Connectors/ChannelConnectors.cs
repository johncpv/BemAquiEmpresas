using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Marketplaces.Infrastructure.Connectors;

/// <summary>
/// Os conectores de canal do build publicado (MKT-01a em diante) e o cliente HTTP que eles usam. O nome de cada canal só existe dentro desta pasta: o resto
/// do módulo chama <see cref="AddChannelConnectors"/> e conhece os canais pelo registro (<see cref="ConnectorRegistry"/>).
/// </summary>
public static class ChannelConnectors
{
    /// <summary>
    /// Cliente HTTP das chamadas aos canais: sem seguir redirecionamento, sem cookie, sem log do <c>HttpClient</c> (o cabeçalho de autorização nunca vai ao
    /// log) e com o tempo limite de cada conector aplicado na chamada. A saída é barrada no ambiente de teste (<c>SandboxEffects</c>).
    /// </summary>
    public const string HttpClientName = "marketplaces-channels";

    public static IServiceCollection AddChannelConnectors(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient(HttpClientName, client => client.Timeout = TimeSpan.FromMinutes(1))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            .RemoveAllLoggers();
        // MKT-01d: o caminho do preço do canal é configuração (trocável sem código quando o canal desligar o campo antigo).
        // Sem configuração (teste do registro), vale o padrão.
        services.AddOptions<MercadoLivreOptions>().Configure<IServiceProvider>((o, sp) =>
            sp.GetService<Microsoft.Extensions.Configuration.IConfiguration>()?.GetSection(MercadoLivreOptions.Section).Bind(o));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMarketplaceConnector, MercadoLivreConnector>());
        return services;
    }
}
