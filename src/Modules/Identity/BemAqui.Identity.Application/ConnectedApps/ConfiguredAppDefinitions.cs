using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Webhooks;
using Microsoft.Extensions.Options;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Definição do Conecta (INT-06a-1, ADR 0058 §3): montada da configuração do ambiente (<c>Integrations:Conecta</c>, <see cref="ConnectedAppOptions"/> e
/// <see cref="ConectaWebhookOptions"/>) somada ao registro do ambiente no Conecta (INT-05), que as duas <c>IOptions</c> efetivas já trazem (mesmo cache
/// de 30 s e mesma invalidação de hoje). É a única fonte nesta story, e o <c>client_id</c> do Conecta é reservado: a INT-06a-2 acrescenta o catálogo
/// <b>atrás</b> dela. Este é, com as opções que ela lê, o único lugar que monta o Conecta; o resto do ERP lê <see cref="IAppDefinitions"/>.
/// </summary>
public sealed class ConfiguredAppDefinitions(IOptions<ConnectedAppOptions> app, IOptions<ConectaWebhookOptions> webhooks) : IAppDefinitions
{
    /// <summary>Categoria da notificação da central para tudo o que é do Conecta (filtro e ícone).</summary>
    public const string NotificationType = "conecta";

    /// <summary>Tela do ERP que as notificações do Conecta abrem.</summary>
    public const string SettingsPath = "/app/configuracoes/integracoes/conecta";

    public AppDefinition Conecta => Build(app.Value, webhooks.Value);

    public IReadOnlyList<AppDefinition> All => [Conecta];

    public AppDefinition? Find(string? clientId)
    {
        var conecta = Conecta;
        return clientId is not null && string.Equals(clientId, conecta.ClientId, StringComparison.Ordinal) ? conecta : null;
    }

    public static AppDefinition Build(ConnectedAppOptions options, ConectaWebhookOptions webhook)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(webhook);
        var hashes = new List<AppSecretHash>();
        if (!string.IsNullOrWhiteSpace(options.ClientSecretHash))
        {
            hashes.Add(new AppSecretHash(options.ClientSecretHash));
        }

        hashes.AddRange(options.RegisteredSecretHashes.Select(h => new AppSecretHash(h)));
        return new AppDefinition
        {
            ClientId = options.ClientId,
            Name = options.Name,
            IsFirstParty = true,
            RequiredModule = options.RequiredModule,
            Contracts = new HashSet<string>(StringComparer.Ordinal) { AppContracts.IntegrationV1 },
            AllowedScopes = options.EffectiveScopes,
            RedirectUris = options.RedirectUris,
            StartUrl = options.StartUrl,
            RequiresPairing = true,
            WebhookUrl = webhook.WebhookUrl,
            WebhookAllowedHosts = webhook.WebhookAllowedHosts,
            DefaultEventTypes = webhook.DefaultEvents,
            SecretHashes = hashes,
            Status = AppStatus.Homologated,
            Notifications = AppNotificationTexts.For(NotificationType, options.Name),
            SettingsPath = SettingsPath,
        };
    }
}
