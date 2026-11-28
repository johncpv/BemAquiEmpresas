using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.HR.Contracts;
using BemAqui.Identity.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Horas por etapa do projeto de serviço (EXE-04a): lançar, corrigir e excluir com o custo na razão <c>commercial.project_costs</c> na mesma
/// transação (lançamento <c>seq</c> 1; correção e exclusão <c>seq</c> n+1 com a diferença), e a aba Horas com a visibilidade por permissão. O custo
/// vem do cargo do funcionário (<see cref="IHourlyCost"/>), nunca do salário; o cargo e o custo-hora ficam em snapshot no lançamento (mesmo
/// retroativo: custo de hoje, decisão do mantenedor). A soma de 24 h no dia é só deste módulo: não há contrato de apontamentos da produção.
/// </summary>
public sealed class ProjectTimeService(
    ICommercialDb db, IEmployees employees, IHourlyCost hourlyCosts, IUserEmployeeLink userLinks, IUserDirectory users, ICurrentUser currentUser,
    TenantContextHolder tenant, IPermissionChecker permissions, TimeProvider clock)
{
    /// <summary>Parâmetro do prazo retroativo (CA 1): de 0 a 31 dias; ausente, 7.</summary>
    public const string RetroactiveDaysKey = "time.retroactive_days";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private DateOnly Today => BusinessTime.Today(clock);

    // ----- Leitura (CA 9) -----

    public async Task<Result<ProjectTimeView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        return loaded.IsFailure ? loaded.Error! : await ViewAsync(loaded.Value, cancellationToken);
    }

    private async Task<ProjectTimeView> ViewAsync(Project project, CancellationToken ct)
    {
        var access = await AccessAsync(ct);
        var frozen = await FrozenAsync(project, ct);
        var days = await RetroactiveDaysAsync(ct);
        var stages = await db.ProjectServiceStages.AsNoTracking().Where(s => s.ProjectId == project.Id).OrderBy(s => s.Sequence).ToListAsync(ct);
        var entries = await db.ProjectTimeEntries.AsNoTracking().Where(e => e.ProjectId == project.Id && e.DeletedAt == null)
            .OrderByDescending(e => e.WorkDate).ThenByDescending(e => e.CreatedAt).ToListAsync(ct);
        var current = ServiceStagePlan.Current(stages.Select(s => (s.Sequence, s.Code, s.Name, s.Status)).ToList());
        var byStage = entries.GroupBy(e => e.StageId).ToDictionary(g => g.Key, g => (Minutes: g.Sum(e => e.Minutes), Amount: g.Sum(e => e.Amount)));
        var stageViews = stages.Select(s =>
        {
            var (minutes, amount) = byStage.GetValueOrDefault(s.Id);
            var logged = ProjectTimeRules.Hours(minutes);
            return new ProjectTimeStageView(s.Id, s.Sequence, s.Code, s.Name, s.Status, s.PlannedHours, logged, ProjectTimeRules.Percent(s.PlannedHours, logged),
                current is { } c && c.Code == s.Code, access.WithCost ? amount : null);
        }).ToList();

        // Lançamentos visíveis: todos para quem vê por pessoa; os próprios (funcionário ligado ou lançados por mim) para os demais.
        var visible = access.ByPerson ? entries : entries.Where(e => Own(e, access)).ToList();
        var names = (await employees.FindAsync(visible.Select(e => e.EmployeeId).Distinct().ToList(), ct)).ToDictionary(e => e.Id, e => e.Name);
        var recorders = new Dictionary<Guid, string?>();
        foreach (var by in visible.Where(e => e.RecordedBy is not null).Select(e => e.RecordedBy!.Value).Distinct())
        {
            recorders[by] = await users.DisplayNameAsync(by, ct);
        }

        var stageCodes = stages.ToDictionary(s => s.Id, s => s.Code);
        var entryViews = visible.Select(e => new ProjectTimeEntryView(
            e.Id, e.StageId, stageCodes.GetValueOrDefault(e.StageId, "?"), e.EmployeeId, names.GetValueOrDefault(e.EmployeeId, "Funcionário"), e.WorkDate, e.Minutes, e.Description, e.Origin,
            e.RecordedBy is { } r ? recorders.GetValueOrDefault(r) : null, e.RecordedByOther, e.CreatedAt, e.CorrectedAt, e.CorrectionReason,
            Own(e, access), e.CostMissing, !frozen && CanChange(e, access, days), e.Version, access.WithCost ? e.Amount : null)).ToList();

        IReadOnlyList<ProjectTimePersonView>? people = null;
        if (access.ByPerson)
        {
            people = entries.GroupBy(e => e.EmployeeId)
                .Select(g => new ProjectTimePersonView(g.Key, names.GetValueOrDefault(g.Key, "Funcionário"), ProjectTimeRules.Hours(g.Sum(e => e.Minutes)), access.WithCost ? g.Sum(e => e.Amount) : null))
                .OrderByDescending(p => p.Hours).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();
        }

        IReadOnlyList<TimeEmployeeOption>? options = null;
        if (access.CanEdit && !frozen)
        {
            options = (await employees.ActiveAsync(ct)).Where(e => e.Status == EmployeeSituation.Active).OrderBy(e => e.Name, StringComparer.Ordinal)
                .Select(e => new TimeEmployeeOption(e.Id, e.Name)).ToList();
        }

        var canAct = access.CanLog || access.CanEdit;
        var canLog = !frozen && ProjectTimeRules.AcceptsProject(project.Status) && canAct && (access.MyEmployeeId is not null || access.CanEdit);
        return new ProjectTimeView(project.Id, frozen, canLog, access.CanEdit && !frozen, canAct && access.MyEmployeeId is null ? ProjectTimeRules.NoEmployee : null,
            access.MyEmployeeId, days, access.ByPerson, stages.Sum(s => s.PlannedHours), ProjectTimeRules.Hours(entries.Sum(e => e.Minutes)), stageViews, entryViews,
            access.WithCost ? entries.Sum(e => e.Amount) : null, people, options);
    }

    // ----- Lançar (CA 1 a 4, 6 a 8) -----

    public async Task<Result<ProjectTimeView>> LogAsync(Guid id, ProjectTimeEntryInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        if (TextError(input.Minutes, input.Description, input.Reason) is { } invalid)
        {
            return invalid;
        }

        var access = await AccessAsync(cancellationToken);
        if (!access.CanLog && !access.CanEdit)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Você não tem acesso a esta funcionalidade. Fale com o administrador.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var project = await LockProjectAsync(id, cancellationToken);
        if (await FrozenAsync(project, cancellationToken))
        {
            return Frozen();
        }

        if (!ProjectTimeRules.AcceptsProject(project.Status))
        {
            return Error.Conflict("project_not_started", "Inicie o projeto (ou a primeira etapa) antes de lançar horas.");
        }

        var stage = await db.ProjectServiceStages.AsNoTracking().FirstOrDefaultAsync(s => s.Id == input.StageId && s.ProjectId == id, cancellationToken);
        if (stage is null)
        {
            return Error.NotFound("project_stage_not_found", "Etapa não encontrada neste projeto.");
        }

        if (stage.Status == ProjectStageStatus.Done && access.CanEdit && string.IsNullOrWhiteSpace(input.Reason))
        {
            return QuoteService.Invalid("reason", "Informe o motivo para lançar horas numa etapa concluída.");
        }

        if (!ProjectTimeRules.AcceptsStage(stage.Status, access.CanEdit))
        {
            return stage.Status == ProjectStageStatus.Done
                ? Error.Conflict("stage_not_accepting_time", "Etapa concluída: só quem edita o projeto lança horas nela, com motivo.")
                : Error.Conflict("stage_not_accepting_time", "Esta etapa ainda não começou: lance as horas na etapa atual.");
        }

        var employeeId = input.EmployeeId ?? access.MyEmployeeId;
        if (employeeId is null)
        {
            return QuoteService.Invalid("employeeId", ProjectTimeRules.NoEmployee);
        }

        if (employeeId != access.MyEmployeeId && !access.CanEdit)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Lançar horas de outro funcionário exige a permissão de editar projetos.");
        }

        var found = await employees.FindAsync([employeeId.Value], cancellationToken);
        var employee = found.Count > 0 ? found[0] : null;
        if (EmployeeError(employee) is { } employeeError)
        {
            return employeeError;
        }

        if (ProjectTimeRules.DateError(input.WorkDate, Today, await RetroactiveDaysAsync(cancellationToken)) is { } dateError)
        {
            return QuoteService.Invalid("workDate", dateError);
        }

        if (await DayErrorAsync(employeeId.Value, input.WorkDate, input.Minutes, null, cancellationToken) is { } dayError)
        {
            return dayError;
        }

        var positionId = employee!.PositionId == Guid.Empty ? (Guid?)null : employee.PositionId;
        var rate = positionId is { } p ? await hourlyCosts.ForPositionAsync(p, cancellationToken) : null;
        var hasRate = rate is > 0;
        var now = clock.GetUtcNow();
        var entry = new ProjectTimeEntry
        {
            ProjectId = id, StageId = stage.Id, EmployeeId = employeeId.Value, PositionId = positionId, WorkDate = input.WorkDate, Minutes = input.Minutes,
            Description = Clean(input.Description), HourlyCostSnapshot = hasRate ? rate : null, Amount = ProjectTimeRules.Cost(input.Minutes, rate), CostMissing = !hasRate,
            RecordedBy = currentUser.UserId, RecordedByOther = employeeId != access.MyEmployeeId, CreatedAt = now, CostSeq = 1,
            Reason = stage.Status == ProjectStageStatus.Done ? Clean(input.Reason) : null,
        };
        db.ProjectTimeEntries.Add(entry);
        AddLedger(entry, 1, entry.Amount, now);
        return await CommitAsync(transaction, project, cancellationToken);
    }

    // ----- Corrigir e excluir (CA 5 a 7) -----

    public async Task<Result<ProjectTimeView>> CorrectAsync(Guid id, Guid entryId, ProjectTimeEntryUpdateInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        if (TextError(input.Minutes, input.Description, input.Reason) is { } invalid)
        {
            return invalid;
        }

        var access = await AccessAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var locked = await LockEntryAsync(id, entryId, input.Version, cancellationToken);
        if (locked.IsFailure)
        {
            return locked.Error!;
        }

        var (project, entry) = locked.Value;
        var days = await RetroactiveDaysAsync(cancellationToken);
        var self = SelfChange(entry, access, days) && ProjectTimeRules.WithinWindow(input.WorkDate, Today, days);
        if (ChangeError(self, access, input.Reason) is { } refused)
        {
            return refused;
        }

        var dateError = self ? ProjectTimeRules.DateError(input.WorkDate, Today, days) : input.WorkDate > Today ? "A data não pode ser depois de hoje." : null;
        if (dateError is not null)
        {
            return QuoteService.Invalid("workDate", dateError);
        }

        if (await DayErrorAsync(entry.EmployeeId, input.WorkDate, input.Minutes, entry.Id, cancellationToken) is { } dayError)
        {
            return dayError;
        }

        var now = clock.GetUtcNow();
        var amount = ProjectTimeRules.Cost(input.Minutes, entry.HourlyCostSnapshot);
        entry.CostSeq++;
        AddLedger(entry, entry.CostSeq, ProjectTimeRules.LedgerDifference(entry.Amount, amount), now);
        entry.Amount = amount;
        entry.WorkDate = input.WorkDate;
        entry.Minutes = input.Minutes;
        entry.Description = Clean(input.Description);
        entry.CorrectedAt = now;
        entry.CorrectedBy = currentUser.UserId;
        entry.CorrectionReason = Clean(input.Reason);
        return await CommitAsync(transaction, project, cancellationToken);
    }

    public async Task<Result<ProjectTimeView>> DeleteAsync(Guid id, Guid entryId, ProjectTimeEntryDeleteInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        if (input.Reason is { Length: > ProjectTimeRules.MaxReason })
        {
            return QuoteService.Invalid("reason", "O motivo tem até 200 caracteres.");
        }

        var access = await AccessAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var locked = await LockEntryAsync(id, entryId, input.Version, cancellationToken);
        if (locked.IsFailure)
        {
            return locked.Error!;
        }

        var (project, entry) = locked.Value;
        if (ChangeError(SelfChange(entry, access, await RetroactiveDaysAsync(cancellationToken)), access, input.Reason) is { } refused)
        {
            return refused;
        }

        var now = clock.GetUtcNow();
        entry.CostSeq++;
        AddLedger(entry, entry.CostSeq, ProjectTimeRules.LedgerDifference(entry.Amount, 0m), now);
        entry.DeletedAt = now;
        entry.DeletedBy = currentUser.UserId;
        entry.DeletionReason = Clean(input.Reason);
        return await CommitAsync(transaction, project, cancellationToken);
    }

    // ----- Apoio -----

    /// <summary>Permissões e o funcionário do usuário, lidos uma vez por pedido.</summary>
    private sealed record Access(bool CanLog, bool CanEdit, bool WithCost, Guid? UserId, Guid? MyEmployeeId)
    {
        public bool ByPerson => CanEdit || WithCost;
    }

    private async Task<Access> AccessAsync(CancellationToken ct)
    {
        var me = currentUser.UserId;
        return new Access(
            await permissions.HasPermissionAsync("projects", "log_time", ct), await permissions.HasPermissionAsync("projects", "edit", ct),
            await permissions.HasPermissionAsync("projects", "view_cost", ct), me, me is { } u ? await userLinks.EmployeeOfUserAsync(u, ct) : null);
    }

    private static bool Own(ProjectTimeEntry e, Access access) =>
        (access.MyEmployeeId is { } mine && e.EmployeeId == mine) || (access.UserId is { } me && e.RecordedBy == me);

    /// <summary>O autor (quem lançou, com <c>projects.log_time</c>) corrige e exclui dentro do prazo retroativo, sem motivo (CA 5).</summary>
    private bool SelfChange(ProjectTimeEntry e, Access access, int days) =>
        access.CanLog && access.UserId is { } me && e.RecordedBy == me && ProjectTimeRules.WithinWindow(e.WorkDate, Today, days);

    private bool CanChange(ProjectTimeEntry e, Access access, int days) => access.CanEdit || SelfChange(e, access, days);

    /// <summary>Fora do caminho do autor no prazo: só com <c>projects.edit</c> e motivo (CA 5).</summary>
    private static Error? ChangeError(bool self, Access access, string? reason)
    {
        if (self)
        {
            return null;
        }

        if (!access.CanEdit)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Só quem lançou, dentro do prazo, ou quem edita o projeto muda este lançamento.");
        }

        return string.IsNullOrWhiteSpace(reason) ? QuoteService.Invalid("reason", "Informe o motivo.") : null;
    }

    private static Error? TextError(int minutes, string? description, string? reason)
    {
        if (ProjectTimeRules.MinutesError(minutes) is { } minutesError)
        {
            return QuoteService.Invalid("minutes", minutesError);
        }

        if (description is { Length: > ProjectTimeRules.MaxDescription })
        {
            return QuoteService.Invalid("description", "A descrição tem até 500 caracteres.");
        }

        return reason is { Length: > ProjectTimeRules.MaxReason } ? QuoteService.Invalid("reason", "O motivo tem até 200 caracteres.") : null;
    }

    /// <summary>Funcionário ativo hoje (CA 2): o RH não guarda a situação por data, então vale a de hoje (afastado ou desligado, 422).</summary>
    private static Error? EmployeeError(EmployeeSummary? employee)
    {
        if (employee is null || !employee.IsActive || employee.Status == EmployeeSituation.Terminated)
        {
            return QuoteService.Invalid("employeeId", "Funcionário desligado nessa data.");
        }

        return employee.Status == EmployeeSituation.OnLeave ? QuoteService.Invalid("employeeId", "Funcionário afastado nessa data.") : null;
    }

    /// <summary>
    /// Soma do dia do funcionário neste módulo (CA 4), com uma trava por funcionário e dia (<c>pg_advisory_xact_lock</c>) para dois lançamentos
    /// paralelos não passarem juntos das 24 h.
    /// </summary>
    private async Task<Error?> DayErrorAsync(Guid employeeId, DateOnly date, int minutes, Guid? except, CancellationToken ct)
    {
        var key = "time-day:" + employeeId.ToString("N") + ":" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))) AS l").ToListAsync(ct);
        var others = await db.ProjectTimeEntries.Where(e => e.EmployeeId == employeeId && e.WorkDate == date && e.DeletedAt == null && e.Id != except)
            .SumAsync(e => (int?)e.Minutes, ct) ?? 0;
        return ProjectTimeRules.ExceedsDay(others, minutes)
            ? QuoteService.Invalid("minutes", $"As horas de {date.ToString("dd/MM/yyyy", PtBr)} passam de 24 h.")
            : null;
    }

    private void AddLedger(ProjectTimeEntry entry, int seq, decimal amount, DateTimeOffset now) =>
        db.ProjectCosts.Add(new ProjectCost
        {
            ProjectId = entry.ProjectId, CostType = CostType.Labor, Source = ProjectTimeRules.Source(seq), SourceId = entry.Id, Seq = seq, Amount = amount,
            OccurredOn = entry.WorkDate, RecordedAt = now,
        });

    /// <summary>Projeto do tenant (404), com o recurso por perfil (403 <c>module_not_released</c>) e de serviço (409). Mesma ordem das etapas.</summary>
    private async Task<Result<Project>> LoadAsync(Guid id, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (project is null)
        {
            return ProjectService.NotFound();
        }

        if (tenant.Resolved?.HasFeature(BusinessProfileCatalog.ServiceExecutionFeature) != true)
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, "Funcionalidade não liberada nessa versão do sistema.");
        }

        return project.ExecutionKind != ExecutionKind.Service
            ? Error.Conflict("not_a_service_project", "As horas por etapa são do projeto de serviço. No projeto de fabricação, as horas vêm dos apontamentos da OS.")
            : project;
    }

    /// <summary>Trava o projeto em modo compartilhado (o encerramento espera) e relê a situação dentro da transação.</summary>
    private async Task<Project> LockProjectAsync(Guid id, CancellationToken ct)
    {
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM commercial.projects WHERE id = {id} FOR SHARE").ToListAsync(ct);
        return await db.Projects.AsNoTracking().FirstAsync(p => p.Id == id, ct);
    }

    /// <summary>
    /// Trava o lançamento (<c>SELECT … FOR UPDATE</c>, CA 6) e o projeto; lançamento de outro projeto ou já excluído, 404 (IDOR, CA 11); versão vista
    /// diferente, 409 <c>concurrency_conflict</c> (CA 5); projeto encerrado, 409 (CA 7).
    /// </summary>
    private async Task<Result<(Project Project, ProjectTimeEntry Entry)>> LockEntryAsync(Guid id, Guid entryId, uint version, CancellationToken ct)
    {
        var project = await LockProjectAsync(id, ct);
        var entry = await db.ProjectTimeEntries.FromSql($"SELECT e.*, e.xmin FROM commercial.project_time_entries e WHERE e.id = {entryId} FOR UPDATE").FirstOrDefaultAsync(ct);
        if (entry is null || entry.ProjectId != id || entry.DeletedAt is not null)
        {
            return Error.NotFound("project_time_entry_not_found", "Lançamento de horas não encontrado neste projeto.");
        }

        if (entry.Version != version)
        {
            return Stale();
        }

        if (await FrozenAsync(project, ct))
        {
            return Frozen();
        }

        db.Entry(entry).Property(e => e.Version).OriginalValue = version;
        return (project, entry);
    }

    private async Task<bool> FrozenAsync(Project project, CancellationToken ct) =>
        ProjectTimeRules.IsFrozen(project.Status, await db.Contracts.AsNoTracking().AnyAsync(c => c.Id == project.ContractId && c.Status == ContractStatus.Cancelled, ct));

    private async Task<int> RetroactiveDaysAsync(CancellationToken ct) =>
        ProjectTimeRules.RetroactiveDays(await db.CommercialParameters.AsNoTracking().Where(p => p.Key == RetroactiveDaysKey).Select(p => p.Value).FirstOrDefaultAsync(ct));

    private async Task<Result<ProjectTimeView>> CommitAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, Project project, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(ex))
        {
            return Stale();
        }

        await transaction.CommitAsync(ct);
        return await ViewAsync(project, ct);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static Error Frozen() => Error.Conflict("project_closed", ProjectTimeRules.ClosedRefusal);

    private static Error Stale() => Error.Conflict("concurrency_conflict", "O lançamento mudou desde que você abriu. Recarregue.");
}
