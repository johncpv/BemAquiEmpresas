using System.Globalization;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Commercial.Domain;
using BemAqui.HR.Contracts;
using BemAqui.Identity.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Parar o cronômetro (EXE-04b CA 1 a 3), sem gravar: o chamador salva na própria transação. Gravado, nasce o lançamento <c>origin = Timer</c> com
/// <c>started_at</c>/<c>ended_at</c> do servidor, o dia do início, o cargo do início e o custo-hora de hoje desse cargo (<see cref="IHourlyCost"/>, nunca o
/// salário), com a linha <c>seq</c> 1 na razão; mais de 24 h, menos de 1 minuto ou o dia passando de 24 h, descarta. Em todos os casos a linha do
/// cronômetro sai. A parada automática (projeto encerrado, contrato cancelado, funcionário desligado) avisa o funcionário.
/// </summary>
public sealed class ProjectTimeTimers(ICommercialDb db, IHourlyCost hourlyCosts, IUserEmployeeLink userLinks, INotificationService notifications, TimeProvider clock)
{
    public const string StoppedNotification = "projects.timer_stopped";
    public const string ReasonClosed = "projeto encerrado";
    public const string ReasonContractCancelled = "contrato cancelado";
    public const string ReasonTerminated = "funcionário desligado";

    /// <summary>Para o cronômetro em <paramref name="endedAt"/>; <paramref name="frozen"/>: o projeto já não aceita horas (descarta).</summary>
    public async Task<(TimerStopOutcome Outcome, ProjectTimeEntry? Entry)> StopAsync(ProjectTimer timer, DateTimeOffset endedAt, bool frozen, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(timer);
        db.ProjectTimers.Remove(timer);
        var outcome = frozen ? TimerStopOutcome.ProjectClosed : ProjectTimerRules.ByDuration(timer.StartedAt, endedAt);
        if (outcome != TimerStopOutcome.Recorded)
        {
            return (outcome, null);
        }

        var minutes = ProjectTimerRules.Minutes(timer.StartedAt, endedAt);
        if (ProjectTimeRules.ExceedsDay(await DayMinutesAsync(db, timer.EmployeeId, timer.WorkDate, null, ct), minutes))
        {
            return (TimerStopOutcome.DayLimit, null);
        }

        var rate = timer.PositionId is { } p ? await hourlyCosts.ForPositionAsync(p, ct) : null;
        var hasRate = rate is > 0;
        var now = clock.GetUtcNow();
        var entry = new ProjectTimeEntry
        {
            ProjectId = timer.ProjectId, StageId = timer.StageId, EmployeeId = timer.EmployeeId, PositionId = timer.PositionId, WorkDate = timer.WorkDate, Minutes = minutes,
            HourlyCostSnapshot = hasRate ? rate : null, Amount = ProjectTimeRules.Cost(minutes, rate), CostMissing = !hasRate, Origin = TimeEntryOrigin.Timer,
            StartedAt = timer.StartedAt, EndedAt = endedAt, RecordedBy = timer.StartedBy, RecordedByOther = false, CreatedAt = now, CostSeq = 1,
        };
        db.ProjectTimeEntries.Add(entry);
        AddLedger(db, entry, 1, entry.Amount, now);
        return (TimerStopOutcome.Recorded, entry);
    }

    /// <summary>Parada automática dos cronômetros abertos no projeto (CA 3), antes de ele ser encerrado ou cancelado, na mesma transação.</summary>
    public async Task StopForProjectAsync(Guid projectId, string reason, CancellationToken ct)
    {
        var timers = await db.ProjectTimers.Where(t => t.ProjectId == projectId).ToListAsync(ct);
        await StopAllAsync(timers, reason, ct);
    }

    /// <summary>Parada automática do cronômetro do funcionário desligado (CA 3).</summary>
    public async Task StopForWorkerAsync(Guid worker, string reason, CancellationToken ct)
    {
        var timers = await db.ProjectTimers.Where(t => t.EmployeeId == worker).ToListAsync(ct);
        await StopAllAsync(timers, reason, ct);
    }

    private async Task StopAllAsync(List<ProjectTimer> timers, string reason, CancellationToken ct)
    {
        if (timers.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var names = await db.Projects.AsNoTracking().Where(p => timers.Select(t => t.ProjectId).Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Number, ct);
        foreach (var timer in timers)
        {
            await StopAsync(timer, now, false, ct);
            var user = timer.StartedBy ?? (await userLinks.UserOfEmployeeAsync(timer.EmployeeId, ct))?.UserId;
            if (user is { } u)
            {
                notifications.Notify(u, StoppedNotification, StoppedMessage(names.GetValueOrDefault(timer.ProjectId, "projeto"), reason), "/app/projetos/minhas-horas");
            }
        }
    }

    /// <summary>"Seu cronômetro em {projeto} foi parado: {motivo}." (CA 3).</summary>
    public static string StoppedMessage(string project, string reason) => $"Seu cronômetro em {project} foi parado: {reason}.";

    /// <summary>
    /// Minutos dos outros lançamentos vigentes do funcionário no dia (EXE-04a CA 4), com uma trava por funcionário e dia (<c>pg_advisory_xact_lock</c>)
    /// para dois lançamentos paralelos não passarem juntos das 24 h.
    /// </summary>
    internal static async Task<int> DayMinutesAsync(ICommercialDb db, Guid worker, DateOnly date, Guid? except, CancellationToken ct)
    {
        var key = "time-day:" + worker.ToString("N") + ":" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))) AS l").ToListAsync(ct);
        return await db.ProjectTimeEntries.Where(e => e.EmployeeId == worker && e.WorkDate == date && e.DeletedAt == null && e.Id != except)
            .SumAsync(e => (int?)e.Minutes, ct) ?? 0;
    }

    internal static void AddLedger(ICommercialDb db, ProjectTimeEntry entry, int seq, decimal amount, DateTimeOffset now) =>
        db.ProjectCosts.Add(new ProjectCost
        {
            ProjectId = entry.ProjectId, CostType = CostType.Labor, Source = ProjectTimeRules.Source(seq), SourceId = entry.Id, Seq = seq, Amount = amount,
            OccurredOn = entry.WorkDate, RecordedAt = now,
        });
}
