using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Security;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>
/// Hash do telefone na auditoria do opt-out de WhatsApp (ATD-06a CA 11, revisão de segurança E4): HMAC-SHA256 com pepper do servidor, derivado por HKDF de
/// <c>Auth:SigningKey</c> com rótulo próprio, como o código de identidade da INT-04 (<c>IdentityCodePepper</c>). Sem o segredo, o hash não é revertido por
/// força bruta nos poucos telefones possíveis (o SHA-256 sem chave era). O prefixo <c>h1:</c> separa os registros novos dos antigos, que ficam como estão
/// (auditoria não é reescrita). Nunca vai para log.
/// </summary>
public sealed class PhoneAuditHash(TokenSigning signing)
{
    public const string Prefix = "h1:";
    private const string Info = "bemaqui/audit-phone-hash/v1";

    private readonly byte[] key = HKDF.DeriveKey(HashAlgorithmName.SHA256, signing.Key.Key, 32, [], Encoding.UTF8.GetBytes(Info));

    /// <summary>Hash do telefone (E.164) da empresa: <c>h1:</c> + 32 hexa do HMAC de tenant e telefone.</summary>
    public string Of(Guid tenantId, string phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        return Prefix + Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(tenantId.ToString("N") + ":phone:" + phone)))[..32];
    }

    public override string ToString() => nameof(PhoneAuditHash);
}
