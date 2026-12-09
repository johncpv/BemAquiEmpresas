using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Cancelamento vindo do canal (MKT-00k1 CA 3 a 10, fluxo 03 §9). Roda depois da reconsulta do pedido (o canal é a verdade; o aviso só dispara a releitura).
/// <list type="bullet">
/// <item><b>Antes da nota</b> (automático): o pedido de venda é cancelado pelo caminho próprio do Vendas (<see cref="IExternallyPaidOrders.CancelFromSourceAsync"/>),
/// que libera a reserva e, pago em diante, estorna a venda (a baixa de estoque volta; venda sem movimento não mexe no estoque); o título contra o canal é cancelado
/// sem baixa. Título já baixado não é estornado: o espelho ganha "Repasse a acertar" (CA 6).</item>
/// <item><b>Com nota autorizada</b>: nada muda sozinho; nasce a tarefa "Cancelar ou devolver a nota", de quem tem <c>fiscal.approve</c> (CA 7). Nota em processamento:
/// a reconsulta é reagendada (CA 9).</item>
/// </list>
/// Nunca cancela nota, emite nota de devolução, dá entrada em estoque, estorna baixa de título nem lança dinheiro (CA 21). Repetir não faz nada (CA 10).
/// </summary>
public sealed class ChannelOrderCancellation(
    IMarketplacesDb db,
    IExternallyPaidOrders salesOrders,
    ISalesOrderLookup salesLookup,
    ChannelOrderFeesService fees,
    IChannelHealth health,
    IEventPublisher events,
    ConnectorResolver connectors,
    ISyncQueue queue,
    TimeProvider clock)
{
    /// <summary>Nota em processamento na SEFAZ: a reconsulta volta depois deste tempo (CA 9).</summary>
    public static readonly TimeSpan ProcessingRecheck = TimeSpan.FromMinutes(15);

    public static string OriginText(ChannelCancelOrigin? origin) => origin switch
    {
        ChannelCancelOrigin.Buyer => "comprador",
        ChannelCancelOrigin.Seller => "vendedor",
        ChannelCancelOrigin.Channel => "canal",
        _ => "canal",
    };

    /// <summary>Motivo gravado no pedido de venda (CA 3): "Cancelado no canal ({origem})".</summary>
    public static string Reason(ChannelCancelOrigin? origin) => "Cancelado no canal (" + OriginText(origin) + ")";

    /// <summary>Texto da linha do tempo (CA 10): "Cancelado pelo comprador no canal" (ou o equivalente).</summary>
    public static string TimelineText(ChannelCancelOrigin? origin) => origin switch
    {
        ChannelCancelOrigin.Buyer => "Cancelado pelo comprador no canal",
        ChannelCancelOrigin.Seller => "Cancelado pelo vendedor no canal",
        ChannelCancelOrigin.Channel => "Cancelado pelo canal",
        _ => "Cancelado no canal",
    };

    /// <summary>Autor na linha do tempo (CA 3): "Integração {canal} (conta {apelido})".</summary>
    public static string ActorLabel(string channelName, string nickname) => "Integração " + channelName + " (conta " + nickname + ")";

    public async Task ApplyAsync(ChannelOrderAccount account, string externalId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        var order = await db.ChannelOrders.Include(o => o.Pendings).Include(o => o.Members)
            .FirstOrDefaultAsync(o => o.AccountId == account.Id && o.ExternalId == externalId, cancellationToken);
        if (order is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var shownCancelled = order.Status is ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned;

        // CA 12: o canal já mostra o cancelamento; o alerta "Cancelar no canal" fecha (com ou sem o "Já fiz").
        if (shownCancelled && order.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.CancelInChannel && p.ResolvedAt is null))
        {
            order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.CancelInChannel, now);
            await db.SaveChangesAsync(cancellationToken);
        }

        if (order.SalesOrderId is not { } salesOrderId || order.Status != ChannelOrderStatus.Cancelled)
        {
            return;
        }

        var sales = await salesLookup.FindAsync(salesOrderId, cancellationToken);
        if (sales is null)
        {
            return;
        }

        if (sales.Status == SalesOrderStatus.Cancelled)
        {
            // Repetição (CA 10): nada muda no pedido de venda; só confere que as pendências e o título acompanharam.
            await SettleAsync(order, now, cancellationToken);
            await fees.CancelReceivableAsync(order, cancellationToken);
            return;
        }

        var nickname = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == account.Id).Select(a => a.Nickname).FirstAsync(cancellationToken);
        var cancelled = await salesOrders.CancelFromSourceAsync(salesOrderId,
            new ExternallyPaidCancel(account.Channel, account.Id, Reason(order.CancelOrigin), TimelineText(order.CancelOrigin),
                ActorLabel(connectors.NameOf(account.Channel), nickname)),
            cancellationToken);
        if (!cancelled.IsSuccess)
        {
            if (cancelled.Error!.Type == ErrorType.NotFound)
            {
                return;
            }

            if (cancelled.Error.Type == ErrorType.Validation)
            {
                await health.RecordAsync(account.Id, HealthKinds.OrderCancelledInChannel, order.ExternalId, HealthSeverity.Critical,
                    "Pedido " + order.ExternalId + " cancelado no canal: o pedido de venda não pôde ser cancelado (" + cancelled.Error.Message + ").", cancellationToken);
                return;
            }

            // Corrida perdida duas vezes ou falha passageira: a fila tenta de novo e a próxima reconsulta reavalia (CA 10).
            throw new ChannelOrderImportException("cancel");
        }

        var result = cancelled.Value;
        if (result.Outcome == ExternallyPaidCancelOutcome.Cancelled)
        {
            await SettleAsync(order, now, cancellationToken);
            await fees.CancelReceivableAsync(order, cancellationToken);
            await health.ResolveAsync(account.Id, HealthKinds.OrderCancelledInChannel, order.ExternalId, cancellationToken);
            return;
        }

        if (result.InvoiceProcessing)
        {
            // CA 9: a nota está na SEFAZ; a releitura volta depois e decide de novo com a resposta.
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Fetch, order.FetchKey(), SyncRequestOrigin.System, NotBefore: now + ProcessingRecheck),
                cancellationToken);
            return;
        }

        // CA 7: com nota autorizada, nada muda sozinho. A tarefa concluída por uma pessoa não volta (ela já decidiu o que fazer com a nota).
        if (order.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.CancelOrReturnInvoice && (p.ResolvedAt is null || p.ResolvedBy is not null)))
        {
            return;
        }

        if (order.OpenPending(ChannelOrderPendingKinds.CancelOrReturnInvoice,
                TimelineText(order.CancelOrigin) + " com a nota autorizada. Cancele a nota ou emita a nota de devolução no Fiscal.", null, now) is not null)
        {
            events.Publish(new ChannelOrderNeedsAction(order.Id, order.SalesOrderId, ChannelOrderPendingKinds.CancelOrReturnInvoice));
            await db.SaveChangesAsync(cancellationToken);
            await health.RecordAsync(account.Id, HealthKinds.OrderCancelledInChannel, order.ExternalId, HealthSeverity.Critical,
                "Pedido " + order.ExternalId + " cancelado no canal com nota: há uma nota a cancelar ou devolver.", cancellationToken);
        }
    }

    /// <summary>O pedido de venda está cancelado: as pendências que dependiam dele fecham (pelo sistema).</summary>
    private async Task SettleAsync(ChannelOrder order, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (order.Pendings.Any(p => p.ResolvedAt is null && ChannelOrderPendingKinds.ClosedBySalesCancel.Contains(p.Kind)))
        {
            order.ResolvePendings(kind => !ChannelOrderPendingKinds.ClosedBySalesCancel.Contains(kind), now);
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

/// <summary>
/// MKT-00k1 CA 12 e a limitação da MKT-00j1 (revisão M2): o pedido de venda de um pedido do canal foi cancelado. As pendências que dependiam dele fecham na hora; se
/// o canal ainda não mostra o cancelamento, abre o alerta "Cancelar no {canal} (abre em outra aba)" com "Já fiz" (o ERP não cancela venda no canal).
/// </summary>
public sealed class ChannelOrderCancelledConsumer(IMarketplacesDb db, IEventPublisher events, TenantContextHolder tenant, TimeProvider clock)
    : IIntegrationEventConsumer<OrderCancelled>
{
    public async Task HandleAsync(OrderCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.Origin != SalesOrderOrigin.Marketplace || tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var order = await db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.SalesOrderId == integrationEvent.OrderId, cancellationToken);
        if (order is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        order.ResolvePendings(kind => !ChannelOrderPendingKinds.ClosedBySalesCancel.Contains(kind), now);
        if (order.Status is not (ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)
            && order.OpenPending(ChannelOrderPendingKinds.CancelInChannel,
                "O pedido de venda foi cancelado no sistema e o canal ainda mostra o pedido ativo: cancele no painel do canal.", null, now) is not null)
        {
            events.Publish(new ChannelOrderNeedsAction(order.Id, order.SalesOrderId, ChannelOrderPendingKinds.CancelInChannel));
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// MKT-00k1 CA 9: a nota do pedido foi cancelada por uma pessoa no Fiscal. A tarefa "Cancelar ou devolver a nota" fecha e o pedido é relido: a reconsulta reaplica o
/// cancelamento (CA 4) com o pedido de venda já sem nota ativa.
/// </summary>
public sealed class ChannelOrderInvoiceCancelledConsumer(IMarketplacesDb db, ISaleLookup sales, ISyncQueue queue, TenantContextHolder tenant, TimeProvider clock)
    : IIntegrationEventConsumer<InvoiceCancelled>
{
    private const string SalesOrderSource = "SalesOrder";

    public async Task HandleAsync(InvoiceCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.SaleId is not { } saleId || tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var order = await db.ChannelOrders.Include(o => o.Pendings).Include(o => o.Members).FirstOrDefaultAsync(o => o.SaleId == saleId, cancellationToken);
        if (order is null && await sales.FindAsync(saleId, cancellationToken) is { SourceType: SalesOrderSource, SourceId: { } salesOrderId })
        {
            order = await db.ChannelOrders.Include(o => o.Pendings).Include(o => o.Members).FirstOrDefaultAsync(o => o.SalesOrderId == salesOrderId, cancellationToken);
        }

        if (order is null || !order.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.CancelOrReturnInvoice && p.ResolvedAt is null))
        {
            return;
        }

        order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.CancelOrReturnInvoice, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        await queue.EnqueueAsync(new SyncEnqueueRequest(order.AccountId, OrderSyncKinds.Fetch, order.FetchKey(), SyncRequestOrigin.System), cancellationToken);
    }
}
