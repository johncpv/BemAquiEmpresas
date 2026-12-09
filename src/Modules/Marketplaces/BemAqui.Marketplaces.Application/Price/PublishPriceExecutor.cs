using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Price;

/// <summary>
/// Envia o preço publicado de um vínculo (<c>price.publish</c>, MKT-00h CA 9 a 13, 16 e 18). Mesmo desenho do estoque (MKT-00g2): <b>calcula na execução</b>, envia o
/// <b>valor absoluto</b> e só chama o canal quando o alvo difere do publicado. Nunca abaixo do mínimo e nunca sem mínimo (S-4): nesses casos o canal não é
/// chamado e o anúncio fica com o preço que tinha. Queda acima do limite da conta fica <b>retida</b> até alguém com <c>marketplaces.approve</c> aprovar; alta nunca
/// é retida. Recusa do canal é estado ("Recusado pelo canal"), não falha: não repete até o alvo ou o anúncio mudar, ou "Reenviar preço". Falha passageira volta à
/// fila; esgotada, "Erro".
/// </summary>
public sealed class PublishPriceExecutor(IMarketplacesDb db, PublishedPriceCalculator calculator, PriceSendSupport support, IChannelHealth health, TimeProvider clock)
    : ISyncExecutor
{
    public string Kind => PriceSyncKinds.Publish;

    public SyncPriority Priority => SyncPriority.Price;

    public IReadOnlyCollection<string> PayloadKeys => [PriceSyncKinds.CauseKey];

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
        var state = await db.PublishedStates.FirstOrDefaultAsync(x => x.LinkId == linkId, cancellationToken);
        if (state is null)
        {
            state = PublishedState.For(linkId);
            db.PublishedStates.Add(state);
        }

        var before = (state.PriceStatus, state.PriceSkipReason);
        var previousTarget = state.PriceTarget;
        var wasHeld = state.PriceStatus == PublishedPriceStatus.Held;
        var rejectionHolds = line.Target is { } t0 && state.PriceRejectionHolds(t0, line.ListingHash);
        state.PriceCalculated(line.Target, line.Minimum, line.PriceListVersion, now);
        if (line.Outcome != PriceLineOutcome.Send)
        {
            // CA 10 a 12: abaixo do mínimo, sem mínimo ou sem preço: o canal não é chamado; o anúncio fica com o preço que tinha.
            if (line.Outcome == PriceLineOutcome.BelowMinimum)
            {
                state.PriceBelowMinimum();
            }
            else
            {
                state.PriceSkip(line.SkipReason!);
            }

            await SaveAsync(account, state, before, wasHeld, cancellationToken);
            return SyncExecution.NoCall;
        }

        var target = line.Target!.Value;
        if (before.PriceStatus == PublishedPriceStatus.Skipped && before.PriceSkipReason == PriceSkipReasons.Discarded && previousTarget == target)
        {
            // Descartado em "Retidos": o anúncio fica com o publicado até o alvo mudar.
            state.PriceSkip(PriceSkipReasons.Discarded);
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        if (rejectionHolds && cause != PriceCauses.Manual)
        {
            // CA 18: o canal recusou este alvo neste anúncio e nada mudou: não repete.
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        var baseline = state.PricePublished ?? line.ChannelPriceRead;
        if (baseline == target)
        {
            // CA 13: igual ao que o canal tem: "Em dia", sem chamada.
            state.PricePublishedAs(target, now);
            await SaveAsync(account, state, before, wasHeld, cancellationToken);
            return SyncExecution.NoCall;
        }

        // CA 16: cair é a direção perigosa. Queda acima do limite (ou abaixo do alvo aprovado) fica retida; alta nunca. Retido cuja queda voltou ao limite sai.
        if (baseline is { } from && target < from)
        {
            var covered = state.PriceApprovalCovers(target);
            if (!covered && (PriceBreaker.IsDropHeld(from, target, account.PriceDropLimitPercent) || (state.IsPriceApproved && !covered)))
            {
                state.PriceHold(wasHeld ? state.PriceHeldCause ?? cause : cause, now);
                if (!wasHeld)
                {
                    db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, linkId, now, StockSendOutcomes.Held, cause, from, target));
                }

                await SaveAsync(account, state, before, wasHeld, cancellationToken, heldNow: true);
                return SyncExecution.NoCall;
            }
        }

        var approvedBy = state.PriceApprovedBy;
        var result = await context.Connector.SetPriceAsync(context.Call, line.ListingExternalId, line.VariationExternalId, target, cancellationToken);
        if (result is null || !result.IsSuccess)
        {
            var error = ConnectorGuard.CheckError(result?.Error);
            switch (error)
            {
                case ConnectorError.RejectedError rejected:
                    Reject(accountId, state, line, rejected.Code, rejected.SafeMessage, cause, baseline, target);
                    break;
                case ConnectorError.ConflictError conflict:
                    Reject(accountId, state, line, conflict.Code, "O canal não aceitou a mudança de preço por uma regra dele.", cause, baseline, target);
                    break;
                case ConnectorError.NotFoundError:
                    Reject(accountId, state, line, "not_found", "O anúncio não existe mais no canal.", cause, baseline, target);
                    break;
                default:
                    // Passageira, limite, acesso: a fila decide a espera e a nova tentativa; esgotada, OnDeadLetteredAsync marca "Erro".
                    await db.SaveChangesAsync(cancellationToken);
                    return SyncExecution.Fail(error);
            }

            await SaveAsync(account, state, before, wasHeld, cancellationToken);
            return SyncExecution.Ok;
        }

        if (result.Value?.Price is { } echoed && !PublishedPriceMath.IsReadable(echoed))
        {
            // CA 20: o que o canal devolve não é confiável: fora da forma, descartado com registro (vale o valor enviado e aceito).
            await health.RecordAsync(accountId, HealthKinds.PriceUnreadable, linkId.ToString("N"), HealthSeverity.Warning,
                "O canal devolveu um preço fora da forma para um anúncio: o valor foi descartado.", cancellationToken);
        }

        state.PricePublishedAs(target, now);
        db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, linkId, now, StockSendOutcomes.Sent, cause, baseline, target, approvedBy));
        await SaveAsync(account, state, before, wasHeld, cancellationToken);
        return SyncExecution.Ok;
    }

    private void Reject(Guid accountId, PublishedState state, PriceTargetLine line, string code, string message, string cause, decimal? from, decimal to)
    {
        state.PriceReject(code, StockSendSupport.SafeText(message), line.ListingHash);
        db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, line.LinkId, clock.GetUtcNow(), StockSendOutcomes.Rejected, cause, from, to));
    }

    private async Task SaveAsync(
        ChannelAccount account, PublishedState state, (PublishedPriceStatus? Status, string? Reason) before, bool wasHeld, CancellationToken cancellationToken, bool heldNow = false)
    {
        await db.SaveChangesAsync(cancellationToken);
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
        await db.SaveChangesAsync(cancellationToken);
    }
}
