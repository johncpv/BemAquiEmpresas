using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application.Invoices;

/// <summary>
/// Pedido pago (VND-02b-2 CA 1): com o Fiscal liberado, a venda ganha o rascunho da NF-e e quem tem <c>fiscal.approve</c> é avisado. Nunca emite sozinho.
/// Idempotente pela inbox, pela conferência da nota ativa e pelo índice único parcial da venda. Pendência do cadastro fica no rascunho, não derruba o aviso.
/// </summary>
public sealed class SaleInvoiceDraftConsumer(OutgoingInvoiceService invoices, TenantContextHolder tenant) : IIntegrationEventConsumer<OrderPaid>, IIntegrationEventConsumer<OrderCancelled>
{
    /// <summary>B2: pedido cancelado não fica com rascunho (o rascunho que nasceu junto com o cancelamento sai aqui).</summary>
    public Task HandleAsync(OrderCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return invoices.DiscardForCancelledOrderAsync(integrationEvent.OrderId, cancellationToken);
    }

    public async Task HandleAsync(OrderPaid integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(FiscalModuleInfo.Code) != true)
        {
            return;
        }

        // Cancelado, sem venda ou sem item de mercadoria: nada a fazer (o pedido segue; a tela mostra o caminho).
        _ = await invoices.CreateForSaleAsync(integrationEvent.OrderId, notify: true, cancellationToken);
    }
}

/// <summary>
/// <see cref="ISalesOrderInvoices"/>: o rascunho da nota do pedido sai do caminho no cancelamento e no "Enviar sem nota" (CA 12, 13, 19 e 20), na transação de
/// quem chama (mesmo banco do tenant; quem chama grava). A nota que já foi à SEFAZ recusa. A corrida com "Emitir nota" fecha pela versão (<c>xmin</c>): o
/// descarte e o envio mexem na mesma linha, e o segundo a gravar recebe conflito.
/// </summary>
public sealed class SalesOrderInvoices(IFiscalDb db, ICurrentUser currentUser, TimeProvider clock) : ISalesOrderInvoices
{
    public async Task<Result> ReleaseAsync(Guid orderId, SalesOrderInvoiceRelease reason, CancellationToken cancellationToken = default)
    {
        var invoices = await db.OutgoingInvoices.Where(i => i.SalesOrderId == orderId && i.DiscardedAt == null).OrderByDescending(i => i.CreatedAt).ToListAsync(cancellationToken);
        var current = invoices.FirstOrDefault(i => !(i.IsEditableDraft && i.Number is null));
        foreach (var invoice in invoices)
        {
            if (invoice.IsEditableDraft && invoice.Number is null)
            {
                continue;
            }

            if (reason == SalesOrderInvoiceRelease.OrderCancel)
            {
                // CA 13: nota que foi à SEFAZ e não terminou cancelada, rejeitada ou denegada segura o pedido (M6: denegada deixa cancelar).
                if (invoice.Status is OutgoingInvoiceStatus.Processing or OutgoingInvoiceStatus.ContingencyPending or OutgoingInvoiceStatus.Authorized)
                {
                    return Result.Failure(Error.Conflict(FiscalErrorCodes.SaleInvoiceActive, $"Cancele a {OutgoingInvoiceEffects.Label(invoice)} antes."));
                }
            }
            else if (invoice == current && invoice.Status is not (OutgoingInvoiceStatus.Cancelled or OutgoingInvoiceStatus.Denied))
            {
                // CA 20 e B3: "Enviar sem nota" olha a nota atual: rascunho, cancelada ou denegada (encerrada) deixam; rejeitada, em processamento ou
                // autorizada recusam. Nota antiga encerrada não trava o pedido para sempre.
                return Result.Failure(Error.Conflict(FiscalErrorCodes.SaleInvoiceActive, OutgoingInvoiceService.SaleInvoiceExistsMessage));
            }
        }

        var now = clock.GetUtcNow();
        foreach (var draft in invoices.Where(i => i.IsEditableDraft && i.Number is null))
        {
            draft.Discard(currentUser.UserId, now);
        }

        return Result.Success();
    }
}
