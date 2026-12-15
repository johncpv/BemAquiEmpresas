using BemAqui.BuildingBlocks.Web;
using BemAqui.Production.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Production.Endpoints;

internal static partial class ProductionEndpoints
{
    /// <summary>
    /// CFG-06: a faixa "Roteiro ajustado pelo memorial" e a prévia com production.view; "Aplicar o roteiro do memorial" com production.edit (OS aberta e não
    /// iniciada, conferida no serviço). A OS é achada pelo id da rota; o memorial, pelo item do projeto gravado na OS (IDOR).
    /// </summary>
    private static void MapFabricationMemorialRouting(RouteGroupBuilder orders)
    {
        orders.MapGet("/{id:guid}/memorial-routing", async (Guid id, FabricationOrderService service, CancellationToken ct) => (await service.MemorialRoutingAsync(id, ct)).ToHttpResult())
            .RequirePermission("production.view").RequireRateLimiting(FabricationOrderService.MemorialRoutingRateLimitPolicy)
            .WithName("GetFabricationMemorialRouting").Produces<FabricationMemorialRoutingView>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        orders.MapPost("/{id:guid}/memorial-routing", async (Guid id, FabricationMemorialRoutingInput input, FabricationOrderService service, CancellationToken ct) =>
                (await service.ApplyMemorialRoutingAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("production.edit").RequireRateLimiting(FabricationOrderService.MemorialRoutingRateLimitPolicy)
            .WithName("ApplyFabricationMemorialRouting").Produces<FabricationOrderDetail>().ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}
