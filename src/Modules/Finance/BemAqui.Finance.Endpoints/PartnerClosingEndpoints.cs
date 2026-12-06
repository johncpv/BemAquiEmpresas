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
/// igual ao inexistente e nunca sai id do ERP. Na tela (Financeiro → Fechamentos do aplicativo, CA 7), <c>finance.view</c>; aceitar e recusar (INT-09b), <c>finance.approve</c>.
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

        // INT-09b: aceitar e recusar (finance.approve, nunca concedida a aplicativo), o aceite automático (só o Proprietário, com o código) e o saldo de abertura.
        screen.MapPost("/{id:guid}/accept", async (Guid id, PartnerClosingAcceptInput input, PartnerClosingDecisionService service, CancellationToken ct) =>
                (await service.AcceptAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.approve").RequireIdempotencyKey().WithName("AcceptPartnerClosing").Produces<PartnerClosingDecision>();
        screen.MapPost("/{id:guid}/reject", async (Guid id, PartnerClosingRejectInput input, PartnerClosingDecisionService service, CancellationToken ct) =>
                (await service.RejectAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.approve").RequireIdempotencyKey().WithName("RejectPartnerClosing").Produces<PartnerClosingDecision>();
        screen.MapPut("/auto-accept", async (PartnerClosingAutoAcceptInput input, PartnerClosingDecisionService service, CancellationToken ct) =>
                (await service.SetAutoAcceptAsync(input, ct)).ToHttpResult())
            .RequirePermission("finance.approve").WithName("SetPartnerClosingAutoAccept").Produces<bool>();
        screen.MapGet("/advance-openings", async (string? clientId, PartnerClosingDecisionService service, CancellationToken ct) => Results.Ok(await service.OpeningsAsync(clientId, ct)))
            .RequirePermission("finance.view").WithName("ListPartnerAdvanceOpenings").Produces<IReadOnlyList<PartnerAdvanceOpeningView>>();
        screen.MapPut("/advance-openings", async (PartnerAdvanceOpeningInput input, PartnerClosingDecisionService service, CancellationToken ct) =>
                (await service.SaveOpeningAsync(input, ct)).ToHttpResult())
            .RequirePermission("finance.approve").RequireIdempotencyKey().WithName("SavePartnerAdvanceOpening").Produces<PartnerAdvanceOpeningView>();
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
