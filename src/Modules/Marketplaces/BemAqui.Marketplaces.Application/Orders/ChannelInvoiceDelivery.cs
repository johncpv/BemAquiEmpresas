using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// MKT-00p: o intermediador (NT 2020.006) do pedido de venda que veio de um canal, para o Fiscal (contrato dele, mão única): o CNPJ que o lojista informou na conta e
/// o apelido da conta no canal como identificação do vendedor. E o que segura a nota do lado do canal: linha com produto genérico (revisão M5 da MKT-00j2).
/// Sem o módulo, nada responde (o Fiscal segura a nota de marketplace sem intermediador).
/// </summary>
public sealed class ChannelSaleIntermediaries(IMarketplacesDb db, TenantContextHolder tenant) : ISaleIntermediaries
{
    private bool Released => tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) == true;

    public async Task<SaleIntermediary?> ForSalesOrderAsync(Guid salesOrderId, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return null;
        }

        // Revisão B7 da MKT-00j1: com dois espelhos do mesmo pedido de venda, vale o da conta conectada, depois o mais recente.
        var mirror = await ChannelMirrors.Current(db, db.ChannelOrders.AsNoTracking().Where(o => o.SalesOrderId == salesOrderId)).FirstOrDefaultAsync(cancellationToken);
        var account = mirror is null ? null : await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == mirror.AccountId, cancellationToken);
        return account?.IntermediaryCnpj is { } cnpj ? new SaleIntermediary(cnpj, SellerIdOf(account)) : null;
    }

    /// <summary>
    /// O que o canal segura (revisão): pedido cancelado ou devolvido no canal (no espelho vigente) e linha com produto genérico (em qualquer espelho do pedido).
    /// Conferido de novo a cada emissão: o cancelamento entre a prévia e a confirmação segura a nota.
    /// </summary>
    public async Task<string?> InvoiceRefusalAsync(Guid salesOrderId, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return null;
        }

        var current = await ChannelMirrors.Current(db, db.ChannelOrders.AsNoTracking().Include(o => o.Pendings).Where(o => o.SalesOrderId == salesOrderId))
            .FirstOrDefaultAsync(cancellationToken);
        if (current?.CancelledInChannel == true)
        {
            return ChannelInvoiceService.CancelledRefusal;
        }

        // MKT-00p3: o lojista já enviou o XML da nota emitida por fora; o sistema não emite outra para o mesmo pedido.
        if (await db.ChannelOrders.AsNoTracking().AnyAsync(o => o.SalesOrderId == salesOrderId && o.ExternalInvoiceAt != null, cancellationToken))
        {
            return ChannelInvoiceService.ExternalInvoiceRefusal;
        }

        return await db.ChannelOrders.AsNoTracking().AnyAsync(o => o.SalesOrderId == salesOrderId
            && (o.Lines.Any(l => l.IsGeneric) || o.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.GenericLine && p.ResolvedAt == null)), cancellationToken)
            ? ChannelInvoiceService.GenericLineRefusal
            : null;
    }

    /// <summary>A identificação do vendedor no canal (<c>idCadIntTran</c>): o apelido da conta, de 2 a 60 caracteres; curto demais, o id do vendedor.</summary>
    public static string SellerIdOf(ChannelAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var nickname = account.Nickname?.Trim() ?? string.Empty;
        var value = nickname.Length >= 2 ? nickname : account.SellerId;
        return value.Length <= 60 ? value : value[..60];
    }
}

/// <summary>
/// MKT-00p CA 13 e 16: a nota do pedido de venda chegou (o Vendas publica <see cref="OrderInvoiced"/> só com a nota de produção autorizada) ou foi cancelada. O
/// espelho guarda o id e a chave lidos <b>na fonte</b> (o contrato do Fiscal; nada vem do evento nem do canal) e a entrega entra na fila. A nota informada por fora,
/// o canal que não recebe a nota e o pedido do centro do canal ficam "não precisa". A cancelada depois de entregue abre o alerta para a pessoa conferir no canal.
/// </summary>
public sealed class ChannelInvoiceConsumer(IMarketplacesDb db, IOutgoingInvoices invoices, ISaleLookup sales, ConnectorResolver connectors, ISyncQueue queue,
    TenantContextHolder tenant, TimeProvider clock, IChannelHealth health) : IIntegrationEventConsumer<OrderInvoiced>, IIntegrationEventConsumer<InvoiceCancelled>
{
    public const string Authorized = "Authorized";
    public const string Production = "Production";

    public const string DuplicateInvoiceText = "o pedido já tem o XML da nota emitida por fora e o sistema também autorizou uma nota: cancele a nota do sistema no Fiscal.";

    private bool Released => tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) == true;

    public async Task HandleAsync(OrderInvoiced integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!Released || integrationEvent.Origin != SalesOrderOrigin.Marketplace)
        {
            return;
        }

        var order = await ChannelMirrors.Current(db, db.ChannelOrders.Include(o => o.Pendings).Where(o => o.SalesOrderId == integrationEvent.OrderId))
            .FirstOrDefaultAsync(cancellationToken);
        var invoice = order is null ? null : await invoices.ForSalesOrderAsync(integrationEvent.OrderId, cancellationToken);
        if (order is null || invoice is null || invoice.Status != Authorized || invoice.Environment != Production || invoice.AccessKey is null)
        {
            return; // CA 15: só a nota autorizada de produção do próprio pedido; homologação nunca sai do ERP.
        }

        var deliver = !invoice.IssuedOutside && order.Fulfillment == ChannelOrderFulfillment.Seller && connectors.IsChannelReleased(order.Channel)
            && connectors.ReceivesInvoice(order.Channel);
        // Revisão B4: o XML de fora chegou antes e a nota do sistema saiu mesmo assim (corrida entre o envio e a emissão): o pedido fica com duas notas
        // autorizadas. A do sistema não entra por cima; abre a pendência e o alerta para cancelá-la no Fiscal.
        if (order.HasExternalInvoice && !string.Equals(order.InvoiceAccessKey, invoice.AccessKey, StringComparison.Ordinal))
        {
            order.OpenPending(ChannelOrderPendingKinds.DuplicateInvoice, DuplicateInvoiceText, null, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            await health.RecordAsync(order.AccountId, HealthKinds.OrderDuplicateInvoice, order.ExternalId, HealthSeverity.Critical,
                $"Pedido {order.ExternalId}: {DuplicateInvoiceText}", cancellationToken);
            return;
        }

        var enqueue = order.RecordInvoice(invoice.Id, invoice.AccessKey, deliver);
        await db.SaveChangesAsync(cancellationToken);
        if (enqueue)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(order.AccountId, OrderSyncKinds.Invoice, order.ExternalId, SyncRequestOrigin.System), cancellationToken);
        }
    }

    public async Task HandleAsync(InvoiceCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!Released || integrationEvent.SaleId is not { } saleId)
        {
            return;
        }

        var order = await ChannelMirrors.Current(db, db.ChannelOrders.Include(o => o.Pendings).Where(o => o.SaleId == saleId)).FirstOrDefaultAsync(cancellationToken);
        if (order is null && await sales.FindAsync(saleId, cancellationToken) is { SourceType: "SalesOrder", SourceId: { } salesOrderId })
        {
            order = await ChannelMirrors.Current(db, db.ChannelOrders.Include(o => o.Pendings).Where(o => o.SalesOrderId == salesOrderId)).FirstOrDefaultAsync(cancellationToken);
        }

        if (order is null || order.InvoiceId != integrationEvent.InvoiceId)
        {
            return;
        }

        // MKT-00k1: o pedido já cancelado ou devolvido no canal não pede conferência lá (a nota cancelada é o fim esperado da tarefa da nota).
        if (order.CancelInvoice(integrationEvent.InvoiceId) && order.Status is not (ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned))
        {
            order.OpenPending(ChannelOrderPendingKinds.InvoiceCancelled, $"A nota foi cancelada: confira o pedido no {connectors.NameOf(order.Channel)} (abre em outra aba).", null,
                clock.GetUtcNow());
        }

        order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.InvoiceNotSent, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        // MKT-01f (revisão de segurança B5): a nota cancelada não espera mais a aceitação do canal.
        await health.ResolveAsync(order.AccountId, HealthKinds.OrderInvoiceNotAccepted, order.ExternalId, cancellationToken);
    }
}

/// <summary>
/// O espelho vigente de um pedido de venda (revisão B7 da MKT-00j1 e revisão da MKT-00p): com dois espelhos do mesmo pedido, vale o da conta conectada e, depois,
/// o lido por último.
/// </summary>
internal static class ChannelMirrors
{
    public static IOrderedQueryable<ChannelOrder> Current(IMarketplacesDb db, IQueryable<ChannelOrder> mirrors) =>
        mirrors.OrderByDescending(o => db.ChannelAccounts.Any(a => a.Id == o.AccountId && a.Status == ChannelAccountStatus.Connected))
            .ThenByDescending(o => o.LastFetchedAt).ThenByDescending(o => o.Id);
}
