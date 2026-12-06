using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application.PartnerSettlement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// Lote de liquidação diário (INT-14a). Para o aplicativo parceiro (contrato <c>partner-finance-v1</c>): <c>POST /integration/settlement-batches</c> com
/// <c>finance.create</c> e <c>Idempotency-Key</c> (até 256 KB) e <c>GET /integration/settlement-batches/{externalId}</c> com <c>finance.view</c>; o lote de outro
/// aplicativo responde 404 igual ao inexistente. Para a pessoa: Financeiro → Liquidações do aplicativo com <c>finance.view</c> (CA 8) e, na conta de gateway sem
/// extrato, "Conferido sem extrato" com <c>finance.approve</c> (INT-14b CA 6).
/// </summary>
internal static class SettlementBatchEndpoints
{
    public const int MaxBodyBytes = 256 * 1024;

    public static IEndpointRouteBuilder MapSettlementBatches(this IEndpointRouteBuilder api)
    {
        var integration = api.MapIntegrationGroup(AppContracts.PartnerFinanceV1).MapGroup("/settlement-batches");
        integration.MapPost(string.Empty, async (PartnerSettlementBatchBody body, SettlementBatchService service, CancellationToken ct) =>
            {
                var result = await service.ReceiveAsync(body, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                var (outcome, view) = result.Value;
                view = view with { Result = outcome.ToString().ToLowerInvariant() };
                return outcome == SettlementBatchOutcome.Created
                    ? Results.Created("/api/v1/integration/settlement-batches/" + Uri.EscapeDataString(view.ExternalId), view)
                    : Results.Ok(view);
            })
            .RequirePermission("finance.create").RequireIdempotencyKey().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
            .WithName("IntegrationPostSettlementBatch").Produces<PartnerSettlementBatchView>().Produces<PartnerSettlementBatchView>(StatusCodes.Status201Created);
        integration.MapGet("/{externalId}", async (string externalId, SettlementBatchService service, CancellationToken ct) =>
                await service.FindAsync(externalId, ct) is { } view ? Results.Ok(view) : IntegrationApi.NotFound())
            .RequirePermission("finance.view").WithName("IntegrationGetSettlementBatch").Produces<PartnerSettlementBatchView>();

        var screen = api.MapGroup("/finance/settlement-batches").WithTags("Financeiro").RequireModule("finance")
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });
        screen.MapGet(string.Empty, async (Guid? bankAccountId, DateOnly? from, DateOnly? to, int? page, int? pageSize, SettlementBatchQueries queries, CancellationToken ct) =>
                Results.Ok(await queries.ListAsync(bankAccountId, from, to, new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)))
            .RequirePermission("finance.view").WithName("ListSettlementBatches").Produces<PagedList<SettlementBatchRow>>();
        screen.MapGet("/{id:guid}", async (Guid id, SettlementBatchQueries queries, CancellationToken ct) => (await queries.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("finance.view").WithName("GetSettlementBatch").Produces<SettlementBatchDetail>();

        // INT-14b CA 6: conta de gateway sem extrato, conferida por quem aprova, com motivo (auditado).
        screen.MapPost("/{id:guid}/checked-without-statement", async (Guid id, CheckWithoutStatementInput input, SettlementBatchCheckService service, CancellationToken ct) =>
                (await service.CheckAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.approve").WithName("CheckSettlementBatchWithoutStatement").Produces<SettlementBatchRow>();
        screen.MapPost("/{id:guid}/checked-without-statement/undo", async (Guid id, UncheckWithoutStatementInput input, SettlementBatchCheckService service, CancellationToken ct) =>
                (await service.UncheckAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.approve").WithName("UncheckSettlementBatchWithoutStatement").Produces<SettlementBatchRow>();
        return api;
    }
}
