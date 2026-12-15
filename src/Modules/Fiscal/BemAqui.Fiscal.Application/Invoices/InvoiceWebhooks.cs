using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Fiscal.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application.Invoices;

/// <summary>
/// Tradutor dos eventos da nota para os avisos <c>invoice.*</c> (INT-02 CA 7, catálogo v1): id, tipo, data, total e o id do destinatário; nunca
/// <c>Taxes</c>, <c>CostTaxAmount</c> nem dado do destinatário. Roda na transação do consumidor (outbox + inbox).
/// <para>
/// Dono do aviso (INT-06a-2 CA 18, LGPD): a nota só vai à inscrição do aplicativo dono (<see cref="OutboundWebhookMessage.OwnerAppId"/>). Hoje a nota
/// não guarda o aplicativo de origem (a FIS-07 liga a nota ao aplicativo do fechamento), então <c>OwnerAppAsync</c> devolve null e o aviso
/// não é publicado a aplicativo nenhum (falha fechada), em vez de vazar nota de cliente de outro aplicativo ou nota própria do ERP.
/// </para>
/// </summary>
public sealed class InvoiceWebhooks(IOutboundWebhookPublisher publisher, IFiscalDb db, TimeProvider clock)
    : IIntegrationEventConsumer<InvoiceAuthorized>, IIntegrationEventConsumer<InvoiceCancelled>, IIntegrationEventConsumer<InvoiceRejected>
{
    public async Task HandleAsync(InvoiceAuthorized integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (await OwnerAppAsync(integrationEvent.InvoiceId, cancellationToken) is not { } owner)
        {
            return;
        }

        await Publish("invoice.authorized", integrationEvent.InvoiceId, owner, new Dictionary<string, object?>
        {
            ["id"] = integrationEvent.InvoiceId, ["type"] = Type(integrationEvent.Type), ["issued_on"] = integrationEvent.IssuedOn,
            ["total"] = integrationEvent.TotalAmount, ["party_id"] = integrationEvent.PartyId,
        }, cancellationToken);
    }

    public async Task HandleAsync(InvoiceCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (await OwnerAppAsync(integrationEvent.InvoiceId, cancellationToken) is not { } owner)
        {
            return;
        }

        await Publish("invoice.cancelled", integrationEvent.InvoiceId, owner, new Dictionary<string, object?>
        {
            ["id"] = integrationEvent.InvoiceId, ["type"] = Type(integrationEvent.Type), ["cancelled_on"] = integrationEvent.CancelledOn, ["total"] = integrationEvent.TotalAmount,
            ["party_id"] = await PartyAsync(integrationEvent.InvoiceId, cancellationToken),
        }, cancellationToken);
    }

    public async Task HandleAsync(InvoiceRejected integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (await OwnerAppAsync(integrationEvent.InvoiceId, cancellationToken) is not { } owner)
        {
            return;
        }

        await Publish("invoice.rejected", integrationEvent.InvoiceId, owner, new Dictionary<string, object?>
        {
            ["id"] = integrationEvent.InvoiceId, ["type"] = Type(integrationEvent.Type), ["party_id"] = await PartyAsync(integrationEvent.InvoiceId, cancellationToken),
        }, cancellationToken);
    }

    /// <summary>INT-04 CA 3: o destinatário da nota (aditivo, contrato 1); sem destinatário ainda, nulo.</summary>
    private Task<Guid?> PartyAsync(Guid invoiceId, CancellationToken cancellationToken) =>
        db.OutgoingInvoices.AsNoTracking().Where(i => i.Id == invoiceId).Select(i => i.PartyId).FirstOrDefaultAsync(cancellationToken);

    private static string Type(InvoiceType type) => type == InvoiceType.NFe ? "nfe" : "nfse";

    /// <summary>
    /// Aplicativo dono da nota, ou null quando não há (hoje sempre: a nota ainda não guarda o aplicativo de origem; FIS-07). Sem dono, o aviso não sai.
    /// </summary>
    private static Task<Guid?> OwnerAppAsync(Guid invoiceId, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

    private Task Publish(string type, Guid id, Guid ownerAppId, Dictionary<string, object?> data, CancellationToken cancellationToken) =>
        publisher.PublishAsync(new OutboundWebhookMessage(type, id, clock.GetUtcNow(), data, ownerAppId), cancellationToken);
}
