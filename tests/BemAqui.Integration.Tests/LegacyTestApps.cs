using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.Identity.Application.ConnectedApps;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests;

/// <summary>
/// INT-06a-2 CA 26: linha de aplicativo sem definição responde 401, sem o fallback da INT-06a-1. As suítes anteriores (IntegrationApiTests,
/// IntegrationQuoteRequestTests, WhatsAppConectaTests) gravam linhas de aplicativo de teste com <c>client_id</c> <c>teste-*</c> e <c>outro-*</c>; aqui elas
/// ganham uma definição com o mesmo comportamento que o fallback dava (primeira parte, módulo <c>conecta</c>, textos do Conecta, sem avisos), para a
/// montagem mudar sem mudar nenhuma asserção.
/// </summary>
internal sealed class LegacyTestAppDefinitions(ConfiguredAppDefinitions inner) : IAppDefinitions
{
    private static readonly string[] Prefixes = ["teste-", "outro-"];

    public AppDefinition Conecta => inner.Conecta;

    public IReadOnlyList<AppDefinition> All => inner.All;

    public AppDefinition? Find(string? clientId)
    {
        if (inner.Find(clientId) is { } found)
        {
            return found;
        }

        return clientId is not null && Prefixes.Any(p => clientId.StartsWith(p, StringComparison.Ordinal)) ? Legacy(clientId) : null;
    }

    private AppDefinition Legacy(string clientId) => inner.Conecta with
    {
        ClientId = clientId,
        Name = clientId,
        IsFirstParty = true,
        RequiresTenantRelease = false,
        RequiredModule = ModuleCatalog.ConectaCode,
        Contracts = new HashSet<string>(StringComparer.Ordinal) { AppContracts.IntegrationV1 },
        WebhookUrl = string.Empty,
        WebhookAllowedHosts = [],
        DefaultEventTypes = [],
        SecretHashes = [],
        Status = AppStatus.Homologated,
    };

    public static void Register(IServiceCollection services)
    {
        services.TryAddSingleton<ConfiguredAppDefinitions>();
        services.Replace(ServiceDescriptor.Singleton<IAppDefinitions>(sp => new LegacyTestAppDefinitions(sp.GetRequiredService<ConfiguredAppDefinitions>())));
    }
}
