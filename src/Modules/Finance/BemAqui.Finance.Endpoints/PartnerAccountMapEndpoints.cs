using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// Mapa de contas do aplicativo parceiro (INT-13): Configurações → Integrações → Aplicativos → {aplicativo} → "Mapa de contas". Módulos <c>partner_apps</c> e
/// <c>finance</c>; ver exige <c>partner_apps.view</c> e <c>finance.view</c>; alterar, <c>partner_apps.edit</c> e <c>finance.edit</c> (CA 1). O <c>clientId</c> passa pela
/// guarda do aplicativo (404 sempre igual). Respostas <c>no-store</c>.
/// </summary>
internal static class PartnerAccountMapEndpoints
{
    public static IEndpointRouteBuilder MapPartnerAccountMap(this IEndpointRouteBuilder api)
    {
        var map = api.MapGroup("/connected-apps/partners/{clientId}/account-map").WithTags("Aplicativos conectados")
            .RequireModule(ModuleCatalog.PartnerAppsCode).RequireModule("finance")
            .RequireRateLimiting(BemAqui.BuildingBlocks.Web.ConnectedAppEndpoints.PartnerPagesRateLimitPolicy) // por usuário, como as páginas do aplicativo (INT-11 CA 27)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });

        map.MapGet(string.Empty, async (string clientId, PartnerAccountMapService service, CancellationToken ct) => (await service.GetAsync(clientId, ct)).ToHttpResult())
            .RequirePermission("partner_apps.view").RequirePermission("finance.view").WithName("GetPartnerAccountMap").Produces<PartnerAccountMapView>();
        map.MapPut("/rules", async (string clientId, PartnerMapRuleInput input, PartnerAccountMapService service, CancellationToken ct) => (await service.SaveRuleAsync(clientId, input, ct)).ToHttpResult())
            .RequirePermission("partner_apps.edit").RequirePermission("finance.edit").WithName("SavePartnerAccountRule").Produces<PartnerAccountMapView>();
        map.MapDelete("/rules/{ruleId:guid}", async (string clientId, Guid ruleId, PartnerAccountMapService service, CancellationToken ct) => (await service.DeleteRuleAsync(clientId, ruleId, ct)).ToHttpResult())
            .RequirePermission("partner_apps.edit").RequirePermission("finance.edit").WithName("DeletePartnerAccountRule").Produces<PartnerAccountMapView>();
        map.MapPut("/account-keys", async (string clientId, PartnerAccountKeyInput input, PartnerAccountMapService service, CancellationToken ct) => (await service.SaveAccountKeyAsync(clientId, input, ct)).ToHttpResult())
            .RequirePermission("partner_apps.edit").RequirePermission("finance.edit").WithName("SavePartnerAccountKey").Produces<PartnerAccountMapView>();
        map.MapDelete("/account-keys/{keyId:guid}", async (string clientId, Guid keyId, PartnerAccountMapService service, CancellationToken ct) => (await service.DeleteAccountKeyAsync(clientId, keyId, ct)).ToHttpResult())
            .RequirePermission("partner_apps.edit").RequirePermission("finance.edit").WithName("DeletePartnerAccountKey").Produces<PartnerAccountMapView>();
        map.MapPut("/default-cost-center", async (string clientId, PartnerDefaultCostCenterInput input, PartnerAccountMapService service, CancellationToken ct) => (await service.SetDefaultCostCenterAsync(clientId, input, ct)).ToHttpResult())
            .RequirePermission("partner_apps.edit").RequirePermission("finance.edit").WithName("SavePartnerDefaultCostCenter").Produces<PartnerAccountMapView>();
        map.MapPost("/use-suggestion", async (string clientId, PartnerAccountMapService service, CancellationToken ct) => (await service.UseSuggestionAsync(clientId, ct)).ToHttpResult())
            .RequirePermission("partner_apps.edit").RequirePermission("finance.edit").WithName("ApplyPartnerAccountSuggestion").Produces<PartnerAccountMapView>();
        map.MapPost("/confirm", async (string clientId, PartnerAccountMapService service, CancellationToken ct) => (await service.ConfirmAsync(clientId, ct)).ToHttpResult())
            .RequirePermission("partner_apps.edit").RequirePermission("finance.edit").WithName("ConfirmPartnerAccountMap").Produces<PartnerAccountMapView>();
        return api;
    }
}
