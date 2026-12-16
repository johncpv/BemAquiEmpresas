using System.Globalization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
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
    IMarketplacesDb db, PublishedStateStore store, PublishedStockService stock, StockSendSupport support, IChannelHealth health, IServiceProvider services, IOptions<PublishedStockOptions> options,
    TimeProvider clock) : ISyncExecutor
{
    public string Kind => StockSyncKinds.Publish;

    public SyncPriority Priority => SyncPriority.Stock;

    public IReadOnlyCollection<string> PayloadKeys => [StockSyncKinds.CauseKey, StockSyncKinds.SinceKey, StockSyncKinds.VerifyKey];

    /// <summary>A releitura do anúncio (conferência) e a gravação: até duas chamadas.</summary>
    public int CallCost(IMarketplaceConnector connector) => Declared(connector);

    /// <summary>A releitura (uma chamada) e a gravação (as chamadas que o conector declara, MKT-01d).</summary>
    private static int Declared(IMarketplaceConnector? connector) => 1 + Math.Max(1, connector?.SetStockCalls ?? 1);

    private PublishedStockOptions Options => options.Value;

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (StockSyncKinds.LinkOf(context.Key) is not { } linkId)
        {
            return SyncExecution.NoCall;
        }

        var accountId = context.Call.Account.AccountId;
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null || !account.PublishStockEnabled)
        {
            // CA 2: chave desligada (ou aguardando aprovação), nada sai.
            return SyncExecution.NoCall;
        }

        var cause = context.Payload.TryGetValue(StockSyncKinds.CauseKey, out var c) && StockCauses.IsKnown(c) ? c : StockCauses.Event;
        var verify = context.Payload.TryGetValue(StockSyncKinds.VerifyKey, out var v) && v == "1";
        if (cause is not (StockCauses.Sweep or StockCauses.Manual)
            && await db.SyncCursors.AsNoTracking().AnyAsync(x => x.AccountId == accountId && x.Kind == StockSyncKinds.GateCursor, cancellationToken))
        {
            // CA 14: a conta voltou a "Conectada" ou a chave ligou: a conferência completa vem antes; ela cobre este vínculo.
            await services.GetRequiredService<StockSignals>().EnqueueSweepAsync(accountId, StockCauses.Sweep, cancellationToken);
            return SyncExecution.NoCall;
        }

        var link = await db.ListingLinks.AsNoTracking().FirstOrDefaultAsync(k => k.Id == linkId && k.AccountId == accountId && k.Status == ListingLinkStatus.Confirmed, cancellationToken);
        var listing = link is null ? null : await db.Listings.AsNoTracking().Include(l => l.Variations)
            .FirstOrDefaultAsync(l => l.Id == link.ListingId && l.AccountId == accountId && l.RemovedAt == null && l.Status != ListingStatus.Closed, cancellationToken);
        if (link is null || listing is null)
        {
            return SyncExecution.NoCall;
        }

        var line = (await stock.TargetsAsync(account, [listing], cancellationToken)).FirstOrDefault(l => l.LinkId == linkId);
        var unreadOnly = line?.ExcludedReason == PublishedStockService.Reasons.Unread;
        if (line?.Target is not { } target || (line.ExcludedReason is not null && !(verify && unreadOnly)))
        {
            return SyncExecution.NoCall;
        }

        var now = clock.GetUtcNow();
        var state = await db.PublishedStates.FirstOrDefaultAsync(x => x.LinkId == linkId, cancellationToken);
        if (state is null)
        {
            state = await store.EnsureAsync(linkId, cancellationToken);
            state.SetStock(target, PublishedStockStatus.Pending, null, now);
        }

        state.Recalculated(target, now);
        if (StockRejection.Holds(state, line.ListingHash, account.ConnectorSettings) && cause != StockCauses.Manual)
        {
            // CA 18: o canal recusou este anúncio e ele não mudou desde então: não repete.
            await store.SaveAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        var made = 0;
        decimal? channel = null;
        // MKT-01d: o conector escolhe o caminho (anúncio, variação ou estoque por origem) pelos dados guardados do anúncio e pelos parâmetros desta conta.
        var write = new ChannelWriteTarget(line.ListingExternalId, line.VariationExternalId, listing.ConnectorData,
            line.VariationId is { } variationRowId ? listing.Variations.FirstOrDefault(x => x.Id == variationRowId)?.ConnectorData : null, account.ConnectorSettings);
        var originKnown = true;
        if (line.StockByOrigin)
        {
            // Revisão M1: no estoque por origem, a quantidade do anúncio é a soma das origens. A comparação usa a da origem que recebe o envio, lida no canal antes
            // (a mesma leitura serve à gravação). Revisão M3: essa leitura tem limite próprio do aplicativo; sem vez na janela, só este pedido espera.
            if (!await ReserveStockReadAsync(account, context.Connector, now, cancellationToken))
            {
                await store.SaveAsync(cancellationToken);
                return SyncExecution.Fail(ConnectorError.RateLimited(ConnectorScope.Resource, SyncPolicy.NextWindow(now) - now), Declared(context.Connector));
            }

            var read = await context.Connector.ReadStockAsync(context.Call, write, cancellationToken);
            if (read is { IsSuccess: false })
            {
                return await FailAsync(context, account, state, line, cause, read.Error, made + write.Meter.Made, wasHeldBefore: state.StockStatus == PublishedStockStatus.Held,
                    cancellationToken);
            }

            if (read?.Value is { } origin && StockPreviewGroups.IsReadable(origin.Quantity))
            {
                channel = origin.Quantity;
                write = write with { Read = origin };
            }
            else
            {
                // O canal não disse quanto a origem tem: nada de "igual = Em dia"; a comparação usa o último aceito (ou zero) e a alta passa pelo disjuntor (S-4).
                originKnown = false;
                if (read?.Value is { } unread)
                {
                    write = write with { Read = unread };
                }

                if (unreadOnly)
                {
                    await store.SaveAsync(cancellationToken);
                    return Done(context.Connector, made + write.Meter.Made);
                }
            }
        }
        else if (verify)
        {
            made++;
            var read = await context.Connector.GetListingAsync(context.Call, line.ListingExternalId, cancellationToken);
            if (read is null || !read.IsSuccess)
            {
                var error = ConnectorGuard.CheckError(read?.Error);
                if (error is ConnectorError.NotFoundError)
                {
                    await RejectAsync(account, state, line, "O anúncio não existe mais no canal.", cause, cancellationToken);
                    return Done(context.Connector, made);
                }

                await store.SaveAsync(cancellationToken);
                return SyncExecution.Fail(error, Declared(context.Connector) - made);
            }

            var quantity = line.VariationExternalId is { } variationId
                ? read.Value.Variations?.FirstOrDefault(x => x.ExternalId == variationId)?.Quantity
                : read.Value.Quantity;
            if (!StockPreviewGroups.IsReadable(quantity))
            {
                // CA 20: número fora de faixa, negativo ou não inteiro: descartado com registro; o anúncio não é corrigido nesta rodada.
                await store.SaveAsync(cancellationToken);
                await health.RecordAsync(accountId, HealthKinds.StockUnreadable, linkId.ToString("N"), HealthSeverity.Warning,
                    "O canal devolveu uma quantidade fora da forma para um anúncio: ele não foi corrigido nesta rodada.", cancellationToken);
                return Done(context.Connector, made);
            }

            channel = quantity;
            await health.ResolveAsync(accountId, HealthKinds.StockUnreadable, linkId.ToString("N"), cancellationToken);
        }
        else if (unreadOnly)
        {
            return SyncExecution.NoCall;
        }

        var baseline = originKnown ? channel ?? state.StockPublished ?? line.ChannelQuantity ?? 0m : state.StockPublished ?? 0m;
        var wasHeld = state.StockStatus == PublishedStockStatus.Held;
        if (originKnown && target == baseline)
        {
            // CA 6: igual ao que o canal tem: "Em dia", sem chamada. Um retido cujo alvo voltou ao publicado deixa de estar retido.
            state.Published(target, now);
            await store.SaveAsync(cancellationToken);
            if (wasHeld)
            {
                await support.HeldChangedAsync(account, cancellationToken);
            }

            return Done(context.Connector, made);
        }

        // Subir é a direção perigosa (S-4). Baixar nunca é retido, nem a zero, nem em rajada (revisão A2): a venda que esgota o produto vai ao canal na hora. Um
        // retido cujo alvo caiu abaixo do publicado solta a retenção e envia a queda (revisão M2).
        if (target > baseline)
        {
            if (wasHeld)
            {
                // CA 17: a alta retida só sai por aprovação; nenhum outro pedido a envia.
                await store.SaveAsync(cancellationToken);
                return Done(context.Connector, made);
            }

            if (await support.OrdersBehindAsync(account, cancellationToken))
            {
                // CA 12: subir com pedido por importar pode devolver ao canal uma unidade vendida lá. Espera, inclusive o aprovado (revisão M1); quem retoma é a
                // próxima conferência ou o pedido importado (revisão M3), nunca um reenfileiramento a cada minuto.
                state.Wait(StockSendSupport.WaitingOrders);
                await store.SaveAsync(cancellationToken);
                return Done(context.Connector, made);
            }

            var held = state.IsApproved
                ? state.ApprovalCovers(target) ? null : cause
                : PublishBreaker.IsRiseHeld(baseline, target, account.StockRiseLimitUnits, account.StockRiseLimitFactor, Options.RiseFactorFloorUnits)
                    ? cause
                    : cause == StockCauses.Event && await BurstAsync(account, now, cancellationToken) ? StockCauses.Burst : null;
            if (held is not null)
            {
                // CA 15: alta acima do limite (ou acima do que foi aprovado, revisão M1), e a rajada de altas acima do lote, fica retida; nenhuma chamada sai.
                state.Hold(held, now);
                db.StockSendLogs.Add(StockSendLog.Of(accountId, linkId, now, StockSendOutcomes.Held, held, baseline, target));
                await store.SaveAsync(cancellationToken);
                await support.HeldChangedAsync(account, cancellationToken);
                return Done(context.Connector, made);
            }
        }

        var approvedBy = state.StockApprovedBy;
        var result = await context.Connector.SetStockAsync(context.Call, write, (int)target, cancellationToken);
        made += write.Meter.Made;
        if (result is null || !result.IsSuccess)
        {
            return await FailAsync(context, account, state, line, cause, result?.Error, made, wasHeld, cancellationToken);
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

        await store.SaveAsync(cancellationToken);
        if (wasHeld)
        {
            await support.HeldChangedAsync(account, cancellationToken);
        }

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

        return Done(context.Connector, made);
    }

    /// <summary>
    /// Recusa ou falha do canal na leitura da origem ou na gravação. Recusa vira estado (com o código neutro, revisão B1); passageira, limite e acesso voltam para a
    /// fila, que decide a espera e a nova tentativa (MKT-00d1; esgotada, OnDeadLetteredAsync marca "Erro"). As chamadas não feitas voltam ao orçamento também aqui
    /// (revisão B3).
    /// </summary>
    private async Task<SyncExecution> FailAsync(
        SyncContext context, ChannelAccount account, PublishedState state, StockTargetLine line, string cause, ConnectorError? raw, int made, bool wasHeldBefore,
        CancellationToken cancellationToken)
    {
        var error = ConnectorGuard.CheckError(raw);
        switch (error)
        {
            case ConnectorError.RejectedError rejected:
                await RejectAsync(account, state, line, rejected.SafeMessage, cause, cancellationToken, rejected.Code);
                break;
            case ConnectorError.ConflictError:
                await RejectAsync(account, state, line, "O canal recusou o estoque: o anúncio está pausado, encerrado ou em revisão.", cause, cancellationToken);
                break;
            case ConnectorError.NotFoundError:
                await RejectAsync(account, state, line, "O anúncio não existe mais no canal.", cause, cancellationToken);
                break;
            default:
                await store.SaveAsync(cancellationToken);
                return SyncExecution.Fail(error, Declared(context.Connector) - made);
        }

        if (wasHeldBefore)
        {
            await support.HeldChangedAsync(account, cancellationToken);
        }

        return Done(context.Connector, made);
    }

    /// <summary>
    /// Reserva uma leitura do estoque por origem na cota própria do aplicativo (revisão M3), somada de todas as empresas no catálogo. Canal sem limite próprio:
    /// sempre há vez.
    /// </summary>
    private async Task<bool> ReserveStockReadAsync(ChannelAccount account, IMarketplaceConnector connector, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var limit = connector.StockReadsPerMinutePerApp;
        if (limit <= 0)
        {
            return true;
        }

        var directory = services.GetRequiredService<IMarketplaceDirectory>();
        return await directory.ReserveQuotaAsync(StockReadQuotaKey(account.Channel), limit, 1, SyncPolicy.WindowOf(now), now, cancellationToken) == 1;
    }

    /// <summary>A chave da cota própria da leitura do estoque por origem no catálogo (até 32 caracteres, como o canal).</summary>
    public static string StockReadQuotaKey(string channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        const string suffix = ":stock_read";
        return (channel.Length > 32 - suffix.Length ? channel[..(32 - suffix.Length)] : channel) + suffix;
    }

    /// <summary>Devolve ao orçamento as chamadas declaradas e não feitas (revisão M3): a releitura e a gravação custam uma cada.</summary>
    private static SyncExecution Done(IMarketplaceConnector connector, int made) => SyncExecution.Unused(Math.Max(0, Declared(connector) - made));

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
        await store.SaveAsync(cancellationToken);
    }

    private async Task RejectAsync(
        ChannelAccount account, PublishedState state, StockTargetLine line, string message, string cause, CancellationToken cancellationToken, string? code = null)
    {
        // A recusa por falta da origem vale até a origem escolhida na conta mudar (revisões M4 e B1): a impressão guardada leva a origem.
        state.Reject(StockSendSupport.SafeText(message), StockRejection.Hash(line.ListingHash, code, account.ConnectorSettings), code);
        db.StockSendLogs.Add(StockSendLog.Of(account.Id, line.LinkId, clock.GetUtcNow(), StockSendOutcomes.Rejected, cause, state.StockPublished, state.StockTarget));
        await store.SaveAsync(cancellationToken);
    }

    /// <summary>
    /// A rajada (revisão de segurança do disjuntor): <b>altas</b> nascidas de movimento na janela, na conta, já chegaram ao limite de lote. As quedas não contam
    /// (revisão A2): sessenta vendas em dez minutos nunca seguram o zero do produto esgotado.
    /// </summary>
    private async Task<bool> BurstAsync(ChannelAccount account, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now.AddMinutes(-Options.BurstWindowMinutes);
        var sent = await db.StockSendLogs.CountAsync(l => l.AccountId == account.Id && l.At >= since && l.Cause == StockCauses.Event
            && (l.Outcome == StockSendOutcomes.Sent || l.Outcome == StockSendOutcomes.Held) && l.ToQuantity > l.FromQuantity, cancellationToken);
        return sent >= account.PublishBatchLimit;
    }
}
