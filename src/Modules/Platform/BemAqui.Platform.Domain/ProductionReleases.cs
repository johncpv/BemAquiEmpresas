using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>Situação do pedido de liberação (ADR 0064 §1).</summary>
public enum ProductionReleaseStatus
{
    /// <summary>Aguardando o BemAqui (um por tipo e tenant).</summary>
    Pending,

    /// <summary>Aprovado: a marca foi ligada.</summary>
    Approved,

    /// <summary>Recusado pelo super admin, com o motivo.</summary>
    Refused,

    /// <summary>Caiu: a credencial, o certificado ou a configuração mudou depois do pedido (impressão digital diferente).</summary>
    Invalidated,

    /// <summary>A liberação foi suspensa pela plataforma (freio de emergência), com o motivo.</summary>
    Suspended,
}

/// <summary>
/// Pedido de liberação da cobrança real ou da emissão fiscal (<c>catalog.production_release_requests</c>, LIB-01, ADR 0064): quem pediu no tenant, a
/// evidência fotografada (JSON sem segredo), a impressão digital da credencial e do certificado e a decisão do super admin. <see cref="Manual"/> marca a
/// linha criada pela suspensão de uma liberação feita por SQL, sem pedido.
/// </summary>
public sealed class ProductionReleaseRequest : Entity
{
    public Guid TenantId { get; init; }

    /// <summary><c>bank</c> ou <c>fiscal</c> (<c>ProductionReleaseKinds</c>, ADR 0064).</summary>
    public required string Kind { get; init; }

    /// <summary>Número legível do pedido ("pedido nº 12"), sequencial no catálogo.</summary>
    public long Number { get; init; }

    public ProductionReleaseStatus Status { get; private set; } = ProductionReleaseStatus.Pending;

    /// <summary>Conta do Inter (banco) de onde veio o pedido; nulo no fiscal.</summary>
    public Guid? SubjectId { get; init; }

    public string? SubjectName { get; init; }

    /// <summary>JSONB: as pré-condições e os fatos do momento do pedido, sem segredo.</summary>
    public string Evidence { get; init; } = "{}";

    /// <summary>SHA-256 da credencial, do certificado e da configuração no momento do pedido.</summary>
    public string Fingerprint { get; init; } = string.Empty;

    public bool Manual { get; init; }

    public DateTimeOffset RequestedAt { get; init; }

    public Guid? RequestedByUserId { get; init; }

    public string? RequestedByName { get; init; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public Guid? DecidedByAdminId { get; private set; }

    /// <summary>Motivo da recusa (obrigatório) ou da queda do pedido.</summary>
    public string? DecisionReason { get; private set; }

    public DateTimeOffset? SuspendedAt { get; private set; }

    public Guid? SuspendedByAdminId { get; private set; }

    public string? SuspensionReason { get; private set; }

    /// <summary>Ambiente fiscal antes da aprovação (LIB-02): a suspensão volta a ele.</summary>
    public string? PreviousValue { get; set; }

    public static ProductionReleaseRequest ManualSuspension(Guid tenantId, string kind, DateTimeOffset at, Guid adminId, string reason) =>
        new ProductionReleaseRequest { TenantId = tenantId, Kind = kind, Manual = true, RequestedAt = at, Evidence = "{}" }.WithSuspension(at, adminId, reason);

    public void Approve(DateTimeOffset at, Guid adminId)
    {
        Status = ProductionReleaseStatus.Approved;
        DecidedAt = at;
        DecidedByAdminId = adminId;
    }

    public void Refuse(DateTimeOffset at, Guid adminId, string reason)
    {
        Status = ProductionReleaseStatus.Refused;
        DecidedAt = at;
        DecidedByAdminId = adminId;
        DecisionReason = reason;
    }

    /// <summary>O pedido caiu (impressão digital diferente); <paramref name="adminId"/> nulo quando caiu na tela do tenant.</summary>
    public void Invalidate(DateTimeOffset at, Guid? adminId, string reason)
    {
        Status = ProductionReleaseStatus.Invalidated;
        DecidedAt = at;
        DecidedByAdminId = adminId;
        DecisionReason = reason;
    }

    public void Suspend(DateTimeOffset at, Guid adminId, string reason) => WithSuspension(at, adminId, reason);

    private ProductionReleaseRequest WithSuspension(DateTimeOffset at, Guid adminId, string reason)
    {
        Status = ProductionReleaseStatus.Suspended;
        SuspendedAt = at;
        SuspendedByAdminId = adminId;
        SuspensionReason = reason;
        return this;
    }
}

/// <summary>
/// Documento fotografado no pedido (<c>catalog.production_release_documents</c>, LIB-02 CA 3): no fiscal, o PDF "Baixar para a contadora" do momento do pedido,
/// para o super admin conferir o que a empresa marcou como conferido. Tabela própria para a fila e o histórico não carregarem o arquivo.
/// </summary>
public sealed class ProductionReleaseDocument : Entity
{
    public Guid RequestId { get; init; }

    public required byte[] Content { get; init; }

    public required string FileName { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}
