using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Application;

/// <summary>Marco do orçamento; EXE-05a: a letra e o nome da etapa no gatilho "ao concluir a etapa".</summary>
public sealed record QuoteMilestoneView(
    Guid Id, int Sequence, string Description, decimal Percent, decimal Amount, MilestoneTrigger Trigger, TriggerEvent? TriggerEvent, DateOnly? DueDate, int? DaysAfterEvent,
    string? TriggerStageCode = null, string? TriggerStageName = null);

/// <summary>
/// Condições do orçamento (CA 1 a 4): marcos com % e valor, a soma e o aviso quando não fecha 100%. EXE-05a: <c>Stages</c> são as etapas de referência
/// (do modelo que a aprovação copiaria); só as de Execução servem ao "Ao concluir a etapa…".
/// </summary>
public sealed record QuoteConditions(
    IReadOnlyList<QuoteMilestoneView> Milestones, decimal PercentSum, string? Warning, DateOnly? ValidUntil, Guid? DefaultPaymentTermId, uint Version,
    IReadOnlyList<MilestoneStageOption>? Stages = null);

public sealed record QuoteMilestoneInput(string Description, decimal Percent, MilestoneTrigger Trigger, TriggerEvent? TriggerEvent, DateOnly? DueDate, int? DaysAfterEvent, string? TriggerStageCode = null);

public sealed record QuoteConditionsInput(IReadOnlyList<QuoteMilestoneInput> Milestones, DateOnly? ValidUntil, uint Version);

public sealed record QuoteLoseInput(QuoteLostReason? Reason, string? Detail, uint Version);

/// <summary>Cópia (CA 13): cliente, contato e obra do novo orçamento; nulos ficam os do original.</summary>
public sealed record QuoteCopyInput(Guid? PartyId, Guid? ContactId, Guid? SiteAddressId);

public sealed record QuoteCopyItemsInput(Guid SourceQuoteId, IReadOnlyList<Guid> ItemIds, uint Version);

public sealed record QuoteCopyOption(Guid Id, string Number, int Revision, string PartyName, QuoteStatus Status, decimal TotalPrice, IReadOnlyList<QuoteCopyItemOption> Items);

public sealed record QuoteCopyItemOption(Guid Id, string Description, decimal Quantity);
