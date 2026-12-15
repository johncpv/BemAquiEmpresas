using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application.PartnerHealth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// Saúde da integração (INT-15): Configurações → Integrações → Aplicativos → {aplicativo} → "Saúde". Ver exige <c>partner_apps.view</c> (os valores saem só com
/// <c>finance.view</c>, conferido no serviço); o prazo do lote exige <c>partner_apps.edit</c> e <c>finance.edit</c>. O <c>clientId</c> passa pela guarda do aplicativo
/// (404 igual). Leitura não audita; o prazo vai pela entidade auditada. Respostas <c>no-store</c>.
/// </summary>
internal static class PartnerHealthEndpoints
{
    public static IEndpointRouteBuilder MapPartnerHealth(this IEndpointRouteBuilder api)
    {
        var health = api.MapGroup("/connected-apps/partners/{clientId}/health").WithTags("Aplicativos conectados")
            .RequireModule(ModuleCatalog.PartnerAppsCode)
            .RequireRateLimiting(BemAqui.BuildingBlocks.Web.ConnectedAppEndpoints.PartnerPagesRateLimitPolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });

        health.MapGet(string.Empty, async (string clientId, PartnerHealthService service, CancellationToken ct) => (await service.GetAsync(clientId, ct)).ToHttpResult())
            .RequirePermission("partner_apps.view").WithName("GetPartnerHealth").Produces<PartnerHealthView>();
        health.MapPut("/settings", async (string clientId, PartnerHealthSettingsInput input, PartnerHealthService service, CancellationToken ct) =>
                (await service.SaveSettingsAsync(clientId, input, ct)).ToHttpResult())
            .RequireModule("finance").RequirePermission("partner_apps.edit").RequirePermission("finance.edit").WithName("SavePartnerHealthSettings").Produces<PartnerHealthView>();
        return api;
    }
}
