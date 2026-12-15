using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Tarifas do pedido e título contra o canal (MKT-00l, fluxo 03 §14). Recebe o que o executor <c>orders.fees</c> leu no canal e:
/// <list type="number">
/// <item>saneia (os valores do canal não são confiáveis; o bruto vem do pedido de venda, pelo contrato do Vendas) e regrava as tarifas <c>Expected</c> (CA 3 a 5 e 7);</item>
/// <item>canal fora do ar, sem as tarifas ou valores recusados: "Tarifas a confirmar", tarifa zero, a varredura tenta de novo (CA 6 e 7);</item>
/// <item>pedido pago no canal e já pedido de venda pago, com o módulo <c>finance</c> liberado: grava o título pelo <see cref="IChannelReceivables"/> (CA 8 a 12);</item>
/// <item>pedido cancelado ou devolvido no canal: cancela o título sem baixa; com baixa, abre a pendência que o repasse resolve (CA 13).</item>
/// </list>
/// Nada aqui lança despesa: as tarifas viram despesa na confirmação do repasse (MKT-00m2). Mão única: Marketplaces → Finance.Contracts.
/// </summary>
public sealed class ChannelOrderFeesService(
    IMarketplacesDb db,
    ISalesOrderLookup salesOrders,
    IChannelBuyers parties,
    IChannelReceivables receivables,
    IChannelHealth health,
    ConnectorResolver connectors,
    TenantContextHolder tenant,
    TimeProvider clock)
{
    public const string FinanceModule = "finance";

    /// <summary>O pedido da conta com as tarifas e as pendências (rastreado), ou nulo.</summary>
    public Task<ChannelOrder?> LoadAsync(Guid accountId, string externalId, CancellationToken cancellationToken) =>
        db.ChannelOrders.Include(o => o.Fees).Include(o => o.Pendings).Include(o => o.Members).AsSplitQuery()
            .FirstOrDefaultAsync(o => o.AccountId == accountId && o.ExternalId == externalId, cancellationToken);

    /// <summary>O canal informou as tarifas: saneia, regrava as esperadas e grava (ou cancela) o título.</summary>
    public async Task ApplyAsync(ChannelOrder order, ChannelFeesData data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(data);
        var account = await AccountAsync(order.AccountId, cancellationToken);
        var sales = order.SalesOrderId is { } id ? await salesOrders.FindAsync(id, cancellationToken) : null;
        var raw = new ChannelFeesRaw(data.Currency, data.OrderTotal,
            data.Fees?.Select(f => f is null ? null! : new ChannelFeeRaw(f.Kind, f.Amount, f.Direction, f.Source, f.ExternalRef)).ToList(), data.ExpectedPayoutDate,
            data.ExpectedDeliveryDate);
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(raw, sales?.Total);
        if (rejection is not null)
        {
            // CA 7: o motivo vai para a Saúde; o título nasce (ou fica) com tarifa zero e o pedido ganha "Tarifas a confirmar".
            await health.RecordAsync(order.AccountId, HealthKinds.OrderFeesRejected, order.ExternalId, HealthSeverity.Warning,
                ChannelFeeMessages.Rejected(order.ExternalId, rejection.Message), cancellationToken);
            await UnavailableAsync(order, account, sales, cancellationToken);
            return;
        }

        var now = clock.GetUtcNow();
        var (payout, payoutToConfirm) = ChannelPayoutDate.Choose(snapshot!.ExpectedPayoutDate, snapshot.ExpectedDeliveryDate, account?.PayoutDaysAfterDelivery, PaidOn(order));
        await StepAsync(() =>
        {
            foreach (var removed in order.ReplaceExpectedFees(snapshot, sales?.Total, payout, payoutToConfirm, now))
            {
                db.ChannelOrderFees.Remove(removed);
            }
        }, cancellationToken);
        await health.ResolveAsync(order.AccountId, HealthKinds.OrderFeesRejected, order.ExternalId, cancellationToken);
        if (snapshot.UnknownKinds.Count > 0)
        {
            await health.RecordAsync(order.AccountId, HealthKinds.OrderFeesUnknownKind, order.ExternalId, HealthSeverity.Warning,
                ChannelFeeMessages.UnknownKinds(order.ExternalId, snapshot.UnknownKinds), cancellationToken);
        }

        await PostReceivableAsync(order, account, sales, snapshot.Total, cancellationToken);
    }

    /// <summary>
    /// Canal fora do ar, sem as tarifas, ou valores recusados (CA 6 e 7): "Tarifas a confirmar". O que já estava informado fica; sem nada, a tarifa é zero e o título
    /// nasce com ela. A varredura periódica pede as tarifas de novo e, ao conseguir, regrava.
    /// </summary>
    public async Task UnavailableAsync(ChannelOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        var account = await AccountAsync(order.AccountId, cancellationToken);
        var sales = order.SalesOrderId is { } id ? await salesOrders.FindAsync(id, cancellationToken) : null;
        await UnavailableAsync(order, account, sales, cancellationToken);
    }

    private async Task UnavailableAsync(ChannelOrder order, ChannelFeeAccountParams? account, SalesOrderSummary? sales, CancellationToken cancellationToken)
    {
        var (payout, payoutToConfirm) = ChannelPayoutDate.Choose(null, null, account?.PayoutDaysAfterDelivery, PaidOn(order));
        await StepAsync(() => order.MarkFeesToConfirm(sales?.Total, payout, payoutToConfirm, clock.GetUtcNow()), cancellationToken);
        await PostReceivableAsync(order, account, sales, order.FeesExpected ?? 0m, cancellationToken);
    }

    /// <summary>
    /// Grava o título contra o canal (CA 8 a 12) ou o cancela (CA 13). Só para pedido que virou venda: pago no canal e pedido de venda pago; aberto (aguardando
    /// pagamento) guarda as tarifas e não gera título (CA 10). Sem o módulo <c>finance</c>, nenhum título nasce e as tarifas continuam guardadas (CA 21).
    /// </summary>
    private async Task PostReceivableAsync(ChannelOrder order, ChannelFeeAccountParams? account, SalesOrderSummary? sales, decimal fee, CancellationToken cancellationToken)
    {
        if (account is null || sales is null || tenant.Resolved?.IsReleased(FinanceModule) != true)
        {
            return;
        }

        // MKT-00k1 (revisão A2): o título só é cancelado depois que o pedido de venda o for (venda estornada). Cancelado ou devolvido no canal com o pedido de
        // venda ainda de pé (nota autorizada, enviado, devolvido), o título fica como está até a pessoa decidir.
        if (sales.Status == SalesOrderStatus.Cancelled)
        {
            await CancelReceivableAsync(order, cancellationToken);
            return;
        }

        if (order.Status is ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)
        {
            return;
        }

        if (!order.IsPaid || !IsPaid(sales.Status))
        {
            return;
        }

        var party = await parties.EnsureChannelAsync(order.Channel, connectors.NameOf(order.Channel), cancellationToken);
        if (!party.IsSuccess)
        {
            await health.RecordAsync(order.AccountId, HealthKinds.OrderReceivableFailed, order.ExternalId, HealthSeverity.Critical,
                ChannelFeeMessages.ReceivableFailed(order.ExternalId, "o terceiro do canal não pôde ser gravado"), cancellationToken);
            return;
        }

        var paidOn = PaidOn(order);
        var due = order.ExpectedPayoutDate ?? paidOn;
        var post = new ChannelReceivablePost(sales.Id, party.Value, "Pedido do canal " + connectors.NameOf(order.Channel) + " " + order.ExternalId, sales.Total, fee, paidOn,
            due, account.CostCenterId);
        var written = await receivables.PostAsync(post, cancellationToken);
        if (!written.IsSuccess)
        {
            if (written.Error!.Type == ErrorType.Validation)
            {
                await health.RecordAsync(order.AccountId, HealthKinds.OrderReceivableFailed, order.ExternalId, HealthSeverity.Critical,
                    ChannelFeeMessages.ReceivableFailed(order.ExternalId, written.Error.Message), cancellationToken);
                return;
            }

            throw new ChannelOrderImportException("receivable");
        }

        var write = written.Value;
        await health.ResolveAsync(order.AccountId, HealthKinds.OrderReceivableFailed, order.ExternalId, cancellationToken);
        await StepAsync(() =>
        {
            order.SetReceivable(write.ReceivableId);
            var at = clock.GetUtcNow();
            if (write.Outcome == ChannelReceivableOutcome.AlreadySettled && write.ExpectedFee != fee)
            {
                // CA 12: com baixa, o título não muda; a diferença fica visível no pedido.
                order.OpenPending(ChannelOrderPendingKinds.FeesChangedAfterSettlement, ChannelFeeMessages.ChangedAfterSettlement(write.ExpectedFee, fee), fee - write.ExpectedFee, at);
            }
            else if (write.Outcome != ChannelReceivableOutcome.AlreadySettled)
            {
                order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.FeesChangedAfterSettlement, at);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Pedido cancelado (CA 13, usado também pela MKT-00k1): cancela o título se não há baixa; com baixa, o título fica como está e o pedido ganha a pendência que o
    /// repasse resolve com a linha de estorno (MKT-00m1).
    /// </summary>
    public async Task CancelReceivableAsync(ChannelOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        // Revisão M1: não depende do ReceivableId do espelho (o título pode ter sido gravado e a marca no espelho, perdida); o Financeiro acha pelo pedido de venda.
        if (order.SalesOrderId is not { } salesOrderId || tenant.Resolved?.IsReleased(FinanceModule) != true)
        {
            return;
        }

        // Revisão M1 (00k1): no caminho repetido, o título já cancelado não é pedido de novo.
        if (await receivables.FindAsync(salesOrderId, cancellationToken) is not { } current || current.Status == ReceivableStatus.Cancelled)
        {
            return;
        }

        var cancelled = await receivables.CancelAsync(salesOrderId, cancellationToken);
        if (!cancelled.IsSuccess)
        {
            if (cancelled.Error!.Type == ErrorType.NotFound)
            {
                return;
            }

            throw new ChannelOrderImportException("receivable_cancel");
        }

        var write = cancelled.Value;
        if (order.ReceivableId != write.ReceivableId || write.Outcome == ChannelReceivableOutcome.AlreadySettled)
        {
            await StepAsync(() =>
            {
                order.SetReceivable(write.ReceivableId);
                if (write.Outcome == ChannelReceivableOutcome.AlreadySettled)
                {
                    order.OpenPendingUnlessDecided(ChannelOrderPendingKinds.CancelledAfterSettlement, "Pedido cancelado com o título já baixado: o repasse traz a linha de estorno.", write.Net,
                        clock.GetUtcNow());
                }
            }, cancellationToken);
        }
    }

    /// <summary>Data do pagamento no dia de negócio (America/Sao_Paulo); sem ela, a data de hoje.</summary>
    private DateOnly PaidOn(ChannelOrder order) =>
        order.PaidAt is { } paid ? DateOnly.FromDateTime(BusinessTime.ToBusiness(paid).DateTime) : BusinessTime.Today(clock);

    private static bool IsPaid(SalesOrderStatus status) =>
        status is not (SalesOrderStatus.Draft or SalesOrderStatus.Open or SalesOrderStatus.AwaitingPayment or SalesOrderStatus.Cancelled);

    private Task<ChannelFeeAccountParams?> AccountAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.ChannelAccounts.AsNoTracking().Where(a => a.Id == accountId)
            .Select(a => new ChannelFeeAccountParams(a.PayoutDaysAfterDelivery, a.CostCenterId)).FirstOrDefaultAsync(cancellationToken);

    private async Task StepAsync(Action change, CancellationToken cancellationToken)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        try
        {
            change();
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    private sealed record ChannelFeeAccountParams(int? PayoutDaysAfterDelivery, Guid? CostCenterId);
}
