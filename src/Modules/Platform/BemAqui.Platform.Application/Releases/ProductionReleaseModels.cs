using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Releases;

public interface IProductionReleasesDb
{
    DbSet<Tenant> Tenants { get; }

    DbSet<ProductionReleaseRequest> ProductionReleaseRequests { get; }

    DbSet<ProductionReleaseDocument> ProductionReleaseDocuments { get; }

    DbSet<PlatformAdmin> PlatformAdmins { get; }

    DbSet<AuditEntry> AuditEntries { get; }

    Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade Database { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>Situação da liberação na tela (LIB-01 CA 1 e 7; ADR 0064 §5).</summary>
public static class ProductionReleaseStates
{
    public const string NotReleased = BemAqui.BuildingBlocks.Integration.Overview.ProductionReleaseStateCodes.NotReleased;
    public const string Pending = BemAqui.BuildingBlocks.Integration.Overview.ProductionReleaseStateCodes.Pending;
    public const string Released = BemAqui.BuildingBlocks.Integration.Overview.ProductionReleaseStateCodes.Released;

    /// <summary>Marca ligada por SQL, sem pedido registrado (o caso do tenant <c>bemaqui</c> em 14/12/2026).</summary>
    public const string ReleasedWithoutRequest = BemAqui.BuildingBlocks.Integration.Overview.ProductionReleaseStateCodes.ReleasedWithoutRequest;

    public const string Refused = BemAqui.BuildingBlocks.Integration.Overview.ProductionReleaseStateCodes.Refused;
    public const string Suspended = BemAqui.BuildingBlocks.Integration.Overview.ProductionReleaseStateCodes.Suspended;
}

/// <summary>Bloco "Cobrança real" (ou "Emissão com valor fiscal") na tela do tenant: situação, pré-condições de agora e se o usuário pode pedir.</summary>
public sealed record ProductionReleaseView(
    string Kind,
    string State,
    string? Reason,
    string? Notice,
    long? Number,
    DateTimeOffset? RequestedAt,
    string? RequestedByName,
    DateTimeOffset? DecidedAt,
    string? PendingSubjectName,
    IReadOnlyList<ProductionReleaseCheck> Checks,
    bool Ready,
    bool IsOwner,
    bool CanRequest,
    string Acknowledgement);

/// <summary>Pedir a liberação (LIB-01 CA 2): a conta de origem (banco) e a ciência marcada.</summary>
public sealed record ProductionReleaseRequestInput(Guid? BankAccountId, bool Acknowledged);

/// <summary>Pedido da emissão com valor fiscal (LIB-02): só a ciência; vale para o tenant inteiro.</summary>
public sealed record FiscalProductionReleaseInput(bool Acknowledged);

/// <summary>Um pedido no painel da plataforma, com a evidência do momento do pedido.</summary>
public sealed record PlatformReleaseRequestRow(
    Guid Id,
    long Number,
    string TenantKey,
    string TenantName,
    string Kind,
    string Status,
    bool Manual,
    DateTimeOffset RequestedAt,
    string? RequestedByName,
    string? SubjectName,
    DateTimeOffset? DecidedAt,
    string? DecidedByEmail,
    string? DecisionReason,
    DateTimeOffset? SuspendedAt,
    string? SuspendedByEmail,
    string? SuspensionReason,
    IReadOnlyList<ProductionReleaseCheck> Checks,
    IReadOnlyList<ProductionReleaseFact> Facts,
    bool HasDocument);

/// <summary>Um tipo de liberação na aba "Liberações" do tenant: a marca, a situação e o pedido pendente.</summary>
public sealed record PlatformReleaseKindView(string Kind, string Label, bool Released, string State, string? Reason, PlatformReleaseRequestRow? Pending);

/// <summary>Aba "Liberações" do tenant (LIB-01 CA 4).</summary>
public sealed record PlatformTenantReleases(string TenantKey, bool IsSandbox, IReadOnlyList<PlatformReleaseKindView> Kinds, IReadOnlyList<PlatformReleaseRequestRow> History);

/// <summary>PDF guardado no pedido (LIB-02 CA 3).</summary>
public sealed record ProductionReleaseDocumentFile(byte[] Content, string FileName);

public sealed record ApproveReleaseRequest(string? TotpCode);

public sealed record RefuseReleaseRequest(string? Reason, string? TotpCode);

public sealed record SuspendReleaseRequest(string? Reason, string? TotpCode);

/// <summary>Regras puras da liberação (LIB-01; ADR 0064): situação, motivo, ciência e as pré-condições que valem só no pedido.</summary>
public static class ProductionReleaseRules
{
    public const int MinReason = 10;
    public const int MaxReason = 300;

    /// <summary>Teto de pedidos por tipo e tenant em 24 horas (ADR 0064 §1).</summary>
    public const int DailyLimit = 5;

    /// <summary>Teto do PDF gravado com o pedido (LIB-02 CA 3): 2 MiB; acima disso o pedido é recusado.</summary>
    public const int MaxDocumentBytes = 2 * 1024 * 1024;

    /// <summary>Pré-condição conferida só no pedido: "Testar conexão" nas últimas 24 horas (a aprovação pode vir depois de um dia).</summary>
    public const string TestRecentCode = ProductionReleaseCheckCodes.TestRecent;

    public static readonly IReadOnlySet<string> RequestTimeOnly = new HashSet<string>(StringComparer.Ordinal) { TestRecentCode };

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Acknowledgement(string kind) => kind == ProductionReleaseKinds.Fiscal
        ? "A partir da liberação, as notas emitidas têm valor fiscal."
        : "A partir da liberação, os boletos são cobrança de verdade.";

    /// <summary>Motivo de recusa e de suspensão: 10 a 300 caracteres, sem espaço nas pontas.</summary>
    public static Error? ReasonProblem(string? reason)
    {
        var text = reason?.Trim();
        return text is { Length: >= MinReason and <= MaxReason }
            ? null
            : Error.Validation(Error.Codes.Validation, "Escreva o motivo com 10 a 300 caracteres.", new Dictionary<string, string[]> { ["reason"] = ["Escreva o motivo com 10 a 300 caracteres."] });
    }

    /// <summary>A evidência de agora ainda permite aprovar: tudo atendido, menos o que só vale no pedido.</summary>
    public static IReadOnlyList<ProductionReleaseCheck> MissingAtApproval(ProductionReleaseEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        return evidence.Checks.Where(c => !c.Ok && !RequestTimeOnly.Contains(c.Code)).ToList();
    }

    /// <summary>
    /// Situação a partir da marca e dos pedidos (mais recentes primeiro): marca ligada é "Liberada" (com o pedido aprovado) ou "Liberada (sem pedido registrado)";
    /// desligada, vale o pendente, senão a última decisão (recusa ou suspensão); pedido que caiu ou aprovado desligado por fora volta a "Não liberada".
    /// </summary>
    public static (string State, ProductionReleaseRequest? Row) StateOf(bool released, IReadOnlyList<ProductionReleaseRequest> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (released)
        {
            var approved = rows.FirstOrDefault(r => r.Status == ProductionReleaseStatus.Approved);
            return approved is null ? (ProductionReleaseStates.ReleasedWithoutRequest, null) : (ProductionReleaseStates.Released, approved);
        }

        if (rows.FirstOrDefault(r => r.Status == ProductionReleaseStatus.Pending) is { } pending)
        {
            return (ProductionReleaseStates.Pending, pending);
        }

        var last = rows.OrderByDescending(LastChange).FirstOrDefault();
        return last?.Status switch
        {
            ProductionReleaseStatus.Refused => (ProductionReleaseStates.Refused, last),
            ProductionReleaseStatus.Suspended => (ProductionReleaseStates.Suspended, last),
            _ => (ProductionReleaseStates.NotReleased, last),
        };
    }

    public static DateTimeOffset LastChange(ProductionReleaseRequest row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var at = row.RequestedAt;
        if (row.DecidedAt is { } decided && decided > at)
        {
            at = decided;
        }

        return row.SuspendedAt is { } suspended && suspended > at ? suspended : at;
    }

    /// <summary>Motivo mostrado com a situação: o da recusa ou o da suspensão.</summary>
    public static string? ReasonOf(string state, ProductionReleaseRequest? row) => state switch
    {
        ProductionReleaseStates.Refused => row?.DecisionReason,
        ProductionReleaseStates.Suspended => row?.SuspensionReason,
        _ => null,
    };

    /// <summary>Evidência gravada no pedido: as pré-condições e os fatos (JSON, sem segredo).</summary>
    public static string Serialize(ProductionReleaseEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        return JsonSerializer.Serialize(new StoredEvidence(evidence.Checks, evidence.Facts), Json);
    }

    public static (IReadOnlyList<ProductionReleaseCheck> Checks, IReadOnlyList<ProductionReleaseFact> Facts) Deserialize(string? json)
    {
        try
        {
            var stored = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<StoredEvidence>(json, Json);
            return (stored?.Checks ?? [], stored?.Facts ?? []);
        }
        catch (JsonException)
        {
            return ([], []);
        }
    }

    private sealed record StoredEvidence(IReadOnlyList<ProductionReleaseCheck>? Checks, IReadOnlyList<ProductionReleaseFact>? Facts);
}
