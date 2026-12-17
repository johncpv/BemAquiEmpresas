using BemAqui.BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.BuildingBlocks.Integration.Overview;

public static class IntegrationOverviewEndpoints
{
    /// <summary>
    /// <c>GET /api/v1/settings/integrations/overview</c> (ITG-02): a Central de integrações. Módulo <c>settings</c> e <c>settings.view</c>; cada cartão confere o
    /// módulo dono (liberado e habilitado em grupo do usuário) e a leitura dele no agregador. Sem segredo na resposta, mas <c>no-store</c> no navegador
    /// (situação de integração bancária e fiscal); no servidor, o resultado bruto das fontes fica 30 s por tenant (<see cref="IntegrationOverviewCache"/>).
    /// </summary>
    public static IEndpointRouteBuilder MapIntegrationOverviewEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/settings/integrations/overview", async (IIntegrationOverviewService overview, HttpContext http, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return Results.Ok(await overview.ForUserAsync(false, ct));
            })
            .RequireModule("settings").RequirePermission("settings.view").WithTags("Configurações").WithName("GetIntegrationOverview").Produces<IntegrationOverview>();
        return api;
    }
}
