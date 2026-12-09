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
        var account = await db.ChannelOrders.AsNoTracking().Where(o => o.SalesOrderId == salesOrderId)
            .Join(db.ChannelAccounts.AsNoTracking(), o => o.AccountId, a => a.Id, (o, a) => new { Account = a, o.LastFetchedAt })
            .OrderByDescending(x => x.Account.Status == ChannelAccountStatus.Connected).ThenByDescending(x => x.LastFetchedAt)
            .Select(x => x.Account).FirstOrDefaultAsync(cancellationToken);
        return account?.IntermediaryCnpj is { } cnpj ? new SaleIntermediary(cnpj, SellerIdOf(account)) : null;
    }

    public async Task<string?> InvoiceRefusalAsync(Guid salesOrderId, CancellationToken cancellationToken = default) =>
        Released && await db.ChannelOrders.AsNoTracking().AnyAsync(o => o.SalesOrderId == salesOrderId
            && (o.Lines.Any(l => l.IsGeneric) || o.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.GenericLine && p.ResolvedAt == null)), cancellationToken)
            ? ChannelInvoiceService.GenericLineRefusal
            : null;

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
    TenantContextHolder tenant, TimeProvider clock) : IIntegrationEventConsumer<OrderInvoiced>, IIntegrationEventConsumer<InvoiceCancelled>
{
    public const string Authorized = "Authorized";
    public const string Production = "Production";

    private bool Released => tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) == true;

    public async Task HandleAsync(OrderInvoiced integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!Released || integrationEvent.Origin != SalesOrderOrigin.Marketplace)
        {
            return;
        }

        var order = await db.ChannelOrders.FirstOrDefaultAsync(o => o.SalesOrderId == integrationEvent.OrderId, cancellationToken);
        var invoice = order is null ? null : await invoices.ForSalesOrderAsync(integrationEvent.OrderId, cancellationToken);
        if (order is null || invoice is null || invoice.Status != Authorized || invoice.Environment != Production || invoice.AccessKey is null)
        {
            return; // CA 15: só a nota autorizada de produção do próprio pedido; homologação nunca sai do ERP.
        }

        var deliver = !invoice.IssuedOutside && order.Fulfillment == ChannelOrderFulfillment.Seller && connectors.IsChannelReleased(order.Channel)
            && connectors.ReceivesInvoice(order.Channel);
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

        var order = await db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.SaleId == saleId, cancellationToken);
        if (order is null && await sales.FindAsync(saleId, cancellationToken) is { SourceType: "SalesOrder", SourceId: { } salesOrderId })
        {
            order = await db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.SalesOrderId == salesOrderId, cancellationToken);
        }

        if (order is null || order.InvoiceId != integrationEvent.InvoiceId)
        {
            return;
        }

        if (order.CancelInvoice(integrationEvent.InvoiceId))
        {
            order.OpenPending(ChannelOrderPendingKinds.InvoiceCancelled, $"A nota foi cancelada: confira o pedido no {connectors.NameOf(order.Channel)} (abre em outra aba).", null,
                clock.GetUtcNow());
        }

        order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.InvoiceNotSent, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Executor do <c>orders.invoice</c> (MKT-00p CA 13 a 15): entrega ao canal o XML da nota do pedido. Confere de novo, na hora: o pedido é da conta, a entrega está
/// pendente e a nota é a autorizada de produção do pedido, lida pelo contrato do Fiscal com o hash conferido. O XML só existe em memória: não vai no
/// <c>payload</c>, em log, em <c>health_events</c> nem em mensagem. Credencial, limite e falha passageira ficam com a fila (tenta de novo); recusa do canal e
/// tentativas esgotadas abrem a pendência "Nota não entregue ao canal".
/// </summary>
public sealed class SendInvoiceExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    public string Kind => OrderSyncKinds.Invoice;

    public SyncPriority Priority => SyncPriority.ChannelOrder;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var order = ChannelValues.IsExternalId(context.Key) ? await LoadAsync(context.Call.Account.AccountId, context.Key, cancellationToken) : null;
        if (order is null || order.InvoiceSendStatus != ChannelInvoiceSendStatus.Pending || order.InvoiceId is not { } invoiceId || order.SalesOrderId is not { } salesOrderId)
        {
            return SyncExecution.NoCall;
        }

        if (!context.Connector.Capabilities.HasFlag(ConnectorCapabilities.InvoiceUpload))
        {
            order.MarkInvoiceNotRequired();
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        var xml = await services.GetRequiredService<ISalesOrderInvoicing>().AuthorizedXmlAsync(salesOrderId, invoiceId, cancellationToken);
        if (xml is null || !string.Equals(xml.AccessKey, order.InvoiceAccessKey, StringComparison.Ordinal))
        {
            await FailAsync(order, "A nota não está autorizada em produção para este pedido, ou o arquivo dela não confere.", cancellationToken);
            return SyncExecution.NoCall;
        }

        var result = await context.Connector.SendInvoiceAsync(context.Call, order.ExternalId, xml.Content, xml.AccessKey, cancellationToken);
        if (result is not null && result.IsSuccess && result.Value is not null)
        {
            await DeliveredAsync(order, result.Value.Accepted, cancellationToken);
            return SyncExecution.Ok;
        }

        var error = result?.Error ?? ConnectorError.Transient();
        switch (error)
        {
            case ConnectorError.ConflictError { Code: ChannelInvoiceCodes.AlreadySent }:
                await DeliveredAsync(order, true, cancellationToken);
                return SyncExecution.Ok;
            case ConnectorError.UnauthorizedError or ConnectorError.AppUnauthorizedError or ConnectorError.RateLimitedError or ConnectorError.TransientError:
                return SyncExecution.Fail(error);
            case ConnectorError.RejectedError rejected:
                await FailAsync(order, rejected.SafeMessage, cancellationToken);
                return SyncExecution.Ok;
            default:
                await FailAsync(order, "O canal não aceitou a nota.", cancellationToken);
                return SyncExecution.Ok;
        }
    }

    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (await LoadAsync(accountId, key, cancellationToken) is { InvoiceSendStatus: ChannelInvoiceSendStatus.Pending } order)
        {
            await FailAsync(order, "O canal ficou fora do ar até esgotar as tentativas. Reenvie a nota.", cancellationToken);
        }
    }

    private Task<ChannelOrder?> LoadAsync(Guid accountId, string key, CancellationToken ct) =>
        db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.AccountId == accountId && o.ExternalId == key, ct);

    private async Task DeliveredAsync(ChannelOrder order, bool accepted, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        order.MarkInvoiceDelivered(accepted, now);
        order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.InvoiceNotSent, now);
        await db.SaveChangesAsync(ct);
    }

    private async Task FailAsync(ChannelOrder order, string message, CancellationToken ct)
    {
        order.MarkInvoiceFailed(message);
        order.OpenPending(ChannelOrderPendingKinds.InvoiceNotSent, order.InvoiceSendError, null, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }
}
