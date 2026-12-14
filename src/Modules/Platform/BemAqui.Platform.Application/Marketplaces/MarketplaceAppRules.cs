using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>Seção <c>Marketplaces</c> da plataforma: o host de integrações (onde o canal devolve a autorização) e o domínio da plataforma.</summary>
public sealed class MarketplacePlatformOptions
{
    public const string Section = "Marketplaces";

    /// <summary>Host próprio que recebe a volta da autorização de todas as empresas (ADR 0060 §4). A URL de retorno do aplicativo só é aceita nele.</summary>
    public string IntegrationsHost { get; set; } = "integracoes.bemaquiapp.com.br";

    /// <summary>Domínio da plataforma: o host do tenant sob ele é onde a conexão começa e termina (premissa da S-5).</summary>
    public string PlatformDomain { get; set; } = "bemaquiapp.com.br";

    /// <summary>
    /// Liga o roteador central da volta da autorização (MKT-00c1) no <see cref="IntegrationsHost"/> (variável <c>Marketplaces__CallbackRouterEnabled</c>).
    /// Desligado (padrão) ou com o host vazio, a rota do roteador responde 404 em todo host e nada muda.
    /// </summary>
    public bool CallbackRouterEnabled { get; set; }

    /// <summary>Voltas por minuto aceitas pelo roteador, por IP (política própria, separada da dos provedores com <c>tenantKey</c>).</summary>
    public int CallbackRouterPerMinute { get; set; } = 30;

    /// <summary>O host do roteador normalizado, ou nulo com o roteador desligado (chave falsa ou host vazio).</summary>
    public string? RouterHost =>
        CallbackRouterEnabled && !string.IsNullOrWhiteSpace(IntegrationsHost) ? IntegrationsHost.Trim().TrimEnd('.').ToLowerInvariant() : null;

    /// <summary>Por quanto tempo o segredo anterior do aplicativo vale junto do novo depois de "Trocar segredo" (MKT-00b2 CA 12), em horas.</summary>
    public int SecretOverlapHours { get; set; } = 168;

    /// <summary>Prazo da saída da empresa (MKT-00b2 CA 19, S-12, premissa de 30 dias): empresa suspensa ou com o módulo desligado por este tempo tem o acesso encerrado.</summary>
    public int ExitGraceDays { get; set; } = 30;

    /// <summary>Recepção dos avisos dos canais pelo host de integrações (MKT-00c2), seção <c>Marketplaces:Notices</c>.</summary>
    public MarketplaceNoticeOptions Notices { get; set; } = new();

    /// <summary>O host de integrações normalizado para os avisos, ou nulo com a recepção desligada (chave falsa ou host vazio).</summary>
    public string? NoticesHost =>
        Notices.Enabled && !string.IsNullOrWhiteSpace(IntegrationsHost) ? IntegrationsHost.Trim().TrimEnd('.').ToLowerInvariant() : null;

    /// <summary>O host de integrações em uso (roteador da volta ou avisos ligados), ou nulo com os dois desligados.</summary>
    public string? ActiveIntegrationsHost => RouterHost ?? NoticesHost;
}

/// <summary>
/// Recepção dos avisos dos canais (MKT-00c2, seção <c>Marketplaces:Notices</c>). Tudo é configuração por ambiente, sem segredo; <b>desligada por padrão</b>,
/// e só ligada em produção depois da fila própria da MKT-00d1 no ar (docs/infra/host-integracoes.md, S-9).
/// </summary>
public sealed class MarketplaceNoticeOptions
{
    /// <summary>Liga <c>POST /webhooks/{canal}</c> no host de integrações (variável <c>Marketplaces__Notices__Enabled</c>). Desligada, a rota responde 404 em todo host.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Tempo mínimo fixo até a resposta, em milissegundos (CA 7, sem oráculo): todo aviso que passa pela forma sai no mesmo tempo. Nunca passa da metade do
    /// prazo de resposta que o conector declara (a rota usa o menor dos dois).
    /// </summary>
    public int MinResponseMilliseconds { get; set; } = 300;

    /// <summary>Avisos por minuto do mesmo endereço de origem (política própria da rota, 429 antes do corpo).</summary>
    public int PerSourcePerMinute { get; set; } = 600;

    /// <summary>Avisos por minuto do mesmo vendedor, de qualquer origem (CA 9). Acima, descartados com a resposta de sempre. Em memória.</summary>
    public int PerSellerPerMinute { get; set; } = 120;

    /// <summary>
    /// A lista de origens confiáveis do canal é obrigatória para receber os avisos dele (MKT-00c3)? A lista fica no catálogo (tela da plataforma "Origens
    /// confiáveis"), não na configuração. Em produção é sempre obrigatória (<c>false</c> é recusado na subida); nulo ou <c>false</c> fora de produção: canal sem lista não tem filtro por endereço; <c>true</c> exige a lista também fora de produção.
    /// Variável <c>Marketplaces__Notices__RequireAllowedSources</c>.
    /// </summary>
    public bool? RequireAllowedSources { get; set; }

    /// <summary>Por quanto tempo a lista de origens lida do catálogo vale em memória, em segundos (MKT-00c3). Salvar pela tela invalida na hora neste processo.</summary>
    public int SourcesCacheSeconds { get; set; } = 60;

    /// <summary>Descartes do mesmo canal e motivo, na janela, que disparam o alerta de plataforma (CA 18).</summary>
    public int DiscardAlertThreshold { get; set; } = 50;

    /// <summary>Janela do alerta de descartes, em minutos.</summary>
    public int DiscardAlertWindowMinutes { get; set; } = 5;

    /// <summary>Linhas lidas da caixa de entrada por rodada do job de entrega (CA 12).</summary>
    public int DeliveryBatchSize { get; set; } = 50;

    /// <summary>Teto global de linhas pendentes na caixa de entrada (revisão de segurança M2). Acima, o aviso não é gravado (descartado com o motivo <c>caixa_cheia</c>, mesma resposta).</summary>
    public int MaxPendingInbox { get; set; } = 50_000;

    /// <summary>Tentativas de entrega de uma linha antes de descartá-la com o motivo <c>max_attempts</c> e disparar o alerta (revisão de segurança B1).</summary>
    public int MaxDeliveryAttempts { get; set; } = 24;

    /// <summary>Dias que a linha entregue ou descartada fica na caixa de entrada antes do expurgo diário (CA 19).</summary>
    public int RetentionDays { get; set; } = 7;
}

/// <summary>Dados do catálogo de canais (modelo §3): só o módulo de plataforma mapeia estas tabelas (A-10).</summary>
public interface IMarketplaceCatalogDb
{
    DbSet<MarketplaceApp> MarketplaceApps { get; }

    DbSet<MarketplaceSellerIndexEntry> MarketplaceSellerIndex { get; }

    DbSet<MarketplaceAppQuota> MarketplaceAppQuotas { get; }

    DbSet<MarketplaceAppRefusal> MarketplaceAppRefusals { get; }

    DbSet<MarketplaceAccountFailure> MarketplaceAccountFailures { get; }

    DbSet<MarketplaceNoticeInboxEntry> MarketplaceNoticeInbox { get; }

    /// <summary>Conferência dos avisos perdidos, uma linha por aplicativo (MKT-01b2).</summary>
    DbSet<MarketplaceMissedNoticeRun> MarketplaceMissedNoticeRuns { get; }

    /// <summary>Origens confiáveis dos avisos por canal (MKT-00c3).</summary>
    DbSet<MarketplaceNoticeSourceList> MarketplaceNoticeSources { get; }

    /// <summary>Usuários de teste criados na conta do dono do aplicativo (MKT-000b1).</summary>
    DbSet<MarketplaceTestUser> MarketplaceTestUsers { get; }

    /// <summary>Cache de categorias dos canais (MKT-06b, R-07): escrito só pelo job de plataforma.</summary>
    DbSet<ChannelCategory> ChannelCategories { get; }

    /// <summary>Atributos das categorias em cache (MKT-06b).</summary>
    DbSet<ChannelCategoryFeature> ChannelCategoryAttributes { get; }

    /// <summary>Pedidos de leitura de categoria ao job de plataforma, um por (canal, categoria) (MKT-06b CA 2).</summary>
    DbSet<ChannelCategoryRequest> ChannelCategoryRequests { get; }

    /// <summary>Acesso ao catálogo para as escritas atômicas da cota (<c>ON CONFLICT</c>, <c>FOR UPDATE</c>).</summary>
    DatabaseFacade Database { get; }

    /// <summary>Para descartar o que ficou pendente depois de uma falha no meio da gravação do cache de categorias (revisão B2).</summary>
    Microsoft.EntityFrameworkCore.ChangeTracking.ChangeTracker ChangeTracker { get; }

    DbSet<Tenant> Tenants { get; }

    DbSet<TenantDomain> TenantDomains { get; }

    DbSet<AuditEntry> AuditEntries { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Regras puras do cadastro do aplicativo do canal (CA 3 e 10), separadas para o teste de unidade.</summary>
public static partial class MarketplaceAppRules
{
    public const int ClientIdMax = 80;
    public const int SecretMax = 512;
    public const int ReasonMin = 10;
    public const int ReasonMax = 300;

    /// <summary>Faixa aceita para os tetos de validade sobrescritos: de 1 minuto a 400 dias.</summary>
    public const int MinLifetimeSeconds = 60;
    public const int MaxLifetimeSeconds = 400 * 24 * 3600;

    [GeneratedRegex("^[a-z][a-z0-9]{1,31}$")]
    private static partial Regex ChannelPattern();

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex ClientIdPattern();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+$")]
    private static partial Regex HostPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex SellerPattern();

    public static bool IsChannel(string? value) => value is not null && ChannelPattern().IsMatch(value);

    public static bool IsClientId(string? value) => value is { Length: > 0 and <= ClientIdMax } && ClientIdPattern().IsMatch(value);

    public static bool IsSellerId(string? value) => value is { Length: > 0 and <= 40 } && SellerPattern().IsMatch(value);

    /// <summary>Segredo do aplicativo: de 8 a 512 caracteres visíveis, sem espaço nem caractere de controle.</summary>
    public static bool IsSecret(string? value) => value is { Length: >= 8 and <= SecretMax } && value.All(c => c > ' ' && c < 127);

    /// <summary>Texto livre curto (motivo da exceção do PKCE, motivo da liberação): de 10 a 300 caracteres, sem caractere de controle.</summary>
    public static bool IsReason(string? value) => value is { Length: >= ReasonMin and <= ReasonMax } && !value.Any(char.IsControl);

    /// <summary>
    /// URL de retorno (CA 3): <c>https</c>, exatamente no host de integrações da plataforma, porta padrão, sem usuário, consulta nem fragmento, no caminho
    /// <c>/oauth/{canal}/callback</c>. Qualquer outro domínio é recusado (nada de redirecionamento aberto).
    /// </summary>
    public static bool IsRedirectUri(string? value, string channel, string integrationsHost)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 500 || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme == Uri.UriSchemeHttps
            && uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo)
            && string.IsNullOrEmpty(uri.Query)
            && string.IsNullOrEmpty(uri.Fragment)
            && string.Equals(uri.IdnHost, integrationsHost, StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath == "/oauth/" + channel + "/callback"
            && value == uri.AbsoluteUri;
    }

    /// <summary>
    /// Regra de ativação (CA 10): o aplicativo só vai a <c>Active</c> com conector registrado e, quando o conector não declara PKCE, com a exceção registrada
    /// (motivo). Devolve o motivo da recusa ou nulo.
    /// </summary>
    public static string? ActivationRefusal(MarketplaceAppStatus target, bool connectorRegistered, bool supportsPkce, string? pkceExceptionReason, bool hasSecret, bool hasClientId)
    {
        if (target is not (MarketplaceAppStatus.Active or MarketplaceAppStatus.Testing))
        {
            return null;
        }

        if (!hasClientId || !hasSecret)
        {
            return "Informe o client_id e o segredo antes de pôr o aplicativo em teste ou ativo.";
        }

        if (!connectorRegistered)
        {
            return "Este canal ainda não tem conector nesta versão do sistema.";
        }

        if (target == MarketplaceAppStatus.Active && !supportsPkce && !IsReason(pkceExceptionReason))
        {
            return "O conector deste canal não usa PKCE. Para ativar, registre a exceção com o motivo.";
        }

        return null;
    }

    /// <summary>
    /// Host sob o domínio da plataforma (MKT-00c1 CA 6, S-5): só nome de host em minúsculas (sem esquema, porta, usuário, caminho nem caractere fora de
    /// <c>[a-z0-9.-]</c>), terminado em <c>.{domínio}</c> e com ao menos um rótulo antes dele. Domínio próprio do cliente, o próprio domínio e as formas
    /// parecidas (<c>x.bemaquiapp.com.br.outro.com</c>, <c>xbemaquiapp.com.br</c>) são recusados.
    /// </summary>
    public static bool IsUnderPlatformDomain(string? host, string? platformDomain)
    {
        var domain = platformDomain?.Trim().Trim('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(domain) || host is not { Length: > 0 and <= 253 } || !HostPattern().IsMatch(host))
        {
            return false;
        }

        return host.Length > domain.Length + 1 && host.EndsWith("." + domain, StringComparison.Ordinal);
    }

    public static bool IsLifetime(int? seconds) => seconds is null or (>= MinLifetimeSeconds and <= MaxLifetimeSeconds);
}
