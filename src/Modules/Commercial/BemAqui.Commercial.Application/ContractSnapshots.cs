using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Commercial.Domain;

namespace BemAqui.Commercial.Application;

// Snapshot do contrato (COM-04a CA 12), esquema "v1": o cliente só por id e nome; custo só com projects.view_cost. EXE-01a CA 3: executionKind
// (ausente no snapshot antigo = Fabrication na leitura); o que vale é o tipo do projeto (CA 4). EXE-03a CA 2: stages congeladas (código, nome, papel),
// aditivo ao v1 e ausente quando o projeto nasce sem etapas.

public sealed record SnapshotParty(Guid Id, string Name);

public sealed record SnapshotCost(string CostType, string? Description, Guid? ItemId, decimal Quantity, decimal UnitCost, decimal Total);

public sealed record SnapshotItem(int Sequence, string Kind, Guid? ItemId, string Description, decimal Quantity, decimal UnitPrice, decimal Total, decimal? UnitCost, IReadOnlyList<SnapshotCost>? Costs);

/// <summary>Marco congelado; EXE-05a CA 1 e 4: <c>StageCode</c> (aditivo ao v1, ausente quando nulo) é a letra do gatilho "ao concluir a etapa".</summary>
public sealed record SnapshotMilestone(
    int Sequence, string Description, decimal Percent, decimal Amount, string Trigger, string? TriggerEvent, DateOnly? DueDate, int? DaysAfterEvent, bool ReceivedBeforeOnboarding = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StageCode = null);

/// <summary>Etapa congelada no snapshot (EXE-03a CA 2): só letra, nome e papel; horas, responsável e checklist ficam no projeto.</summary>
public sealed record SnapshotStage(string Code, string Name, string Role);

public sealed record ContractSnapshot(
    string Schema, string QuoteNumber, int QuoteRevision, SnapshotParty Party, int? DeliveryDays, string? Notes, string PricingMode, IReadOnlyList<SnapshotItem> Items,
    IReadOnlyList<SnapshotMilestone> Milestones, decimal TotalPrice, decimal? TotalCost, decimal? MarginPct, bool IsOnboarding = false, string ExecutionKind = "Fabrication",
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SnapshotStage>? Stages = null);

public static class ContractSnapshots
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(
        Quote quote, string partyName, IReadOnlyList<QuoteItem> items, IReadOnlyList<QuoteItemCost> costs, IReadOnlyList<QuoteMilestone> milestones, bool isOnboarding = false,
        IReadOnlyDictionary<Guid, OnboardingMilestoneInput>? onboarding = null, ExecutionKind executionKind = ExecutionKind.Fabrication,
        IReadOnlyList<SnapshotStage>? stages = null)
    {
        ArgumentNullException.ThrowIfNull(quote);
        return JsonSerializer.Serialize(new ContractSnapshot(
            "v1", quote.Number, quote.Revision, new SnapshotParty(quote.PartyId, partyName), quote.DeliveryDays, quote.Notes, quote.PricingMode.ToString(),
            items.Select(i => new SnapshotItem(i.Sequence, i.Kind.ToString(), i.ItemId, i.Description, i.Quantity, i.UnitPrice, QuotePricing.Money(i.Quantity * i.UnitPrice), i.UnitCost,
                costs.Where(c => c.QuoteItemId == i.Id).Select(c => new SnapshotCost(c.CostType.ToString(), c.Description, c.ItemId, c.Quantity, c.UnitCost, c.Total)).ToList())).ToList(),
            milestones.Select(m => new SnapshotMilestone(m.Sequence, m.Description, m.Percent, m.Amount, m.Trigger.ToString(), m.TriggerEvent?.ToString(),
                onboarding?.GetValueOrDefault(m.Id)?.DueDate ?? m.DueDate, m.DaysAfterEvent, onboarding?.GetValueOrDefault(m.Id)?.ReceivedBefore ?? false, m.TriggerStageCode)).ToList(),
            quote.TotalPrice, quote.TotalCost, quote.MarginPct, isOnboarding, executionKind.ToString(), stages is { Count: > 0 } ? stages : null), Json);
    }

    /// <summary>Lê o snapshot; sem <c>projects.view_cost</c>, tira composições, custo e margem (D7).</summary>
    public static ContractSnapshot Read(string json, bool withCost)
    {
        var snapshot = JsonSerializer.Deserialize<ContractSnapshot>(json, Json) ?? throw new InvalidOperationException("Snapshot do contrato inválido.");
        return withCost ? snapshot : snapshot with
        {
            Items = snapshot.Items.Select(i => i with { UnitCost = null, Costs = null }).ToList(), TotalCost = null, MarginPct = null,
        };
    }
}
