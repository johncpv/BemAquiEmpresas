using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Projeção diária da receita recorrente (REC-01f CA 5) e a leitura pública (<see cref="IRecurringRevenueReader"/>). A gravação é idempotente por
/// <c>snapshot_date</c> (<c>INSERT … ON CONFLICT DO UPDATE</c>: a segunda rodada do dia, ou duas em paralelo, deixam uma linha só). Tenant sem nenhuma
/// assinatura (Konebras) não grava nada.
/// </summary>
public sealed class MrrSnapshotService(ICommercialDb db, RecurringRevenueLoader loader, TimeProvider clock) : IRecurringRevenueReader
{
    public const string UniqueIndex = "ux_mrr_snapshots_snapshot_date";

    /// <summary>Grava (ou regrava) a fotografia de hoje. Devolve false quando o tenant não tem assinatura.</summary>
    public async Task<bool> TakeAsync(CancellationToken cancellationToken = default)
    {
        var sources = await loader.LoadAsync(null, cancellationToken);
        if (sources.Count == 0)
        {
            return false;
        }

        var today = BusinessTime.Today(clock);
        var month = RecurringRevenue.Month(sources.Select(s => s.Revenue).ToList(), today);
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO commercial.mrr_snapshots (id, snapshot_date, competence, mrr, active_count, new_mrr, expansion_mrr, contraction_mrr, churn_mrr, paused_mrr, reactivation_mrr, updated_at)
            VALUES ({Guid.CreateVersion7()}, {today}, {month.Competence}, {month.Mrr}, {month.ActiveCount}, {month.New}, {month.Expansion}, {month.Contraction}, {month.Churn}, {month.Paused}, {month.Reactivation}, {now})
            ON CONFLICT (snapshot_date) DO UPDATE SET competence = EXCLUDED.competence, mrr = EXCLUDED.mrr, active_count = EXCLUDED.active_count, new_mrr = EXCLUDED.new_mrr,
                expansion_mrr = EXCLUDED.expansion_mrr, contraction_mrr = EXCLUDED.contraction_mrr, churn_mrr = EXCLUDED.churn_mrr, paused_mrr = EXCLUDED.paused_mrr,
                reactivation_mrr = EXCLUDED.reactivation_mrr, updated_at = EXCLUDED.updated_at
            """, cancellationToken);
        return true;
    }

    public async Task<RecurringRevenueSnapshot?> LatestAsync(CancellationToken cancellationToken = default) =>
        await db.MrrSnapshots.AsNoTracking().OrderByDescending(s => s.SnapshotDate)
            .Select(s => new RecurringRevenueSnapshot(s.SnapshotDate, s.Competence, s.Mrr, s.ActiveCount, s.ChurnMrr, s.UpdatedAt))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<decimal> ContractMrrAsync(Guid contractId, DateOnly competence, CancellationToken cancellationToken = default) =>
        RecurringRevenue.MrrOf((await loader.LoadAsync(contractId, cancellationToken)).Select(s => s.Revenue), competence);
}

public sealed record MrrSnapshotArgs;

/// <summary>Fotografia diária da receita recorrente de um tenant (REC-01f), com <c>tenantId</c>; só com o módulo liberado.</summary>
public sealed class MrrSnapshotJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<MrrSnapshotJob> logger)
    : TenantJob<MrrSnapshotArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, MrrSnapshotArgs args, CancellationToken cancellationToken) =>
        services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(SubscriptionAdjustmentJob.Module) != true
            ? Task.CompletedTask
            : services.GetRequiredService<MrrSnapshotService>().TakeAsync(cancellationToken);
}

/// <summary>Recorrente diário (06:30 de São Paulo, depois do ciclo de vida, da ativação e da cobrança) que enfileira a fotografia por tenant com o módulo liberado.</summary>
public sealed class MrrSnapshotRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<MrrSnapshotJob, MrrSnapshotArgs>(directory, jobs)
{
    public const string Id = "commercial-mrr-snapshot";
    public const string Cron = "30 6 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override MrrSnapshotArgs ArgsFor(TenantInfo tenant) => new();

    protected override Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken) =>
        SubscriptionAdjustmentJob.ReleasedAsync(resolver, tenant, cancellationToken);
}
