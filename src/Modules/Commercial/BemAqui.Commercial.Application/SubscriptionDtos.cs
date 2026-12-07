using System.Text.Json.Serialization;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Application;

/// <summary>Condições da assinatura de uma linha do orçamento (REC-01a CA 2 e 3), com o que a tela precisa para propor o próximo passo.</summary>
public sealed record QuoteSubscriptionView(
    Guid QuoteItemId, string PlanName, decimal MonthlyAmount, int DueDay, SubscriptionStartMode StartMode, DateOnly? StartDate, TriggerEvent? TriggerEvent, string? TriggerStageCode,
    int FidelityMonths, int FreeMonths, FirstMonthMode FirstMonthMode, AdjustmentIndex AdjustmentIndex, decimal? AdjustmentFixedPct, decimal? EarlyCancelFeePct, int NoticeDays,
    string Summary, bool HasProject, ExecutionKind ExecutionKind, IReadOnlyList<MilestoneStageOption> Stages, uint Version);

/// <summary>Salvar condições (CA 3). <c>Version</c> é a do orçamento (rascunho editável na versão aberta).</summary>
public sealed record QuoteSubscriptionInput(
    decimal MonthlyAmount, int DueDay, SubscriptionStartMode StartMode, DateOnly? StartDate, TriggerEvent? TriggerEvent, string? TriggerStageCode, int FidelityMonths, int FreeMonths,
    FirstMonthMode FirstMonthMode, AdjustmentIndex AdjustmentIndex, decimal? AdjustmentFixedPct, decimal? EarlyCancelFeePct, int NoticeDays, uint Version)
{
    public SubscriptionTerms Terms => new(MonthlyAmount, DueDay, StartMode, StartDate, TriggerEvent, TriggerStageCode, FidelityMonths, FreeMonths, FirstMonthMode, AdjustmentIndex,
        AdjustmentFixedPct, EarlyCancelFeePct, NoticeDays);
}

/// <summary>Assinatura do contrato (CA 10, aba "Assinatura"), só com <c>subscriptions.view</c>: condições congeladas, situação e a regra de início em texto.</summary>
public sealed record ContractSubscriptionView(
    Guid Id, Guid ContractId, Guid? ItemId, string PlanName, decimal MonthlyAmount, int DueDay, SubscriptionStartMode StartMode, DateOnly? StartDate, TriggerEvent? TriggerEvent,
    string? TriggerStageCode, int FidelityMonths, int FreeMonths, FirstMonthMode FirstMonthMode, AdjustmentIndex AdjustmentIndex, decimal? AdjustmentFixedPct, decimal? EarlyCancelFeePct,
    int NoticeDays, SubscriptionStatus Status, DateOnly? StartedOn, string StartRule, string Summary, SubscriptionSource Source, DateTimeOffset CreatedAt,
    DateOnly? BillingStartCompetence = null, decimal? AdjustedAmount = null, DateOnly? AdjustedFrom = null, bool AdjustmentNoDeflation = true)
{
    /// <summary>REC-01e: versão (xmin) para as ações do ciclo de vida (sempre presente: revisão B1).</summary>
    [JsonRequired]
    public uint Version { get; init; }

    /// <summary>REC-01e: o ciclo de vida (fim, renovação, suspensão, cancelamento e multa, regra de atraso, fidelidade).</summary>
    public SubscriptionLifecycleView? Lifecycle { get; init; }

    /// <summary>REC-01g CA 1: os itens (quantidade contratada × preço unitário); a mensalidade é a soma.</summary>
    public IReadOnlyList<SubscriptionItemView> Items { get; init; } = [];

    /// <summary>REC-01g: cobrada pelo uso informado a cada mês (a assinatura do aplicativo parceiro).</summary>
    public bool ByUsage { get; init; }
}

/// <summary>
/// Ciclo de vida da assinatura na aba (REC-01e): o que a tela mostra e quais ações cabem agora. <c>CurrentAmount</c> é a mensalidade vigente (com reajuste e
/// troca); <c>OverdueDays</c> preenchido = sugestão de suspensão por atraso (CA 4, nunca automática).
/// </summary>
public sealed record SubscriptionLifecycleView(
    decimal CurrentAmount, DateOnly? EndsOn, bool AutoRenew, DateTimeOffset? SuspendedAt, string? SuspendReason, DateOnly? CancelRequestedOn, string? CancelReason,
    decimal? FeeAmount, bool FeeWaived, bool SuspendOnOverdue, int SuspendAfterDays, DateOnly? FidelityStart, DateOnly? FidelityUntil, int? OverdueDays, int OverdueCount,
    Guid? PendingChangeId, bool CanSuspend, bool CanResume, bool CanChangePlan, bool CanCancel, bool CanUndoCancel);

/// <summary>Suspender (CA 3): motivo e versão.</summary>
public sealed record SuspendSubscriptionInput(string? Reason, [property: JsonRequired] uint Version);

/// <summary>Retomar (CA 3): versão.</summary>
public sealed record ResumeSubscriptionInput([property: JsonRequired] uint Version);

/// <summary>Regra "Suspender por inadimplência" (CA 4): ligada e dias (5 a 90).</summary>
public sealed record OverdueRuleInput(bool SuspendOnOverdue, int SuspendAfterDays, [property: JsonRequired] uint Version);

/// <summary>Prévia do cancelamento (CA 5): data do pedido (padrão hoje).</summary>
public sealed record CancelPreviewInput(DateOnly? RequestedOn);

/// <summary>
/// Cancelar (CA 6 e 7): pedido, motivo, a digitação "CANCELAR", a multa mostrada na prévia (<c>ExpectedFee</c>: se mudou, 409) e, para dispensar ou reduzir,
/// o valor cobrado (<c>FeeAmount</c>) com o motivo (só com <c>subscriptions.approve</c>).
/// </summary>
public sealed record CancelSubscriptionInput(DateOnly? RequestedOn, string? Reason, string? Confirmation, decimal ExpectedFee, decimal? FeeAmount, string? FeeReason, [property: JsonRequired] uint Version);

/// <summary>Desfazer o cancelamento (CA 9): versão.</summary>
public sealed record UndoCancelInput([property: JsonRequired] uint Version);

/// <summary>
/// Prévia do cancelamento (CA 5 e 7), calculada no servidor pela mesma regra da confirmação: fim do aviso, última competência cobrada, fim, fidelidade
/// restante, mensalidade vigente, % e multa; os títulos que serão cancelados e os que ficam (com o motivo). Revisão da REC-01e: quantidade e total
/// dos títulos (sem <c>finance.view</c>, as listas vêm vazias e só os totais aparecem, M5); os vencidos que serão cancelados (A2) e se o cancelamento
/// exige <c>finance.approve</c> (vencido ou total acima do limite da FIN-01).
/// </summary>
public sealed record SubscriptionCancelPreview(
    DateOnly RequestedOn, DateOnly NoticeUntil, int NoticeDays, DateOnly LastBilledCompetence, DateOnly EndsOn, int RemainingFidelityMonths, decimal MonthlyAmount, decimal FeePct,
    decimal Fee, DateOnly FeeDueDate, IReadOnlyList<BemAqui.Finance.Contracts.SubscriptionChargeInfo> ToCancel, IReadOnlyList<BemAqui.Finance.Contracts.SubscriptionChargeInfo> Kept,
    bool CanWaiveFee, bool HasRevenueAccount, string Summary, int ToCancelCount, decimal ToCancelTotal, int KeptCount, decimal KeptTotal, int OverdueCount,
    decimal OverdueTotal, bool RequiresFinanceApproval, bool ShowsCharges);

/// <summary>
/// Resultado das ações (verbo igual: "Suspensa", "Retomada", "Cancelada"...), com os títulos que a tela mostra como próximo passo. Sem
/// <c>finance.view</c> (revisão M5), as listas vêm vazias e só a quantidade e o total aparecem.
/// </summary>
public sealed record SubscriptionActionResult(
    ContractSubscriptionView Subscription, string Message, IReadOnlyList<BemAqui.Finance.Contracts.SubscriptionChargeInfo> OpenCharges,
    IReadOnlyList<BemAqui.Finance.Contracts.SubscriptionChargeInfo> Kept, Guid? FeeReceivableId, int OpenCount, decimal OpenTotal, int KeptCount,
    decimal KeptTotal, bool ShowsCharges);

/// <summary>
/// Propor a troca de plano (CA 1, <c>subscriptions.edit</c>): outro item recorrente (ou o mesmo plano com outro valor), mensalidade, fidelidade (e se
/// reinicia), prazo (renovação automática ou fim) e a opção de cobrar a diferença proporcional; motivo e a versão da assinatura.
/// </summary>
public sealed record PlanChangeInput(
    Guid? ItemId, decimal MonthlyAmount, int? FidelityMonths, bool RestartFidelity, bool AutoRenew, DateOnly? EndsOn, bool ChargeDifference, string? Reason, [property: JsonRequired] uint Version);

/// <summary>Aprovar a troca (CA 1 e 2): a versão da proposta e a vigência mostrada (se mudou, 409).</summary>
public sealed record ApprovePlanChangeInput([property: JsonRequired] uint Version, [property: JsonRequired] DateOnly ExpectedEffectiveCompetence);

/// <summary>Recusar ou retirar a troca proposta: motivo e versão.</summary>
public sealed record RejectPlanChangeInput(string? Reason, [property: JsonRequired] uint Version);

/// <summary>
/// Registro do histórico da assinatura (REC-01e): troca (de/para, vigência, diferença), suspensão, retomada, cancelamento (multa calculada e cobrada), multa
/// dispensada, desfazer, encerramento e regra de atraso. Na troca pendente, a vigência e a diferença se aprovada hoje.
/// </summary>
public sealed record SubscriptionChangeView(
    Guid Id, Guid SubscriptionId, SubscriptionChangeKind Kind, SubscriptionChangeStatus Status, DateOnly? On, string? FromPlanName, string? ToPlanName, decimal? FromAmount,
    decimal? ToAmount, int? ToFidelityMonths, bool RestartFidelity, bool? ToAutoRenew, DateOnly? ToEndsOn, bool ChargeDifference, DateOnly? EffectiveCompetence,
    DateOnly? EffectiveIfApprovedToday, decimal? CurrentAmount, decimal? DifferenceAmount, decimal? DifferenceIfApprovedToday, decimal? ComputedFee, decimal? FeeAmount,
    string? Reason, string? DecisionReason, string? RequestedByName, string? DecidedByName, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, string Summary, uint Version);

/// <summary>Resultado da troca (proposta, aprovada ou recusada) com a mensagem do verbo.</summary>
public sealed record PlanChangeResult(SubscriptionChangeView Change, string Message);
