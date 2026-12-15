using System.Globalization;
using System.Text;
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

    /// <summary>Instante (UTC) da última carga bem-sucedida da foto; null antes da primeira. A entrega de aviso de parceiro exige foto recente (B5).</summary>
    DateTimeOffset? LoadedAt { get; }

    Task RefreshAsync(CancellationToken cancellationToken = default);
}

/// <summary>O que a validação do cadastro precisa saber do ambiente (INT-11 CA 6): o <c>client_id</c> do Conecta e os hosts que nunca recebem aviso.</summary>
public sealed record PartnerAppValidationContext(string? ConectaClientId, IReadOnlyCollection<string> ForbiddenWebhookHosts);

/// <summary>Fato que a plataforma avisa aos Proprietários das empresas com conexão viva do aplicativo (INT-11 CA 22).</summary>
public enum PartnerAppNotice
{
    Suspended,
    Reactivated,
    WebhookChanged,
    NameChanged,
}

/// <summary>Conexão do aplicativo numa empresa, como a aba Empresas da plataforma mostra (INT-11 CA 3 e 17).</summary>
public enum PartnerAppConnectionState
{
    NotConnected,
    Connected,
    NeedsReauthorization,
}

/// <summary>Uso do aplicativo numa empresa (INT-11 CA 3): situação da conexão e o último uso aproximado.</summary>
public sealed record PartnerAppTenantUsage(PartnerAppConnectionState Connection, DateTimeOffset? LastUsedAt);

/// <summary>
/// O que a plataforma faz dentro do banco de um tenant sobre um aplicativo parceiro (INT-11): a plataforma não lê tabela de tenant; quem implementa é o
/// Identity, chamado num escopo do tenant (<see cref="ITenantScopeFactory"/>).
/// </summary>
public interface IPartnerAppTenantOps
{
    /// <summary>Conexão e último uso do aplicativo nesta empresa (só leitura).</summary>
    Task<PartnerAppTenantUsage> UsageAsync(string clientId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retirada da liberação (CA 18): invalida códigos de autorização e intenções não usados e revoga, numa transação, toda conexão não revogada do aplicativo
    /// criada até <paramref name="cutoff"/> (o instante da execução, revisão B1) com os tokens; avisa os Proprietários uma vez. Idempotente. Devolve quantas
    /// conexões foram revogadas.
    /// </summary>
    Task<int> RevokeForWithdrawalAsync(string clientId, DateTimeOffset cutoff, CancellationToken cancellationToken = default);

    /// <summary>Avisa os Proprietários (CA 22), só se a empresa tem conexão não revogada do aplicativo. Uma vez por conexão e fato (<paramref name="at"/>).</summary>
    Task NotifyOwnersAsync(string clientId, PartnerAppNotice notice, DateTimeOffset at, string? previousName, CancellationToken cancellationToken = default);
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
    /// Escopos do contrato <c>partner-finance-v1</c> (ADR 0058 §6) que já existem no catálogo (<c>projects.register_external</c> entrou com a INT-07b).
    /// O teste de varredura exige que cada um seja pedido por alguma rota do contrato; os de módulos sem rota ainda ficam numa lista explícita do teste (INT-07a em diante).
    /// </summary>
    public static readonly IReadOnlyList<string> PartnerFinanceV1Scopes =
    [
        "parties.view", "parties.create", "parties.edit", "projects.view", "projects.register_external", "finance.view", "finance.create", "finance.edit", "fiscal.view", "subscriptions.view",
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

    private static readonly IReadOnlySet<AppStatus> LiveStatuses = new HashSet<AppStatus> { AppStatus.Homologated };

    private static readonly IReadOnlySet<AppStatus> SandboxStatuses = new HashSet<AppStatus> { AppStatus.Testing, AppStatus.Certifying, AppStatus.Homologated };

    private static readonly IReadOnlySet<AppStatus> NoStatuses = new HashSet<AppStatus>();

    /// <summary>Prefixo do segredo de teste (ADR 0058 §18, INT-11 CA 15).</summary>
    public const string TestSecretPrefix = "bqa_test_";

    /// <summary>Prefixo do segredo de produção.</summary>
    public const string LiveSecretPrefix = "bqa_live_";

    /// <summary>
    /// Fonte única das situações que valem (INT-12a CA 21): empresa real → só Homologado; empresa de teste → Em teste, Em homologação e Homologado; sem tenant →
    /// nenhuma. A regra do Suspenso com conexão viva (D5 da INT-06b) é somada só na lista de aplicativos (<c>PartnerAppAccess</c>).
    /// </summary>
    public static IReadOnlySet<AppStatus> AcceptedStatuses(ResolvedTenant? tenant) => tenant switch
    {
        null => NoStatuses,
        { IsSandbox: true } => SandboxStatuses,
        { IsDemo: true } => NoStatuses, // DEMO-02 CA 10: não há aplicativo parceiro em demonstração (ADR 0063 §2)
        _ => LiveStatuses,
    };

    /// <summary>
    /// O aplicativo pode autenticar e chamar agora (CA 7 e 13; INT-12a CA 21 e 22): situação aceita pelo tipo de empresa e, se parceiro do catálogo, liberado para o
    /// tenant. Em empresa de teste, aplicativo de primeira parte (o Conecta) é recusado de forma explícita: ele não depende de liberação por empresa.
    /// Conferido a cada requisição, fora do cache do token; a situação e a liberação vêm da foto do catálogo e do <see cref="ResolvedTenant"/>.
    /// </summary>
    public static bool IsAvailable(AppDefinition app, ResolvedTenant? tenant)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (tenant is null || tenant.IsDemo || (tenant.IsSandbox && (app.IsFirstParty || !app.RequiresTenantRelease)))
        {
            return false;
        }

        return AcceptedStatuses(tenant).Contains(app.Status) && (!app.RequiresTenantRelease || tenant.IsPartnerAppReleased(app.ClientId));
    }

    /// <summary>
    /// Hashes que valem no <c>/oauth/token</c> agora (CA 10 e 11; INT-12a CA 20): os do aplicativo, dentro do vencimento de cada um, do ambiente da empresa —
    /// empresa de teste, só os de teste; empresa real, só os de produção; sem tenant, nenhum.
    /// </summary>
    public static IEnumerable<AppSecretHash> AcceptedSecrets(AppDefinition app, ResolvedTenant? tenant, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (tenant is null || tenant.IsDemo)
        {
            return [];
        }

        var environment = tenant.IsSandbox ? AppCredentialEnvironment.Test : AppCredentialEnvironment.Production;
        return app.SecretHashes.Where(h => h.Environment == environment && h.IsValidAt(now));
    }

    /// <summary>
    /// Segredo do ambiente errado (INT-12a CA 23): decide só pelo prefixo do texto recebido, antes de qualquer hash e sem olhar o <c>client_id</c> (sem oráculo).
    /// <c>bqa_test_</c> em empresa real → <c>sandbox_only</c>; <c>bqa_live_</c> em empresa de teste → <c>live_only</c>; sem prefixo conhecido ou sem tenant → null
    /// (segue o caminho normal, que recusa sem tenant).
    /// </summary>
    public static string? EnvironmentMismatch(string? secret, ResolvedTenant? tenant)
    {
        if (tenant is null || string.IsNullOrEmpty(secret))
        {
            return null;
        }

        if (!tenant.IsSandbox && secret.StartsWith(TestSecretPrefix, StringComparison.Ordinal))
        {
            return Sandbox.SandboxErrors.SandboxOnlyCode;
        }

        return tenant.IsSandbox && secret.StartsWith(LiveSecretPrefix, StringComparison.Ordinal) ? Sandbox.SandboxErrors.LiveOnlyCode : null;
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

    /// <summary>Prefixos de <c>client_id</c> que o cadastro recusa (INT-11 CA 6): primeira parte e os do ambiente de teste e dos exemplos.</summary>
    public static readonly IReadOnlyList<string> ReservedClientIdPrefixes = [ModuleCatalog.ConectaCode, "bemaqui", "teste-", "outro-"];

    /// <summary>Partes do nome que o cadastro recusa (INT-11 CA 6): o nome aparece no consentimento do Proprietário.</summary>
    public static readonly IReadOnlyList<string> ReservedNameParts = [ModuleCatalog.ConectaCode, "bemaqui"];

    public const int MaxRedirectUris = 10;
    public const int MaxUrlLength = 500;
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;

    /// <summary><c>client_id</c> no formato aceito (o mesmo da carga e da rota).</summary>
    public static bool IsClientIdFormat(string? clientId) => clientId is not null && ClientIdPattern().IsMatch(clientId);

    /// <summary><c>client_id</c> reservado: o do Conecta (comparação ordinal) ou começando por um prefixo reservado.</summary>
    public static bool IsReservedClientId(string clientId, string? conectaClientId)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        return string.Equals(clientId, conectaClientId, StringComparison.Ordinal)
            || ReservedClientIdPrefixes.Any(p => clientId.StartsWith(p, StringComparison.Ordinal));
    }

    /// <summary>Nome como é gravado (INT-11 CA 6): NFKC e aparado. Formas de compatibilidade (largura total, ligaduras) viram o caractere comum.</summary>
    public static string NormalizeName(string? name) => (name ?? string.Empty).Normalize(NormalizationForm.FormKC).Trim();

    /// <summary>
    /// Chave de comparação do nome (unicidade e nomes reservados): sem acento, minúsculas, só letras e dígitos. "Bem Aqui", "BEM-AQUI" e "bemaqui" dão a mesma
    /// chave.
    /// </summary>
    public static string NameKey(string? name)
    {
        var decomposed = NormalizeName(name).Normalize(NormalizationForm.FormD);
        var key = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c))
            {
                key.Append(char.ToLowerInvariant(c));
            }
        }

        return key.ToString();
    }

    /// <summary>Caractere permitido no nome: letra latina (com acento), dígito ASCII, espaço e a pontuação básica <c>. , - &amp; ( ) ' /</c>.</summary>
    public static bool IsNameChar(char c) =>
        c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or ' ' or '.' or ',' or '-' or '&' or '(' or ')' or '\'' or '/'
        || (c is (>= 'À' and <= 'ɏ') or (>= 'Ḁ' and <= 'ỿ') && c is not ('×' or '÷') && char.IsLetter(c));

    /// <summary>
    /// Host da inscrição ainda aceito pela definição atual do aplicativo (INT-11 CA 7, decisão P13): o host de <paramref name="subscriptionUrl"/> está em
    /// <see cref="AppDefinition.AllowedWebhookHosts"/>. Endereço ilegível ou aplicativo sem endereço de avisos = não aceito.
    /// </summary>
    public static bool IsWebhookHostCurrent(AppDefinition app, string? subscriptionUrl)
    {
        ArgumentNullException.ThrowIfNull(app);
        return Uri.TryCreate(subscriptionUrl, UriKind.Absolute, out var uri)
            && app.AllowedWebhookHosts().Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Host da plataforma quando <c>Platform:Host</c> não está configurado (nunca recebe aviso de parceiro, CA 6).</summary>
    public const string DefaultPlatformHost = "plataforma.bemaquiapp.com.br";

    /// <summary>
    /// Forma canônica de um host para comparar com a lista proibida (revisão B4): IDN em punycode, sem o ponto final e em minúsculas. "Exemplo.COM.",
    /// "exemplo.com" e a forma Unicode do mesmo domínio dão a mesma chave. Ilegível = vazio.
    /// </summary>
    public static string NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || !Uri.TryCreate("https://" + host.Trim() + "/", UriKind.Absolute, out var uri))
        {
            return string.Empty;
        }

        return uri.IdnHost.TrimEnd('.').ToLowerInvariant();
    }

    /// <summary>Host da lista proibida (plataforma e domínios de empresa), comparado pela forma canônica (<see cref="NormalizeHost"/>).</summary>
    public static bool IsForbiddenHost(string? host, IEnumerable<string> forbiddenHosts)
    {
        ArgumentNullException.ThrowIfNull(forbiddenHosts);
        var key = NormalizeHost(host);
        return key.Length > 0 && forbiddenHosts.Any(f => string.Equals(NormalizeHost(f), key, StringComparison.Ordinal));
    }

    /// <summary>Host que o cadastro de parceiro recusa pela forma (B4): IP literal (v4 ou v6) ou nome terminado em ponto.</summary>
    public static bool IsRefusedHostForm(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || uri.Host.EndsWith('.');
    }

    /// <summary>
    /// Validação da gravação pela plataforma (INT-11 CA 6): as mesmas regras que a carga aplica, só que recusando em vez de remover. Devolve, por campo (nome
    /// do campo da API), a mensagem em português; vazio = válido. Unicidade de nome e de <c>client_id</c> é conferida pelo serviço, dentro da transação.
    /// Todo registro aceito aqui carrega em <see cref="Load"/> sem problema nenhum (teste de propriedade).
    /// </summary>
    public static IReadOnlyDictionary<string, string> Validate(PartnerAppRecord record, PartnerAppValidationContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        var forbiddenHosts = context?.ForbiddenWebhookHosts ?? [];

        if (!IsClientIdFormat(record.ClientId))
        {
            problems["clientId"] = "Use de 3 a 40 letras minúsculas, números, ponto, hífen ou sublinhado, começando por letra ou número.";
        }
        else if (IsReservedClientId(record.ClientId, context?.ConectaClientId))
        {
            problems["clientId"] = "Este identificador é reservado. Escolha outro.";
        }

        var name = record.Name ?? string.Empty;
        if (!string.Equals(name, NormalizeName(name), StringComparison.Ordinal) || name.Length is < 2 or > MaxNameLength)
        {
            problems["name"] = "Informe um nome de 2 a 100 caracteres.";
        }
        else if (!name.All(IsNameChar))
        {
            problems["name"] = "Use só letras, números, espaço e . , - & ( ) ' /.";
        }
        else if (ReservedNameParts.Any(p => NameKey(name).Contains(p, StringComparison.Ordinal)))
        {
            problems["name"] = "O nome não pode conter Conecta nem BemAqui.";
        }

        var description = record.Description ?? string.Empty;
        if (description.Length > MaxDescriptionLength || description.Any(c => char.IsControl(c) && c is not ('\n' or '\r')))
        {
            problems["description"] = "Use até 500 caracteres de texto simples.";
        }

        if (UrlProblem(record.StartUrl) is not null)
        {
            problems["startUrl"] = "Informe um endereço https completo, sem usuário e senha, de até 500 caracteres.";
        }

        var uris = record.RedirectUris ?? [];
        if (uris.Count is < 1 or > MaxRedirectUris)
        {
            problems["redirectUris"] = "Informe de 1 a 10 endereços de retorno.";
        }
        else if (uris.FirstOrDefault(u => UrlProblem(u) is not null || u.Contains('#', StringComparison.Ordinal) || u.Contains('*', StringComparison.Ordinal)) is { } bad)
        {
            problems["redirectUris"] = "O retorno " + Cut(bad) + " não serve: use https completo, sem #, sem * e sem usuário e senha.";
        }
        else if (uris.Distinct(StringComparer.Ordinal).Count() != uris.Count)
        {
            problems["redirectUris"] = "Há endereço de retorno repetido.";
        }

        var webhook = record.WebhookUrl ?? string.Empty;
        if (webhook.Length > 0)
        {
            var host = Uri.TryCreate(webhook, UriKind.Absolute, out var parsed) ? parsed.Host : null;
            if (host is null || webhook.Length > MaxUrlLength || UrlProblem(webhook) is not null || WebhookProblem(record with { WebhookAllowedHosts = [host] }) is not null
                || record.WebhookAllowedHosts.Any(h => !string.Equals(h, host, StringComparison.OrdinalIgnoreCase)))
            {
                problems["webhookUrl"] = "Use um endereço https público, na porta 443, sem usuário e senha, de até 500 caracteres.";
            }
            else if (IsRefusedHostForm(parsed!))
            {
                problems["webhookUrl"] = "Use um nome de domínio, sem IP e sem ponto no final.";
            }
            else if (IsForbiddenHost(host, forbiddenHosts))
            {
                problems["webhookUrl"] = "O endereço de avisos não pode ser da plataforma nem de uma empresa do BemAqui.";
            }
        }
        else if (record.WebhookAllowedHosts.Count > 0)
        {
            problems["webhookUrl"] = "Sem endereço de avisos não há host de avisos.";
        }

        var scopes = record.AllowedScopes ?? [];
        if (scopes.Count == 0)
        {
            problems["allowedScopes"] = "Escolha pelo menos um escopo.";
        }
        else if (scopes.FirstOrDefault(s => !IsScopeAllowed(s ?? string.Empty)) is { } refused)
        {
            problems["allowedScopes"] = "O escopo " + Cut(refused) + " não pode ser dado a aplicativo parceiro.";
        }
        else if (scopes.Distinct(StringComparer.Ordinal).Count() != scopes.Count)
        {
            problems["allowedScopes"] = "Há escopo repetido.";
        }

        var events = record.EventTypes ?? [];
        if (events.Count > 0 && webhook.Length == 0)
        {
            problems["eventTypes"] = "Sem endereço de avisos, não marque tipos de aviso.";
        }
        else if (events.FirstOrDefault(e => !IsPartnerEventAllowed(e, [.. scopes])) is { } refusedEvent)
        {
            problems["eventTypes"] = "O tipo de aviso " + Cut(refusedEvent) + " não pode ser dado a este aplicativo (fora do contrato ou sem o escopo dele).";
        }
        else if (events.Distinct(StringComparer.Ordinal).Count() != events.Count)
        {
            problems["eventTypes"] = "Há tipo de aviso repetido.";
        }

        return problems;
    }

    /// <summary>Tipo de aviso que o cadastro aceita para um parceiro com estes escopos: do catálogo, permitido a parceiro e com o escopo dele entre os do aplicativo.</summary>
    public static bool IsPartnerEventAllowed(string? type, IReadOnlyCollection<string> allowedScopes)
    {
        ArgumentNullException.ThrowIfNull(allowedScopes);
        return type is not null && OutboundWebhookCatalog.Find(type) is { } known && known.Type != OutboundWebhookCatalog.Ping
            && (known.Module is null || !ForbiddenModules.Contains(known.Module)) && IsPartnerEventScope(known)
            && (known.Scope is null || allowedScopes.Contains(known.Scope, StringComparer.Ordinal));
    }

    private static string? UrlProblem(string? url) =>
        string.IsNullOrEmpty(url) || url.Length > MaxUrlLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
        || !string.IsNullOrEmpty(uri.UserInfo) || url.Any(char.IsWhiteSpace)
            ? "url"
            : null;

    private static string Cut(string? value) => value is null ? string.Empty : value.Length > 60 ? value[..60] + "…" : value;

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
