using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class ProjectService
{
    /// <summary>
    /// Pauta "Aceite do cliente pendente" (EXE-01b CA 16): projetos de serviço entregues sem aceite vigente, com o valor das parcelas de aceite
    /// (contrato + aditivos aprovados). Lê só tabelas do Commercial; sem o recurso, nada.
    /// </summary>
    async Task<IReadOnlyList<ProjectAwaitingAcceptance>> IProjects.AwaitingAcceptanceAsync(DateOnly today, CancellationToken cancellationToken)
    {
        if (!ServiceExecutionReleased)
        {
            return [];
        }

        var rows = await db.Projects.AsNoTracking()
            .Where(p => p.ExecutionKind == ExecutionKind.Service && p.Status == ProjectStatus.Delivered && p.DeliveredOn != null && p.AcceptedOn == null
                && !db.ProjectAcceptances.Any(a => a.ProjectId == p.Id && a.RevertedAt == null))
            .Select(p => new { p.Id, p.Number, p.Name, p.ManagerUserId, DeliveredOn = p.DeliveredOn!.Value, p.ContractId })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return [];
        }

        var contracts = rows.Select(r => r.ContractId).Distinct().ToList();
        var own = await db.ContractMilestones.AsNoTracking().Where(m => contracts.Contains(m.ContractId) && m.TriggerEvent == TriggerEvent.TechnicalAcceptance)
            .Select(m => new { m.ContractId, m.Amount }).ToListAsync(cancellationToken);
        var amended = await (from m in db.ContractAmendmentMilestones.AsNoTracking()
                             join a in db.ContractAmendments.AsNoTracking() on m.AmendmentId equals a.Id
                             where contracts.Contains(a.ContractId) && a.Status == AmendmentStatus.Approved && m.TriggerEvent == TriggerEvent.TechnicalAcceptance
                             select new { a.ContractId, m.Amount }).ToListAsync(cancellationToken);
        var amounts = own.Concat(amended).GroupBy(m => m.ContractId).ToDictionary(g => g.Key, g => g.Sum(m => m.Amount));
        return rows.OrderBy(r => r.DeliveredOn).ThenBy(r => r.Number, StringComparer.Ordinal)
            .Select(r => new ProjectAwaitingAcceptance(r.Id, r.Number, r.Name, r.ManagerUserId, r.DeliveredOn, today.DayNumber - r.DeliveredOn.DayNumber,
                amounts.TryGetValue(r.ContractId, out var amount) ? amount : null))
            .ToList();
    }

    /// <summary>
    /// Pauta das etapas (EXE-03c CA 7): dos projetos de serviço abertos, as etapas aguardando aprovação (vence as demais), atrasadas (fim previsto antes
    /// de hoje, não concluídas) e prontas para começar. Lê só tabelas do Commercial; sem o recurso, nada.
    /// </summary>
    async Task<IReadOnlyList<ProjectStageAgenda>> IProjects.StageAgendaAsync(DateOnly today, CancellationToken cancellationToken)
    {
        if (!ServiceExecutionReleased)
        {
            return [];
        }

        var rows = await (from s in db.ProjectServiceStages.AsNoTracking()
                          join p in db.Projects.AsNoTracking() on s.ProjectId equals p.Id
                          where p.ExecutionKind == ExecutionKind.Service && p.Status != ProjectStatus.Closed && p.Status != ProjectStatus.Cancelled
                              && (s.Status == ProjectStageStatus.Ready || s.Status == ProjectStageStatus.AwaitingApproval
                                  || (s.Status != ProjectStageStatus.Done && s.PlannedEnd != null && s.PlannedEnd < today))
                          orderby p.Number, s.Sequence
                          select new { ProjectId = p.Id, p.Number, ProjectName = p.Name, StageId = s.Id, s.Code, s.Name, s.Status, s.ResponsibleUserId, s.PlannedEnd })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new ProjectStageAgenda(r.ProjectId, r.Number, r.ProjectName, r.StageId, r.Code, r.Name,
                r.Status == ProjectStageStatus.AwaitingApproval ? StageAgendaKind.AwaitingApproval
                    : r.PlannedEnd is { } end && end < today ? StageAgendaKind.Late : StageAgendaKind.Ready,
                r.ResponsibleUserId, r.PlannedEnd))
            .ToList();
    }
}
