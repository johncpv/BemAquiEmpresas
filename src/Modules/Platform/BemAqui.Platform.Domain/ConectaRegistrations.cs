using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

public enum ConectaRegistrationStatus
{
    /// <summary>Hash gravado, falta a confirmação do Conecta (o pendente já é aceito).</summary>
    Pending,
    Active,
    Revoked,
}

/// <summary>
/// Registro deste ambiente do BemAqui Empresas no Conecta (<c>catalog.conecta_registrations</c>, INT-05). Guarda só o SHA-256 do
/// <c>client_secret</c>, que nasce e fica no Conecta. Na rotação, o pendente é aceito desde a gravação e o anterior por 10 min depois da
/// confirmação (CA 16 e 17).
/// </summary>
public sealed class ConectaRegistration : Entity
{
    public static readonly TimeSpan PreviousOverlap = TimeSpan.FromMinutes(10);

    public Guid ConectaEnvironmentId { get; init; }

    public required string Host { get; set; }

    public ConectaRegistrationStatus Status { get; private set; } = ConectaRegistrationStatus.Pending;

    [ProtectedSecret]
    public string? SecretHash { get; private set; }

    [ProtectedSecret]
    public string? PendingSecretHash { get; private set; }

    [ProtectedSecret]
    public string? PreviousSecretHash { get; private set; }

    public DateTimeOffset? PreviousValidUntil { get; private set; }

    [ProtectedSecret]
    public string? ConfirmTokenCipher { get; private set; }

    public DateTimeOffset? ConfirmBefore { get; private set; }

    public string StartUrl { get; private set; } = string.Empty;

    public string RedirectUri { get; private set; } = string.Empty;

    public string WebhookUrl { get; private set; } = string.Empty;

    public DateTimeOffset RegisteredAt { get; init; }

    public Guid? RegisteredByAdminId { get; init; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    public DateTimeOffset? RotatedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public Guid? RevokedByAdminId { get; private set; }

    public bool AwaitingConfirmation => Status != ConectaRegistrationStatus.Revoked && PendingSecretHash is not null;

    /// <summary>Resposta do <c>register</c> do Conecta: o hash novo fica pendente (registro novo ou rotação) até a confirmação.</summary>
    public void Receive(string secretHash, string confirmTokenCipher, DateTimeOffset confirmBefore, string startUrl, string redirectUri, string webhookUrl, DateTimeOffset now)
    {
        if (Status == ConectaRegistrationStatus.Revoked)
        {
            throw new InvalidOperationException("Registro revogado não recebe credencial nova.");
        }

        if (Status == ConectaRegistrationStatus.Active)
        {
            RotatedAt = now;
        }

        PendingSecretHash = secretHash;
        ConfirmTokenCipher = confirmTokenCipher;
        ConfirmBefore = confirmBefore;
        StartUrl = startUrl;
        RedirectUri = redirectUri;
        WebhookUrl = webhookUrl;
    }

    /// <summary>O Conecta confirmou: o pendente vira o atual; o atual de antes vale mais 10 min (pedidos em andamento).</summary>
    public void Confirm(DateTimeOffset now)
    {
        if (PendingSecretHash is null || Status == ConectaRegistrationStatus.Revoked)
        {
            return;
        }

        if (SecretHash is not null)
        {
            PreviousSecretHash = SecretHash;
            PreviousValidUntil = now + PreviousOverlap;
        }

        SecretHash = PendingSecretHash;
        PendingSecretHash = null;
        ConfirmTokenCipher = null;
        ConfirmBefore = null;
        ConfirmedAt = now;
        Status = ConectaRegistrationStatus.Active;
    }

    public void Revoke(Guid? adminId, DateTimeOffset now)
    {
        Status = ConectaRegistrationStatus.Revoked;
        SecretHash = PendingSecretHash = PreviousSecretHash = ConfirmTokenCipher = null;
        PreviousValidUntil = ConfirmBefore = null;
        RevokedAt = now;
        RevokedByAdminId = adminId;
    }

    /// <summary>A confirmação pendente passou do prazo do Conecta (<c>ConfirmBefore</c>): a tela pede "Rotacionar".</summary>
    public bool ConfirmationExpired(DateTimeOffset now) => AwaitingConfirmation && ConfirmBefore is { } before && before <= now;

    /// <summary>
    /// Hashes aceitos no <c>/oauth/token</c> agora (CA 17). Revisão de segurança B1: depois do <c>ConfirmBefore</c>, o pendente só continua aceito
    /// no primeiro registro (sem hash atual); numa rotação vencida, só o atual vale até alguém rotacionar de novo.
    /// </summary>
    public IEnumerable<string> AcceptedHashes(DateTimeOffset now)
    {
        if (Status == ConectaRegistrationStatus.Revoked)
        {
            yield break;
        }

        if (SecretHash is not null)
        {
            yield return SecretHash;
        }

        if (PendingSecretHash is not null && (SecretHash is null || !ConfirmationExpired(now)))
        {
            yield return PendingSecretHash;
        }

        if (PreviousSecretHash is not null && PreviousValidUntil > now)
        {
            yield return PreviousSecretHash;
        }
    }
}

/// <summary>
/// Prova de domínio do registro (<c>catalog.conecta_registration_proofs</c>, INT-05 CA 15): o Conecta busca o <c>binding</c> no host da
/// prova, uma vez, em até 2 min. Guarda só o hash do <c>proofId</c>.
/// </summary>
public sealed class ConectaRegistrationProof : Entity
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    public required string ProofHash { get; init; }

    public required string Host { get; init; }

    [ProtectedSecret]
    public required string Binding { get; init; }

    public Guid AdminId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? UsedAt { get; set; }
}
