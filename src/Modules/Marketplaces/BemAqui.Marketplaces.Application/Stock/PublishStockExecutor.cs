using System.Globalization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// Envia o estoque publicado de um vínculo (<c>stock.publish</c>, MKT-00g2 CA 5, 6, 12, 15, 17, 18 e 20). <b>Calcula na execução</b> (nunca confia no alvo gravado)
/// e envia o <b>valor absoluto</b>: dez avisos do mesmo item viram um pedido (a junção da fila) e uma chamada, com o valor do momento. Só chama o canal quando o
/// alvo difere do publicado. Com <c>verify</c> (pedido da conferência), relê o anúncio no canal antes: quantidade fora da forma é descartada com registro e o
/// anúncio não é corrigido nesta rodada; diferença do publicado é corrigida e registrada. A alta acima do limite da conta e a rajada acima do lote ficam
/// <b>retidas</b>; a alta espera enquanto a importação de pedidos estiver em falta. Recusa do canal (anúncio pausado, encerrado, em revisão) não se repete até o
/// anúncio mudar; falha passageira volta para a fila, que tenta de novo e, esgotada, marca "Erro" com "Reenviar estoque".
/// </summary>
public sealed class PublishStockExecutor(
    IMarketplacesDb db, PublishedStockService stock, StockSendSupport support, IChannelHealth health, IServiceProvider services, IOptions<PublishedStockOptions> options,
    TimeProvider clock) : ISyncExecutor
{
    public string Kind => StockSyncKinds.Publish;

    public SyncPriority Priority => SyncPriority.Stock;

    public IReadOnlyCollection<string> PayloadKeys => [StockSyncKinds.CauseKey, StockSyncKinds.SinceKey, StockSyncKinds.VerifyKey];

    /// <summary>A releitura do anúncio (conferência) e a gravação: até duas chamadas.</summary>
    public int CallCost(IMarketplaceConnector connector) => 2;

    private PublishedStockOptions Options => options.Value;

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (StockSyncKinds.LinkOf(context.Key) is not { } linkId)
        {
            return SyncExecution.Ok;
        }

        var accountId = context.Call.Account.AccountId;
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null || !account.PublishStockEnabled)
        {
            // CA 2: chave desligada (ou aguardando aprovação), nada sai.
            return SyncExecution.Ok;
        }

        var cause = context.Payload.TryGetValue(StockSyncKinds.CauseKey, out var c) && StockCauses.IsKnown(c) ? c : StockCauses.Event;
        var verify = context.Payload.TryGetValue(StockSyncKinds.VerifyKey, out var v) && v == "1";
        if (cause is not (StockCauses.Sweep or StockCauses.Manual)
            && await db.SyncCursors.AsNoTracking().AnyAsync(x => x.AccountId == accountId && x.Kind == StockSyncKinds.GateCursor, cancellationToken))
        {
            // CA 14: a conta voltou a "Conectada" ou a chave ligou: a conferência completa vem antes; ela cobre este vínculo.
            await services.GetRequiredService<StockSignals>().EnqueueSweepAsync(accountId, StockCauses.Sweep, cancellationToken);
            return SyncExecution.Ok;
        }

        var link = await db.ListingLinks.AsNoTracking().FirstOrDefaultAsync(k => k.Id == linkId && k.AccountId == accountId && k.Status == ListingLinkStatus.Confirmed, cancellationToken);
        var listing = link is null ? null : await db.Listings.AsNoTracking().Include(l => l.Variations)
            .FirstOrDefaultAsync(l => l.Id == link.ListingId && l.AccountId == accountId && l.RemovedAt == null, cancellationToken);
        if (link is null || listing is null)
        {
            return SyncExecution.Ok;
        }

        var line = (await stock.TargetsAsync(account, [listing], cancellationToken)).FirstOrDefault(l => l.LinkId == linkId);
        var unreadOnly = line?.ExcludedReason == PublishedStockService.Reasons.Unread;
        if (line?.Target is not { } target || (line.ExcludedReason is not null && !(verify && unreadOnly)))
        {
            return SyncExecution.Ok;
        }

        var now = clock.GetUtcNow();
        var state = await db.PublishedStates.FirstOrDefaultAsync(x => x.LinkId == linkId, cancellationToken);
        if (state is null)
        {
            state = PublishedState.For(linkId);
            db.PublishedStates.Add(state);
            state.SetStock(target, PublishedStockStatus.Pending, null, now);
        }

        state.Recalculated(target, now);
        if (state.StockStatus == PublishedStockStatus.RejectedByChannel && state.StockRejectedHash == line.ListingHash && cause != StockCauses.Manual)
        {
            // CA 18: o canal recusou este anúncio e ele não mudou desde então: não repete.
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.Ok;
        }

        decimal? channel = null;
        if (verify)
        {
            var read = await context.Connector.GetListingAsync(context.Call, line.ListingExternalId, cancellationToken);
            if (read is null || !read.IsSuccess)
            {
                var error = ConnectorGuard.CheckError(read?.Error);
                if (error is ConnectorError.NotFoundError)
                {
                    return await RejectAsync(account, state, line, "O anúncio não existe mais no canal.", cause, cancellationToken);
                }

                await db.SaveChangesAsync(cancellationToken);
                return SyncExecution.Fail(error);
            }

            var quantity = line.VariationExternalId is { } variationId
                ? read.Value.Variations?.FirstOrDefault(x => x.ExternalId == variationId)?.Quantity
                : read.Value.Quantity;
            if (!StockPreviewGroups.IsReadable(quantity))
            {
                // CA 20: número fora de faixa, negativo ou não inteiro: descartado com registro; o anúncio não é corrigido nesta rodada.
                await db.SaveChangesAsync(cancellationToken);
                await health.RecordAsync(accountId, HealthKinds.StockUnreadable, linkId.ToString("N"), HealthSeverity.Warning,
                    "O canal devolveu uma quantidade fora da forma para um anúncio: ele não foi corrigido nesta rodada.", cancellationToken);
                return SyncExecution.Ok;
            }

            channel = quantity;
            await health.ResolveAsync(accountId, HealthKinds.StockUnreadable, linkId.ToString("N"), cancellationToken);
        }
        else if (unreadOnly)
        {
            return SyncExecution.Ok;
        }

        var baseline = channel ?? state.StockPublished ?? line.ChannelQuantity ?? 0m;
        if (target == baseline)
        {
            // CA 6: igual ao que o canal tem: "Em dia", sem chamada. Um retido cujo alvo voltou ao publicado deixa de estar retido.
            var wasHeldBefore = state.StockStatus == PublishedStockStatus.Held;
            state.Published(target, now);
            await db.SaveChangesAsync(cancellationToken);
            if (wasHeldBefore)
            {
                await support.HeldChangedAsync(account, cancellationToken);
            }

            return SyncExecution.Ok;
        }

        if (state.StockStatus == PublishedStockStatus.Held && !state.IsApproved)
        {
            // CA 17: retido só sai por aprovação (ou quando o alvo volta ao publicado); nenhum outro pedido o envia.
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.Ok;
        }

        var rise = target > baseline;
        if (!state.IsApproved)
        {
            if (rise && await support.OrdersBehindAsync(account, cancellationToken))
            {
                // CA 12: subir com pedido por importar pode devolver ao canal uma unidade vendida lá. Espera; baixar segue.
                state.Wait(StockSendSupport.WaitingOrders);
                await db.SaveChangesAsync(cancellationToken);
                await RetryLaterAsync(accountId, context, cancellationToken);
                return SyncExecution.Ok;
            }

            var held = rise && PublishBreaker.IsRiseHeld(baseline, target, account.StockRiseLimitUnits, account.StockRiseLimitFactor, Options.RiseFactorFloorUnits)
                ? cause
                : (rise || target == 0m) && cause == StockCauses.Event && await BurstAsync(account, now, cancellationToken) ? StockCauses.Burst : null;
            if (held is not null)
            {
                // CA 15: alta acima do limite (e a rajada de movimentos acima do lote) fica retida; nenhuma chamada sai para este anúncio.
                var wasHeld = state.StockStatus == PublishedStockStatus.Held;
                state.Hold(held, now);
                if (!wasHeld)
                {
                    db.StockSendLogs.Add(StockSendLog.Of(accountId, linkId, now, StockSendOutcomes.Held, held, baseline, target));
                }

                await db.SaveChangesAsync(cancellationToken);
                if (!wasHeld)
                {
                    await support.HeldChangedAsync(account, cancellationToken);
                }

                return SyncExecution.Ok;
            }
        }

        var approvedBy = state.StockApprovedBy;
        var result = await context.Connector.SetStockAsync(context.Call, line.ListingExternalId, line.VariationExternalId, (int)target, cancellationToken);
        if (result is null || !result.IsSuccess)
        {
            var error = ConnectorGuard.CheckError(result?.Error);
            switch (error)
            {
                case ConnectorError.RejectedError rejected:
                    return await RejectAsync(account, state, line, rejected.SafeMessage, cause, cancellationToken);
                case ConnectorError.ConflictError:
                    return await RejectAsync(account, state, line, "O canal recusou o estoque: o anúncio está pausado, encerrado ou em revisão.", cause, cancellationToken);
                case ConnectorError.NotFoundError:
                    return await RejectAsync(account, state, line, "O anúncio não existe mais no canal.", cause, cancellationToken);
                default:
                    // Passageira, limite, acesso: a fila decide a espera e a nova tentativa (MKT-00d1); esgotada, OnDeadLetteredAsync marca "Erro".
                    await db.SaveChangesAsync(cancellationToken);
                    return SyncExecution.Fail(error);
            }
        }

        var previous = state.StockPublished;
        state.Published(target, now);
        var latency = context.Payload.TryGetValue(StockSyncKinds.SinceKey, out var since)
            && long.TryParse(since, NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
            ? (int?)Math.Clamp(now.ToUnixTimeMilliseconds() - ms, 0, int.MaxValue)
            : null;
        var divergence = verify && previous is { } p && channel is { } had && had != p;
        if (divergence)
        {
            // CA 13: o canal tinha outro número (alguém mexeu lá, ou uma chamada se perdeu): corrigido, registrado e somado na Saúde.
            state.Fixed(channel!.Value, target, now);
            db.StockSendLogs.Add(StockSendLog.Of(accountId, linkId, now, StockSendOutcomes.Fixed, cause, channel, target, approvedBy));
        }
        else
        {
            db.StockSendLogs.Add(StockSendLog.Of(accountId, linkId, now, StockSendOutcomes.Sent, cause, baseline, target, approvedBy, latency));
        }

        await db.SaveChangesAsync(cancellationToken);
        if (divergence)
        {
            await health.RecordAsync(accountId, HealthKinds.StockDivergenceFixed, linkId.ToString("N"), HealthSeverity.Info,
                $"Corrigido pela conferência: o canal tinha {channel!.Value.ToString("0.####", CultureInfo.InvariantCulture)}, foi para {target.ToString("0.####", CultureInfo.InvariantCulture)}.",
                cancellationToken);
        }

        if (latency is not null)
        {
            await support.LatencyRecordedAsync(accountId, cancellationToken);
        }

        return SyncExecution.Ok;
    }

    /// <summary>Esgotou as tentativas (CA 18): "Erro" com "Reenviar estoque" (o alerta agrupado e o evento de saúde são da fila).</summary>
    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (StockSyncKinds.LinkOf(key) is not { } linkId)
        {
            return;
        }

        var state = await db.PublishedStates.FirstOrDefaultAsync(x => x.LinkId == linkId, cancellationToken);
        if (state is null || state.StockStatus == PublishedStockStatus.Skipped)
        {
            return;
        }

        state.Fail("O canal não respondeu depois de várias tentativas.");
        db.StockSendLogs.Add(StockSendLog.Of(accountId, linkId, clock.GetUtcNow(), StockSendOutcomes.Failed, StockCauses.Event, state.StockPublished, state.StockTarget));
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<SyncExecution> RejectAsync(ChannelAccount account, PublishedState state, StockTargetLine line, string message, string cause, CancellationToken cancellationToken)
    {
        state.Reject(StockSendSupport.SafeText(message), line.ListingHash);
        db.StockSendLogs.Add(StockSendLog.Of(account.Id, line.LinkId, clock.GetUtcNow(), StockSendOutcomes.Rejected, cause, state.StockPublished, state.StockTarget));
        await db.SaveChangesAsync(cancellationToken);
        return SyncExecution.Ok;
    }

    /// <summary>A rajada (revisão de segurança do disjuntor): envios nascidos de movimento na janela, na conta, já chegaram ao limite de lote.</summary>
    private async Task<bool> BurstAsync(ChannelAccount account, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now.AddMinutes(-Options.BurstWindowMinutes);
        var sent = await db.StockSendLogs.CountAsync(l => l.AccountId == account.Id && l.At >= since && l.Cause == StockCauses.Event
            && (l.Outcome == StockSendOutcomes.Sent || l.Outcome == StockSendOutcomes.Held), cancellationToken);
        return sent >= account.PublishBatchLimit;
    }

    /// <summary>A alta que esperou os pedidos tenta de novo mais tarde (o pedido atual termina; um novo, igual, nasce com espera).</summary>
    private Task<BemAqui.SharedKernel.Result<SyncEnqueueOutcome>> RetryLaterAsync(Guid accountId, SyncContext context, CancellationToken cancellationToken) =>
        services.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(accountId, StockSyncKinds.Publish, context.Key, SyncRequestOrigin.System,
            context.Payload.Where(p => PayloadKeys.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value),
            NotBefore: clock.GetUtcNow().AddSeconds(Math.Max(Options.OrdersWaitStepSeconds, 5) * 3)), cancellationToken);
}
