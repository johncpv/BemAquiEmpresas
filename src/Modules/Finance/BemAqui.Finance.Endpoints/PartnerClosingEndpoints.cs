using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// Fechamento de competência (INT-09a). Pela API dos aplicativos parceiros (contrato <c>partner-finance-v1</c>): <c>POST /integration/period-closings</c> com
/// <c>finance.create</c> e <c>Idempotency-Key</c>, e <c>GET /integration/period-closings/{externalId}</c> com <c>finance.view</c>; o de outro aplicativo responde 404
/// igual ao inexistente e nunca sai id do ERP. Na tela (Financeiro → Fechamentos do aplicativo, CA 7), <c>finance.view</c>. Aceitar e recusar são da INT-09b.
/// </summary>
internal static class PartnerClosingEndpoints
{
    public static IEndpointRouteBuilder MapPartnerClosings(this IEndpointRouteBuilder api)
    {
        var closings = api.MapIntegrationGroup(AppContracts.PartnerFinanceV1).MapGroup("/period-closings");
        closings.MapPost(string.Empty, PostAsync).RequirePermission("finance.create").RequireIdempotencyKey().WithName("IntegrationPostPeriodClosing")
            .Produces<PartnerClosingView>().Produces<PartnerClosingView>(StatusCodes.Status201Created);
        closings.MapGet("/{externalId}", async (string externalId, PartnerClosingService service, CancellationToken ct) =>
                await service.FindAsync(externalId, ct) is { } view ? Results.Ok(view) : IntegrationApi.NotFound())
            .RequirePermission("finance.view").WithName("IntegrationGetPeriodClosing").Produces<PartnerClosingView>();

        var screen = api.MapGroup("/finance/partner-closings").WithTags("Financeiro").RequireModule("finance").AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        screen.MapGet(string.Empty, async (string? clientId, PartnerClosingService service, CancellationToken ct) => Results.Ok(await service.ListAsync(clientId, ct)))
            .RequirePermission("finance.view").WithName("ListPartnerClosings").Produces<PartnerClosingsPage>();
        screen.MapGet("/{id:guid}", async (Guid id, PartnerClosingService service, CancellationToken ct) => (await service.DetailAsync(id, ct)).ToHttpResult())
            .RequirePermission("finance.view").WithName("GetPartnerClosing").Produces<PartnerClosingDetail>();
        return api;
    }

    private static async Task<IResult> PostAsync(PartnerClosingBody body, PartnerClosingService service, CancellationToken ct)
    {
        var result = await service.ReceiveAsync(body, ct);
        if (result.IsFailure)
        {
            return result.Error!.ToProblem();
        }

        if (await service.FindByIdAsync(result.Value.ClosingId, ct) is not { } view)
        {
            return IntegrationApi.NotFound();
        }

        var outcome = view with { Outcome = result.Value.Created ? "created" : "unchanged" };
        return result.Value.Created
            ? Results.Created("/api/v1/integration/period-closings/" + Uri.EscapeDataString(outcome.ExternalId), outcome)
            : Results.Ok(outcome);
    }
}
