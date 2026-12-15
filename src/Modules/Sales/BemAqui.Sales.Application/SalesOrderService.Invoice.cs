using BemAqui.Fiscal.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// VND-02b-2: a nota da venda no pedido. <c>Picked ──NF-e autorizada──&gt; Invoiced</c>, <c>Invoiced ──NF-e cancelada──&gt; Picked</c>; a cancelada depois do
/// envio não volta o pedido (M5) e a autorizada de pedido cancelado vira alerta (CA 14). "Enviar sem nota" do separado só com o parâmetro, <c>sales.approve</c>
/// e o motivo, nunca em pedido de marketplace (CA 18 a 21).
/// </summary>
public sealed partial class SalesOrderService
{
    public const string WithoutInvoiceCode = "order_without_invoice_refused";
    public const string InvoiceActiveCode = "order_invoice_active";
    public const string InvoiceAlertType = "sales.order_invoice";
    public const string FiscalModule = "fiscal";
    private const string FiscalLabel = "Fiscal";

    /// <summary>
    /// Consumidor da nota (CA 6, 10, 11 e 14): relê a nota atual do pedido (A4) e decide pela situação dela, não pelo evento. Autorizada com o pedido separado:
    /// faturado e <see cref="OrderInvoiced"/>. Não autorizada com o pedido faturado: volta a separado. Cancelada com o pedido enviado ou entregue: só o aviso
    /// "Nota cancelada depois do envio". Autorizada com o pedido cancelado: o alerta "Nota autorizada de pedido cancelado" para <c>fiscal.approve</c>.
    /// </summary>
    internal async Task HandleInvoiceChangedAsync(Guid saleId, Guid invoiceId, bool cancelled, CancellationToken cancellationToken)
    {
        var order = await db.SalesOrders.FirstOrDefaultAsync(o => o.SaleId == saleId, cancellationToken);
        if (order is null)
        {
            return;
        }

        var system = new SalesOrderActor(order.Origin, null);
        await InTransactionAsync(order.Id, async () =>
        {
            await db.Entry(order).ReloadAsync(cancellationToken);
            var current = await outgoingInvoices.ForSalesOrderAsync(order.Id, includeHomologation: true, cancellationToken);
            // M4: só a nota de produção fatura; a autorizada em homologação é nota de teste (faixa "Nota de teste") e o pedido fica separado.
            var authorized = current?.Status == "Authorized" && current.Environment == ProductionEnvironment;
            var now = clock.GetUtcNow();
            if (authorized && order.Status == SalesOrderStatus.Picked)
            {
                order.Invoice(now);
                Record(order, SalesOrderStatus.Picked, "invoice", system, current!.Label, now, FiscalLabel);
                events.Publish(new OrderInvoiced(order.Id, order.Number, order.Origin, order.SourceAppId, order.ExternalId, order.Status, order.Total, now));
            }
            else if (!authorized && order.Status == SalesOrderStatus.Invoiced)
            {
                order.Uninvoice(now);
                Record(order, SalesOrderStatus.Invoiced, "uninvoice", system, current is null ? null : current.Label + " cancelada", now, FiscalLabel);
            }
            else if (authorized && !cancelled && order.Status == SalesOrderStatus.Cancelled)
            {
                await AlertFiscalAsync(order, $"Nota autorizada de pedido cancelado: {order.Number}", "authorized-after-cancel:" + invoiceId, cancellationToken);
            }
            else if (cancelled && current?.Id == invoiceId && current.Status == "Cancelled" && SalesOrderRules.AlreadyShipped(order.Status))
            {
                await AlertFiscalAsync(order, $"Nota cancelada depois do envio: pedido {order.Number}", "cancelled-after-shipment:" + invoiceId, cancellationToken);
            }
            else
            {
                return Result.Success(order.Id);
            }

            await db.SaveChangesAsync(cancellationToken);
            return Result.Success(order.Id);
        }, cancellationToken);
    }

    /// <summary>A tarefa de quem tem <c>fiscal.approve</c> (e dos Proprietários): o aviso leva ao pedido, uma vez só por nota.</summary>
    private async Task AlertFiscalAsync(SalesOrder order, string title, string dedupKey, CancellationToken ct)
    {
        var recipients = (await users.UsersWithPermissionAsync("fiscal.approve", ct)).Concat(await users.OwnerIdsAsync(ct)).Distinct().ToList();
        foreach (var user in recipients)
        {
            await notifications.NotifyOnceAsync(user, InvoiceAlertType, title, Link(order.Id), dedupKey, ct);
        }
    }

    /// <summary>
    /// CA 13 e 19 a 21: o que segura o pedido separado de sair sem nota. Do faturado, nada (a nota já saiu). Do separado: parâmetro, origem, permissão e o
    /// motivo obrigatório; depois, o Fiscal descarta o rascunho na mesma transação (nota que não seja rascunho recusa).
    /// </summary>
    private async Task<Error?> WithoutInvoiceGuardAsync(SalesOrder order, SalesOrderActor actor, string? reason, CancellationToken ct)
    {
        if (order.Status != SalesOrderStatus.Picked)
        {
            return null;
        }

        var settings = await parameters.CurrentAsync(ct);
        if (SalesOrderRules.WithoutInvoiceRefusal(order.Origin, settings.ShipWithoutInvoice, FiscalReleased) is { } refusal)
        {
            return Error.Conflict(WithoutInvoiceCode, refusal);
        }

        if (actor.IsApp || !await permissions.HasPermissionAsync(SaleService.Module, "approve", ct))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Só quem aprova em Vendas envia ou entrega sem nota.");
        }

        if (reason is null)
        {
            return Field("withoutInvoiceReason", "Informe o motivo de seguir sem nota (de 3 a 200 caracteres).");
        }

        var released = await fiscalInvoices.ReleaseAsync(order.Id, SalesOrderInvoiceRelease.ShipWithoutInvoice, ct);
        return released.IsFailure ? Error.Conflict(InvoiceActiveCode, released.Error!.Message) : null;
    }

    /// <summary>CA 13: faturado não cancela; a nota ativa vem primeiro ("Cancele a NF-e {número} antes.").</summary>
    private async Task<Error> InvoicedCancelRefusalAsync(SalesOrder order, CancellationToken ct)
    {
        // M5: o número da nota só para quem vê o Fiscal.
        var current = FiscalReleased && await permissions.HasPermissionAsync(FiscalModule, "view", ct)
            ? await outgoingInvoices.ForSalesOrderAsync(order.Id, includeHomologation: true, ct)
            : null;
        return Error.Conflict(InvoiceActiveCode, current is null ? "Cancele a nota do pedido antes (no Fiscal)." : $"Cancele a {current.Label} antes.");
    }

    private bool FiscalReleased => tenant.Resolved?.IsReleased(FiscalModule) == true;

    public const string ProductionEnvironment = "Production";

    /// <summary>Aba Nota (CA 6, 9 a 11, 16, 17 e 21): a nota atual, a faixa e as ações (cada uma com a permissão do Fiscal; o DANFE só com <c>fiscal.view</c>).</summary>
    private async Task<SalesOrderInvoiceView?> InvoiceViewAsync(SalesOrder order, CancellationToken ct)
    {
        if (order.Status is SalesOrderStatus.Draft or SalesOrderStatus.Open or SalesOrderStatus.AwaitingPayment)
        {
            return null;
        }

        var released = FiscalReleased;
        var settings = await parameters.CurrentAsync(ct);
        var invoice = released || order.InvoicedAt is not null || order.Status == SalesOrderStatus.Cancelled
            ? await outgoingInvoices.ForSalesOrderAsync(order.Id, includeHomologation: true, ct)
            : null;
        var view = released && await permissions.HasPermissionAsync(FiscalModule, "view", ct);
        var create = released && await permissions.HasPermissionAsync(FiscalModule, "create", ct);
        var edit = released && await permissions.HasPermissionAsync(FiscalModule, "edit", ct);
        var approve = await permissions.HasPermissionAsync(SaleService.Module, "approve", ct);
        var status = invoice?.Status;
        SalesOrderInvoiceBand? band = status switch
        {
            "Processing" or "ContingencyPending" => SalesOrderInvoiceBand.Processing,
            "Rejected" => SalesOrderInvoiceBand.Rejected,
            "Denied" => SalesOrderInvoiceBand.Denied,
            "Cancelled" when SalesOrderRules.AlreadyShipped(order.Status) && order.InvoicedAt is not null => SalesOrderInvoiceBand.CancelledAfterShipment,
            "Authorized" when order.Status == SalesOrderStatus.Cancelled => SalesOrderInvoiceBand.AuthorizedAfterCancel,
            "Authorized" when invoice?.Environment != ProductionEnvironment => SalesOrderInvoiceBand.TestInvoice,
            _ => null,
        };
        var picked = order.Status == SalesOrderStatus.Picked;
        var refusal = picked ? SalesOrderRules.WithoutInvoiceRefusal(order.Origin, settings.ShipWithoutInvoice, released) : null;
        var closedInvoice = invoice is null || status is "Cancelled" or "Denied";
        var draftOrClosed = invoice is null || status is "Draft" or "Cancelled" or "Denied";
        var fiscalApprove = released && await permissions.HasPermissionAsync(FiscalModule, "approve", ct);
        // M5: sem fiscal.view, a nota aparece só com o id e a situação (sem número, chave, data, valor nem motivo).
        var full = view ? invoice : null;
        return new SalesOrderInvoiceView(
            released, settings.ShipWithoutInvoice, invoice?.Id, status, full?.Label, full?.Series, full?.Number, full?.AccessKey, full?.IssuedOn, full?.TotalAmount,
            full?.Environment, invoice?.SaleAttempt ?? 0, full?.CancellationDeadline, invoice?.IssuedOutside ?? false, full?.RejectionReason, full?.CalculationError,
            full?.HasXml ?? false, full?.HasDanfe ?? false, band, view, create && picked && status == "Draft", edit && status == "Rejected", create && picked && closedInvoice,
            fiscalApprove && picked && draftOrClosed, picked && refusal is null && approve && draftOrClosed, refusal, invoice?.Version ?? 0);
    }
}
