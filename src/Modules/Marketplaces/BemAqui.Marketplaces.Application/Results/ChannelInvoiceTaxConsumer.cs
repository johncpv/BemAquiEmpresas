using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Results;

/// <summary>
/// O imposto da nota do pedido do canal (MKT-00n CA 13): a nota da venda autorizada <b>em produção</b> (conferida pelo contrato do Fiscal; homologação não conta) copia
/// a soma dos tributos que o Fiscal publica (sem o DIFAL) no pedido, com a origem "nota do sistema" ou "nota enviada pelo lojista" (informada por fora); o chip
/// "Imposto estimado" some. Nota cancelada devolve o pedido à regra do imposto estimado. Só grava o imposto do próprio pedido; sem o módulo, nada é lido nem gravado.
/// O Fiscal não sabe que este consumidor existe (mão única).
/// </summary>
public sealed class ChannelInvoiceTaxConsumer(IMarketplacesDb db, IOutgoingInvoices invoices, ISaleLookup sales, TenantContextHolder tenant)
    : IIntegrationEventConsumer<InvoiceAuthorized>, IIntegrationEventConsumer<InvoiceCancelled>
{
    /// <summary>Situação da nota autorizada no contrato do Fiscal (revisão B3: só a autorizada conta).</summary>
    public const string AuthorizedStatus = "Authorized";

    private const string SalesOrderSource = "SalesOrder";

    public async Task HandleAsync(InvoiceAuthorized integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.SaleId is not { } saleId || tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        // Revisão A1: nota sem tributo (a informada por fora sem itens) não zera o imposto; o pedido segue no estimado ou em "Sem imposto: falta a nota".
        if (ChannelResultRules.InvoiceTax([.. integrationEvent.Taxes.Select(t => (t.Tax, t.Amount))]) is not { } amount)
        {
            return;
        }

        var order = await FindAsync(saleId, cancellationToken);
        if (order is null || await invoices.FindProductionAsync(integrationEvent.InvoiceId, cancellationToken) is not { } invoice
            || !string.Equals(invoice.Status, AuthorizedStatus, StringComparison.Ordinal))
        {
            return;
        }

        var source = invoice.IssuedOutside ? ChannelTaxSource.ExternalXml : ChannelTaxSource.Invoice;
        if (order.SetInvoiceTax(integrationEvent.InvoiceId, amount, source))
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task HandleAsync(InvoiceCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.SaleId is not { } saleId || tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        if (await FindAsync(saleId, cancellationToken) is { } order && order.ClearInvoiceTax(integrationEvent.InvoiceId))
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>O pedido do canal da venda: pelo id da venda guardado no espelho ou, quando o pedido virou venda depois, pelo pedido de venda de origem.</summary>
    private async Task<ChannelOrder?> FindAsync(Guid saleId, CancellationToken cancellationToken)
    {
        var order = await db.ChannelOrders.FirstOrDefaultAsync(o => o.SaleId == saleId, cancellationToken);
        if (order is not null)
        {
            return order;
        }

        var sale = await sales.FindAsync(saleId, cancellationToken);
        // Revisão B4: só a venda que nasceu de um pedido de venda leva ao pedido do canal.
        return sale is { SourceType: SalesOrderSource, SourceId: { } salesOrderId } ? await db.ChannelOrders.FirstOrDefaultAsync(o => o.SalesOrderId == salesOrderId, cancellationToken) : null;
    }
}
