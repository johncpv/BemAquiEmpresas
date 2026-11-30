using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

internal static partial class CommercialEndpoints
{
    /// <summary>
    /// Receita recorrente (REC-01f): módulo <c>subscriptions</c> e <c>subscriptions.view</c> (sem ela, 403 <c>forbidden</c>; módulo desligado, 403
    /// <c>module_not_released</c>). Tudo do tenant da requisição; o atraso só para quem tem <c>finance.view</c> (no serviço). O CSV tem as mesmas linhas do
    /// filtro, só nome do cliente e valores, e vai para a auditoria.
    /// </summary>
    private static void MapRecurringRevenue(IEndpointRouteBuilder api)
    {
        var revenue = api.MapGroup("/subscriptions/revenue").WithTags("Assinaturas").RequireModule("subscriptions");
        revenue.MapGet(string.Empty, async (string? month, string? plan, Guid? partyId, int? page, int? pageSize, RecurringRevenueService service, CancellationToken ct) =>
                (await service.GetAsync(new RecurringRevenueFilter(month, plan, partyId), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("GetRecurringRevenue").Produces<RecurringRevenueView>().ProducesValidationProblem();
        revenue.MapGet("/export", async (string? month, string? plan, Guid? partyId, HttpContext http, RecurringRevenueService service, CancellationToken ct) =>
            {
                var result = await service.ExportAsync(new RecurringRevenueFilter(month, plan, partyId), ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                AttachmentEndpoints.ApplyDownloadHeaders(http.Response);
                return Results.File(result.Value.Content, result.Value.ContentType, result.Value.FileName);
            })
            .RequirePermission("subscriptions.view").RequireRateLimiting(RecurringRevenueService.ExportRateLimitPolicy).WithName("ExportRecurringRevenue")
            .Produces(StatusCodes.Status200OK, contentType: "text/csv").ProducesValidationProblem().ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}
