using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Cronômetro e Minhas horas (EXE-04b CA 1 a 6). O cronômetro é sempre do funcionário ligado ao usuário; início e fim são o relógio do servidor (a
/// duração nunca vem do navegador) e o dia é a data de São Paulo do início. Parar o de outro funcionário só com <c>projects.edit</c>, pela aba Horas.
/// </summary>
public sealed partial class ProjectTimeService
{
    private static readonly ProjectStageStatus[] OpenStages = [ProjectStageStatus.Ready, ProjectStageStatus.InProgress, ProjectStageStatus.AwaitingApproval];

    // ----- Cronômetro (CA 1 a 5) -----

    public async Task<Result<MyTimerView>> MyTimerAsync(CancellationToken cancellationToken = default)
    {
        if (FeatureError() is { } released)
        {
            return released;
        }

        var access = await AccessAsync(cancellationToken);
        return await MyTimerViewAsync(access, cancellationToken);
    }

    public async Task<Result<MyTimerView>> StartTimerAsync(TimerStartInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadAsync(input.ProjectId, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var access = await AccessAsync(cancellationToken);
        if (!access.CanLog && !access.CanEdit)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Você não tem acesso a esta funcionalidade. Fale com o administrador.");
        }

        if (access.MyEmployeeId is not { } mine)
        {
            return QuoteService.Invalid("employeeId", ProjectTimeRules.NoEmployee);
        }

        var found = await employees.FindAsync([mine], cancellationToken);
        var employee = found.Count > 0 ? found[0] : null;
        if (EmployeeError(employee) is { } employeeError)
        {
            return employeeError;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var project = await LockProjectAsync(input.ProjectId, cancellationToken);
        if (await FrozenAsync(project, cancellationToken))
        {
            return Frozen();
        }

        if (!ProjectTimeRules.AcceptsProject(project.Status))
        {
            return Error.Conflict("project_not_started", "Inicie o projeto (ou a primeira etapa) antes de lançar horas.");
        }

        var stage = await db.ProjectServiceStages.AsNoTracking().FirstOrDefaultAsync(s => s.Id == input.StageId && s.ProjectId == input.ProjectId, cancellationToken);
        if (stage is null)
        {
            return Error.NotFound("project_stage_not_found", "Etapa não encontrada neste projeto.");
        }

        // Etapa concluída aceita horas só à mão, com motivo (EXE-04a CA 1): o cronômetro fica nas etapas abertas.
        if (!ProjectTimeRules.AcceptsStage(stage.Status, false))
        {
            return stage.Status == ProjectStageStatus.Done
                ? Error.Conflict("stage_not_accepting_time", "Etapa concluída: lance as horas à mão, com o motivo.")
                : Error.Conflict("stage_not_accepting_time", "Esta etapa ainda não começou: use a etapa atual.");
        }

        if (await db.ProjectTimers.AnyAsync(t => t.EmployeeId == mine, cancellationToken))
        {
            return Running();
        }

        var now = clock.GetUtcNow();
        db.ProjectTimers.Add(new ProjectTimer
        {
            EmployeeId = mine, ProjectId = project.Id, StageId = stage.Id, PositionId = employee!.PositionId == Guid.Empty ? null : employee.PositionId,
            StartedBy = currentUser.UserId, StartedAt = now, WorkDate = DateOnly.FromDateTime(BusinessTime.ToBusiness(now).DateTime),
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return Running();
        }

        await transaction.CommitAsync(cancellationToken);
        return await MyTimerViewAsync(access, cancellationToken);
    }

    /// <summary>Para o meu cronômetro (CA 1 e 2): trava a linha, decide pela duração e grava o lançamento na mesma transação.</summary>
    public async Task<Result<TimerStopView>> StopMyTimerAsync(CancellationToken cancellationToken = default)
    {
        if (FeatureError() is { } released)
        {
            return released;
        }

        var access = await AccessAsync(cancellationToken);
        if (access.MyEmployeeId is not { } mine)
        {
            return QuoteService.Invalid("employeeId", ProjectTimeRules.NoEmployee);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var timer = await db.ProjectTimers.FromSql($"SELECT * FROM commercial.project_timers WHERE employee_id = {mine} FOR UPDATE").FirstOrDefaultAsync(cancellationToken);
        return timer is null ? NoTimer() : await StopLockedAsync(transaction, timer, cancellationToken);
    }

    /// <summary>Parar o cronômetro de outro funcionário (CA 5): só com <c>projects.edit</c>; cronômetro de outro projeto, 404 (IDOR).</summary>
    public async Task<Result<TimerStopView>> StopTimerAsync(Guid id, Guid timerId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var access = await AccessAsync(cancellationToken);
        if (!access.CanEdit)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Parar o cronômetro de outro funcionário exige a permissão de editar projetos.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var timer = await db.ProjectTimers.FromSql($"SELECT * FROM commercial.project_timers WHERE id = {timerId} FOR UPDATE").FirstOrDefaultAsync(cancellationToken);
        return timer is null || timer.ProjectId != id ? NoTimer() : await StopLockedAsync(transaction, timer, cancellationToken);
    }

    private async Task<Result<TimerStopView>> StopLockedAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, ProjectTimer timer, CancellationToken ct)
    {
        var project = await LockProjectAsync(timer.ProjectId, ct);
        var (outcome, entry) = await timers.StopAsync(timer, clock.GetUtcNow(), await FrozenAsync(project, ct), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new TimerStopView(outcome, ProjectTimerRules.Message(outcome), timer.ProjectId, entry?.Id, entry?.Minutes);
    }

    private async Task<MyTimerView> MyTimerViewAsync(Access access, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var warning = access.MyEmployeeId is null && (access.CanLog || access.CanEdit) ? ProjectTimeRules.NoEmployee : null;
        if (access.MyEmployeeId is not { } mine)
        {
            return new MyTimerView(null, warning, now);
        }

        var open = await (from t in db.ProjectTimers.AsNoTracking()
                          join p in db.Projects.AsNoTracking() on t.ProjectId equals p.Id
                          join s in db.ProjectServiceStages.AsNoTracking() on t.StageId equals s.Id
                          where t.EmployeeId == mine
                          select new { t.Id, t.ProjectId, p.Number, p.Name, t.StageId, s.Code, StageName = s.Name, t.StartedAt, t.WorkDate }).FirstOrDefaultAsync(ct);
        if (open is null)
        {
            return new MyTimerView(null, null, now);
        }

        var stale = ProjectTimerRules.IsStale(open.StartedAt, now);
        return new MyTimerView(
            new TimerView(open.Id, open.ProjectId, open.Number, open.Name, open.StageId, open.Code, open.StageName, open.StartedAt, open.WorkDate, Elapsed(open.StartedAt, now), stale,
                stale ? $"Cronômetro aberto há {ProjectTimerRules.OpenHours(open.StartedAt, now)} h. Pare ou corrija." : null),
            null, now);
    }

    private async Task<IReadOnlyList<OpenTimerView>> OpenTimersAsync(Guid projectId, IReadOnlyDictionary<Guid, string> stageCodes, CancellationToken ct)
    {
        var open = await db.ProjectTimers.AsNoTracking().Where(t => t.ProjectId == projectId).OrderBy(t => t.StartedAt).ToListAsync(ct);
        if (open.Count == 0)
        {
            return [];
        }

        var names = (await employees.FindAsync(open.Select(t => t.EmployeeId).Distinct().ToList(), ct)).ToDictionary(e => e.Id, e => e.Name);
        var now = clock.GetUtcNow();
        return open.Select(t => new OpenTimerView(t.Id, names.GetValueOrDefault(t.EmployeeId, "Funcionário"), stageCodes.GetValueOrDefault(t.StageId, "?"), t.StartedAt, Elapsed(t.StartedAt, now)))
            .ToList();
    }

    private static long Elapsed(DateTimeOffset startedAt, DateTimeOffset now) => now <= startedAt ? 0 : (long)(now - startedAt).TotalSeconds;

    // ----- Minhas horas (CA 6) -----

    public async Task<Result<MyWeekView>> MyWeekAsync(DateOnly? week, CancellationToken cancellationToken = default)
    {
        if (FeatureError() is { } released)
        {
            return released;
        }

        var access = await AccessAsync(cancellationToken);
        var today = Today;
        var start = ProjectTimerRules.WeekStart(week ?? today);
        var end = start.AddDays(6);
        var days = await RetroactiveDaysAsync(cancellationToken);
        if (access.MyEmployeeId is not { } mine)
        {
            return new MyWeekView(start, end, today, 0, Enumerable.Range(0, 7).Select(i => new MyDayView(start.AddDays(i), 0, [])).ToList(), [], [],
                ProjectTimeRules.NoEmployee, days, access.WithCost ? 0m : null);
        }

        var rows = await (from e in db.ProjectTimeEntries.AsNoTracking()
                          join p in db.Projects.AsNoTracking() on e.ProjectId equals p.Id
                          join s in db.ProjectServiceStages.AsNoTracking() on e.StageId equals s.Id
                          where e.EmployeeId == mine && e.DeletedAt == null && e.WorkDate >= start && e.WorkDate <= end
                          orderby e.WorkDate, e.CreatedAt
                          select new { e.Id, e.WorkDate, e.ProjectId, p.Number, p.Name, e.StageId, s.Code, StageName = s.Name, e.Minutes, e.Description, e.Origin, e.CostMissing, e.Amount })
            .ToListAsync(cancellationToken);
        var byDay = rows.ToLookup(r => r.WorkDate);
        var dayViews = Enumerable.Range(0, 7).Select(i =>
        {
            var date = start.AddDays(i);
            var entries = byDay[date].Select(r => new MyTimeEntryView(r.Id, r.ProjectId, r.Number, r.Name, r.StageId, r.Code, r.StageName, r.Minutes, r.Description, r.Origin, r.CostMissing,
                access.WithCost ? r.Amount : null)).ToList();
            return new MyDayView(date, entries.Sum(e => e.Minutes), entries);
        }).ToList();

        var targets = await TargetsAsync(cancellationToken);
        var recent = await db.ProjectTimeEntries.AsNoTracking().Where(e => e.EmployeeId == mine && e.DeletedAt == null && e.WorkDate >= today.AddDays(-60))
            .OrderByDescending(e => e.CreatedAt).Select(e => new { e.ProjectId, e.StageId }).Take(200).ToListAsync(cancellationToken);
        var byStage = targets.ToDictionary(t => t.StageId);
        var suggestions = recent.Select(r => r.StageId).Distinct().Where(byStage.ContainsKey).Take(5).Select(id => byStage[id]).ToList();
        return new MyWeekView(start, end, today, rows.Sum(r => r.Minutes), dayViews, suggestions, targets, null, days, access.WithCost ? rows.Sum(r => r.Amount) : null);
    }

    /// <summary>Etapas abertas (pronta, em andamento, aguardando aprovação) dos projetos de serviço que aceitam horas, até 300.</summary>
    private async Task<List<TimeTarget>> TargetsAsync(CancellationToken ct) =>
        await (from s in db.ProjectServiceStages.AsNoTracking()
               join p in db.Projects.AsNoTracking() on s.ProjectId equals p.Id
               where p.ExecutionKind == ExecutionKind.Service && (p.Status == ProjectStatus.InProgress || p.Status == ProjectStatus.Delivered) && OpenStages.Contains(s.Status)
                     && !db.Contracts.Any(c => c.Id == p.ContractId && c.Status == ContractStatus.Cancelled)
               orderby p.Number, s.Sequence
               select new TimeTarget(p.Id, p.Number, p.Name, s.Id, s.Code, s.Name)).Take(300).ToListAsync(ct);

    // ----- Histórico do custo (CA 7) -----

    public async Task<Result<IReadOnlyList<TimeEntryCostHistoryView>>> CostHistoryAsync(Guid id, Guid entryId, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        if (!await db.ProjectTimeEntries.AsNoTracking().AnyAsync(e => e.Id == entryId && e.ProjectId == id, cancellationToken))
        {
            return Error.NotFound("project_time_entry_not_found", "Lançamento de horas não encontrado neste projeto.");
        }

        var history = await db.TimeEntryCostHistory.AsNoTracking().Where(h => h.TimeEntryId == entryId).OrderBy(h => h.Seq)
            .Select(h => new TimeEntryCostHistoryView(h.Seq, h.PreviousHourlyCost, h.HourlyCost, h.PreviousAmount, h.Amount, h.Reason, h.RecordedAt)).ToListAsync(cancellationToken);
        return Result<IReadOnlyList<TimeEntryCostHistoryView>>.Success(history);
    }

    private Error? FeatureError() => tenant.Resolved?.HasFeature(BusinessProfileCatalog.ServiceExecutionFeature) == true
        ? null
        : Error.Forbidden(Error.Codes.ModuleNotReleased, "Funcionalidade não liberada nessa versão do sistema.");

    private static Error Running() => Error.Conflict("timer_already_running", ProjectTimerRules.AlreadyRunning);

    private static Error NoTimer() => Error.NotFound("timer_not_found", "Nenhum cronômetro aberto.");
}
