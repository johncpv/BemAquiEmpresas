using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class ProjectService
{
    /// <summary>Lista de projetos (COM-05 CA 1, 2): por página, com nomes resolvidos em lote; margem e recebido em rotas próprias.</summary>
    public async Task<ProjectListPage> ListAsync(
        string? q, string? situation, Guid? partyId, Guid? managerId, PageRequest page, CancellationToken cancellationToken = default) =>
        await ListAsync(q, situation, partyId, managerId, page, null, cancellationToken);

    /// <summary>Lista com o filtro "Tipo" (EXE-01b CA 12): <c>fabricacao</c> ou <c>servico</c>; outro valor, todos.</summary>
    public async Task<ProjectListPage> ListAsync(
        string? q, string? situation, Guid? partyId, Guid? managerId, PageRequest page, string? kind, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var projects = db.Projects.AsNoTracking();
        projects = situation switch
        {
            "andamento" => projects.Where(p => p.Status != ProjectStatus.Closed && p.Status != ProjectStatus.Cancelled && p.Status != ProjectStatus.Delivered),
            "entregue" => projects.Where(p => p.Status == ProjectStatus.Delivered),
            "encerrado" => projects.Where(p => p.Status == ProjectStatus.Closed),
            "cancelado" => projects.Where(p => p.Status == ProjectStatus.Cancelled),
            _ => projects,
        };
        projects = kind switch
        {
            "fabricacao" => projects.Where(p => p.ExecutionKind == ExecutionKind.Fabrication),
            "servico" => projects.Where(p => p.ExecutionKind == ExecutionKind.Service),
            _ => projects,
        };
        if (partyId is { } party)
        {
            projects = projects.Where(p => p.PartyId == party);
        }

        if (managerId is { } manager)
        {
            projects = projects.Where(p => p.ManagerUserId == manager);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = $"%{q.Trim()}%";
            projects = projects.Where(p => EF.Functions.ILike(p.Number, pattern) || EF.Functions.ILike(p.Name, pattern));
        }

        var total = await projects.CountAsync(cancellationToken);
        var rows = await projects.OrderByDescending(p => p.CreatedAt).Skip(page.Skip).Take(page.PageSize)
            .Join(db.Contracts, p => p.ContractId, c => c.Id, (p, c) => new
            {
                Project = p,
                TotalValue = c.TotalValue + db.ContractAmendments.Where(a => a.ContractId == c.Id && a.Status == AmendmentStatus.Approved).Sum(a => a.ValueDelta),
            })
            .ToListAsync(cancellationToken);
        var names = (await parties.FindManyAsync(rows.Select(r => r.Project.PartyId).Distinct().ToList(), cancellationToken)).ToDictionary(p => p.Id, p => p.TradeName ?? p.LegalName);
        var managers = new Dictionary<Guid, string?>();
        foreach (var userId in rows.Where(r => r.Project.ManagerUserId is not null).Select(r => r.Project.ManagerUserId!.Value).Distinct())
        {
            managers[userId] = await users.DisplayNameAsync(userId, cancellationToken);
        }

        // PLN-01b CA 8 e 9: entrega prevista, folga e risco pela mesma função do Projeto 360 e do Kanban.
        var forecasts = await ForecastViewsAsync([.. rows.Select(r => (r.Project.Id, r.Project.Status, r.Project.PromisedDate, r.Project.ExecutionKind))], cancellationToken);
        // EXE-01a CA 29: etapa pela função única; no serviço, o "A" depende do marco de aceite do contrato (uma consulta para a página).
        var serviceContracts = rows.Where(r => r.Project.ExecutionKind == ExecutionKind.Service).Select(r => r.Project.ContractId).Distinct().ToList();
        HashSet<Guid> withAcceptance = serviceContracts.Count == 0 ? [] : (await db.ContractMilestones.AsNoTracking()
            .Where(m => serviceContracts.Contains(m.ContractId) && m.TriggerEvent == TriggerEvent.TechnicalAcceptance).Select(m => m.ContractId).Distinct().ToListAsync(cancellationToken))
            .Concat(await (from m in db.ContractAmendmentMilestones.AsNoTracking()
                           join a in db.ContractAmendments.AsNoTracking() on m.AmendmentId equals a.Id
                           where serviceContracts.Contains(a.ContractId) && a.Status == AmendmentStatus.Approved && m.TriggerEvent == TriggerEvent.TechnicalAcceptance
                           select a.ContractId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var delays = await StageDelaysAsync([.. rows.Where(r => r.Project.ExecutionKind == ExecutionKind.Service).Select(r => r.Project.Id)], cancellationToken);
        return new ProjectListPage(rows.Select(r =>
        {
            var f = forecasts[r.Project.Id];
            var stage = ProjectStageMap.For(r.Project.ExecutionKind, r.Project.Status, r.Project.AcceptedOn is not null, withAcceptance.Contains(r.Project.ContractId));
            return new ProjectListRow(
                r.Project.Id, r.Project.Number, r.Project.Name, r.Project.PartyId, names.GetValueOrDefault(r.Project.PartyId, string.Empty), r.Project.Status, r.Project.PromisedDate,
                f.DelayDays, r.TotalValue, r.Project.ManagerUserId, r.Project.ManagerUserId is { } m ? managers.GetValueOrDefault(m) : null, r.Project.ContractId,
                f.ForecastDate, f.SlackDays, f.Risk, f.Reason, r.Project.ExecutionKind, stage, delays.GetValueOrDefault(r.Project.Id));
        }).ToList(), page.Page, page.PageSize, total);
    }

    /// <summary>
    /// Pior prazo das etapas dos projetos de serviço da página (EXE-03c CA 6), com o recurso por perfil; encerrado ou cancelado fica no prazo.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, StageDelay>> StageDelaysAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken ct)
    {
        if (projectIds.Count == 0 || !ServiceExecutionReleased)
        {
            return new Dictionary<Guid, StageDelay>();
        }

        var today = BusinessTime.Today(clock);
        var riskDays = await CommercialParametersService.StageRiskDaysAsync(db, ct);
        var rows = await (from s in db.ProjectServiceStages.AsNoTracking()
                          join p in db.Projects.AsNoTracking() on s.ProjectId equals p.Id
                          where projectIds.Contains(s.ProjectId) && s.Status != ProjectStageStatus.Done && s.PlannedEnd != null
                              && p.Status != ProjectStatus.Closed && p.Status != ProjectStatus.Cancelled
                          select new { s.ProjectId, s.Status, s.PlannedEnd }).ToListAsync(ct);
        return rows.GroupBy(r => r.ProjectId).ToDictionary(g => g.Key, g => ServiceStageFlow.Worst(g.Select(r => ServiceStageFlow.Delay(r.Status, r.PlannedEnd, today, riskDays))));
    }

    /// <summary>Margem orçada dos projetos da página (CA 1), com <c>projects.view_cost</c>; sem orçamento de custo, null (não é 100%).</summary>
    public async Task<Result<IReadOnlyList<ProjectMargin>>> MarginsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (!await permissions.HasPermissionAsync("projects", "view_cost", cancellationToken))
        {
            return NoCost();
        }

        var rows = await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id)).Join(db.Contracts, p => p.ContractId, c => c.Id, (p, c) => new { p.Id, c.TotalValue })
            .ToListAsync(cancellationToken);
        var budgets = await db.ProjectBudgets.AsNoTracking().Where(b => ids.Contains(b.ProjectId)).GroupBy(b => b.ProjectId)
            .Select(g => new { g.Key, Total = g.Sum(b => b.BudgetedAmount) }).ToDictionaryAsync(g => g.Key, g => g.Total, cancellationToken);
        return rows.Select(r => new ProjectMargin(r.Id, r.TotalValue == 0 || budgets.GetValueOrDefault(r.Id) == 0 ? null : Math.Round((r.TotalValue - budgets.GetValueOrDefault(r.Id)) / r.TotalValue * 100, 1, MidpointRounding.AwayFromZero))).ToList();
    }

    /// <summary>% recebido do contratado (CA 1), com <c>finance.view</c>.</summary>
    public async Task<Result<IReadOnlyList<ProjectReceived>>> ReceivedAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (!await permissions.HasPermissionAsync("finance", "view", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "O financeiro do projeto é restrito. Fale com o administrador.");
        }

        var rows = await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id)).Join(db.Contracts, p => p.ContractId, c => c.Id, (p, c) => new { p.Id, c.TotalValue })
            .ToListAsync(cancellationToken);
        var list = new List<ProjectReceived>();
        foreach (var r in rows)
        {
            var received = (await receivables.ByProjectAsync(r.Id, cancellationToken)).Where(x => x.Status != BemAqui.Finance.Contracts.ReceivableStatus.Cancelled).Sum(x => x.Amount - x.Balance);
            list.Add(new ProjectReceived(r.Id, received, r.TotalValue == 0 ? 0 : Math.Round(received / r.TotalValue * 100, 1, MidpointRounding.AwayFromZero)));
        }

        return list;
    }

    private static Error NoCost() => Error.Forbidden(Error.Codes.Forbidden, "Custo e margem do projeto são restritos. Fale com o administrador.");
}
