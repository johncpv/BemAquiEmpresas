using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Application;

public sealed record ContractSummary(Guid Id, string Number, Guid PartyId, string PartyName, decimal TotalValue, DateOnly SignedAt, ContractStatus Status, Guid? ProjectId, string? ProjectNumber,
    string? ExternalOrigin = null);

public sealed record ContractPage(IReadOnlyList<ContractSummary> Items, int Page, int PageSize, int Total);

public sealed record ContractMilestoneView(
    Guid Id, int Sequence, string Description, decimal Percent, decimal Amount, MilestoneTrigger Trigger, TriggerEvent? TriggerEvent, DateOnly? DueDate, int? DaysAfterEvent,
    bool HasReceivable = false, MilestoneReceivable? Receivable = null, bool ReceivedBeforeOnboarding = false, string? TriggerStageCode = null, string? TriggerStageName = null);

/// <summary>Parcela do marco (COM-04b CA 16), só para quem tem <c>finance.view</c>; sem ela, o marco diz só "Parcela gerada".</summary>
public sealed record MilestoneReceivable(Guid Id, string Number, string Status, DateOnly? DueDate, decimal Amount, decimal Balance);

/// <summary>Contrato (CA 16): o cliente vem do cadastro na hora; itens e marcos do snapshot, sem custo para quem não tem <c>projects.view_cost</c>.</summary>
public sealed record ContractDetail(
    Guid Id, string Number, ContractStatus Status, Guid PartyId, string PartyName, string? PartyDocument, decimal TotalValue, DateOnly SignedAt, Guid? RevenueAccountId,
    string? RevenueAccount, Guid? QuoteId, string? QuoteNumber, int? QuoteRevision, Guid? ProjectId, string? ProjectNumber, string? ProjectName, DateTimeOffset CreatedAt,
    IReadOnlyList<ContractMilestoneView> Milestones, ContractSnapshot Snapshot, int Receivables, uint Version, string? CancelReason = null,
    DateTimeOffset? CancelledAt = null, DateTimeOffset? CompletedAt = null, ProjectStatus? ProjectStatus = null, bool IsOnboarding = false, decimal? CurrentValue = null,
    ExecutionKind ExecutionKind = ExecutionKind.Fabrication, int Subscriptions = 0,
    IReadOnlyList<BemAqui.BuildingBlocks.Terms.TermsBlock>? Terms = null, string? ExternalOrigin = null);

public sealed record ProjectItemView(Guid Id, int Sequence, string Description, decimal Quantity, Guid? ItemId, Guid QuoteItemId);

public sealed record ProjectDetail(
    Guid Id, string Number, string Name, ProjectStatus Status, Guid PartyId, string PartyName, Guid ContractId, string ContractNumber, Guid? SiteAddressId, string? SiteAddress,
    DateOnly? PromisedDate, DateOnly? ForecastDate, int? Priority, Guid? ManagerUserId, string? ManagerName, DateTimeOffset CreatedAt, IReadOnlyList<ProjectItemView> Items, uint Version,
    DateOnly? FabricatedOn = null, DateOnly? DeliveredOn = null, bool DeliveredManually = false, bool HasFabricationMilestone = false, string? ContractStatus = null, bool IsOnboarding = false,
    bool FabricatedByOrders = false, int FabricationOrders = 0, int OpenFabricationOrders = 0, ProjectForecastView? Forecast = null, bool HasInstallation = false,
    ExecutionKind ExecutionKind = ExecutionKind.Fabrication, ProjectStage? Stage = null, DateOnly? StartedOn = null, DateOnly? AcceptedOn = null,
    ProjectAcceptanceView? Acceptance = null, bool AcceptanceRequired = false, bool ServiceExecution = false, ProjectCurrentStage? CurrentStage = null,
    string? ExternalOrigin = null);

/// <summary>
/// Aceite vigente do projeto de serviço (EXE-01a), só no detalhe e só com o recurso <c>projects.service_execution</c> (CA 22): nome e papel de quem
/// aceitou são dado pessoal, fora da lista, dos eventos, do PDF e das exportações.
/// </summary>
public sealed record ProjectAcceptanceView(
    Guid Id, int Version, AcceptanceKind Kind, DateOnly OccurredOn, DateTimeOffset RecordedAt, Guid? RecordedBy, string? RecordedByName, string? AcceptedByName,
    string? AcceptedByRole, Guid? AttachmentId, string? BackdateReason);

/// <summary>Orçado por natureza (CA 8), só com <c>projects.view_cost</c>.</summary>
public sealed record ProjectBudgetLine(CostType CostType, decimal BudgetedAmount);
