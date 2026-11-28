using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Security;

namespace BemAqui.Parties.Application;

/// <summary>
/// Pepper do HMAC do código de identidade (INT-04, revisão de segurança): derivado por HKDF do segredo do servidor <c>Auth:SigningKey</c> (o mesmo
/// mecanismo de segredo da assinatura dos tokens, obrigatório fora de Development), com rótulo próprio, então não é a chave dos tokens e nunca fica no
/// banco. Trocar o segredo só invalida os desafios pendentes (10 min). Nunca vai para log.
/// </summary>
public sealed class IdentityCodePepper(TokenSigning signing)
{
    private const string Info = "bemaqui/identity-code-pepper/v1";

    private readonly byte[] key = HKDF.DeriveKey(HashAlgorithmName.SHA256, signing.Key.Key, 32, [], Encoding.UTF8.GetBytes(Info));

    public ReadOnlySpan<byte> Key => key;

    public override string ToString() => nameof(IdentityCodePepper);
}
