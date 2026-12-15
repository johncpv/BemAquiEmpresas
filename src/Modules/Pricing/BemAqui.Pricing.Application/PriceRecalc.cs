using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Engineering.Contracts;
using BemAqui.HR.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Pricing.Application;

/// <summary>
/// Fila de recálculo (PRC-05 CA 3 e 4): sem política, nada (a Konebras não grava nada). Com ela, o item entra uma vez na fila
/// (<c>ON CONFLICT DO NOTHING</c>) e, se não há job agendado para depois de agora, agenda um para daqui a <see cref="GroupingDelay"/>: os gatilhos
/// desse intervalo vão no mesmo job.
/// </summary>
public sealed class PriceRecalcTrigger(IPricingDb db, IPriceRecalcJobs jobs, TimeProvider clock)
{
    public static readonly TimeSpan GroupingDelay = TimeSpan.FromMinutes(2);

    public async Task RequestAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var ids = itemIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0 || !await db.PricingPolicies.AsNoTracking().AnyAsync(cancellationToken))
        {
            return;
        }

        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO pricing.price_recalc_queue (item_id, requested_at) SELECT unnest({ids}), {now} ON CONFLICT (item_id) DO NOTHING", cancellationToken);
        await EnsureScheduledAsync(GroupingDelay, cancellationToken);
    }

    /// <summary>Agenda o job para daqui a <paramref name="delay"/>, a não ser que já haja um agendado para depois de agora.</summary>
    public async Task EnsureScheduledAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var at = now + delay;
        var claimed = await db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO pricing.price_recalc_schedule (id, scheduled_for) VALUES ({PriceRecalcSchedule.SingletonId}, {at})
             ON CONFLICT (id) DO UPDATE SET scheduled_for = EXCLUDED.scheduled_for WHERE price_recalc_schedule.scheduled_for < {now}
             """, cancellationToken);
        if (claimed > 0)
        {
            await jobs.ScheduleAsync(delay, cancellationToken);
        }
    }

    /// <summary>
    /// Rede de segurança (revisão de segurança M2): com a política configurada e a fila com item, agenda o job já (<c>EnsureScheduledAsync(0)</c>),
    /// a não ser que haja um agendado para depois de agora. Cobre o job perdido (processo reiniciado entre o commit e o agendamento).
    /// </summary>
    public async Task<bool> SweepAsync(CancellationToken cancellationToken = default)
    {
        if (!await db.PricingPolicies.AsNoTracking().AnyAsync(cancellationToken) || !await db.PriceRecalcRequests.AsNoTracking().AnyAsync(cancellationToken))
        {
            return false;
        }

        await EnsureScheduledAsync(TimeSpan.Zero, cancellationToken);
        return true;
    }
}

/// <summary>Argumentos da varredura da fila: nada além do tenant.</summary>
public sealed record PriceRecalcSweepArgs;

/// <summary>Varredura da fila no tenant (M2): confere o módulo <c>pricing</c> liberado no início e chama <see cref="PriceRecalcTrigger.SweepAsync"/>.</summary>
public sealed class PriceRecalcSweepJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<PriceRecalcSweepJob> logger)
    : TenantJob<PriceRecalcSweepArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, PriceRecalcSweepArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(PricingPolicyContract.Module) != true)
        {
            return;
        }

        await services.GetRequiredService<PriceRecalcTrigger>().SweepAsync(cancellationToken);
    }
}

/// <summary>
/// Recorrente global <c>pricing-recalc-sweep</c> (a cada 10 min): enfileira a <see cref="PriceRecalcSweepJob"/> para cada tenant ativo com o
/// módulo <c>pricing</c> liberado (a política e a fila são conferidas no job, no banco do tenant).
/// </summary>
public sealed class PriceRecalcSweepRecurringJob(ITenantDirectory directory, ITenantResolver resolver, IBackgroundJobClient jobs)
    : GlobalRecurringJob<PriceRecalcSweepJob, PriceRecalcSweepArgs>(directory, jobs)
{
    public const string Id = "pricing-recalc-sweep";
    public const string Cron = "*/10 * * * *";

    protected override string Queue => JobQueues.Default;

    protected override PriceRecalcSweepArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(PricingPolicyContract.Module) == true;
    }
}

/// <summary>Agenda o job de recálculo do tenant atual depois do commit, sempre com o <c>tenantId</c>.</summary>
public interface IPriceRecalcJobs
{
    Task ScheduleAsync(TimeSpan delay, CancellationToken cancellationToken = default);
}

/// <summary>Argumentos do job: nada além do tenant (a fila está no banco do tenant).</summary>
public sealed record PriceRecalcJobArgs;

public sealed partial class HangfirePriceRecalcJobs(IAfterCommit afterCommit, TenantContextHolder tenant, IServiceProvider services, ILogger<HangfirePriceRecalcJobs> logger)
    : IPriceRecalcJobs
{
    public Task ScheduleAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        if (tenant.Tenant is not { } info || services.GetService<IBackgroundJobClient>() is not { } client)
        {
            LogNoJobs(logger);
            return Task.CompletedTask;
        }

        var tenantId = info.Id;
        return afterCommit.RunAsync(_ =>
        {
            client.Create<PriceRecalcJob>(j => j.ExecuteAsync(tenantId, new PriceRecalcJobArgs(), CancellationToken.None), new ScheduledState(delay));
            return Task.CompletedTask;
        }, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recálculo de preços não agendado: processo sem Hangfire ou fora de um tenant.")]
    private static partial void LogNoJobs(ILogger logger);
}

/// <summary>Job do recálculo (PRC-05 CA 4), por tenant.</summary>
public sealed class PriceRecalcJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<PriceRecalcJob> logger)
    : TenantJob<PriceRecalcJobArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, PriceRecalcJobArgs args, CancellationToken cancellationToken) =>
        services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(PricingPolicyContract.Module) == true
            ? services.GetRequiredService<PriceRecalcProcessor>().RunAsync(cancellationToken)
            : Task.CompletedTask;
}

/// <summary>
/// Gatilhos do recálculo (PRC-05 CA 3), por eventos de contrato: custo médio (Estoque), custo-hora do cargo (HR, os itens cujas fichas usam o
/// cargo) e estrutura padrão liberada (Engenharia). Repetir o evento só repete o <c>ON CONFLICT DO NOTHING</c>. Sem o módulo <c>pricing</c>
/// liberado, sai logo (B6); o custo-hora confere a política antes de consultar as fichas (M4).
/// </summary>
public sealed class PriceRecalcConsumers(IPricingDb db, PriceRecalcTrigger queue, TenantContextHolder tenant)
    : IIntegrationEventConsumer<ItemAverageCostChanged>, IIntegrationEventConsumer<HourlyCostChanged>, IIntegrationEventConsumer<StandardBomReleased>
{
    private bool Released => tenant.Resolved?.IsReleased(PricingPolicyContract.Module) == true;

    public Task HandleAsync(ItemAverageCostChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return Released ? queue.RequestAsync([integrationEvent.ItemId], cancellationToken) : Task.CompletedTask;
    }

    public async Task HandleAsync(HourlyCostChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!Released || !await db.PricingPolicies.AsNoTracking().AnyAsync(cancellationToken))
        {
            return;
        }

        var positionId = integrationEvent.PositionId;
        var items = await db.CostSheetLines.AsNoTracking().Where(l => l.PositionId == positionId)
            .Join(db.CostSheets.AsNoTracking(), l => l.CostSheetId, s => s.Id, (_, s) => s.ItemId).Distinct().ToListAsync(cancellationToken);
        await queue.RequestAsync(items, cancellationToken);
    }

    public Task HandleAsync(StandardBomReleased integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return Released ? queue.RequestAsync([integrationEvent.ItemId], cancellationToken) : Task.CompletedTask;
    }
}

/// <summary>
/// Recálculo (PRC-05 CA 4 a 9): tira até <see cref="BatchSize"/> itens da fila por transação (<c>DELETE … RETURNING</c> sobre
/// <c>FOR UPDATE SKIP LOCKED</c>: um gatilho que chega durante o lote entra como linha nova e gera outra rodada, A1), com uma trava consultiva do
/// tenant tentada sem esperar (quem não consegue sai: o outro job já está tratando a fila, B3) e <c>lock_timeout</c> local; sobe para as fichas
/// que usam esses itens (até <see cref="MaxAffectedPerBatch"/> por lote; o excedente volta para a fila, M3), recalcula pelo
/// <see cref="IItemPricing"/> (a mesma conta da aba), grava <c>item_prices</c> e abre, atualiza ou resolve as revisões. Conflito de versão
/// refaz o lote uma vez (B1). Nunca grava preço de tabela. Idempotente: o mesmo item recalculado de novo dá o mesmo resultado e não abre
/// revisão nova.
/// </summary>
public sealed partial class PriceRecalcProcessor(
    IPricingDb db, IItemPricing pricing, IItemListPriceReader listPrices, IStandardBoms standardBoms, PriceRecalcTrigger queue, IUserDirectory users,
    INotificationService notifications, TimeProvider clock, ILogger<PriceRecalcProcessor> logger)
{
    public const int BatchSize = 200;

    /// <summary>Teto de itens recalculados num lote (as sementes mais as fichas acima); o excedente volta para a fila.</summary>
    public const int MaxAffectedPerBatch = 500;

    public const int MaxBatchesPerRun = 25;

    /// <summary>Espera máxima por trava de linha dentro do lote (<c>lock_timeout</c> da transação).</summary>
    public const string LockTimeout = "5s";

    public const string NotificationType = "pricing.price_reviews";

    public const string ReviewLink = "/app/precificacao/revisar";

    /// <summary>Processa a fila; devolve quantas revisões abriu.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var policy = await db.PricingPolicies.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (policy is null)
        {
            return 0;
        }

        // As estruturas padrão liberadas são lidas uma vez por execução (M3), não a cada lote.
        var boms = await StandardBomsAsync(cancellationToken);
        var opened = 0;
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            var (claimed, openedNow) = await RunBatchWithRetryAsync(policy.CostAlertPct, boms, cancellationToken);
            opened += openedNow;
            if (claimed == 0)
            {
                break;
            }

            if (batch == MaxBatchesPerRun - 1 && await db.PriceRecalcRequests.AnyAsync(cancellationToken))
            {
                // Fila grande: continua num job novo (o agendamento só sai depois do commit).
                await queue.EnsureScheduledAsync(TimeSpan.FromMinutes(1), cancellationToken);
            }
        }

        if (opened > 0)
        {
            await NotifyAsync(cancellationToken);
        }

        LogRun(logger, opened);
        return opened;
    }

    /// <summary>Conflito de versão (outra gravação mudou a revisão no meio do lote, B1): desfaz e refaz o lote uma vez; a segunda falha sobe.</summary>
    private async Task<(int Claimed, int Opened)> RunBatchWithRetryAsync(decimal costAlertPct, IReadOnlyDictionary<Guid, ReleasedStandardBom> boms, CancellationToken ct)
    {
        try
        {
            return await RunBatchAsync(costAlertPct, boms, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            LogRetry(logger);
            return await RunBatchAsync(costAlertPct, boms, ct);
        }
    }

    private async Task<(int Claimed, int Opened)> RunBatchAsync(decimal costAlertPct, IReadOnlyDictionary<Guid, ReleasedStandardBom> boms, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', {LockTimeout}, true)", ct);
        // Outro job já está no lote do tenant: sai (a fila continua com ele, e a varredura recorrente cobre o resto).
        var locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtext('pricing.price_recalc')) AS \"Value\"").SingleAsync(ct);
        if (!locked)
        {
            await transaction.CommitAsync(ct);
            return (0, 0);
        }

        // A1: a reivindicação apaga na mesma transação. Um gatilho do mesmo item durante o lote espera o commit e entra como linha nova.
        var seeds = await db.Database.SqlQuery<Guid>(
                $"""
                 DELETE FROM pricing.price_recalc_queue WHERE item_id IN (
                     SELECT item_id FROM pricing.price_recalc_queue ORDER BY requested_at, item_id LIMIT {BatchSize} FOR UPDATE SKIP LOCKED)
                 RETURNING item_id AS "Value"
                 """)
            .ToListAsync(ct);
        if (seeds.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return (0, 0);
        }

        var expanded = await ExpandAsync(seeds, boms, ct);
        var affected = expanded.Take(MaxAffectedPerBatch).ToList();
        if (expanded.Count > affected.Count)
        {
            var rest = expanded.Skip(MaxAffectedPerBatch).ToArray();
            var now = clock.GetUtcNow();
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO pricing.price_recalc_queue (item_id, requested_at) SELECT unnest({rest}), {now} ON CONFLICT (item_id) DO NOTHING", ct);
        }

        var opened = await RecalculateAsync(affected, costAlertPct, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (seeds.Count, opened);
    }

    private async Task<IReadOnlyDictionary<Guid, ReleasedStandardBom>> StandardBomsAsync(CancellationToken ct)
    {
        var standardItems = await db.CostSheets.AsNoTracking().Where(s => s.UseStandardBom).Select(s => s.ItemId).ToListAsync(ct);
        return standardItems.Count == 0 ? new Dictionary<Guid, ReleasedStandardBom>() : await standardBoms.ReleasedForItemsAsync(standardItems, ct);
    }

    /// <summary>
    /// Os itens e as fichas que os usam como componente (CA 5): linha de material da ficha ou estrutura padrão liberada das fichas com "Usar a
    /// estrutura padrão", subindo até <see cref="CostSheetRules.MaxDepth"/> níveis. As sementes vêm primeiro, depois cada nível acima.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ExpandAsync(IReadOnlyCollection<Guid> seeds, IReadOnlyDictionary<Guid, ReleasedStandardBom> boms, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(seeds);
        ArgumentNullException.ThrowIfNull(boms);
        var affected = new HashSet<Guid>(seeds);
        var ordered = seeds.Distinct().ToList();
        var frontier = ordered.ToList();
        for (var depth = 0; depth < CostSheetRules.MaxDepth && frontier.Count > 0; depth++)
        {
            var current = frontier;
            var parents = await db.CostSheetLines.AsNoTracking().Where(l => l.ItemId != null && current.Contains(l.ItemId.Value))
                .Join(db.CostSheets.AsNoTracking(), l => l.CostSheetId, s => s.Id, (_, s) => s.ItemId).Distinct().ToListAsync(ct);
            var set = current.ToHashSet();
            parents.AddRange(boms.Values.Where(b => b.Components.Any(c => set.Contains(c.ItemId))).Select(b => b.ItemId));
            frontier = parents.Where(affected.Add).ToList();
            ordered.AddRange(frontier);
        }

        return ordered;
    }

    private async Task<int> RecalculateAsync(IReadOnlyList<Guid> itemIds, decimal costAlertPct, CancellationToken ct)
    {
        var stored = await db.ItemPrices.Where(p => itemIds.Contains(p.ItemId)).ToDictionaryAsync(p => p.ItemId, ct);
        var open = await db.PriceReviews.Where(r => r.Status == PriceReviewStatus.Open && itemIds.Contains(r.ItemId)).ToDictionaryAsync(r => r.ItemId, ct);
        var decisions = (await db.PriceReviews.AsNoTracking()
                .Where(r => (r.Status == PriceReviewStatus.Applied || r.Status == PriceReviewStatus.Kept) && itemIds.Contains(r.ItemId))
                .Select(r => new { r.ItemId, r.SuggestedPrice, r.Reason, r.DecidedAt }).ToListAsync(ct))
            .GroupBy(r => r.ItemId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.DecidedAt).Select(r => new PriceReviewDecision(r.SuggestedPrice, r.Reason)).First());
        var tablePrices = await listPrices.DefaultListPricesAsync(itemIds, ct);
        var now = clock.GetUtcNow();
        var opened = 0;
        foreach (var itemId in itemIds)
        {
            if (await pricing.ResultForItemAsync(itemId, ct) is not { } result)
            {
                continue;
            }

            stored.TryGetValue(itemId, out var price);
            if (result.ReferenceCost is null && price is null)
            {
                continue;
            }

            var previousSuggested = price?.SuggestedPrice;
            Store(price, result, now, db);
            var listPrice = tablePrices.TryGetValue(itemId, out var listed) ? listed.Price : null;
            var input = new PriceReviewInput(listPrice, previousSuggested, result.SuggestedPrice, result.MinimumPrice, costAlertPct);
            open.TryGetValue(itemId, out var review);
            // M1: a revisão aberta compara com o sugerido de quando abriu, não com o do recálculo anterior.
            var reason = review is null ? PriceReviewRules.ReasonOf(input) : PriceReviewRules.ReasonOfOpen(input, review.PreviousSuggestedPrice);
            if (reason is not { } why)
            {
                if (review is not null)
                {
                    review.Status = PriceReviewStatus.Resolved;
                    review.DecidedAt = now;
                    review.UpdatedAt = now;
                }

                continue;
            }

            if (review is null)
            {
                if (!PriceReviewRules.Reopens(why, decisions.GetValueOrDefault(itemId), result.SuggestedPrice, costAlertPct))
                {
                    continue;
                }

                review = new PriceReview { ItemId = itemId, OpenedAt = now, PreviousSuggestedPrice = previousSuggested };
                db.PriceReviews.Add(review);
                opened++;
            }

            review.Reason = why;
            review.ListPrice = listPrice;
            review.SuggestedPrice = result.SuggestedPrice;
            review.MinimumPrice = result.MinimumPrice;
            review.ReferenceCost = result.ReferenceCost;
            review.VariablePct = result.VariablePct;
            review.UpdatedAt = now;
        }

        return opened;
    }

    /// <summary>Grava o resultado (CA 6) só quando muda.</summary>
    private static void Store(ItemPrice? price, ItemPriceResult result, DateTimeOffset now, IPricingDb db)
    {
        var revision = result.SheetRevision ?? 0;
        if (price is not null && price.ReferenceCost == result.ReferenceCost && price.SuggestedPrice == result.SuggestedPrice
            && price.MinimumPrice == result.MinimumPrice && price.MarginPct == result.SuggestedMarginPct && price.SheetRevision == revision)
        {
            return;
        }

        if (price is null)
        {
            price = new ItemPrice { ItemId = result.ItemId };
            db.ItemPrices.Add(price);
        }

        price.ReferenceCost = result.ReferenceCost;
        price.SuggestedPrice = result.SuggestedPrice;
        price.MinimumPrice = result.MinimumPrice;
        price.MarginPct = result.SuggestedMarginPct;
        price.SheetRevision = revision;
        price.CalculatedAt = now;
    }

    /// <summary>Sino (CA 15): uma vez por dia para quem pode decidir (aplicar exige <c>catalog.edit_price</c>; ver, <c>pricing.view</c>).</summary>
    private async Task NotifyAsync(CancellationToken ct)
    {
        var deciders = (await users.UsersWithPermissionAsync("catalog.edit_price", ct)).Intersect(await users.UsersWithPermissionAsync("pricing.view", ct)).ToList();
        if (deciders.Count == 0)
        {
            return;
        }

        var count = await db.PriceReviews.CountAsync(r => r.Status == PriceReviewStatus.Open, ct);
        var title = count == 1 ? "1 preço a revisar: o custo mudou." : $"{count} preços a revisar: o custo mudou.";
        var day = BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(clock.GetUtcNow()).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var user in deciders)
        {
            await notifications.NotifyOnceAsync(user, NotificationType, title, ReviewLink, $"price-reviews:{day}", ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Recálculo de preços concluído: {Opened} revisões abertas.")]
    private static partial void LogRun(ILogger logger, int opened);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recálculo de preços: conflito de versão no lote; refazendo uma vez.")]
    private static partial void LogRetry(ILogger logger);
}
