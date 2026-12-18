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

        // ITG-06: "Baixar roteiro" de um checklist da Central, em PDF. A mesma leitura da Central (settings.view) e, no serviço, o mesmo cartão filtrado para
        // quem baixa (módulo dono liberado e habilitado em grupo, leitura do cartão). Inter por conta (subjectId é a linha do cartão; outra conta, 404).
        // Sem rota anônima: o arquivo é que é repassado (decisão 1 do PO). Attachment com nome sanitizado e no-store.
        api.MapGet("/settings/integrations/{key}/roadmap-pdf", async (string key, Guid? subjectId, IntegrationRoadmapService roadmap, HttpContext http, CancellationToken ct) =>
            {
                var result = await roadmap.PdfAsync(key, subjectId, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                Attachments.AttachmentEndpoints.ApplyDownloadHeaders(http.Response);
                return Results.File(result.Value.Content, "application/pdf", result.Value.FileName);
            })
            .RequireModule("settings").RequirePermission("settings.view").RequireRateLimiting(IntegrationRoadmapService.RateLimitPolicy).WithTags("Configurações")
            .WithName("DownloadIntegrationRoadmapPdf").Produces(StatusCodes.Status200OK, contentType: "application/pdf").ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return api;
    }
}
