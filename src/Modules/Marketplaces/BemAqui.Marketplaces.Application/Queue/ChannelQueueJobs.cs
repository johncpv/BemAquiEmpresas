using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Queue;

/// <summary>Argumentos do job da conta: o id da conta e a reserva própria do job (o <c>tenantId</c> é o primeiro argumento de todo <c>TenantJob</c>).</summary>
public sealed record ChannelQueueArgs(Guid AccountId, DateTimeOffset ReservedUntil);

/// <summary>
/// Executa a fila de UMA conta (CA 8 e 9): no máximo o lote e o tempo configurados, e termina. Se ainda sobrou trabalho que cabe agora, recoloca o job da conta
/// no <b>fim</b> da fila <c>channels</c> do Hangfire (rodízio: as outras contas, da mesma empresa e de outras, esperam no máximo uma execução por conta com
/// pendência). Confere de novo o módulo e a situação da conta no início; <c>Paused</c>, <c>AccessExpired</c> e <c>Disconnected</c> deixam tudo pendente.
/// </summary>
public sealed class ChannelQueueJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ChannelQueueJob> logger)
    : TenantJob<ChannelQueueArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ChannelQueueArgs args, CancellationToken cancellationToken)
    {
        var budget = services.GetRequiredService<ChannelBudget>();
        var clock = services.GetRequiredService<TimeProvider>();
        var lease = QueueLease(services.GetRequiredService<IOptions<ChannelQueueOptions>>().Value);
        // Só o dono da reserva roda: um job que sobrou (a reserva dele venceu e outro reservou) termina sem tocar na reserva do outro. Ao começar, a reserva é renovada
        // para cobrir a execução; o valor novo é o que este job solta ou renova no fim.
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            // Módulo desligado entre o enfileiramento e a execução: não roda nada e solta a reserva que era deste job.
            await budget.ReleaseJobAsync(args.AccountId, args.ReservedUntil, CancellationToken.None);
            return;
        }

        var mine = clock.GetUtcNow() + lease;
        if (!await budget.ExtendJobAsync(args.AccountId, args.ReservedUntil, mine, cancellationToken))
        {
            return;
        }

        var summary = new RunSummary(0, RunEnd.Idle);
        try
        {
            summary = await services.GetRequiredService<SyncRunner>().RunAsync(args.AccountId, cancellationToken);
        }
        finally
        {
            if (summary.End == RunEnd.LimitReached)
            {
                // Volta ao fim da vez com a PRÓPRIA reserva renovada: nenhuma linha paralela, nenhum segundo job para a conta.
                var next = clock.GetUtcNow() + lease;
                if (await budget.ExtendJobAsync(args.AccountId, mine, next, CancellationToken.None))
                {
                    services.GetRequiredService<IChannelQueueDispatcher>().Dispatch(tenant.Id, args.AccountId, next);
                }
            }
            else
            {
                await budget.ReleaseJobAsync(args.AccountId, mine, CancellationToken.None);
            }
        }
    }

    /// <summary>A reserva do job cobre a espera na fila de jobs e a execução; se o job se perder, a reserva vence e a varredura enfileira de novo.</summary>
    public static TimeSpan QueueLease(ChannelQueueOptions settings) => TimeSpan.FromSeconds((settings.MaxRunSeconds * 2) + 120);
}

/// <summary>Põe o <see cref="ChannelQueueJob"/> da conta na fila <c>channels</c> do Hangfire, só com ids.</summary>
public sealed class HangfireChannelQueueDispatcher(IBackgroundJobClient jobs) : IChannelQueueDispatcher
{
    public void Dispatch(Guid tenantId, Guid accountId, DateTimeOffset reservedUntil)
    {
        var args = new ChannelQueueArgs(accountId, reservedUntil);
        jobs.Create<ChannelQueueJob>(j => j.ExecuteAsync(tenantId, args, CancellationToken.None), new EnqueuedState(JobQueues.Channels));
    }
}

/// <summary>
/// Acorda as contas com pedido vencido (CA 8): para cada conta conectada, com o módulo do canal liberado, sem pausa e sem job já esperando, reserva o lugar do job
/// (um por conta) e o enfileira. Um recorrente global por minuto enfileira um destes por tenant com o módulo liberado.
/// </summary>
public sealed class ChannelQueueScheduler(
    IMarketplacesDb db, ConnectorResolver resolver, ChannelBudget budget, IMarketplaceDirectory directory, IChannelQueueDispatcher dispatcher, SyncKindCatalog kinds,
    IOptions<ChannelQueueOptions> options, TimeProvider clock)
{
    public async Task<int> WakeAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var names = kinds.ExecutorKinds.ToList();
        var due = await (from r in db.SyncRequests.AsNoTracking()
                         join a in db.ChannelAccounts.AsNoTracking() on r.AccountId equals a.Id
                         where r.Status == SyncRequestStatus.Pending && r.NotBefore <= now && a.Status == ChannelAccountStatus.Connected && names.Contains(r.Kind)
                         select new { a.Id, a.Channel }).Distinct().ToListAsync(cancellationToken);
        var lease = ChannelQueueJob.QueueLease(options.Value);
        var window = SyncPolicy.WindowOf(now);
        var woken = 0;
        foreach (var account in due)
        {
            if (!resolver.IsChannelReleased(account.Channel) || await directory.AppPausedUntilAsync(account.Channel, now, cancellationToken) is not null)
            {
                continue;
            }

            var snapshot = await budget.ReadAsync(account.Id, window, cancellationToken);
            if (snapshot.PausedUntil is { } paused && paused > now)
            {
                continue;
            }

            if (await budget.TryReserveJobAsync(account.Id, window, now, now + lease, cancellationToken))
            {
                dispatcher.Dispatch(tenantId, account.Id, now + lease);
                woken++;
            }
        }

        return woken;
    }
}

public sealed record ChannelQueueWakeArgs;

/// <summary>Job por tenant da varredura que acorda as contas; confere o módulo no início (CA 1).</summary>
public sealed class ChannelQueueWakeJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ChannelQueueWakeJob> logger)
    : TenantJob<ChannelQueueWakeArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ChannelQueueWakeArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        await services.GetRequiredService<ChannelQueueScheduler>().WakeAsync(tenant.Id, cancellationToken);
    }
}

/// <summary>Recorrente global (a cada minuto) que enfileira o <see cref="ChannelQueueWakeJob"/> por tenant ativo com o módulo <c>marketplaces</c> liberado.</summary>
public sealed class ChannelQueueWakeRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<ChannelQueueWakeJob, ChannelQueueWakeArgs>(directory, jobs)
{
    public const string Id = "marketplaces-queue-wake";
    public const string Cron = "* * * * *";

    protected override string Queue => JobQueues.Channels;

    protected override ChannelQueueWakeArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}

/// <summary>Expurgo da fila (CA 21): <c>Done</c> há mais de 7 dias, <c>DeadLettered</c> há mais de 90 e eventos de saúde resolvidos há mais de 180 (prazos de configuração).</summary>
public sealed class ChannelQueuePurge(IMarketplacesDb db, IMarketplaceDirectory directory, IOptions<ChannelQueueOptions> options,
    IOptions<BemAqui.Marketplaces.Application.Stock.PublishedStockOptions> stockOptions, TimeProvider clock)
{
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var done = now - TimeSpan.FromDays(settings.DoneRetentionDays);
        var dead = now - TimeSpan.FromDays(settings.DeadLetteredRetentionDays);
        var health = now - TimeSpan.FromDays(settings.HealthResolvedRetentionDays);
        var removed = await db.SyncRequests.Where(r => r.Status == SyncRequestStatus.Done && r.CompletedAt < done).ExecuteDeleteAsync(cancellationToken);
        removed += await db.SyncRequests.Where(r => r.Status == SyncRequestStatus.DeadLettered && r.CompletedAt < dead).ExecuteDeleteAsync(cancellationToken);
        removed += await db.HealthEvents.Where(h => h.ResolvedAt != null && h.ResolvedAt < health).ExecuteDeleteAsync(cancellationToken);
        // MKT-00g2 CA 21: o histórico de envios de estoque fica pelo prazo de configuração (90 dias por padrão).
        var history = now - TimeSpan.FromDays(Math.Max(1, stockOptions.Value.HistoryRetentionDays));
        removed += await db.StockSendLogs.Where(l => l.At < history).ExecuteDeleteAsync(cancellationToken);
        // Janelas de cota já encerradas (catálogo): não acumulam.
        await directory.PurgeQuotasAsync(now - TimeSpan.FromHours(1), cancellationToken);
        return removed;
    }
}

public sealed record ChannelQueuePurgeArgs;

public sealed class ChannelQueuePurgeJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ChannelQueuePurgeJob> logger)
    : TenantJob<ChannelQueuePurgeArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ChannelQueuePurgeArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        await services.GetRequiredService<ChannelQueuePurge>().RunAsync(cancellationToken);
    }
}

/// <summary>Recorrente global diário (03:20 de São Paulo) do expurgo da fila.</summary>
public sealed class ChannelQueuePurgeRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<ChannelQueuePurgeJob, ChannelQueuePurgeArgs>(directory, jobs)
{
    public const string Id = "marketplaces-queue-purge";
    public const string Cron = "20 3 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override ChannelQueuePurgeArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
