using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Price;

/// <summary>
/// Envia o preço publicado de um vínculo (<c>price.publish</c>, MKT-00h CA 9 a 13, 16 e 18). Mesmo desenho do estoque (MKT-00g2): <b>calcula na execução</b>, envia o
/// <b>valor absoluto</b> e só chama o canal quando o alvo difere do publicado. Nunca abaixo do mínimo e nunca sem mínimo (S-4): nesses casos o canal não é
/// chamado e o anúncio fica com o preço que tinha. Queda acima do limite da conta fica <b>retida</b> até alguém com <c>marketplaces.approve</c> aprovar; alta nunca
/// é retida. Recusa do canal é estado ("Recusado pelo canal"), não falha: não repete até o alvo ou o anúncio mudar, ou "Reenviar preço". Falha passageira volta à
/// fila; esgotada, "Erro". A queda é medida contra o maior publicado das últimas 24 h, e as quedas por aviso de produto passam pelo lote da conta numa janela
/// curta (MKT-00h2).
/// </summary>
public sealed class PublishPriceExecutor(
    IMarketplacesDb db, PublishedStateStore store, PublishedPriceCalculator calculator, PriceSendSupport support, IChannelHealth health, ChannelBudget budget,
    IOptions<PublishedStockOptions> options, TimeProvider clock)
    : ISyncExecutor
{
    public string Kind => PriceSyncKinds.Publish;

    public SyncPriority Priority => SyncPriority.Price;

    public IReadOnlyCollection<string> PayloadKeys => [PriceSyncKinds.CauseKey];

    /// <summary>As chamadas que o conector declara para gravar um preço (MKT-01d); as não feitas voltam ao orçamento.</summary>
    public int CallCost(IMarketplaceConnector connector) => Math.Max(1, connector?.SetPriceCalls ?? 1);

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (PriceSyncKinds.LinkOf(context.Key) is not { } linkId)
        {
            return SyncExecution.NoCall;
        }

        var accountId = context.Call.Account.AccountId;
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null || !account.PublishPriceEnabled || account.PriceListId is null)
        {
            // CA 8: chave desligada, nada sai.
            return SyncExecution.NoCall;
        }

        var cause = context.Payload.TryGetValue(PriceSyncKinds.CauseKey, out var c) && PriceCauses.IsKnown(c) ? c : PriceCauses.Event;
        var lines = await calculator.TargetsAsync(account, [linkId], cancellationToken: cancellationToken);
        var line = lines.Count > 0 ? lines[0] : null;
        if (line is null)
        {
            return SyncExecution.NoCall;
        }

        var now = clock.GetUtcNow();
        var state = await store.EnsureAsync(linkId, cancellationToken);
        var before = (state.PriceStatus, state.PriceSkipReason);
        var previousTarget = state.PriceTarget;
        var wasHeld = state.PriceStatus == PublishedPriceStatus.Held;
        var rejectionHolds = line.Target is { } t0 && state.PriceRejectionHolds(t0, line.ListingHash, now);
        state.PriceCalculated(line.Target, line.Minimum, line.PriceListVersion, now, line.FromPromotion);
        if (line.Outcome != PriceLineOutcome.Send)
        {
            // CA 10 a 12: abaixo do mínimo, sem mínimo, sem preço ou tabela fora da vigência: o canal não é chamado; o anúncio fica com o preço que tinha.
            // Retido continua retido (revisão A2): só "Aprovar" ou "Descartar" o tiram de lá.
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

            await SaveAsync(account, state, before, wasHeld, cancellationToken);
            if (line.SkipReason == PriceSkipReasons.PriceListUnavailable)
            {
                await support.ListUnavailableAsync(accountId, cancellationToken);
            }

            return SyncExecution.NoCall;
        }

        var target = line.Target!.Value;
        if (before.PriceStatus == PublishedPriceStatus.Skipped && before.PriceSkipReason == PriceSkipReasons.Discarded && previousTarget == target)
        {
            // Descartado em "Retidos": o anúncio fica com o publicado até o alvo mudar.
            state.PriceSkip(PriceSkipReasons.Discarded);
            await store.SaveAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        if (rejectionHolds && cause != PriceCauses.Manual)
        {
            // CA 18 e revisão M5: o canal recusou este alvo neste anúncio há menos de 24 h e nada mudou: não repete.
            await store.SaveAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        var published = state.PricePublished;
        var read = line.ChannelPriceRead;
        var baseline = published ?? read;
        if (baseline == target)
        {
            // CA 13: igual ao que o canal tem: "Em dia", sem chamada (o retido que voltou ao publicado sai sozinho: nada muda no canal).
            state.PricePublishedAs(target, now);
            await SaveAsync(account, state, before, wasHeld, cancellationToken);
            return SyncExecution.NoCall;
        }

        // Revisão M3 e MKT-00h2 CA 1: a queda é medida contra o maior entre o publicado, o lido e o maior publicado das últimas 24 h (quedas fatiadas somam);
        // sem base nenhuma (nunca publicado e leitura fora da forma), retém.
        var reference = state.PriceReference(read, now);
        if (wasHeld || ShouldHold(state, account, cause, reference, target))
        {
            // CA 16 e revisões A2 e M1: queda acima do limite, abaixo do alvo aprovado, sem base, ou causada por parâmetro sem aprovação fica retida; o que já
            // estava retido continua retido, qualquer que seja a causa nova. Alta nunca é retida por aqui.
            return await HoldAsync(account, state, before, wasHeld, cause, PriceHeldKinds.Drop, reference, target, now, cancellationToken);
        }

        DateTimeOffset? reserved = null;
        if (CountsForBatch(state, cause, reference, target))
        {
            // MKT-00h2 CA 2 e revisão M3: toda queda sem aprovação que não veio da conferência (aviso do produto, reenvio) passa pelo lote da conta numa janela
            // curta (reserva atômica); acima dele, retida como lote.
            reserved = await budget.TryReservePriceDropAsync(accountId, now, BatchWindow, account.PublishBatchLimit, cancellationToken);
            if (reserved is null)
            {
                return await HoldAsync(account, state, before, wasHeld, cause, PriceHeldKinds.Batch, reference, target, now, cancellationToken);
            }
        }

        var sent = false;
        try
        {
            var approvedBy = state.PriceApprovedBy;
            // Revisões M1 e M2: só a queda (abaixo do que está no canal) coberta por aprovação recomeça a memória do disjuntor; alta ou "sem leitura" aprovadas
            // não mexem nela.
            decimal? shown = published is { } p0 && read is { } r0 ? Math.Max(p0, r0) : published ?? read;
            var approvedDrop = state.PriceApprovalCovers(target) && shown is { } s0 && target < s0;
            // MKT-01d: o conector escolhe o caminho pelos dados guardados do anúncio (só da conta da chamada) e pelos parâmetros desta conta.
            var listing = await db.Listings.AsNoTracking().Include(l => l.Variations)
                .FirstOrDefaultAsync(l => l.Id == line.ListingId && l.AccountId == accountId, cancellationToken);
            var write = new ChannelWriteTarget(line.ListingExternalId, line.VariationExternalId, listing?.ConnectorData,
                line.VariationId is { } variationRowId ? listing?.Variations.FirstOrDefault(x => x.Id == variationRowId)?.ConnectorData : null, account.ConnectorSettings);
            var result = await context.Connector.SetPriceAsync(context.Call, write, target, cancellationToken);
            if (result is null || !result.IsSuccess)
            {
                var error = ConnectorGuard.CheckError(result?.Error);
                switch (error)
                {
                    case ConnectorError.RejectedError rejected:
                        Reject(accountId, state, line, rejected.Code, rejected.SafeMessage, cause, reference, target);
                        break;
                    case ConnectorError.NotFoundError:
                        Reject(accountId, state, line, "not_found", "O anúncio não existe mais no canal.", cause, reference, target);
                        break;
                    case ConnectorError.ConflictError:
                        // Revisão M5: conflito do canal é passageiro (outra escrita no anúncio ao mesmo tempo): a fila tenta de novo.
                        await store.SaveAsync(cancellationToken);
                        return SyncExecution.Fail(ConnectorError.Transient(), CallCost(context.Connector) - write.Meter.Made);
                    default:
                        // Passageira, limite, acesso: a fila decide a espera e a nova tentativa; esgotada, OnDeadLetteredAsync marca "Erro".
                        await store.SaveAsync(cancellationToken);
                        return SyncExecution.Fail(error, CallCost(context.Connector) - write.Meter.Made);
                }

                await SaveAsync(account, state, before, wasHeld, cancellationToken);
                return SyncExecution.Unused(CallCost(context.Connector) - write.Meter.Made);
            }

            sent = true;
            if (result.Value?.Price is { } echoed && !PublishedPriceMath.IsReadable(echoed))
            {
                // CA 20: o que o canal devolve não é confiável: fora da forma, descartado com registro (vale o valor enviado e aceito).
                await health.RecordAsync(accountId, HealthKinds.PriceUnreadable, linkId.ToString("N"), HealthSeverity.Warning,
                    "O canal devolveu um preço fora da forma para um anúncio: o valor foi descartado.", cancellationToken);
            }

            state.PricePublishedAs(target, now, approvedDrop);
            // Revisão B4: o histórico grava a mesma base que o disjuntor mediu (com o maior publicado das 24 h).
            db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, linkId, now, StockSendOutcomes.Sent, cause, reference, target, approvedBy));
            await SaveAsync(account, state, before, wasHeld, cancellationToken);
            return SyncExecution.Unused(CallCost(context.Connector) - write.Meter.Made);
        }
        finally
        {
            if (!sent && reserved is { } window)
            {
                // Revisão B3: nada chegou ao canal (falha, recusa ou exceção): devolve o lugar no lote (a nova tentativa reserva de novo).
                await budget.ReleasePriceDropAsync(accountId, window, CancellationToken.None);
            }
        }
    }

    /// <summary>
    /// A regra do disjuntor de preço, comum ao envio e à conferência (CA 16, revisões M1 e M3): a aprovação até este alvo libera; sem base, retém; queda acima do
    /// limite, abaixo do alvo aprovado ou causada por parâmetro (quem mudou sem <c>marketplaces.approve</c>) retém. Alta passa.
    /// </summary>
    public static bool ShouldHold(PublishedState? state, ChannelAccount account, string cause, decimal? reference, decimal target)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (state?.PriceApprovalCovers(target) == true)
        {
            return false;
        }

        if (reference is not { } from)
        {
            return true;
        }

        return target < from && (PriceBreaker.IsDropHeld(from, target, account.PriceDropLimitPercent) || cause == PriceCauses.Parameters || state?.IsPriceApproved == true);
    }

    /// <summary>
    /// Conta para o lote do envio (MKT-00h2 CA 2, revisão M3)? Toda queda não coberta por aprovação, qualquer que seja a causa gravada no pedido (um "Reenviar
    /// preço" pendente absorve os avisos seguintes), exceto as que vieram da conferência (<c>PriceSweep</c>, <c>Repriced</c>, <c>PriceParams</c>): essas já
    /// passaram pelo lote dela e o consumiram. Alta nunca conta.
    /// </summary>
    public static bool CountsForBatch(PublishedState state, string cause, decimal? reference, decimal target)
    {
        ArgumentNullException.ThrowIfNull(state);
        return cause is not (PriceCauses.Sweep or PriceCauses.Repriced or PriceCauses.Parameters) && reference is { } from && target < from
            && !state.PriceApprovalCovers(target);
    }

    /// <summary>A janela do lote do envio (a mesma da rajada do estoque, <c>BurstWindowMinutes</c>).</summary>
    private TimeSpan BatchWindow => TimeSpan.FromMinutes(Math.Max(1, options.Value.BurstWindowMinutes));

    private async Task<SyncExecution> HoldAsync(
        ChannelAccount account, PublishedState state, (PublishedPriceStatus? Status, string? Reason) before, bool wasHeld, string cause, string kind, decimal? reference,
        decimal target, DateTimeOffset now, CancellationToken cancellationToken)
    {
        state.PriceHold(cause, kind, now);
        if (!wasHeld)
        {
            db.StockSendLogs.Add(StockSendLog.OfPrice(account.Id, state.LinkId, now, StockSendOutcomes.Held, cause, reference, target));
        }

        await SaveAsync(account, state, before, wasHeld, cancellationToken, heldNow: true);
        return SyncExecution.NoCall;
    }

    private void Reject(Guid accountId, PublishedState state, PriceTargetLine line, string code, string message, string cause, decimal? from, decimal to)
    {
        state.PriceReject(code, StockSendSupport.SafeText(message), line.ListingHash, clock.GetUtcNow());
        db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, line.LinkId, clock.GetUtcNow(), StockSendOutcomes.Rejected, cause, from, to));
    }

    private async Task SaveAsync(
        ChannelAccount account, PublishedState state, (PublishedPriceStatus? Status, string? Reason) before, bool wasHeld, CancellationToken cancellationToken, bool heldNow = false)
    {
        await store.SaveAsync(cancellationToken);
        if (wasHeld || heldNow)
        {
            await support.HeldChangedAsync(account, cancellationToken);
        }

        if (before != (state.PriceStatus, state.PriceSkipReason)
            && (PriceSendSupport.CountsForAlerts(before.Status, before.Reason) || PriceSendSupport.CountsForAlerts(state.PriceStatus, state.PriceSkipReason)))
        {
            await support.AlertsAsync(account, cancellationToken);
        }
    }

    /// <summary>Esgotou as tentativas: "Erro" com "Reenviar preço" (o alerta da fila é o de chamada que falhou).</summary>
    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (PriceSyncKinds.LinkOf(key) is not { } linkId)
        {
            return;
        }

        var state = await db.PublishedStates.FirstOrDefaultAsync(x => x.LinkId == linkId, cancellationToken);
        if (state?.PriceStatus is null or PublishedPriceStatus.Skipped or PublishedPriceStatus.BelowMinimum)
        {
            return;
        }

        state.PriceFail("O canal não respondeu depois de várias tentativas.");
        db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, linkId, clock.GetUtcNow(), StockSendOutcomes.Failed, PriceCauses.Event, state.PricePublished, state.PriceTarget));
        await store.SaveAsync(cancellationToken);
    }
}
