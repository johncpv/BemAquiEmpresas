using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// Aplicativo parceiro como está no catálogo (<c>catalog.partner_apps</c> e <c>catalog.partner_app_secrets</c>, ADR 0058 §3), antes das regras de carga. Só
/// hashes de segredo, nunca o segredo.
/// </summary>
public sealed record PartnerAppRecord(
    string ClientId,
    string Name,
    AppStatus Status,
    IReadOnlyList<string> RedirectUris,
    string StartUrl,
    string WebhookUrl,
    IReadOnlyList<string> WebhookAllowedHosts,
    IReadOnlyList<string> AllowedScopes,
    IReadOnlyList<string> EventTypes,
    bool RequiresPairing,
    IReadOnlyList<AppSecretHash> SecretHashes,
    string Description = "",
    bool HasLogo = false);

/// <summary>Logo do aplicativo parceiro (só PNG ou JPEG chega à tela, INT-06b CA 5).</summary>
public sealed record PartnerAppLogo(byte[] Content, string ContentType);

/// <summary>Leitura do logo sob demanda (INT-06b CA 5): nunca na foto de 30 s. Implementada na Plataforma, com cache de 5 min.</summary>
public interface IPartnerAppLogos
{
    /// <summary>O logo do aplicativo do catálogo, ou null (sem logo ou aplicativo desconhecido).</summary>
    Task<PartnerAppLogo?> GetAsync(string clientId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Guarda única do <c>clientId</c> da URL nas rotas de uma pessoa sobre um aplicativo parceiro (INT-06b CA 7): devolve a definição só quando o aplicativo
/// existe, não é o Conecta, está liberado para o tenant e a lista o mostra; senão null (a rota responde 404, sempre igual).
/// </summary>
public interface IPartnerAppAccess
{
    Task<AppDefinition?> FindVisibleAsync(string? clientId, CancellationToken cancellationToken = default);
}

/// <summary>Erros das rotas de pessoa sobre um aplicativo parceiro: um só corpo para todo caso de "não visível" (INT-06b CA 7).</summary>
public static class PartnerAppErrors
{
    public static Error NotFound { get; } = Error.NotFound(Error.Codes.NotFound, "Aplicativo não encontrado.");
}

/// <summary>Definição carregada e o que a carga recusou ou tirou (vai para o alerta da plataforma, sem segredo).</summary>
public sealed record PartnerAppLoad(AppDefinition? Definition, IReadOnlyList<string> Problems);

/// <summary>
/// Foto em memória dos aplicativos parceiros do catálogo (INT-06a-2 CA 2 e 3): recarregada pelo aviso <c>pg_notify</c> das tabelas do catálogo e, na falta
/// dele, a cada 30 s. Catálogo fora do ar: a foto fica vazia (falha fechada) e todo parceiro é recusado; o Conecta não depende dela.
/// </summary>
public interface IPartnerAppCatalog
{
    /// <summary>Definições já passadas pelas regras de carga (<see cref="PartnerAppRules.Load"/>).</summary>
    IReadOnlyList<AppDefinition> Current { get; }

    Task RefreshAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Regras do aplicativo parceiro (ADR 0058 §3, §6 e §22; INT-06a-2 CA 4, 11 e 13). Fonte única para a carga do catálogo, a autenticação e a autorização.
/// </summary>
public static partial class PartnerAppRules
{
    /// <summary>Tipo da notificação da central para os aplicativos parceiros (filtro e ícone).</summary>
    public const string NotificationType = "partner_app";

    /// <summary>Módulos cujos escopos nunca vão para parceiro (ADR 0058 §22), além das ações nunca concedidas.</summary>
    public static readonly IReadOnlySet<string> ForbiddenModules = new HashSet<string>(StringComparer.Ordinal)
    {
        ModuleCatalog.ConectaCode, ModuleCatalog.PartnerAppsCode, "identity", "settings", "kiosk", "shopfloor", "pos",
    };

    /// <summary>
    /// Escopos do contrato <c>partner-finance-v1</c> (ADR 0058 §6) que já existem no catálogo. <c>projects.register_external</c> entra com a INT-07b.
    /// O teste de varredura exige que cada um seja pedido por alguma rota do contrato quando ele tiver rotas (INT-07a).
    /// </summary>
    public static readonly IReadOnlyList<string> PartnerFinanceV1Scopes =
    [
        "parties.view", "parties.create", "parties.edit", "projects.view", "finance.view", "finance.create", "finance.edit", "fiscal.view", "subscriptions.view",
        "subscriptions.edit",
    ];

    /// <summary>Tela do ERP do aplicativo parceiro (INT-06b).</summary>
    public static string SettingsPathOf(string clientId) => "/app/configuracoes/integracoes/aplicativos/" + Uri.EscapeDataString(clientId);

    /// <summary>
    /// Escopo que um parceiro pode ter: do contrato <c>partner-finance-v1</c> (<see cref="PartnerFinanceV1Scopes"/>), do catálogo, nunca concedido de fora e fora
    /// dos módulos proibidos. Escopo do catálogo fora do contrato do parceiro também sai na carga.
    /// </summary>
    public static bool IsScopeAllowed(string scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var dot = scope.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 && PartnerFinanceV1Scopes.Contains(scope, StringComparer.Ordinal) && ModuleCatalog.IsKnownPermission(scope)
            && !ConnectedAppScopes.IsNeverGranted(scope) && !ForbiddenModules.Contains(scope[..dot]);
    }

    /// <summary>Tipo de aviso que um parceiro pode assinar na carga: sem escopo ou com escopo do contrato <c>partner-finance-v1</c>.</summary>
    public static bool IsPartnerEventScope(OutboundEventType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Scope is null || PartnerFinanceV1Scopes.Contains(type.Scope, StringComparer.Ordinal);
    }

    /// <summary>
    /// Endereço dos avisos do parceiro na carga (CA 4): vazio = a conexão nasce sem inscrição; senão passa pelo <see cref="OutboundUrlGuard"/> sem rede privada,
    /// e cada host da lista também (o envio confere o IP de novo a cada conexão). Null quando serve; senão o motivo, sem o endereço.
    /// </summary>
    public static string? WebhookProblem(PartnerAppRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        foreach (var host in record.WebhookAllowedHosts)
        {
            if (string.IsNullOrWhiteSpace(host) || !Uri.TryCreate("https://" + host + "/", UriKind.Absolute, out var parsed)
                || !string.Equals(parsed.Host, host, StringComparison.OrdinalIgnoreCase) || OutboundUrlGuard.Validate(parsed.AbsoluteUri, [host], allowPrivate: false) is not null)
            {
                return "host de aviso inválido";
            }
        }

        if (string.IsNullOrEmpty(record.WebhookUrl))
        {
            return null;
        }

        IReadOnlyCollection<string> hosts = record.WebhookAllowedHosts.Count > 0
            ? [.. record.WebhookAllowedHosts]
            : Uri.TryCreate(record.WebhookUrl, UriKind.Absolute, out var uri) ? [uri.Host] : [];
        return OutboundUrlGuard.Validate(record.WebhookUrl, hosts, allowPrivate: false) is null ? null : "endereço de avisos inválido";
    }

    /// <summary>Tipo de aviso que o aplicativo pode assinar: do catálogo, sem o <c>ping</c> e, para parceiro, fora dos módulos proibidos (o WhatsApp do Conecta nunca, CA 17).</summary>
    public static bool IsEventAllowed(AppDefinition app, OutboundEventType type)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(type);
        return type.Type != OutboundWebhookCatalog.Ping && (app.IsFirstParty || type.Module is null || !ForbiddenModules.Contains(type.Module));
    }

    /// <summary>
    /// O aplicativo pode autenticar e chamar agora (CA 7 e 13): homologado e, se parceiro do catálogo, liberado para o tenant. Conferido a cada requisição, fora do cache
    /// do token; a situação e a liberação vêm da foto do catálogo e do <see cref="ResolvedTenant"/>.
    /// </summary>
    public static bool IsAvailable(AppDefinition app, ResolvedTenant? tenant)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Status == AppStatus.Homologated && (!app.RequiresTenantRelease || tenant?.IsPartnerAppReleased(app.ClientId) == true);
    }

    /// <summary>
    /// Hashes que valem no <c>/oauth/token</c> agora (CA 10 e 11): os do aplicativo, dentro do vencimento de cada um, e só de credencial de produção até a INT-12
    /// criar o tenant de teste.
    /// </summary>
    public static IEnumerable<AppSecretHash> AcceptedSecrets(AppDefinition app, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.SecretHashes.Where(h => h.Environment == AppCredentialEnvironment.Production && h.IsValidAt(now));
    }

    /// <summary>
    /// Carga de um aplicativo do catálogo (CA 4): <c>StartUrl</c> obrigatório em <c>https</c>; endereço e hosts dos avisos conferidos pelo guarda de rede;
    /// escopos fora do contrato <c>partner-finance-v1</c> ou do catálogo, nunca concedidos ou de módulo proibido saem (e voltam como problema para o alerta);
    /// tipos de aviso fora do catálogo, proibidos ou de escopo fora do contrato também. Contrato <c>partner-finance-v1</c>, módulo <c>partner_apps</c>.
    /// </summary>
    public static PartnerAppLoad Load(PartnerAppRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var problems = new List<string>();
        if (!ClientIdPattern().IsMatch(record.ClientId ?? string.Empty))
        {
            return new PartnerAppLoad(null, ["client_id fora do formato: aplicativo ignorado"]);
        }

        if (!Uri.TryCreate(record.StartUrl, UriKind.Absolute, out var start) || start.Scheme != Uri.UriSchemeHttps)
        {
            return new PartnerAppLoad(null, [record.ClientId + ": StartUrl ausente ou fora de https: aplicativo ignorado"]);
        }

        // Endereço e hosts dos avisos passam pelo guarda de rede na carga: inválido = aplicativo ignorado (e alerta).
        if (WebhookProblem(record) is { } webhook)
        {
            return new PartnerAppLoad(null, [record.ClientId + ": " + webhook + ": aplicativo ignorado"]);
        }

        var scopes = new List<string>();
        foreach (var scope in record.AllowedScopes.Distinct(StringComparer.Ordinal))
        {
            if (IsScopeAllowed(scope))
            {
                scopes.Add(scope);
            }
            else
            {
                problems.Add(record.ClientId + ": escopo " + scope + " removido (reservado, proibido a parceiro, fora do contrato ou fora do catálogo)");
            }
        }

        var draft = new AppDefinition
        {
            ClientId = record.ClientId!,
            Name = record.Name,
            IsFirstParty = false,
            Description = record.Description ?? string.Empty,
            HasLogo = record.HasLogo,
            RequiresTenantRelease = true,
            RequiredModule = ModuleCatalog.PartnerAppsCode,
            Contracts = new HashSet<string>(StringComparer.Ordinal) { AppContracts.PartnerFinanceV1 },
            AllowedScopes = scopes,
            RedirectUris = RedirectUris(record, problems),
            StartUrl = record.StartUrl,
            RequiresPairing = record.RequiresPairing,
            WebhookUrl = record.WebhookUrl,
            WebhookAllowedHosts = record.WebhookAllowedHosts,
            SecretHashes = record.SecretHashes,
            Status = record.Status,
            Notifications = AppNotificationTexts.For(NotificationType, record.Name),
            SettingsPath = SettingsPathOf(record.ClientId!),
        };

        var events = new List<string>();
        foreach (var type in record.EventTypes.Distinct(StringComparer.Ordinal))
        {
            if (OutboundWebhookCatalog.Find(type) is { } known && IsEventAllowed(draft, known) && IsPartnerEventScope(known))
            {
                events.Add(type);
            }
            else
            {
                problems.Add(record.ClientId + ": tipo de aviso " + type + " removido (proibido a parceiro, fora do contrato ou fora do catálogo)");
            }
        }

        // Sem tipos válidos, a inscrição nasce sem aviso de negócio (nunca "todos do catálogo", que é a regra do Conecta).
        return new PartnerAppLoad(draft with { DefaultEventTypes = events.Count > 0 ? events : [OutboundWebhookCatalog.AppDisconnected] }, problems);
    }

    private static List<string> RedirectUris(PartnerAppRecord record, List<string> problems)
    {
        var uris = new List<string>();
        foreach (var uri in record.RedirectUris)
        {
            if (Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps)
            {
                uris.Add(uri);
            }
            else
            {
                problems.Add(record.ClientId + ": retorno fora de https removido");
            }
        }

        return uris;
    }

    // Até 40 caracteres: o tamanho de identity.connected_apps.client_id.
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,39}$")]
    private static partial Regex ClientIdPattern();
}
