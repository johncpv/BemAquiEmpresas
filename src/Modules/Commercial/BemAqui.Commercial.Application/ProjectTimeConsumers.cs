using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Commercial.Domain;
using BemAqui.HR.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Consumidores do RH para as horas do projeto (EXE-04b CA 3 e 7):
/// <list type="bullet">
/// <item><see cref="HourlyCostChanged"/>: busca o custo-hora novo do cargo por <see cref="IHourlyCost.ForPositionAsync"/> e recompõe <b>só</b> os lançamentos
/// "Sem custo-hora" daquele cargo em projetos não encerrados nem cancelados (razão <c>seq</c> n+1 com a diferença e uma linha no histórico). Os que têm
/// snapshot não mudam (ADR 0025). Idempotente: o recomposto perde a marca, e o evento repetido não acha nada (e a razão tem índice único por versão).</item>
/// <item><see cref="EmployeeTerminated"/>: para o cronômetro aberto do funcionário desligado e o avisa.</item>
/// </list>
/// </summary>
public sealed class ProjectTimeConsumers(ICommercialDb db, IHourlyCost hourlyCosts, ProjectTimeTimers timers, AuditOrigin origin, TimeProvider clock)
    : IIntegrationEventConsumer<HourlyCostChanged>, IIntegrationEventConsumer<EmployeeTerminated>
{
    public const string RecomposeLabel = "Custo-hora do cargo definido";

    public async Task HandleAsync(HourlyCostChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var rate = await hourlyCosts.ForPositionAsync(integrationEvent.PositionId, cancellationToken);
        if (rate is not > 0)
        {
            return;
        }

        var entries = await (from e in db.ProjectTimeEntries
                             join p in db.Projects on e.ProjectId equals p.Id
                             where e.PositionId == integrationEvent.PositionId && e.CostMissing && e.DeletedAt == null
                                   && p.Status != ProjectStatus.Closed && p.Status != ProjectStatus.Cancelled
                                   && !db.Contracts.Any(c => c.Id == p.ContractId && c.Status == ContractStatus.Cancelled)
                             select e).ToListAsync(cancellationToken);
        if (entries.Count == 0)
        {
            return;
        }

        origin.Label = RecomposeLabel + (origin.Label is null ? string.Empty : " · " + origin.Label);
        var now = clock.GetUtcNow();
        foreach (var entry in entries)
        {
            var amount = ProjectTimeRules.Cost(entry.Minutes, rate);
            entry.CostSeq++;
            ProjectTimeTimers.AddLedger(db, entry, entry.CostSeq, ProjectTimeRules.LedgerDifference(entry.Amount, amount), now);
            db.TimeEntryCostHistory.Add(new TimeEntryCostHistory
            {
                TimeEntryId = entry.Id, ProjectId = entry.ProjectId, Seq = entry.CostSeq, PreviousHourlyCost = entry.HourlyCostSnapshot, HourlyCost = rate.Value,
                PreviousAmount = entry.Amount, Amount = amount, Reason = TimeEntryCostReason.HourlyCostChanged, RecordedAt = now,
            });
            entry.HourlyCostSnapshot = rate;
            entry.Amount = amount;
            entry.CostMissing = false;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task HandleAsync(EmployeeTerminated integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        await timers.StopForWorkerAsync(integrationEvent.EmployeeId, ProjectTimeTimers.ReasonTerminated, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }
}
