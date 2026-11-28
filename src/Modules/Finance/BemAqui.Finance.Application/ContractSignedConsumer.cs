using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Parcelas do contrato (COM-04b CA 1 a 4, 7): um título por marco, com a conta de receita do evento. Data e assinatura
/// nascem abertos; os outros eventos nascem previstos, ou já abertos quando o evento chegou antes (registro de gatilhos, pela letra da etapa no
/// <c>StageCompleted</c>, EXE-05a CA 7 e 12).
/// </summary>
public sealed class ContractSignedConsumer(
    IFinanceDb db, INumberSequence numbers, IEnumerable<IContracts> contracts, IUserDirectory users, INotificationService notifications, TimeProvider clock)
    : IIntegrationEventConsumer<ContractSigned>
{
    public const string NotificationType = "finance.contract_receivables";

    public Task HandleAsync(ContractSigned integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return CreateParcelsAsync(integrationEvent.ContractId, integrationEvent.ProjectId, integrationEvent.PartyId, integrationEvent.RevenueAccountId, integrationEvent.SignedAt, integrationEvent.Milestones, cancellationToken);
    }

    /// <summary>Uma parcela por marco ainda sem título (contrato e aditivo, COM-07 CA 7); idempotente pelo marco.</summary>
    public async Task<int> CreateParcelsAsync(Guid contractId, Guid projectId, Guid partyId, Guid revenueAccountId, DateOnly issueDate, IReadOnlyList<ContractMilestoneInfo> milestones, CancellationToken cancellationToken)
    {
        var contract = await ContractEvents.FindAsync(contracts, contractId, cancellationToken);
        if (contract?.Status == ContractState.Cancelled)
        {
            return 0;
        }

        var milestoneIds = milestones.Select(m => m.MilestoneId).ToList();
        var existing = await db.Receivables.Where(r => r.Origin == DocumentOrigin.Contract && r.OriginId != null && milestoneIds.Contains(r.OriginId.Value))
            .Select(r => r.OriginId!.Value).ToListAsync(cancellationToken);
        var triggers = await db.ProjectTriggerEvents.AsNoTracking().Where(t => t.ProjectId == projectId && t.ContractId == contractId && !t.Reverted)
            .ToDictionaryAsync(t => (t.Event, t.StageCode), t => t.OccurredOn, cancellationToken);
        var number = contract?.Number ?? "Contrato";
        var created = new List<Receivable>();
        // Recebido antes da implantação (COM-04c CA 2): o dinheiro já está no saldo de corte, sem título.
        foreach (var m in milestones.OrderBy(m => m.Sequence).Where(m => !m.ReceivedBeforeOnboarding && !existing.Contains(m.MilestoneId)))
        {
            var due = m.Trigger == MilestoneTrigger.Date
                ? m.DueDate
                : m.TriggerEvent == TriggerEvent.Signature
                    ? ProjectTriggerEvent.DueDate(issueDate, m.DaysAfterEvent)
                    : m.TriggerEvent is { } trigger && triggers.TryGetValue((trigger, StageOf(m)), out var on) ? ProjectTriggerEvent.DueDate(on, m.DaysAfterEvent) : null;
            var description = $"{number} — {m.Description} ({m.Percent.ToString("0.####", ContractEvents.PtBr)}%)";
            var receivable = new Receivable
            {
                Number = await numbers.NextAsync(ReceivableService.DocType, cancellationToken), PartyId = partyId, Description = description.Length <= 200 ? description : description[..200],
                AccountId = revenueAccountId, ProjectId = projectId, ContractId = contractId, Amount = m.Amount,
                IssueDate = issueDate, DueDate = due, Status = due is null ? ReceivableStatus.Planned : ReceivableStatus.Open, Origin = DocumentOrigin.Contract,
                OriginId = m.MilestoneId, TriggerEvent = m.Trigger == MilestoneTrigger.Event ? m.TriggerEvent : null, TriggerStageCode = m.Trigger == MilestoneTrigger.Event ? StageOf(m) : null,
                DaysAfterEvent = m.DaysAfterEvent, CreatedAt = clock.GetUtcNow(),
            };
            db.Receivables.Add(receivable);
            created.Add(receivable);
        }

        if (created.Count == 0)
        {
            return 0;
        }

        await db.SaveChangesAsync(cancellationToken);
        var title = $"Contrato {number} gerou {created.Count} {(created.Count == 1 ? "parcela" : "parcelas")} a receber ({ReceivableService.Money(created.Sum(r => r.Amount))}).";
        foreach (var user in await users.UsersWithPermissionAsync("finance.edit", cancellationToken))
        {
            notifications.Notify(user, NotificationType, title, "/app/financeiro/receber?contrato=" + contractId);
        }

        await db.SaveChangesAsync(cancellationToken);
        return created.Count;
    }

    /// <summary>Letra da etapa do marco (EXE-05a CA 7): só no gatilho <c>StageCompleted</c>; marco sem letra nunca acha gatilho de etapa.</summary>
    private static string? StageOf(ContractMilestoneInfo m) => m.TriggerEvent == TriggerEvent.StageCompleted ? m.StageCode : null;
}

internal static class ContractEvents
{
    public static readonly System.Globalization.CultureInfo PtBr = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");

    public static async Task<ContractInfo?> FindAsync(IEnumerable<IContracts> sources, Guid contractId, CancellationToken ct)
    {
        foreach (var source in sources)
        {
            if (await source.FindAsync(contractId, ct) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
