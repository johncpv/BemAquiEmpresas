using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// "Cobranças de assinaturas" (REC-01b CA 13): lista e alerta com <c>finance.view</c>; "Tentar de novo", "Enviar sem boleto" e os parâmetros com
/// <c>finance.edit</c> (a conta de receita também com <c>finance.approve</c>, no serviço). Além do <c>finance</c> do grupo, exige o módulo
/// <c>subscriptions</c> liberado (403 <c>module_not_released</c>).
/// </summary>
internal static partial class FinanceEndpoints
{
    private const string SubscriptionsModule = "subscriptions";

    private static void MapSubscriptionInvoices(RouteGroupBuilder group)
    {
        group.AddEndpointFilter(async (context, next) =>
            ModuleEndpoints.IsReleased(context.HttpContext, SubscriptionsModule) ? await next(context) : ModuleEndpoints.NotReleased(SubscriptionsModule));
        group.MapGet(string.Empty, async (Guid? partyId, DateOnly? competence, bool? pendingOnly, int? page, int? pageSize, SubscriptionBillingService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(new SubscriptionInvoiceQuery(partyId, competence, pendingOnly), new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)))
            .RequirePermission("finance.view").WithName("ListSubscriptionInvoices").Produces<PagedList<SubscriptionInvoiceRow>>();
        group.MapGet("/summary", async (SubscriptionBillingService service, CancellationToken ct) => Results.Ok(await service.SummaryAsync(ct)))
            .RequirePermission("finance.view").WithName("GetSubscriptionBillingSummary").Produces<SubscriptionBillingSummary>();
        group.MapPost("/{id:guid}/retry", async (Guid id, SubscriptionBillingService service, CancellationToken ct) => (await service.RetryAsync(id, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("RetrySubscriptionInvoiceBilling").Produces<SubscriptionInvoiceActionResult>();
        group.MapPost("/{id:guid}/send-without-slip", async (Guid id, SubscriptionNoticeInput input, SubscriptionBillingService service, CancellationToken ct) =>
                (await service.SendWithoutSlipAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("SendSubscriptionInvoiceWithoutSlip").Produces<SubscriptionInvoiceActionResult>();
        // REC-01c CA 8: "Gerar competência agora" para um mês específico, com a mesma trava de cobertura do job.
        group.MapPost("/generate", async (GenerateCompetenceInput input, SubscriptionInvoiceService service, CancellationToken ct) => (await service.GenerateNowAsync(input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").RequireIdempotencyKey().WithName("GenerateSubscriptionCompetence").Produces<GeneratedCompetence>();
        group.MapGet("/settings", async (SubscriptionSettingsService service, CancellationToken ct) => Results.Ok(await service.GetAsync(ct)))
            .RequirePermission("finance.view").WithName("GetSubscriptionBillingSettings").Produces<SubscriptionSettings>();
        group.MapPut("/settings", async (SubscriptionSettingsInput input, SubscriptionSettingsService service, CancellationToken ct) => (await service.UpdateAsync(input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("UpdateSubscriptionBillingSettings").Produces<SubscriptionSettings>();
    }
}
