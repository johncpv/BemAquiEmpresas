using System.Globalization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// Conferência do estoque de uma conta (<c>stock.sweep</c>, MKT-00g2 CA 9 a 16), na menor prioridade da fila. Ordem fixa: <b>primeiro os pedidos</b> (enfileira a
/// varredura de pedidos, que lista os pedidos do canal desde a marca e pede os que faltam) e espera eles terminarem; só então recalcula os alvos e compara. A
/// conferência não chama o canal ela mesma: cada anúncio que mudou, e uma janela dos demais (cursor por vínculo, rodízio), vira um <c>stock.publish</c> com
/// releitura no canal. Uma mesma causa que mudaria mais que o lote da conta <b>retém o lote</b> (altas e idas a zero; as quedas parciais seguem, porque baixar é a
/// direção segura). No fim, tira a marca de conferência completa (CA 14). Andamento em <c>sync_cursors</c>, fora da linha auditada da conta (A-10).
/// </summary>
public sealed class StockSweepExecutor(
    IMarketplacesDb db, PublishedStockService stock, StockSignals signals, StockSendSupport support, IServiceProvider services, IOptions<PublishedStockOptions> options,
    TimeProvider clock) : ISyncExecutor
{
    private const string VerifyCursor = "stock.verify";

    public string Kind => StockSyncKinds.Sweep;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [StockSyncKinds.CauseKey];

    private PublishedStockOptions Options => options.Value;

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null || !account.PublishStockEnabled)
        {
            return SyncExecution.Ok;
        }

        var cause = context.Payload.TryGetValue(StockSyncKinds.CauseKey, out var c) && StockCauses.IsKnown(c) ? c : StockCauses.Sweep;
        var now = clock.GetUtcNow();
        var queue = services.GetRequiredService<ISyncQueue>();
        var phase = await db.SyncCursors.FirstOrDefaultAsync(x => x.AccountId == accountId && x.Kind == StockSyncKinds.SweepCursor, cancellationToken);
        if (phase?.Cursor is not { } waitingSince || !long.TryParse(waitingSince, NumberStyles.None, CultureInfo.InvariantCulture, out var startedMs))
        {
            // CA 10: a conferência começa pelos pedidos. A varredura de pedidos lista os do canal desde a marca e enfileira os que faltam.
            if (account.ImportOrdersEnabled)
            {
                await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, OrderSyncKinds.Sweep, OrderSyncKinds.SweepKey, SyncRequestOrigin.System), cancellationToken);
            }

            if (phase is null)
            {
                phase = SyncCursor.Create(accountId, StockSyncKinds.SweepCursor);
                db.SyncCursors.Add(phase);
            }

            phase.Advance(now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), phase.LastRunAt ?? now);
            await db.SaveChangesAsync(cancellationToken);
            await AgainAsync(queue, accountId, cause, now.AddSeconds(Options.OrdersWaitStepSeconds), cancellationToken);
            return SyncExecution.Ok;
        }

        string[] orderKinds = [OrderSyncKinds.Fetch, OrderSyncKinds.Sweep];
        var ordersRunning = await db.SyncRequests.AnyAsync(r => r.AccountId == accountId && orderKinds.Contains(r.Kind)
            && (r.Status == SyncRequestStatus.Pending || r.Status == SyncRequestStatus.Running), cancellationToken);
        if (ordersRunning && now.ToUnixTimeMilliseconds() - startedMs < Options.OrdersWaitMinutes * 60_000L)
        {
            // Só segue para o estoque depois de os pedidos terminarem (CA 10).
            await AgainAsync(queue, accountId, cause, now.AddSeconds(Options.OrdersWaitStepSeconds), cancellationToken);
            return SyncExecution.Ok;
        }

        await CompareAsync(account, cause, queue, now, cancellationToken);
        phase.Advance(null, now);
        await db.SyncCursors.Where(x => x.AccountId == accountId && x.Kind == StockSyncKinds.GateCursor).ExecuteDeleteAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return SyncExecution.Ok;
    }

    /// <summary>
    /// Recalcula os alvos da conta e decide o que vai ao canal (CA 11 a 13 e 16). Mudou = alvo diferente do publicado (ou, sem envio ainda, da última leitura do
    /// canal). Acima do lote da conta, as altas e as idas a zero não aprovadas ficam retidas com a causa; o resto vira pedido de envio com releitura.
    /// </summary>
    private async Task CompareAsync(ChannelAccount account, string cause, ISyncQueue queue, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await signals.RebuildIndexAsync(account.Id, cancellationToken);
        // "Não lido" fica fora do envio, mas entra na releitura: uma leitura válida no canal o traz de volta (MKT-00g1, achado 4).
        var lines = (await stock.TargetsAsync(account, null, cancellationToken))
            .Where(l => l.Target is not null && (l.ExcludedReason is null || l.ExcludedReason == PublishedStockService.Reasons.Unread)).ToList();
        var ids = lines.Select(l => l.LinkId).ToList();
        var states = await db.PublishedStates.Where(s => ids.Contains(s.LinkId)).ToDictionaryAsync(s => s.LinkId, cancellationToken);
        var changes = new List<(StockTargetLine Line, decimal From, PublishedState? State)>();
        var released = 0;
        foreach (var line in lines.Where(l => l.ExcludedReason is null))
        {
            var state = states.GetValueOrDefault(line.LinkId);
            if (state?.StockStatus == PublishedStockStatus.RejectedByChannel && state.StockRejectedHash == line.ListingHash)
            {
                continue;
            }

            var from = state?.StockPublished ?? line.ChannelQuantity ?? 0m;
            if (line.Target!.Value != from)
            {
                changes.Add((line, from, state));
            }
            else if (state?.StockStatus == PublishedStockStatus.Held)
            {
                // O alvo voltou ao publicado: nada a conferir, o retido sai sozinho.
                state.Published(from, now);
                released++;
            }
        }

        var send = new List<StockTargetLine>();
        var heldNow = 0;
        if (changes.Count > account.PublishBatchLimit)
        {
            // CA 16: a mesma causa mudaria mais anúncios que o lote da conta: o lote fica retido até alguém com marketplaces.approve conferir.
            foreach (var (line, from, state) in changes)
            {
                var dangerous = line.Target!.Value > from || line.Target.Value == 0m;
                if (!dangerous || state?.IsApproved == true)
                {
                    send.Add(line);
                    continue;
                }

                var row = state ?? AddState(line, now);
                if (row.StockStatus != PublishedStockStatus.Held)
                {
                    row.Hold(cause, now);
                    db.StockSendLogs.Add(StockSendLog.Of(account.Id, line.LinkId, now, StockSendOutcomes.Held, cause, from, line.Target));
                    heldNow++;
                }

                row.Recalculated(line.Target.Value, now);
            }
        }
        else
        {
            // Retido não aprovado não volta à fila pela conferência: só sai por aprovação (CA 17).
            send.AddRange(changes.Where(x => x.State is not { StockStatus: PublishedStockStatus.Held } || x.State.IsApproved).Select(x => x.Line));
        }

        // Janela da conferência (S-9): além dos que mudaram, relê no canal uma fatia dos demais, a partir do último vínculo relido, em rodízio.
        var cursor = await db.SyncCursors.FirstOrDefaultAsync(x => x.AccountId == account.Id && x.Kind == VerifyCursor, cancellationToken);
        var after = Guid.TryParseExact(cursor?.Cursor, "N", out var last) ? last : Guid.Empty;
        var changed = changes.Select(x => x.Line.LinkId).ToHashSet();
        var rest = lines.Where(l => !changed.Contains(l.LinkId) && states.GetValueOrDefault(l.LinkId)?.StockStatus != PublishedStockStatus.Held)
            .OrderBy(l => l.LinkId).ToList();
        var window = rest.Where(l => l.LinkId.CompareTo(after) > 0).Take(Options.SweepVerifyPerRun).ToList();
        if (window.Count < Options.SweepVerifyPerRun)
        {
            window.AddRange(rest.Where(l => l.LinkId.CompareTo(after) <= 0).Take(Options.SweepVerifyPerRun - window.Count));
        }

        if (cursor is null)
        {
            cursor = SyncCursor.Create(account.Id, VerifyCursor);
            db.SyncCursors.Add(cursor);
        }

        cursor.Advance(window.Count == 0 ? null : window[^1].LinkId.ToString("N"), now);
        await db.SaveChangesAsync(cancellationToken);
        if (heldNow > 0 || released > 0)
        {
            await support.HeldChangedAsync(account, cancellationToken);
        }

        foreach (var line in send.Concat(window).DistinctBy(l => l.LinkId))
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, StockSyncKinds.Publish, StockSyncKinds.KeyOf(line.LinkId), SyncRequestOrigin.System,
                new Dictionary<string, string> { [StockSyncKinds.CauseKey] = StockCauses.Sweep, [StockSyncKinds.VerifyKey] = "1" }), cancellationToken);
            if (!queued.IsSuccess)
            {
                // Fila cheia: o resto fica para a próxima conferência (nada se perde: o alvo é recalculado na hora).
                break;
            }
        }
    }

    private PublishedState AddState(StockTargetLine line, DateTimeOffset now)
    {
        var state = PublishedState.For(line.LinkId);
        state.SetStock(line.Target, PublishedStockStatus.Pending, null, now);
        db.PublishedStates.Add(state);
        return state;
    }

    private static Task<BemAqui.SharedKernel.Result<SyncEnqueueOutcome>> AgainAsync(ISyncQueue queue, Guid accountId, string cause, DateTimeOffset notBefore, CancellationToken cancellationToken) =>
        queue.EnqueueAsync(new SyncEnqueueRequest(accountId, StockSyncKinds.Sweep, StockSyncKinds.SweepKey, SyncRequestOrigin.System,
            new Dictionary<string, string> { [StockSyncKinds.CauseKey] = cause }, NotBefore: notBefore), cancellationToken);
}
