using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Conecta;

/// <summary>Seção <c>Integrations:Conecta</c>, na parte do registro do ambiente (INT-05). Nada aqui é segredo.</summary>
public sealed class ConectaRegistrationOptions
{
    public const string Section = "Integrations:Conecta";

    public const string DefaultRegistrationUrl = "https://api.atende.bemaquiapp.com.br/api/v1/erp-environments/register";

    /// <summary>Rota de registro do Conecta; a confirmação é a mesma com <c>/confirm</c>.</summary>
    public string RegistrationUrl { get; set; } = DefaultRegistrationUrl;

    /// <summary>Os endereços que o Conecta devolve (início, retorno e avisos) têm de terminar neste sufixo (CA 16).</summary>
    public string TrustedHostSuffix { get; set; } = ".bemaquiapp.com.br";

    public string ClientId { get; set; } = "conecta";

    /// <summary>Só para mostrar "Configuração antiga (variável do servidor)" (CA 13); quem confere o segredo é o Identity.</summary>
    public string ClientSecretHash { get; set; } = string.Empty;

    public string ConfirmUrl => RegistrationUrl.TrimEnd('/') + "/confirm";
}

/// <summary>Regras puras do registro (INT-05), iguais às do Conecta: código, <c>binding</c> da prova e conferência da resposta.</summary>
public static class ConectaRegistrationRules
{
    /// <summary>Mesmo alfabeto do código de pareamento (sem 0, O, 1, I e L).</summary>
    public const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public const string BindingPrefix = "bq-conecta-reg-v1|";

    /// <summary><c>XXXX-XXXX-XXXX</c>: aceita minúsculas, espaços nas pontas e sem os hífens; null fora do formato.</summary>
    public static string? NormalizeCode(string? code)
    {
        var text = (code ?? string.Empty).Trim().ToUpperInvariant().Replace("-", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
        if (text.Length != 12 || text.Any(c => !Alphabet.Contains(c, StringComparison.Ordinal)))
        {
            return null;
        }

        return text[..4] + "-" + text[4..8] + "-" + text[8..];
    }

    /// <summary>
    /// <c>hex(HMAC-SHA256(chave = código sem hífens, "bq-conecta-reg-v1|{proofId}|{host}"))</c> (CA 6): só quem tem o código e iniciou a prova
    /// naquele host sabe calcular; o código não sai do <c>binding</c>.
    /// </summary>
    public static string Binding(string normalizedCode, string proofId, string host)
    {
        ArgumentNullException.ThrowIfNull(normalizedCode);
        var key = Encoding.UTF8.GetBytes(normalizedCode.Replace("-", string.Empty, StringComparison.Ordinal));
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(BindingPrefix + proofId + "|" + host)));
    }

    public static bool IsSecretHash(string? hash) =>
        hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    /// <summary>URL devolvida pelo Conecta (CA 16): <c>https</c>, porta 443, sem usuário, host no sufixo confiável. Null = aceita.</summary>
    public static string? CheckUrl(string? url, string trustedSuffix)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return "endereço que não é https na porta 443";
        }

        var suffix = (trustedSuffix ?? string.Empty).Trim().ToLowerInvariant();
        if (suffix.Length < 4 || !suffix.StartsWith('.') || !uri.Host.ToLowerInvariant().EndsWith(suffix, StringComparison.Ordinal))
        {
            return "endereço fora de " + suffix;
        }

        return null;
    }
}

/// <summary>Tabelas do registro no catálogo.</summary>
public interface IConectaRegistrationDb
{
    DbSet<ConectaRegistration> ConectaRegistrations { get; }

    DbSet<ConectaRegistrationProof> ConectaRegistrationProofs { get; }

    DbSet<Tenant> Tenants { get; }

    DbSet<TenantDomain> TenantDomains { get; }

    DbSet<AuditEntry> AuditEntries { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public sealed record ConectaRegisterRequest(string Code, string Host, string ProofId, string ErpLabel);

public sealed record ConectaRegisterResponse(Guid EnvironmentId, string ClientId, string ClientSecretSha256, string ConfirmToken, DateTimeOffset ConfirmBefore,
    string RedirectUri, string StartUrl, string WebhookUrl)
{
    /// <summary>Nunca o token na representação.</summary>
    public override string ToString() => "ConectaRegisterResponse { environment = " + EnvironmentId + " }";
}

/// <summary>Resultado de uma chamada ao Conecta: o valor, o código de erro que o Conecta devolveu (só os conhecidos) ou falha de comunicação.</summary>
public sealed record ConectaCall<T>(T? Value, string? ErrorCode)
{
    public bool Ok => ErrorCode is null;

    public static ConectaCall<T> Failed(string code) => new(default, code);
}

/// <summary>Cliente do registro no Conecta (Infrastructure): só <c>https</c>, só IP público, sem redirecionamento, 10 s; corpo fora do log.</summary>
public interface IConectaRegistrationClient
{
    Task<ConectaCall<ConectaRegisterResponse>> RegisterAsync(string url, ConectaRegisterRequest request, CancellationToken cancellationToken);

    Task<ConectaCall<bool>> ConfirmAsync(string url, Guid environmentId, string confirmToken, CancellationToken cancellationToken);
}
