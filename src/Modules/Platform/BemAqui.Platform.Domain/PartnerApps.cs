using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>Situação do aplicativo parceiro (ADR 0058 §2). Gravada como texto.</summary>
public enum PartnerAppStatus
{
    Draft,
    Testing,
    Certifying,
    Homologated,
    Suspended,
}

/// <summary>Credencial do aplicativo: de teste (sandbox, INT-12) ou de produção (ADR 0058 §3).</summary>
public enum PartnerAppEnvironment
{
    Test,
    Production,
}

/// <summary>
/// Aplicativo parceiro cadastrado pela plataforma (<c>catalog.partner_apps</c>, ADR 0058 §3). O esquema já tem tudo o que a INT-11 grava pela tela: nome,
/// descrição, logo, contato técnico, URIs de retorno exatas, início da conexão, avisos, escopos e tipos permitidos e a situação com o motivo. O ERP lê daqui a
/// definição do aplicativo (INT-06a-2); a tela é a Plataforma → Aplicativos parceiros (INT-11). Não é <c>IAuditable</c>: a auditoria é explícita, escrita pelo
/// serviço da plataforma, para nunca gravar os bytes do logo (INT-11 CA 23).
/// </summary>
public sealed class PartnerApp : Entity
{
    public required string ClientId { get; init; }

    public required string Name { get; set; }

    public string Description { get; set; } = string.Empty;

    /// <summary>Logo enviado na tela da plataforma: só PNG ou JPEG, conferidos pela assinatura e pelas dimensões (INT-11 CA 8).</summary>
    public byte[]? Logo { get; set; }

    public string? LogoContentType { get; set; }

    public string TechnicalContactName { get; set; } = string.Empty;

    public string TechnicalContactEmail { get; set; } = string.Empty;

    public string? TechnicalContactPhone { get; set; }

    /// <summary>URIs de retorno exatas, só <c>https</c> (comparação caractere a caractere).</summary>
    public string[] RedirectUris { get; set; } = [];

    /// <summary>Página do aplicativo onde a conexão começa (PKCE): obrigatória e em <c>https</c>.</summary>
    public string StartUrl { get; set; } = string.Empty;

    public bool RequiresPairing { get; set; }

    public string WebhookUrl { get; set; } = string.Empty;

    public string[] WebhookAllowedHosts { get; set; } = [];

    public string[] AllowedScopes { get; set; } = [];

    public string[] EventTypes { get; set; } = [];

    public PartnerAppStatus Status { get; set; } = PartnerAppStatus.Draft;

    public string? StatusReason { get; set; }

    public DateTimeOffset? StatusChangedAt { get; set; }

    public Guid? StatusChangedByAdminId { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedByAdminId { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Versão da linha (o <c>xmin</c> do PostgreSQL, coluna de sistema): toda escrita pela tela confere a versão lida (INT-11 CA 11).</summary>
    public uint Version { get; set; }

    /// <summary>Já saiu de Rascunho alguma vez (o banco grava a data e não a deixa voltar a nula): a alteração passa a exigir 2FA (INT-11 CA 7).</summary>
    public bool EverPromoted => StatusChangedAt is not null;

    /// <summary>Só o Rascunho que nunca saiu de Rascunho é apagado (o gatilho do catálogo confere o mesmo).</summary>
    public bool IsDiscardable => Status == PartnerAppStatus.Draft && StatusChangedAt is null;

    /// <summary>Muda a situação com o motivo e quem mudou; a data é do banco (gatilho), aqui só a cópia em memória.</summary>
    public void MoveTo(PartnerAppStatus status, string? reason, Guid adminId, DateTimeOffset now)
    {
        Status = status;
        StatusReason = reason;
        StatusChangedByAdminId = adminId;
        StatusChangedAt = now;
        UpdatedAt = now;
    }
}

/// <summary>
/// Hash de um segredo do aplicativo (<c>catalog.partner_app_secrets</c>): só o SHA-256, por ambiente. Na troca, o anterior ganha <see cref="ExpiresAt"/> 24 h
/// à frente (sobreposição); revogado, para na hora. O vencimento é conferido na hora da autenticação.
/// </summary>
public sealed class PartnerAppSecret : Entity
{
    public static readonly TimeSpan RotationOverlap = TimeSpan.FromHours(24);

    public Guid PartnerAppId { get; init; }

    public PartnerAppEnvironment Environment { get; init; }

    [ProtectedSecret]
    public required string SecretHash { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedByAdminId { get; init; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public Guid? RevokedByAdminId { get; set; }
}

/// <summary>Liberação do aplicativo para uma empresa (<c>catalog.tenant_partner_apps</c>): a linha existe = liberado.</summary>
public sealed class TenantPartnerApp : Entity
{
    public Guid TenantId { get; init; }

    public Guid PartnerAppId { get; init; }

    public DateTimeOffset ReleasedAt { get; init; }

    public Guid? ReleasedByAdminId { get; init; }
}

/// <summary>
/// Retirada da liberação ainda não confirmada no banco do tenant (<c>catalog.partner_app_withdrawals</c>, INT-11 CA 18 e T12): nasce na retirada e é fechada
/// quando a revogação das conexões é confirmada (no pedido ou pelo job). Enquanto aberta, liberar de novo a mesma empresa é recusado.
/// </summary>
public sealed class PartnerAppWithdrawal : Entity
{
    public Guid PartnerAppId { get; init; }

    public Guid TenantId { get; init; }

    public DateTimeOffset WithdrawnAt { get; init; }

    public Guid? WithdrawnByAdminId { get; init; }

    public DateTimeOffset? ConfirmedAt { get; set; }
}

/// <summary>
/// Item manual (ou a parte manual do teste guiado) do checklist de homologação marcado pelo super admin (<c>catalog.partner_app_checklist_marks</c>, INT-17 CA 3):
/// um por aplicativo e item, com quem marcou, quando e a observação. Desmarcar apaga a linha; marcar e desmarcar ficam na auditoria do catálogo.
/// </summary>
public sealed class PartnerAppChecklistMark : Entity
{
    public const int MaxItemLength = 8;
    public const int MaxNoteLength = 300;

    public Guid PartnerAppId { get; init; }

    /// <summary>Número do item no plano §8 (ex.: "11", "8b").</summary>
    public required string Item { get; init; }

    public required string Note { get; init; }

    public DateTimeOffset MarkedAt { get; init; }

    public Guid MarkedByAdminId { get; init; }
}

/// <summary>Segredo do aplicativo vivo: sem revogação e dentro do vencimento.</summary>
public static class PartnerAppSecretRules
{
    public static bool IsLive(this PartnerAppSecret secret, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return secret.RevokedAt is null && (secret.ExpiresAt is null || secret.ExpiresAt > now);
    }
}
