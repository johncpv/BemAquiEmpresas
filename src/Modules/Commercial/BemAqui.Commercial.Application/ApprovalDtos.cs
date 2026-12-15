namespace BemAqui.Commercial.Application;

/// <summary>Pré-condição da aprovação (COM-04a CA 1): o que falta e em qual aba corrigir.</summary>
public sealed record ApprovalPrecondition(bool Ok, string Text, string? FixTab);

public sealed record ApprovalMilestone(
    string Description, decimal Percent, decimal Amount, string When, Guid Id, SharedKernel.MilestoneTrigger Trigger, SharedKernel.TriggerEvent? TriggerEvent, DateOnly? DueDate,
    int? DaysAfterEvent);

public sealed record ApprovalAccount(Guid Id, string Label);

/// <summary>Item que merece atenção na aprovação (CA 3), só para quem vê custo: preço abaixo do custo ou digitado à mão.</summary>
public sealed record ApprovalAlert(int Sequence, string Description, bool BelowCost, bool PriceOverridden);

/// <summary>Diálogo "Aprovar e gerar contrato" (CA 1 a 3): pré-condições, o que vai ser criado, data e conta sugeridas.</summary>
public sealed record ApprovalPreview(
    IReadOnlyList<ApprovalPrecondition> Preconditions, decimal TotalValue, int Items, int? DeliveryDays, IReadOnlyList<ApprovalMilestone> Milestones,
    IReadOnlyList<ApprovalAccount> RevenueAccounts, Guid? SuggestedRevenueAccountId, string ProjectName, ApprovalOnboarding? Onboarding = null,
    IReadOnlyList<ApprovalSubscription>? Subscriptions = null, bool CreatesProject = true);

/// <summary>Plano que vira assinatura na aprovação (REC-01a CA 5 a 7): nome, mensalidade e o resumo das condições.</summary>
public sealed record ApprovalSubscription(string PlanName, decimal MonthlyAmount, string Summary);

public sealed record ApprovalCostView(decimal? MarginPct, IReadOnlyList<ApprovalAlert> Alerts);

public sealed record ApproveInput(DateOnly SignedAt, Guid RevenueAccountId, uint Version, bool IsOnboarding = false, IReadOnlyList<OnboardingMilestoneInput>? Milestones = null);

/// <summary>REC-01a CA 6: orçamento só com planos de assinatura gera contrato sem projeto (projeto nulo) e as assinaturas.</summary>
/// <c>BillingEmailMissing</c>: com assinatura, o cliente não tem contato de cobrança com e-mail (o próximo passo leva ao cadastro).
public sealed record ApprovalResult(Guid ContractId, string ContractNumber, Guid? ProjectId, string? ProjectNumber, int Subscriptions = 0, Guid? PartyId = null,
    bool BillingEmailMissing = false);
