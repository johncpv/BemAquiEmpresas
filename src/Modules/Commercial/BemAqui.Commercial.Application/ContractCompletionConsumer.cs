using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Conclusão do contrato (COM-04b CA 14 e 15): com o projeto entregue e todas as parcelas pagas ou canceladas, o contrato
/// passa a concluído e o projeto a encerrado, no último dos dois eventos; o estorno de uma baixa reabre os dois.
/// </summary>
public sealed class ContractCompletionConsumer(ICommercialDb db, IReceivables receivables, AuditOrigin origin, ProjectTimeTimers timers, TimeProvider clock)
    : IIntegrationEventConsumer<ReceivableSettled>, IIntegrationEventConsumer<ProjectDelivered>, IIntegrationEventConsumer<TechnicalAcceptance>,
        IIntegrationEventConsumer<TechnicalAcceptanceReverted>
{
    public const string ReopenReason = "Baixa estornada";

    /// <summary>EXE-01a CA 21: motivo da reabertura quando o aceite é desfeito com o contrato já concluído (corrida).</summary>
    public const string AcceptanceRevertedReason = "Aceite desfeito";

    /// <summary>EXE-01a CA 20: o aceite do cliente pode ser o último passo que faltava.</summary>
    public Task HandleAsync(TechnicalAcceptance integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return TryCompleteAsync(integrationEvent.ProjectId, cancellationToken);
    }

    /// <summary>EXE-01a CA 21: aceite desfeito com o contrato concluído na corrida reabre contrato e projeto.</summary>
    public async Task HandleAsync(TechnicalAcceptanceReverted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == integrationEvent.ProjectId, cancellationToken);
        if (project is null || project.ContractId != integrationEvent.ContractId || project.AcceptedOn is not null)
        {
            return;
        }

        // M1 (INT-09a): trava o contrato externo antes de ler a situação, como na reabertura pela baixa estornada.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await ContractPartnerLock.LockAsync(db, project.ContractId, cancellationToken);
        var contract = await db.Contracts.FirstAsync(c => c.Id == project.ContractId, cancellationToken);
        if (contract.Status != ContractStatus.Completed)
        {
            return;
        }

        origin.Label = AcceptanceRevertedReason + (origin.Label is null ? string.Empty : " · " + origin.Label);
        contract.Status = ContractStatus.Active;
        contract.CompletedAt = null;
        project.Status = ProjectStatus.Delivered;
        project.ClosedAt = null;
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    public async Task HandleAsync(ReceivableSettled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.ProjectId is not { } projectId)
        {
            return;
        }

        if (integrationEvent.IsReversal)
        {
            await ReopenAsync(projectId, integrationEvent.ReceivableId, cancellationToken);
            return;
        }

        await TryCompleteAsync(projectId, cancellationToken);
    }

    public Task HandleAsync(ProjectDelivered integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return TryCompleteAsync(integrationEvent.ProjectId, cancellationToken);
    }

    /// <summary>REC-01e CA 11: a última assinatura do contrato acabou (job diário): tenta concluir pelo projeto do contrato.</summary>
    public async Task TryCompleteContractAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        if (await db.Projects.Where(p => p.ContractId == contractId).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(cancellationToken) is { } projectId)
        {
            await TryCompleteAsync(projectId, cancellationToken);
        }
    }

    private async Task TryCompleteAsync(Guid projectId, CancellationToken ct)
    {
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project?.Status != ProjectStatus.Delivered)
        {
            return;
        }

        // M1 (INT-09a): trava o contrato externo antes de ler a situação, para o fechamento de competência não conferir o contrato enquanto ele é concluído.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await ContractPartnerLock.LockAsync(db, project.ContractId, ct);
        var contract = await db.Contracts.FirstAsync(c => c.Id == project.ContractId, ct);
        if (contract.Status != ContractStatus.Active)
        {
            return;
        }

        // EXE-01a CA 20: projeto de serviço com marco de aceite só conclui com aceite vigente.
        if (project.AcceptedOn is null && project.ExecutionKind == ExecutionKind.Service)
        {
            var triggers = await db.ContractMilestones.Where(m => m.ContractId == contract.Id).Select(m => m.TriggerEvent).ToListAsync(ct);
            var amended = await (from m in db.ContractAmendmentMilestones
                                 join a in db.ContractAmendments on m.AmendmentId equals a.Id
                                 where a.ContractId == contract.Id && a.Status == AmendmentStatus.Approved
                                 select m.TriggerEvent).ToListAsync(ct);
            if (CompletionRules.RequiresAcceptance(project.ExecutionKind, triggers.Concat(amended)))
            {
                return;
            }
        }

        // Marco recebido antes da implantação conta como quitado (COM-04c CA 5); os demais precisam do título pago ou cancelado.
        var parcels = await receivables.ForContractAsync(contract.Id, ct);
        var expected = await db.ContractMilestones.CountAsync(m => m.ContractId == contract.Id && !m.ReceivedBeforeOnboarding, ct);
        if (parcels.Count < expected || parcels.Any(p => p.Status is not (ReceivableStatus.Paid or ReceivableStatus.Cancelled)))
        {
            return;
        }

        // REC-01a CA 10: contrato com projeto e assinatura só conclui quando as assinaturas também acabaram (encerradas ou canceladas). REC-01e: a
        // cancelada no aviso prévio ainda cobra até o fim; só conta como acabada depois dele.
        var today = BemAqui.BuildingBlocks.Time.BusinessTime.Today(clock);
        var subscriptions = await db.ContractSubscriptions.AsNoTracking().Where(s => s.ContractId == contract.Id).ToListAsync(ct);
        if (!subscriptions.All(s => s.IsOver(today)))
        {
            return;
        }

        var now = clock.GetUtcNow();
        // EXE-04b CA 3: os cronômetros abertos param agora, com custo, antes de o projeto encerrar (mesma gravação).
        await timers.StopForProjectAsync(project.Id, ProjectTimeTimers.ReasonClosed, ct);
        contract.Status = ContractStatus.Completed;
        contract.CompletedAt = now;
        project.Status = ProjectStatus.Closed;
        project.ClosedAt = now;
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
    }

    private async Task ReopenAsync(Guid projectId, Guid receivableId, CancellationToken ct)
    {
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null)
        {
            return;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await ContractPartnerLock.LockAsync(db, project.ContractId, ct);
        var contract = await db.Contracts.FirstAsync(c => c.Id == project.ContractId, ct);
        if (contract.Status != ContractStatus.Completed || (await receivables.ForContractAsync(contract.Id, ct)).All(p => p.Id != receivableId))
        {
            return;
        }

        origin.Label = ReopenReason + (origin.Label is null ? string.Empty : " · " + origin.Label);
        contract.Status = ContractStatus.Active;
        contract.CompletedAt = null;
        project.Status = ProjectStatus.Delivered;
        project.ClosedAt = null;
        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }
    }
}
