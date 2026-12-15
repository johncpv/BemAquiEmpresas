using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Price;

/// <summary>
/// Conferência do preço de uma conta (<c>price.sweep</c>, MKT-00h CA 14, 15 e 17), na menor prioridade da fila. Recalcula os alvos de todos os vínculos, grava o que
/// passou a ficar abaixo do mínimo, sem mínimo ou sem preço (o ERP <b>não</b> muda o preço já publicado para corrigir: só alerta) e enfileira um
/// <c>price.publish</c> por anúncio cujo alvo mudou. Uma mesma causa (troca da tabela da conta, tabela reprecificada, virada de promoção) que mudaria o preço de
/// <b>mais anúncios que o lote da conta</b> retém as quedas desse lote até alguém com <c>marketplaces.approve</c> aprovar; as altas seguem (alta nunca é retida).
/// Não chama o canal.
/// </summary>
public sealed class PriceSweepExecutor(
    IMarketplacesDb db, PublishedStateStore store, PublishedPriceCalculator calculator, PriceSendSupport support, IServiceProvider services, TimeProvider clock)
    : ISyncExecutor
{
    public string Kind => PriceSyncKinds.Sweep;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [PriceSyncKinds.CauseKey];

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return SyncExecution.NoCall;
        }

        if (!account.PublishPriceEnabled || account.PriceListId is null)
        {
            // Revisão M4: com a chave desligada, só o alerta do preço no canal abaixo do mínimo (nada é gravado nem enviado).
            await support.PublishedBelowMinimumAsync(account.Id, await calculator.TargetsAsync(account, null, cancellationToken: cancellationToken), cancellationToken);
            return SyncExecution.NoCall;
        }

        var cause = context.Payload.TryGetValue(PriceSyncKinds.CauseKey, out var c) && PriceCauses.IsKnown(c) ? c : PriceCauses.Sweep;
        var now = clock.GetUtcNow();
        var lines = await calculator.TargetsAsync(account, null, cancellationToken: cancellationToken);
        var states = await store.EnsureAsync(lines.Select(l => l.LinkId).ToList(), cancellationToken);
        var changes = new List<(PriceTargetLine Line, decimal? From, PublishedState State)>();
        var released = false;
        var heldNow = 0;
        foreach (var line in lines)
        {
            var state = states[line.LinkId];
            var wasHeld = state.PriceStatus == PublishedPriceStatus.Held;
            var rejectionHolds = line.Target is { } t0 && state.PriceRejectionHolds(t0, line.ListingHash, now);
            var discarded = state.PriceStatus == PublishedPriceStatus.Skipped && state.PriceSkipReason == PriceSkipReasons.Discarded && state.PriceTarget == line.Target;
            state.PriceCalculated(line.Target, line.Minimum, line.PriceListVersion, now, line.FromPromotion);
            if (line.Outcome != PriceLineOutcome.Send)
            {
                // Retido continua retido (revisão A2); os outros ficam com o motivo e o canal não é chamado.
                if (!wasHeld)
                {
                    if (line.Outcome == PriceLineOutcome.BelowMinimum)
                    {
                        state.PriceBelowMinimum();
                    }
                    else
                    {
                        state.PriceSkip(line.SkipReason!);
                    }
                }

                continue;
            }

            var target = line.Target!.Value;
            if (rejectionHolds || discarded)
            {
                continue;
            }

            var published = state.PricePublished;
            var read = line.ChannelPriceRead;
            if ((published ?? read) == target)
            {
                if (state.PriceStatus != PublishedPriceStatus.InSync)
                {
                    released |= wasHeld;
                    state.PricePublishedAs(target, now);
                }

                continue;
            }

            if (wasHeld)
            {
                // Revisão A2: só a aprovação libera, qualquer que seja a causa nova (o alvo e a hora da retenção se atualizam).
                state.PriceHold(cause, state.PriceHeldKind ?? PriceHeldKinds.Drop, now);
                continue;
            }

            // MKT-00h2 CA 1: a base é a mesma do envio (publicado, lido e o maior publicado das últimas 24 h).
            var reference = state.PriceReference(read, now);
            if (PublishPriceExecutor.ShouldHold(state, account, cause, reference, target))
            {
                state.PriceHold(cause, PriceHeldKinds.Drop, now);
                db.StockSendLogs.Add(StockSendLog.OfPrice(account.Id, line.LinkId, now, StockSendOutcomes.Held, cause, reference, target));
                heldNow++;
                continue;
            }

            changes.Add((line, reference, state));
        }

        var send = new List<PriceTargetLine>();
        var drops = 0;
        var overBatch = changes.Count > account.PublishBatchLimit;
        foreach (var (line, from, state) in changes)
        {
            var target = line.Target!.Value;
            if (overBatch && from is { } f && target < f && !state.PriceApprovalCovers(target))
            {
                // CA 17: a mesma causa mudaria mais anúncios que o lote da conta: as quedas do lote ficam retidas até alguém com marketplaces.approve conferir.
                state.PriceHold(cause, PriceHeldKinds.Batch, now);
                db.StockSendLogs.Add(StockSendLog.OfPrice(account.Id, line.LinkId, now, StockSendOutcomes.Held, cause, from, target));
                heldNow++;
                continue;
            }

            if (from is { } f2 && target < f2 && !state.PriceApprovalCovers(target))
            {
                drops++;
            }

            if (state.PriceStatus is null or PublishedPriceStatus.Skipped or PublishedPriceStatus.BelowMinimum or PublishedPriceStatus.RejectedByChannel)
            {
                state.PriceResend();
            }

            send.Add(line);
        }

        await store.SaveAsync(cancellationToken);
        if (heldNow > 0 || released)
        {
            await support.HeldChangedAsync(account, cancellationToken);
        }

        await support.AlertsAsync(account, cancellationToken);
        await support.PublishedBelowMinimumAsync(account.Id, lines, cancellationToken);
        if (lines.Any(l => l.SkipReason == PriceSkipReasons.PriceListUnavailable) || !await calculator.IsListAvailableAsync(account.PriceListId, cancellationToken))
        {
            // Revisão A3: a tabela da conta não vale hoje: a chave desliga e o alerta do CA 5 abre. Nada é enviado.
            await support.ListUnavailableAsync(account.Id, cancellationToken);
            return SyncExecution.NoCall;
        }

        // Revisão B2: as quedas que a conferência manda consomem o mesmo lote do envio por aviso, para avisos logo depois não somarem por fora.
        await services.GetRequiredService<ChannelBudget>().ConsumePriceDropsAsync(account.Id, now,
            TimeSpan.FromMinutes(Math.Max(1, services.GetRequiredService<IOptions<PublishedStockOptions>>().Value.BurstWindowMinutes)), drops, cancellationToken);
        var queue = services.GetRequiredService<ISyncQueue>();
        foreach (var line in send)
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, PriceSyncKinds.Publish, PriceSyncKinds.KeyOf(line.LinkId), SyncRequestOrigin.System,
                new Dictionary<string, string> { [PriceSyncKinds.CauseKey] = cause }), cancellationToken);
            if (!queued.IsSuccess)
            {
                // Fila cheia: o restante fica para a próxima conferência.
                break;
            }
        }

        return SyncExecution.NoCall;
    }
}

/// <summary>Enfileira a conferência de preço de uma conta (com a causa) e os envios de um produto. Só enfileira: quem calcula é o executor.</summary>
public sealed class PriceSignals(IMarketplacesDb db, IServiceProvider services)
{
    /// <summary>Teto de vínculos por aviso de preço: o resto fica para a conferência.</summary>
    public const int MaxPerEvent = 500;

    public Task EnqueueSweepAsync(Guid accountId, string cause, CancellationToken cancellationToken = default) =>
        services.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(accountId, PriceSyncKinds.Sweep, PriceSyncKinds.SweepKey, SyncRequestOrigin.System,
            new Dictionary<string, string> { [PriceSyncKinds.CauseKey] = PriceCauses.IsKnown(cause) ? cause : PriceCauses.Sweep }), cancellationToken);

    /// <summary>CA 14: o preço de um produto mudou (em qualquer tabela): um <c>price.publish</c> por vínculo dele nas contas com "Enviar preço" ligada.</summary>
    public async Task ProductChangedAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var links = await (from k in db.ListingLinks.AsNoTracking()
                           join a in db.ChannelAccounts.AsNoTracking() on k.AccountId equals a.Id
                           where k.ProductId == productId && k.Status == ListingLinkStatus.Confirmed && a.PublishPriceEnabled && a.Status != ChannelAccountStatus.Disconnected
                           orderby k.Id
                           select new { k.Id, k.AccountId }).Take(MaxPerEvent).ToListAsync(cancellationToken);
        var queue = services.GetRequiredService<ISyncQueue>();
        foreach (var link in links)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(link.AccountId, PriceSyncKinds.Publish, PriceSyncKinds.KeyOf(link.Id), SyncRequestOrigin.System,
                new Dictionary<string, string> { [PriceSyncKinds.CauseKey] = PriceCauses.Event }), cancellationToken);
        }
    }
}

/// <summary>
/// Consumidores do Catálogo (MKT-00h CA 5 e 14). <see cref="PriceChanged"/> de um produto em <b>qualquer</b> tabela enfileira o envio dos vínculos dele (não calcula
/// no consumidor). <see cref="PriceListRepriced"/> enfileira <b>uma</b> conferência por conta afetada (as que apontam a tabela, ou todas quando é a padrão ou uma
/// promoção). Tabela desativada: "Enviar preço" das contas que a apontam desliga sozinha, os preços publicados ficam como estão e nasce o alerta. Sem o módulo
/// liberado, nada.
/// </summary>
public sealed class PriceCatalogConsumer(
    IMarketplacesDb db, PriceSignals signals, PriceSendSupport support, PublishedPriceCalculator calculator, IPriceLists priceLists, IChannelHealth health,
    TenantContextHolder tenant)
    : IIntegrationEventConsumer<PriceChanged>, IIntegrationEventConsumer<PriceListRepriced>
{
    public const string DeactivatedMessage = PriceSendSupport.DeactivatedMessage;

    public async Task HandleAsync(PriceChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        await signals.ProductChangedAsync(integrationEvent.ProductId, cancellationToken);
    }

    public async Task HandleAsync(PriceListRepriced integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var listId = integrationEvent.PriceListId;
        var found = await priceLists.FindAsync([listId], cancellationToken);
        var list = found.Count > 0 ? found[0] : null;
        if (list is null || !await calculator.IsListAvailableAsync(listId, cancellationToken))
        {
            // CA 5 e revisão A3: a tabela da conta saiu (desativada, apagada ou fora da vigência): a chave desliga, as aprovações se apagam, o publicado fica, e a
            // pessoa escolhe outra.
            var pointing = await db.ChannelAccounts.AsNoTracking().Where(a => a.PriceListId == listId && a.Status != ChannelAccountStatus.Disconnected)
                .Select(a => a.Id).ToListAsync(cancellationToken);
            foreach (var account in pointing)
            {
                await support.ListUnavailableAsync(account, cancellationToken);
            }

            if (list is null || !list.IsPromotion)
            {
                return;
            }
        }

        var all = list.IsDefault || list.IsPromotion;
        var accounts = await db.ChannelAccounts.AsNoTracking()
            .Where(a => a.PublishPriceEnabled && a.Status != ChannelAccountStatus.Disconnected && (all || a.PriceListId == listId)).Select(a => a.Id).ToListAsync(cancellationToken);
        foreach (var account in accounts)
        {
            await signals.EnqueueSweepAsync(account, PriceCauses.Repriced, cancellationToken);
        }

        // A tabela voltou a valer (reativada): o alerta de tabela desativada fecha.
        foreach (var account in await db.ChannelAccounts.AsNoTracking().Where(a => a.PriceListId == listId).Select(a => a.Id).ToListAsync(cancellationToken))
        {
            await health.ResolveAsync(account, HealthKinds.PriceListDeactivated, listId.ToString("N"), cancellationToken);
        }
    }
}

public sealed record PriceSweepArgs;

/// <summary>
/// Conferência periódica do preço por tenant (MKT-00h CA 11 e 15): promoção que começa ou termina por data e mínimo que mudou sem mudança de preço (o mínimo não tem
/// evento: depende do custo) são vistos aqui. Para cada conta "Conectada", com o canal liberado e "Enviar preço" ligada, enfileira <c>price.sweep</c>.
/// </summary>
public sealed class PriceSweepJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<PriceSweepJob> logger)
    : TenantJob<PriceSweepArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, PriceSweepArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var db = services.GetRequiredService<IMarketplacesDb>();
        var resolver = services.GetRequiredService<ConnectorResolver>();
        var signals = services.GetRequiredService<PriceSignals>();
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.Status == ChannelAccountStatus.Connected)
            .Select(a => new { a.Id, a.Channel }).ToListAsync(cancellationToken);
        foreach (var account in accounts.Where(a => resolver.IsChannelReleased(a.Channel)))
        {
            await signals.EnqueueSweepAsync(account.Id, PriceCauses.Sweep, cancellationToken);
        }

        // MKT-06a CA 8: o mínimo não tem evento; a mesma conferência de hora em hora recalcula as pendências das fichas do anúncio abertas (sem chamar o canal).
        await services.GetRequiredService<Listings.ListingDraftIssueCalculator>().RecalculateForAccountsAsync(null, cancellationToken);
    }
}

/// <summary>
/// Recorrente global da conferência do preço (a cada hora, no minuto 5): um job por tenant ativo com o módulo <c>marketplaces</c> liberado, com o id do tenant. De
/// hora em hora para o mínimo definido ser publicado no mesmo dia (CA 11) e a virada de promoção chegar ao canal (CA 15).
/// </summary>
public sealed class PriceSweepRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<PriceSweepJob, PriceSweepArgs>(directory, jobs)
{
    public const string Id = "marketplaces-price-sweep";
    public const string Cron = "5 * * * *";

    protected override string Queue => JobQueues.Channels;

    protected override PriceSweepArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
