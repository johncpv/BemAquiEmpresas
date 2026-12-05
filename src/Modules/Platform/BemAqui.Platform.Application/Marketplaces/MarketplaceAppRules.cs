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

    /// <summary>Por quanto tempo o segredo anterior do aplicativo vale junto do novo depois de "Trocar segredo" (MKT-00b2 CA 12), em horas.</summary>
    public int SecretOverlapHours { get; set; } = 168;

    /// <summary>Prazo da saída da empresa (MKT-00b2 CA 19, S-12, premissa de 30 dias): empresa suspensa ou com o módulo desligado por este tempo tem o acesso encerrado.</summary>
    public int ExitGraceDays { get; set; } = 30;
}

/// <summary>Dados do catálogo de canais (modelo §3): só o módulo de plataforma mapeia estas tabelas (A-10).</summary>
public interface IMarketplaceCatalogDb
{
    DbSet<MarketplaceApp> MarketplaceApps { get; }

    DbSet<MarketplaceSellerIndexEntry> MarketplaceSellerIndex { get; }

    DbSet<MarketplaceAppQuota> MarketplaceAppQuotas { get; }

    DbSet<MarketplaceAppRefusal> MarketplaceAppRefusals { get; }

    DbSet<MarketplaceAccountFailure> MarketplaceAccountFailures { get; }

    /// <summary>Acesso ao catálogo para as escritas atômicas da cota (<c>ON CONFLICT</c>, <c>FOR UPDATE</c>).</summary>
    DatabaseFacade Database { get; }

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

    public static bool IsLifetime(int? seconds) => seconds is null or (>= MinLifetimeSeconds and <= MaxLifetimeSeconds);
}
