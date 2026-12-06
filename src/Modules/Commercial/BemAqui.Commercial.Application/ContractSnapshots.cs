using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Commercial.Domain;

namespace BemAqui.Commercial.Application;

// Snapshot do contrato (COM-04a CA 12), esquema "v1": o cliente só por id e nome; custo só com projects.view_cost. EXE-01a CA 3: executionKind
// (ausente no snapshot antigo = Fabrication na leitura); o que vale é o tipo do projeto (CA 4). EXE-03a CA 2: stages congeladas (código, nome, papel),
// aditivo ao v1 e ausente quando o projeto nasce sem etapas.

public sealed record SnapshotParty(Guid Id, string Name);

public sealed record SnapshotCost(string CostType, string? Description, Guid? ItemId, decimal Quantity, decimal UnitCost, decimal Total);

/// <summary>CFG-03d: <c>Configuration</c> (aditivo ao v1, ausente sem memorial) é o memorial vendido do item: raiz, revisão, hashes e a especificação (sem custo).</summary>
public sealed record SnapshotItem(
    int Sequence, string Kind, Guid? ItemId, string Description, decimal Quantity, decimal UnitPrice, decimal Total, decimal? UnitCost, IReadOnlyList<SnapshotCost>? Costs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SnapshotConfiguration? Configuration = null);

/// <summary>Marco congelado; EXE-05a CA 1 e 4: <c>StageCode</c> (aditivo ao v1, ausente quando nulo) é a letra do gatilho "ao concluir a etapa".</summary>
public sealed record SnapshotMilestone(
    int Sequence, string Description, decimal Percent, decimal Amount, string Trigger, string? TriggerEvent, DateOnly? DueDate, int? DaysAfterEvent, bool ReceivedBeforeOnboarding = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StageCode = null);

/// <summary>Etapa congelada no snapshot (EXE-03a CA 2): só letra, nome e papel; horas, responsável e checklist ficam no projeto.</summary>
public sealed record SnapshotStage(string Code, string Name, string Role);

public sealed record ContractSnapshot(
    string Schema, string QuoteNumber, int QuoteRevision, SnapshotParty Party, int? DeliveryDays, string? Notes, string PricingMode, IReadOnlyList<SnapshotItem> Items,
    IReadOnlyList<SnapshotMilestone> Milestones, decimal TotalPrice, decimal? TotalCost, decimal? MarginPct, bool IsOnboarding = false, string ExecutionKind = "Fabrication",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SnapshotStage>? Stages = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SnapshotSubscription>? Subscriptions = null);

/// <summary>
/// Plano de assinatura congelado (REC-01a, aditivo ao v1, ausente sem plano): a linha do orçamento, o item recorrente e as condições. Os valores só saem com
/// <c>subscriptions.view</c> (CA 13).
/// </summary>
public sealed record SnapshotSubscription(
    int Sequence, Guid? ItemId, string PlanName, decimal MonthlyAmount, int DueDay, string StartMode, DateOnly? StartDate, string? TriggerEvent, string? TriggerStageCode,
    int FidelityMonths, int FreeMonths, string FirstMonthMode, string AdjustmentIndex, decimal? AdjustmentFixedPct, decimal? EarlyCancelFeePct, int NoticeDays)
{
    public static SnapshotSubscription From(int sequence, Guid? itemId, string planName, SubscriptionTerms t)
    {
        ArgumentNullException.ThrowIfNull(t);
        return new(sequence, itemId, planName, t.MonthlyAmount, t.DueDay, t.StartMode.ToString(), t.StartDate, t.TriggerEvent?.ToString(), t.TriggerStageCode, t.FidelityMonths,
            t.FreeMonths, t.FirstMonthMode.ToString(), t.AdjustmentIndex.ToString(), t.AdjustmentFixedPct, t.EarlyCancelFeePct, t.NoticeDays);
    }

    public SubscriptionTerms Terms => new(MonthlyAmount, DueDay, Enum.Parse<SubscriptionStartMode>(StartMode), StartDate,
        TriggerEvent is null ? null : Enum.Parse<SharedKernel.TriggerEvent>(TriggerEvent), TriggerStageCode, FidelityMonths, FreeMonths, Enum.Parse<FirstMonthMode>(FirstMonthMode),
        Enum.Parse<AdjustmentIndex>(AdjustmentIndex), AdjustmentFixedPct, EarlyCancelFeePct, NoticeDays);
}

public static class ContractSnapshots
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(
        Quote quote, string partyName, IReadOnlyList<QuoteItem> items, IReadOnlyList<QuoteItemCost> costs, IReadOnlyList<QuoteMilestone> milestones, bool isOnboarding = false,
        IReadOnlyDictionary<Guid, OnboardingMilestoneInput>? onboarding = null, ExecutionKind executionKind = ExecutionKind.Fabrication,
        IReadOnlyList<SnapshotStage>? stages = null, IReadOnlyList<SnapshotSubscription>? subscriptions = null, IReadOnlyDictionary<Guid, SnapshotConfiguration>? configurations = null)
    {
        ArgumentNullException.ThrowIfNull(quote);
        // ATD-03b (LGPD M1): o texto do pedido de orçamento do aplicativo não vai para o snapshot do contrato, que não é anonimizado.
        return JsonSerializer.Serialize(new ContractSnapshot(
            "v1", quote.Number, quote.Revision, new SnapshotParty(quote.PartyId, partyName), quote.DeliveryDays, QuoteRequestRules.WithoutRequestText(quote.Notes), quote.PricingMode.ToString(),
            items.Select(i => new SnapshotItem(i.Sequence, i.Kind.ToString(), i.ItemId, i.Description, i.Quantity, i.UnitPrice, QuotePricing.Money(i.Quantity * i.UnitPrice), i.UnitCost,
                costs.Where(c => c.QuoteItemId == i.Id).Select(c => new SnapshotCost(c.CostType.ToString(), c.Description, c.ItemId, c.Quantity, c.UnitCost, c.Total)).ToList(),
                configurations?.GetValueOrDefault(i.Id))).ToList(),
            milestones.Select(m => new SnapshotMilestone(m.Sequence, m.Description, m.Percent, m.Amount, m.Trigger.ToString(), m.TriggerEvent?.ToString(),
                onboarding?.GetValueOrDefault(m.Id)?.DueDate ?? m.DueDate, m.DaysAfterEvent, onboarding?.GetValueOrDefault(m.Id)?.ReceivedBefore ?? false, m.TriggerStageCode)).ToList(),
            quote.TotalPrice, quote.TotalCost, quote.MarginPct, isOnboarding, executionKind.ToString(), stages is { Count: > 0 } ? stages : null,
            subscriptions is { Count: > 0 } ? subscriptions : null), Json);
    }

    /// <summary>Lê o snapshot; sem <c>projects.view_cost</c>, tira composições, custo e margem (D7).</summary>
    public static ContractSnapshot Read(string json, bool withCost)
    {
        var read = JsonSerializer.Deserialize<ContractSnapshot>(json, Json) ?? throw new InvalidOperationException("Snapshot do contrato inválido.");
        // O contrato externo (INT-07b) não tem orçamento: o snapshot é "{}" e as listas e textos chegam nulos. Lido como snapshot vazio.
        var snapshot = read with
        {
            Schema = read.Schema ?? "v1", QuoteNumber = read.QuoteNumber ?? string.Empty, PricingMode = read.PricingMode ?? string.Empty, Items = read.Items ?? [],
            Milestones = read.Milestones ?? [], ExecutionKind = read.ExecutionKind ?? nameof(BemAqui.Commercial.Domain.ExecutionKind.Fabrication),
        };
        return withCost ? snapshot : snapshot with
        {
            Items = snapshot.Items.Select(i => i with { UnitCost = null, Costs = null }).ToList(), TotalCost = null, MarginPct = null,
        };
    }

    /// <summary>Sem <c>subscriptions.view</c>, os planos (valores) saem do snapshot (REC-01a CA 13).</summary>
    public static ContractSnapshot WithoutSubscriptions(ContractSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot with { Subscriptions = null };
    }
}
