namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// Contratos de rota de aplicativo (ADR 0058 §22): toda rota com <c>RequireConnectedApp</c> ou <c>RequireConnectedAppSelf</c> declara o dela, e a
/// definição do aplicativo lista os que ele pode chamar. O <c>integration-v1</c> é o do Conecta (INT-03).
/// </summary>
public static class AppContracts
{
    public const string IntegrationV1 = "integration-v1";

    /// <summary>Contrato financeiro dos aplicativos parceiros (ADR 0058 §7 e §22). As rotas entram a partir da INT-07a (clientes).</summary>
    public const string PartnerFinanceV1 = "partner-finance-v1";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { IntegrationV1, PartnerFinanceV1 };
}

/// <summary>Ciclo do aplicativo (ADR 0058 §2). Só o <see cref="Homologated"/> conecta e chama a API nesta versão (o sandbox é da INT-12).</summary>
public enum AppStatus
{
    /// <summary>Aplicativo liberado para conectar e chamar a API.</summary>
    Homologated,
    Suspended,
    Draft,
    Testing,
    Certifying,
}

/// <summary>Ambiente da credencial do aplicativo (ADR 0058 §3): o segredo de teste só valerá em tenant de teste (INT-12).</summary>
public enum AppCredentialEnvironment
{
    Production,
    Test,
}

/// <summary>SHA-256 aceito do segredo do aplicativo, até quando vale (null = sem vencimento) e de que credencial é (teste ou produção).</summary>
public sealed record AppSecretHash(string Hash, DateTimeOffset? ExpiresAt = null, AppCredentialEnvironment Environment = AppCredentialEnvironment.Production)
{
    public bool IsValidAt(DateTimeOffset now) => ExpiresAt is null || ExpiresAt > now;
}

/// <summary>
/// Textos e tipo das notificações da vida da conexão (INT-01 CA 20, revisão da INT-06a): saem da definição, não de uma constante do Conecta.
/// <see cref="For"/> monta os do Conecta a partir do nome dele; os formatos com <c>{0}</c> e <c>{1}</c> são preenchidos por quem avisa.
/// </summary>
public sealed record AppNotificationTexts(
    string Type,
    string OwnerPrefix,
    string ReuseText,
    string ByAppText,
    string ModuleOffText,
    string ReconsentSuspended,
    string ReconsentNoticeFormat,
    string GrantorSuspendedFormat,
    string TwoFactorResetFormat,
    string SecretRotated,
    string SecretRotatedNow,
    string SubscriptionEnded,
    string SubscriptionInactive)
{
    /// <summary>Texto da conexão revogada pela retirada da liberação (INT-11 CA 18), gravado na conexão e mostrado na tela do tenant.</summary>
    public const string ReleaseWithdrawnReason = "Desconectada: o BemAqui retirou este aplicativo da empresa.";

    /// <summary>Lista de Aplicativos do tenant (INT-06b), destino do aviso de retirada.</summary>
    public const string PartnerListPath = "/app/configuracoes/integracoes/aplicativos";

    /// <summary>
    /// Avisos da plataforma aos Proprietários sobre um aplicativo parceiro (INT-11 CA 22): textos fixos, com o nome do aplicativo e nunca o motivo escrito pelo
    /// super admin (CA 20).
    /// </summary>
    public static string PartnerNotice(PartnerAppNotice notice, string name, string? previousName = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        return notice switch
        {
            PartnerAppNotice.Suspended => name + ": o BemAqui pausou este aplicativo. Ele não lê nem envia dados até a volta.",
            PartnerAppNotice.Reactivated => name + ": voltou a funcionar. A conexão continua a mesma.",
            PartnerAppNotice.WebhookChanged => name + ": o endereço de avisos mudou. Autorize de novo para ele voltar a receber avisos.",
            PartnerAppNotice.NameChanged => (previousName ?? "O aplicativo") + " agora se chama " + name + ". A conexão continua a mesma.",
            _ => throw new ArgumentOutOfRangeException(nameof(notice)),
        };
    }

    /// <summary>Aviso aos Proprietários quando a plataforma retira o aplicativo da empresa (INT-11 CA 22): leva à lista de Aplicativos.</summary>
    public static string PartnerWithdrawn(string name) => name + ": o BemAqui retirou este aplicativo da empresa. A conexão foi encerrada.";

    /// <summary>Os textos de um aplicativo pelo nome dele. <paramref name="type"/> é a categoria da notificação (filtro e ícone da central).</summary>
    public static AppNotificationTexts For(string type, string name)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(name);
        var format = name.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);
        return new AppNotificationTexts(
            type,
            name + ": ",
            "Desconectada por segurança: o " + name + " usou uma credencial antiga.",
            "Desconectada pelo " + name,
            "Desconectada porque o módulo " + name + " ficou desligado por mais de 30 dias.",
            name + ": autorização vencida. Autorize de novo para continuar.",
            format + ": a autorização vence em {0}. Autorize de novo para não parar.",
            format + " suspenso: {0}, que autorizou a conexão, perdeu o acesso. Autorize de novo.",
            "O 2FA de {0}, que autorizou o " + format + ", foi zerado em {1}. Ver conexão.",
            "O segredo dos avisos do " + name + " foi trocado. O anterior vale por mais 24 horas.",
            "O segredo dos avisos do " + name + " foi trocado e o anterior parou de valer na hora.",
            "A inscrição foi encerrada. Conecte o " + name + " de novo.",
            "A conexão com o " + name + " não está ativa.");
    }
}

/// <summary>
/// Definição de um aplicativo conectado (ADR 0058 §3, INT-06a-1): tudo o que o servidor de autorização, o esquema <c>App</c>, os avisos de saída, a
/// manutenção e a trilha precisam saber do aplicativo. Hoje só o Conecta existe, montado da configuração e do registro do ambiente; a INT-06a-2 soma
/// o catálogo como segunda fonte, sem mudar quem consome.
/// </summary>
public sealed record AppDefinition
{
    public required string ClientId { get; init; }

    public required string Name { get; init; }

    /// <summary>Aplicativo da casa (o Conecta): pode chamar as rotas que só fazem sentido para ele (opt-out de WhatsApp, código de identidade, busca por documento).</summary>
    public bool IsFirstParty { get; init; }

    /// <summary>Descrição curta do cadastro do parceiro, para o cartão da lista (INT-06b); vazia no Conecta.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>O cadastro tem logo (os bytes só saem sob demanda, por <see cref="IPartnerAppLogos"/>); falso no Conecta.</summary>
    public bool HasLogo { get; init; }

    /// <summary>Módulo que o tenant precisa ter liberado para o aplicativo conectar e chamar (camada 1).</summary>
    public required string RequiredModule { get; init; }

    /// <summary>Contratos de rota que o aplicativo pode chamar (<see cref="AppContracts"/>).</summary>
    public IReadOnlySet<string> Contracts { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Escopos que o aplicativo pode pedir (a concessão sai da interseção com o que quem autoriza tem).</summary>
    public IReadOnlyList<string> AllowedScopes { get; init; } = [];

    public IReadOnlyList<string> RedirectUris { get; init; } = [];

    /// <summary>Página do aplicativo que pede login e volta ao <c>/oauth/authorize</c> do tenant.</summary>
    public string StartUrl { get; init; } = string.Empty;

    /// <summary>"Conectar" pede o código de pareamento gerado no aplicativo (INT-04 CA 9).</summary>
    public bool RequiresPairing { get; init; }

    /// <summary>Endereço que recebe os avisos de saída; vazio = a conexão nasce sem inscrição.</summary>
    public string WebhookUrl { get; init; } = string.Empty;

    /// <summary>Hosts aceitos para a URL da inscrição; vazio = só o host de <see cref="WebhookUrl"/>.</summary>
    public IReadOnlyList<string> WebhookAllowedHosts { get; init; } = [];

    /// <summary>Tipos de aviso da inscrição nova; vazio = todos os do catálogo, limitados à concessão.</summary>
    public IReadOnlyList<string> DefaultEventTypes { get; init; } = [];

    public IReadOnlyList<AppSecretHash> SecretHashes { get; init; } = [];

    /// <summary>Situação, sem padrão (INT-12a CA 22): definição sem situação não compila; o padrão antigo (Homologado) falhava aberto.</summary>
    public required AppStatus Status { get; init; }

    /// <summary>Aplicativo parceiro do catálogo: só autentica e chama no tenant que o liberou (<c>catalog.tenant_partner_apps</c>, INT-06a-2 CA 7).</summary>
    public bool RequiresTenantRelease { get; init; }

    public required AppNotificationTexts Notifications { get; init; }

    /// <summary>Tela do ERP para onde as notificações do aplicativo levam.</summary>
    public required string SettingsPath { get; init; }

    /// <summary>Configurado = início, retorno e algum segredo aceito.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(StartUrl) && RedirectUris.Count > 0 && SecretHashes.Count > 0;

    public IReadOnlyList<string> AllowedWebhookHosts()
    {
        if (WebhookAllowedHosts.Count > 0)
        {
            return WebhookAllowedHosts;
        }

        return Uri.TryCreate(WebhookUrl, UriKind.Absolute, out var uri) ? [uri.Host] : [];
    }
}

/// <summary>
/// Definições dos aplicativos conectados. Síncrona e em memória, como o <see cref="IConectaRegistrationState"/>: quem a implementa mantém o cache e a
/// invalidação. O <c>client_id</c> do Conecta é reservado: a definição dele vem sempre da configuração, antes de qualquer outra fonte.
/// </summary>
public interface IAppDefinitions
{
    /// <summary>O Conecta (aplicativo primeira parte), da configuração do ambiente e do registro dele (INT-05).</summary>
    AppDefinition Conecta { get; }

    /// <summary>A definição do <c>client_id</c>, ou null se não é um aplicativo conhecido.</summary>
    AppDefinition? Find(string? clientId);

    /// <summary>Todas as definições conhecidas, o Conecta primeiro.</summary>
    IReadOnlyList<AppDefinition> All { get; }
}
