using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// MKT-00k1 (A-5): o cancelamento vindo da fonte do pedido pago fora (<see cref="IExternallyPaidOrders.CancelFromSourceAsync"/>). Caminho de sistema, sem rota
/// HTTP e sem passar pela rota de cancelamento de pessoa (que continua recusando o pedido de canal com 409 <see cref="ExternalCancelCode"/>).
/// </summary>
public sealed partial class SalesOrderService
{
    /// <summary>Ação gravada na linha do tempo do cancelamento vindo da fonte.</summary>
    public const string SourceCancelAction = "cancel_source";

    /// <summary>Até onde a fonte cancela sem nota ativa: do rascunho à entrega (a fronteira é a nota, não o envio).</summary>
    public static bool SourceCancellable(SalesOrderStatus status) => status is SalesOrderStatus.Draft or SalesOrderStatus.Open or SalesOrderStatus.AwaitingPayment
        or SalesOrderStatus.Paid or SalesOrderStatus.Picked or SalesOrderStatus.Shipped or SalesOrderStatus.Delivered;

    /// <summary>Nota que segura o cancelamento automático: autorizada, em processamento ou em contingência.</summary>
    public static bool InvoiceHolds(string? status) => status is "Authorized" or "Processing" or "ContingencyPending";

    public async Task<Result<ExternallyPaidCancelResult>> CancelFromSourceAsync(Guid orderId, ExternallyPaidCancel input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reason = Plain(input.Reason, 200);
        if (reason is null || reason.Length < 3)
        {
            return Field("reason", "Informe o motivo do cancelamento (de 3 a 200 caracteres).");
        }

        var source = Plain(input.ExternalSource, ExternalSourceMax);
        var found = await db.SalesOrders.AsNoTracking()
            .Where(o => o.Id == orderId && ExternalOrigins.Contains(o.Origin) && o.SourceAppId == null && o.ExternalSource != null && o.ExternalSource == source
                && o.ExternalAccountRef == input.ExternalAccountRef)
            .Select(o => o.Id).FirstOrDefaultAsync(cancellationToken);
        if (found == Guid.Empty)
        {
            return NotFound();
        }

        var text = Plain(input.TimelineText, 200) ?? reason;
        var label = Plain(input.ActorLabel, 120) ?? "Canal";
        var result = await SourceCancelCoreAsync(found, reason, text, label, cancellationToken);
        if (result.IsFailure && result.Error!.Code == Stale().Code)
        {
            // A fonte não tem tela para "Recarregar": relê e decide de novo uma vez (a outra escrita venceu pela trava; a máquina decide se ainda cabe cancelar).
            result = await SourceCancelCoreAsync(found, reason, text, label, cancellationToken);
        }

        return result;
    }

    private async Task<Result<ExternallyPaidCancelResult>> SourceCancelCoreAsync(Guid id, string reason, string text, string label, CancellationToken cancellationToken)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        await using var scope = await ExternalScope.BeginAsync(db.Database, cancellationToken);
        async Task<Result<ExternallyPaidCancelResult>> UndoAsync(Result<ExternallyPaidCancelResult> result)
        {
            await scope.RollbackAsync(cancellationToken);
            await mark.UndoAsync(cancellationToken);
            return result;
        }

        try
        {
            await LockOrderAsync(id, cancellationToken);
            var order = await db.SalesOrders.FirstAsync(o => o.Id == id, cancellationToken);
            await db.Entry(order).ReloadAsync(cancellationToken);
            if (order.Status == SalesOrderStatus.Cancelled)
            {
                return await UndoAsync(new ExternallyPaidCancelResult(ExternallyPaidCancelOutcome.Cancelled, true, false, null, order.Status));
            }

            // A fronteira é a nota: autorizada, em processamento ou em contingência, nada muda sozinho (o Fiscal é da pessoa).
            var invoice = await outgoingInvoices.ForSalesOrderAsync(order.Id, includeHomologation: true, cancellationToken);
            if (order.Status == SalesOrderStatus.Invoiced || InvoiceHolds(invoice?.Status))
            {
                var processing = invoice?.Status is "Processing" or "ContingencyPending";
                return await UndoAsync(new ExternallyPaidCancelResult(ExternallyPaidCancelOutcome.NeedsInvoiceAction, false, processing, invoice?.Id, order.Status));
            }

            if (!SourceCancellable(order.Status))
            {
                return await UndoAsync(InvalidTransition(order, SalesOrderAction.Cancel));
            }

            var now = clock.GetUtcNow();
            var from = order.Status;
            var sold = order.SaleId is not null && from is not (SalesOrderStatus.Draft or SalesOrderStatus.Open or SalesOrderStatus.AwaitingPayment);
            if (sold)
            {
                // O rascunho da nota sai na mesma transação (nunca uma nota ativa: essa já parou acima); a corrida com a emissão recusa aqui e vira tarefa.
                var released = await fiscalInvoices.ReleaseAsync(order.Id, BemAqui.Fiscal.Contracts.SalesOrderInvoiceRelease.OrderCancel, cancellationToken);
                if (released.IsFailure)
                {
                    return await UndoAsync(new ExternallyPaidCancelResult(ExternallyPaidCancelOutcome.NeedsInvoiceAction, false, false, invoice?.Id, order.Status));
                }

                // Estorno da venda pelo caminho de hoje: o pagamento "Pago fora" muda de situação, sem lançamento de dinheiro; a baixa volta pelo SaleCancelled.
                var cancelled = await sales.CancelFromOrderAsync(new SaleCancellationRequest(order.SaleId!.Value, reason, CapturedRefundedOutside: true), cancellationToken);
                if (cancelled.IsFailure)
                {
                    return await UndoAsync(cancelled.Error!);
                }
            }

            await reservations.ReleaseAsync(SalesOrderRules.SourceType, order.Id, "Pedido " + order.Number + " cancelado", cancellationToken);
            order.Cancel(reason, now);
            Record(order, from, SourceCancelAction, new SalesOrderActor(order.Origin, null), text, now, label);
            events.Publish(new OrderCancelled(order.Id, order.Number, order.Origin, order.SourceAppId, order.ExternalId, order.Status, order.Total, now));
            await db.SaveChangesAsync(cancellationToken);
            await scope.CommitAsync(cancellationToken);
            return new ExternallyPaidCancelResult(ExternallyPaidCancelOutcome.Cancelled, false, false, null, order.Status);
        }
        catch (DbUpdateConcurrencyException)
        {
            await scope.RollbackAsync(CancellationToken.None);
            await mark.UndoAsync(CancellationToken.None);
            return Stale();
        }
    }
}
