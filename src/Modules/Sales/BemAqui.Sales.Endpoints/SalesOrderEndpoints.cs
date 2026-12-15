using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Sales.Endpoints;

/// <summary>Filtros da lista de pedidos na URL. MKT-00i1: <c>source</c> (a fonte do pedido pago fora, o filtro "Canal") e <c>account</c> (a conta de fora).</summary>
public sealed record SalesOrderListParams(
    SalesOrderNextStep? Step, SalesOrderOrigin? Origin, Guid? App, Guid? CustomerId, DateOnly? From, DateOnly? To, int? StaleDays, bool? IncludeCancelled, string? Q,
    string? Source = null, Guid? Account = null)
{
    public SalesOrderListQuery ToQuery() => new(Step, Origin, App, CustomerId, From, To, StaleDays, IncludeCancelled ?? false, Q, Source, Account);
}

/// <summary>
/// Pedido de venda (VND-02a): <c>/api/v1/sales/orders</c> no grupo do módulo <c>sales</c> (403 <c>module_not_released</c> quando não liberado). Rotas de
/// pessoa: a origem é sempre <c>Backoffice</c> e o autor é o usuário da sessão (CA 2); a rota de aplicativo é da INT-03. Pedido de outro tenant ou
/// inexistente: 404 igual (IDOR).
/// </summary>
internal static class SalesOrderEndpoints
{
    public static void MapSalesOrderEndpoints(this RouteGroupBuilder sales)
    {
        var orders = sales.MapGroup("/orders");
        orders.MapGet(string.Empty, async ([AsParameters] SalesOrderListParams query, SalesOrderService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(query.ToQuery(), ct)))
            .RequirePermission("sales.view").WithName("ListSalesOrders").Produces<SalesOrderListPage>();
        orders.MapGet("/summary", async (SalesOrderService service, CancellationToken ct) => Results.Ok(await service.SummaryAsync(ct)))
            .RequirePermission("sales.view").WithName("GetSalesOrderSummary").Produces<SalesOrderSummaryView>();
        orders.MapGet("/product-options", async (string? q, Guid? locationId, Guid? customerId, SalesOrderService service, CancellationToken ct) =>
                Results.Ok(await service.ProductOptionsAsync(q, locationId, customerId, ct)))
            .RequireAnyPermissionOf("sales.create", "sales.edit").WithName("ListSalesOrderProductOptions").Produces<IReadOnlyList<SalesOrderProductOption>>();
        orders.MapGet("/customer-options", async (string? q, SalesOrderService service, CancellationToken ct) => Results.Ok(await service.CustomerOptionsAsync(q, ct)))
            .RequireAnyPermissionOf("sales.create", "sales.edit").WithName("ListSalesOrderCustomerOptions").Produces<IReadOnlyList<SalesOrderCustomerOption>>();
        orders.MapGet("/payment-options", async (SalesOrderService service, CancellationToken ct) => Results.Ok(await service.PaymentOptionsAsync(ct)))
            .RequirePermission("sales.approve").WithName("ListSalesOrderPaymentOptions").Produces<IReadOnlyList<SalesOrderPaymentOption>>();
        orders.MapGet("/parameters", async (SalesOrderParametersService service, CancellationToken ct) => Results.Ok(await service.GetAsync(ct)))
            .RequirePermission("sales.view").WithName("GetSalesOrderParameters").Produces<SalesOrderParametersView>();
        // Salvar exige settings.edit (no serviço), como as outras seções de Configurações → Parâmetros.
        orders.MapPut("/parameters", async (SalesOrderParametersInput input, SalesOrderParametersService service, CancellationToken ct) =>
                (await service.UpdateAsync(input, ct)).ToHttpResult())
            .RequirePermission("sales.view").WithName("UpdateSalesOrderParameters").Produces<SalesOrderParametersView>();

        orders.MapPost(string.Empty, async (SalesOrderInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.CreateAsync(input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult(o => Results.Created($"/api/v1/sales/orders/{o.Id}", o)))
            .RequirePermission("sales.create").RequireIdempotencyKey().WithName("CreateSalesOrder").Produces<SalesOrderDetail>(StatusCodes.Status201Created);
        orders.MapGet("/{id:guid}", async (Guid id, SalesOrderService service, CancellationToken ct) =>
                await service.DetailAsync(id, ct) is { } detail ? Results.Ok(detail) : Error.NotFound(Error.Codes.NotFound, "Pedido não encontrado.").ToProblem())
            .RequirePermission("sales.view").WithName("GetSalesOrder").Produces<SalesOrderDetail>();
        // COM-10b: termos do pedido (ver com sales.view; mudar com sales.edit, só no rascunho).
        orders.MapDocumentTerms<SalesOrderTermsHandler, BemAqui.Sales.Domain.SalesOrder>("SalesOrder", "sales.view", "sales.edit");
        orders.MapPut("/{id:guid}", async (Guid id, SalesOrderEditInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.UpdateAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.edit").WithName("UpdateSalesOrder").Produces<SalesOrderDetail>();
        orders.MapPost("/{id:guid}/confirm", async (Guid id, SalesOrderConfirmInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.ConfirmAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.create").WithName("ConfirmSalesOrder").Produces<SalesOrderDetail>();
        // PRC-04 CA 7 e 8: pedir aprovação do preço abaixo do mínimo (quem edita) e aprovar (sales.approve; quem pediu não aprova, no serviço).
        orders.MapPost("/{id:guid}/price-floor/request", async (Guid id, SalesOrderVersionInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.RequestPriceFloorApprovalAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.edit").WithName("RequestSalesOrderPriceFloorApproval").Produces<SalesOrderDetail>();
        orders.MapPost("/{id:guid}/price-floor/approve", async (Guid id, SalesOrderVersionInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.ApprovePriceFloorAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.approve").WithName("ApproveSalesOrderPriceFloor").Produces<SalesOrderDetail>();
        orders.MapGet("/{id:guid}/charge", async (Guid id, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.ChargeDraftAsync(id, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.edit").WithName("GetSalesOrderChargeDraft").Produces<SalesOrderChargeDraft>();
        orders.MapPost("/{id:guid}/charge", async (Guid id, SalesOrderChargeInput input, HttpContext http, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.ChargeAsync(id, input, SalesOrderActor.Person(user.UserId), Key(http), ct)).ToHttpResult())
            .RequirePermission("sales.edit").RequireIdempotencyKey().WithName("ChargeSalesOrder").Produces<SalesOrderDetail>();
        orders.MapPost("/{id:guid}/payments", async (Guid id, SalesOrderPaymentInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.RegisterPaymentAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.approve").RequireIdempotencyKey().WithName("RegisterSalesOrderPayment").Produces<SalesOrderDetail>();
        // Antes do pagamento, sales.edit; pago ou separado só com sales.approve (conferido no serviço); enviado ou entregue, 409 (devolução).
        orders.MapPost("/{id:guid}/cancel", async (Guid id, SalesOrderCancelInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.CancelAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.edit").WithName("CancelSalesOrder").Produces<SalesOrderDetail>();
        // VND-02b-1: separar, informar envio e entregar (sales.edit); a lista de separação (sales.view) sem dado pessoal do cliente.
        orders.MapPost("/{id:guid}/pick", async (Guid id, SalesOrderPickInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.PickAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.edit").WithName("PickSalesOrder").Produces<SalesOrderDetail>();
        orders.MapPost("/{id:guid}/ship", async (Guid id, SalesOrderShipInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.ShipAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.edit").WithName("ShipSalesOrder").Produces<SalesOrderDetail>();
        orders.MapPost("/{id:guid}/deliver", async (Guid id, SalesOrderDeliverInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.DeliverAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.edit").WithName("DeliverSalesOrder").Produces<SalesOrderDetail>();
        orders.MapGet("/{id:guid}/picking-list.pdf", async (Guid id, HttpContext http, SalesOrderPickingListService service, CancellationToken ct) =>
            {
                var file = await service.PdfAsync(id, ct);
                if (file.IsFailure)
                {
                    return file.Error!.ToProblem();
                }

                AttachmentEndpoints.ApplyDownloadHeaders(http.Response);
                return Results.File(file.Value.Content, "application/pdf", file.Value.FileName);
            })
            .RequirePermission("sales.view").WithName("DownloadSalesOrderPickingList").Produces(StatusCodes.Status200OK, contentType: "application/pdf");
        orders.MapPost("/{id:guid}/reopen", async (Guid id, SalesOrderVersionInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.ReopenAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.approve").WithName("ReopenSalesOrder").Produces<SalesOrderDetail>();
        orders.MapPost("/{id:guid}/refund", async (Guid id, SalesOrderVersionInput input, ICurrentUser user, SalesOrderService service, CancellationToken ct) =>
                (await service.RefundAsync(id, input, SalesOrderActor.Person(user.UserId), ct)).ToHttpResult())
            .RequirePermission("sales.approve").WithName("RefundSalesOrder").Produces<SalesOrderDetail>();

        // MKT-00k2: devolução de venda de pedido pago fora (sem caixa e sem dinheiro). Ver com sales.view; registrar, dar entrada e descartar com sales.approve,
        // só por pessoa (o serviço recusa aplicativo conectado). Pedido ou devolução de outra empresa: 404 igual ao inexistente.
        orders.MapGet("/{id:guid}/returns", async (Guid id, OrderSaleReturnService service, CancellationToken ct) =>
                await service.GetAsync(id, ct) is { } view ? Results.Ok(view) : Error.NotFound(Error.Codes.NotFound, "Pedido não encontrado.").ToProblem())
            .RequirePermission("sales.view").WithName("GetSalesOrderReturns").Produces<OrderReturnsView>();
        orders.MapPost("/{id:guid}/returns", async (Guid id, OrderReturnRegisterInput input, OrderSaleReturnService service, CancellationToken ct) =>
                (await service.RegisterAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("sales.approve").WithName("RegisterSalesOrderReturn").Produces<OrderReturnView>();
        orders.MapPost("/{id:guid}/returns/{returnId:guid}/complete", async (Guid id, Guid returnId, OrderReturnCompleteInput input, OrderSaleReturnService service, CancellationToken ct) =>
                (await service.CompleteAsync(id, returnId, input, ct)).ToHttpResult())
            .RequirePermission("sales.approve").WithName("CompleteSalesOrderReturn").Produces<OrderReturnCompleted>();
        orders.MapPost("/{id:guid}/returns/{returnId:guid}/discard", async (Guid id, Guid returnId, OrderSaleReturnService service, CancellationToken ct) =>
                (await service.DiscardAsync(id, returnId, ct)).ToHttpResult())
            .RequirePermission("sales.approve").WithName("DiscardSalesOrderReturn").Produces<OrderReturnView>();
    }

    private static Guid? Key(HttpContext http) => Guid.TryParse(http.Request.Headers[IdempotencyFilter.Header].ToString(), out var key) ? key : null;
}
