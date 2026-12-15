using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Production.Application;
using BemAqui.Production.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Production.Endpoints;

internal static partial class ProductionEndpoints
{
    // PRD-03a CA 31: apontamento, pausa e correção também entram no histórico da OS (antes e depois).
    // PRD-05 CA 15: decisões de qualidade (tentativa e "Autoinspeção") e NC também entram no histórico da OS.
    private static readonly string[] OrderHistoryChildren =
        [nameof(ProductionOrderStep), nameof(ProductionOrderChecklistItem), nameof(LaborEntry), nameof(StepPause), nameof(QualityDecision), nameof(NonConformity)];

    /// <summary>
    /// OS de fabricação (PRD-01): ver com production.view, gerar com production.create, etapas, troca de roteiro e cancelamento
    /// com production.edit (a iniciada pede production.approve no serviço). OS, etapa e anexo conferidos pelo id da OS (IDOR).
    /// </summary>
    private static void MapFabricationOrders(RouteGroupBuilder orders)
    {
        orders.MapGet(string.Empty, async (Guid? projectId, Guid? partyId, string? line, string? situation, bool? late, int? page, int? pageSize, FabricationOrderService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(new FabricationListQuery(projectId, partyId, line, situation, late == true), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)))
            .RequirePermission("production.view").WithName("ListFabricationOrders").Produces<FabricationOrderPage>();
        orders.MapGet("/pending-items", async (Guid? projectId, int? page, int? pageSize, FabricationOrderService service, CancellationToken ct) =>
                Results.Ok(await service.PendingAsync(projectId, new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)))
            .RequirePermission("production.view").WithName("ListPendingFabricationItems").Produces<PendingFabricationPage>();
        orders.MapPost(string.Empty, async (FabricationGenerateInput input, FabricationOrderService service, CancellationToken ct) =>
                (await service.GenerateAsync(input, ct)).ToHttpResult(saved => Results.Created("/api/v1/production/production-orders/" + saved.Id, saved)))
            .RequirePermission("production.create").RequireIdempotencyKey().WithName("GenerateFabricationOrder").Produces<FabricationOrderDetail>(StatusCodes.Status201Created);
        orders.MapPost("/batch", async (FabricationBatchInput input, FabricationOrderService service, CancellationToken ct) => (await service.GenerateManyAsync(input, ct)).ToHttpResult())
            .RequirePermission("production.create").RequireIdempotencyKey().WithName("GenerateFabricationOrders").Produces<FabricationBatchResult>();
        orders.MapGet("/{id:guid}", async (Guid id, FabricationOrderService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("production.view").WithName("GetFabricationOrder").Produces<FabricationOrderDetail>();
        // CFG-05b (ADR 0061): bloco "OS dos conjuntos" com production.view; prévia e geração com production.create. A OS é conferida no tenant (404) e o
        // item e a necessidade vêm da BOM liberada no servidor (B-11).
        orders.MapGet("/{id:guid}/component-orders", async (Guid id, ComponentOrderService service, CancellationToken ct) => (await service.ListAsync(id, ct)).ToHttpResult())
            .RequirePermission("production.view").WithName("ListComponentOrders").Produces<ComponentOrdersView>();
        orders.MapGet("/{id:guid}/component-orders/preview", async (Guid id, ComponentOrderService service, CancellationToken ct) => (await service.PreviewAsync(id, ct)).ToHttpResult())
            .RequirePermission("production.create").WithName("PreviewComponentOrders").Produces<ComponentOrderPreview>();
        orders.MapPost("/{id:guid}/component-orders", async (Guid id, ComponentOrderGenerateInput input, ComponentOrderService service, CancellationToken ct) =>
                (await service.GenerateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.create").RequireIdempotencyKey().WithName("GenerateComponentOrders").Produces<ComponentOrderGenerated>();
        // EXP-03 CA 10 a 15: ficha da OS em PDF (etapas, checklist, materiais, desenhos listados, QR por etapa), sem custo, com a permissão da tela.
        orders.MapGet("/{id:guid}/pdf", async (Guid id, HttpContext http, ProductionOrderDocumentService service, CancellationToken ct) =>
            {
                var result = await service.PdfAsync(id, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                AttachmentEndpoints.ApplyDownloadHeaders(http.Response);
                return Results.File(result.Value.Content, "application/pdf", result.Value.FileName);
            })
            .RequirePermission("production.view").WithName("DownloadFabricationOrderPdf").Produces(StatusCodes.Status200OK, contentType: "application/pdf");
        orders.MapPut("/{id:guid}/steps", async (Guid id, FabricationStepsInput input, FabricationOrderService service, CancellationToken ct) => (await service.SaveStepsAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.edit").WithName("SaveFabricationOrderSteps").Produces<FabricationOrderDetail>();
        orders.MapGet("/{id:guid}/routings", async (Guid id, FabricationOrderService service, CancellationToken ct) => (await service.RoutingOptionsAsync(id, ct)).ToHttpResult())
            .RequirePermission("production.edit").WithName("ListFabricationRoutingOptions").Produces<IReadOnlyList<FabricationRoutingOption>>();
        orders.MapPost("/{id:guid}/routing", async (Guid id, FabricationRoutingInput input, FabricationOrderService service, CancellationToken ct) => (await service.ChangeRoutingAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.edit").WithName("ChangeFabricationRouting").Produces<FabricationOrderDetail>();
        // CFG-04c CA 3: "Trazer a conferência do contrato" (OS não iniciada); só o checklist muda.
        orders.MapPost("/{id:guid}/contract-checklist", async (Guid id, FabricationContractInput input, FabricationOrderService service, CancellationToken ct) =>
                (await service.BringContractChecklistAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.edit").WithName("BringFabricationContractChecklist").Produces<FabricationOrderDetail>();
        orders.MapPost("/{id:guid}/cancel", async (Guid id, FabricationCancelInput input, FabricationOrderService service, CancellationToken ct) => (await service.CancelAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.edit").WithName("CancelFabricationOrder").Produces<FabricationOrderDetail>();
        orders.MapPost("/{id:guid}/steps/{stepId:guid}/complete", async (Guid id, Guid stepId, CompleteStepInput input, FabricationOrderService service, CancellationToken ct) =>
                (await service.CompleteStepAsync(id, stepId, input, ct)).ToHttpResult())
            .RequirePermission("production.approve").WithName("CompleteFabricationStep").Produces<FabricationOrderDetail>();
        // PRD-06a1 CA 2, 6, 10 e 13: concluir e estornar só com production.approve (fora da lista permitida da sessão por PIN, ADR 0026 §4);
        // a OS de outro tenant ou de instalação dá 404.
        orders.MapGet("/{id:guid}/completion", async (Guid id, FabricationOrderService service, CancellationToken ct) => (await service.CompletionPreviewAsync(id, ct)).ToHttpResult())
            .RequirePermission("production.approve").WithName("GetFabricationOrderCompletion").Produces<OrderCompletionPreview>();
        // PRD-06a2 CA 2, 3 e 14: o custo apurado da OS em DTO separado, com production.view e projects.view_cost (como a aba Custos).
        orders.MapGet("/{id:guid}/completion/cost", async (Guid id, FabricationOrderService service, CancellationToken ct) => (await service.CompletionCostAsync(id, ct)).ToHttpResult())
            .RequirePermission("production.view").RequirePermission("projects.view_cost").WithName("GetFabricationOrderCompletionCost").Produces<OrderCost>();
        orders.MapPost("/{id:guid}/complete", async (Guid id, CompleteOrderInput input, FabricationOrderService service, CancellationToken ct) =>
                (await service.CompleteOrderAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.approve").WithName("CompleteFabricationOrder").Produces<FabricationOrderDetail>();
        orders.MapPost("/{id:guid}/reverse-completion", async (Guid id, ReverseCompletionInput input, FabricationOrderService service, CancellationToken ct) =>
                (await service.ReverseCompletionAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.approve").WithName("ReverseFabricationOrderCompletion").Produces<FabricationOrderDetail>();
        // PRD-06a2 CA 1: "Escolher item do produto" na OS sem item de estoque, com production.edit; a busca é dos produtos e componentes.
        orders.MapGet("/{id:guid}/product-options", async (Guid id, string? q, FabricationOrderService service, CancellationToken ct) => Results.Ok(await service.ProductOptionsAsync(q, ct)))
            .RequirePermission("production.edit").WithName("ListFabricationProductOptions").Produces<IReadOnlyList<OrderProductOption>>();
        orders.MapPut("/{id:guid}/product", async (Guid id, OrderProductInput input, FabricationOrderService service, CancellationToken ct) => (await service.SetProductAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.edit").WithName("SetFabricationOrderProduct").Produces<FabricationOrderDetail>();
        orders.MapGet("/{id:guid}/history", async (Guid id, int? page, int? pageSize, AuditHistory history, CancellationToken ct) =>
                (await history.GetWithChildrenAsync(nameof(ProductionOrder), id.ToString(), OrderHistoryChildren, "orderId", new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)).ToHttpResult())
            .RequirePermission("production.view").WithName("GetFabricationOrderHistory").Produces<PagedList<RelatedAuditEntryDto>>();
    }

    /// <summary>Kanban (PRD-02 CA 1 a 6, 15): o quadro inteiro numa resposta, com production.view; filtros na query.</summary>
    private static void MapBoard(RouteGroupBuilder board) =>
        board.MapGet(string.Empty, async (Guid? projectId, Guid? partyId, string? line, Guid? routingTemplateId, bool? late, bool? atRisk, ProductionBoardService service, CancellationToken ct) =>
                Results.Ok(await service.GetAsync(new ProductionBoardQuery(projectId, partyId, line, routingTemplateId, late == true, atRisk == true), ct)))
            .RequirePermission("production.view").WithName("GetProductionBoard").Produces<ProductionBoard>();
}