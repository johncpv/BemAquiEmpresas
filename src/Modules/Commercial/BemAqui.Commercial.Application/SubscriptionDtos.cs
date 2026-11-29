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
    DateOnly? BillingStartCompetence = null, decimal? AdjustedAmount = null, DateOnly? AdjustedFrom = null, bool AdjustmentNoDeflation = true);
