using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace BemAqui.Marketplaces.Application.Authorization;

/// <summary>O que o <c>state</c> carrega (CA 9): tenant, usuário, canal e 256 bits aleatórios. A validade vai na própria proteção.</summary>
public sealed record OAuthStatePayload(Guid TenantId, Guid UserId, string Channel, string Nonce);

/// <summary>
/// O <c>state</c> da autorização de conta de canal (MKT-00b1 CA 9): 256 bits aleatórios com tenant, usuário e canal, <b>assinado e cifrado</b> pelo Data
/// Protection com propósito próprio e validade (<see cref="ITimeLimitedDataProtector"/>), nunca com a chave do JWT (um <c>state</c> jamais vale como sessão).
/// O roteador central (MKT-00c1) só lê o tenant daqui; o ERP consome a linha de <c>oauth_states</c> pelo SHA-256 (uso único).
/// </summary>
public sealed class OAuthStateCodec(IDataProtectionProvider provider)
{
    /// <summary>Propósito fixo: mudar invalida os inícios em andamento (10 minutos), nada mais.</summary>
    public const string Purpose = "bemaqui.marketplaces.oauth-state.v1";

    /// <summary>Teto do tamanho do <c>state</c> aceito na volta (o gerado tem cerca de 250 caracteres).</summary>
    public const int MaxLength = 1024;

    private ITimeLimitedDataProtector Protector => provider.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    public string Create(Guid tenantId, Guid userId, string channel, DateTimeOffset expiresAt)
    {
        var nonce = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var text = string.Join('|', tenantId.ToString("N"), userId.ToString("N"), channel, nonce);
        return Protector.Protect(text, expiresAt);
    }

    /// <summary>O conteúdo do <c>state</c>, ou nulo se foi adulterado, venceu, é de outro propósito ou está fora da forma.</summary>
    public OAuthStatePayload? Read(string? state)
    {
        if (string.IsNullOrEmpty(state) || state.Length > MaxLength)
        {
            return null;
        }

        string text;
        try
        {
            text = Protector.Unprotect(state, out _);
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }

        var parts = text.Split('|');
        return parts.Length == 4
            && Guid.TryParseExact(parts[0], "N", out var tenant)
            && Guid.TryParseExact(parts[1], "N", out var user)
            && parts[3].Length == 43
                ? new OAuthStatePayload(tenant, user, parts[2], parts[3])
                : null;
    }

    /// <summary>SHA-256 em hexadecimal minúsculo: o que vai para o banco no lugar do <c>state</c> e do cookie de início.</summary>
    public static string Hash(string value) => OpaqueToken.Hash(value);

    /// <summary>Compara dois hashes em tempo constante.</summary>
    public static bool SameHash(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}

/// <summary>
/// PKCE (RFC 7636, CA 10): verificador de 256 bits em base64url (43 caracteres) e desafio <c>S256</c> = base64url(SHA-256(verificador)).
/// </summary>
public static class Pkce
{
    public const string Method = "S256";

    public static string NewVerifier() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string Challenge(string verifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(verifier);
        return WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    }

    /// <summary>Formato do verificador (RFC 7636 §4.1): de 43 a 128 caracteres de <c>[A-Za-z0-9-._~]</c>.</summary>
    public static bool IsVerifier(string? value) =>
        value is { Length: >= 43 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~');
}
