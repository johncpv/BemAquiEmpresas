using BemAqui.BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.BuildingBlocks.Terms;

/// <summary>
/// Configurações → Termos e condições (COM-10a): módulo <c>settings</c>; ver, sugestões e prévia com <c>settings.view</c>; criar, editar, padrão e
/// excluir com <c>settings.edit</c> (o módulo não tem <c>delete</c>; excluir é lógico e não mexe em documento). Nenhuma ação nova.
/// </summary>
public static class TermsTemplateEndpoints
{
    public static IEndpointRouteBuilder MapTermsTemplateEndpoints(this IEndpointRouteBuilder api)
    {
        var routes = api.MapGroup("/settings/terms-templates").WithTags("Configurações").RequireModule("settings");
        routes.MapGet(string.Empty, async (string? documentType, TermsTemplateService service, CancellationToken ct) => Results.Ok(await service.ListAsync(documentType, ct)))
            .RequirePermission("settings.view").WithName("ListTermsTemplates").Produces<IReadOnlyList<TermsTemplateSummary>>();
        routes.MapGet("/catalog", (TermsTemplateService service) => Results.Ok(service.Catalog()))
            .RequirePermission("settings.view").WithName("GetTermsCatalog").Produces<TermsCatalogView>();
        routes.MapGet("/suggestions", (TermsTemplateService service) => Results.Ok(service.Suggestions()))
            .RequirePermission("settings.view").WithName("ListTermsSuggestions").Produces<IReadOnlyList<TermsSuggestionView>>();
        routes.MapPost("/preview", (TermsPreviewInput input) => TermsTemplateService.Preview(input).ToHttpResult())
            .RequirePermission("settings.view").WithName("PreviewTermsTemplate").Produces<TermsPreview>();
        routes.MapGet("/{id:guid}", async (Guid id, TermsTemplateService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("settings.view").WithName("GetTermsTemplate").Produces<TermsTemplateDetail>();
        routes.MapPost(string.Empty, async (TermsTemplateInput input, TermsTemplateService service, CancellationToken ct) =>
                (await service.CreateAsync(input, ct)).ToHttpResult(saved => Results.Created("/api/v1/settings/terms-templates/" + saved.Id, saved)))
            .RequirePermission("settings.edit").WithName("CreateTermsTemplate").Produces<TermsTemplateDetail>(StatusCodes.Status201Created);
        routes.MapPut("/{id:guid}", async (Guid id, TermsTemplateUpdate input, TermsTemplateService service, CancellationToken ct) => (await service.UpdateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("settings.edit").WithName("UpdateTermsTemplate").Produces<TermsTemplateDetail>();
        routes.MapPost("/{id:guid}/default", async (Guid id, TermsTemplateVersionInput input, TermsTemplateService service, CancellationToken ct) =>
                (await service.SetDefaultAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("settings.edit").WithName("SetDefaultTermsTemplate").Produces<TermsTemplateDetail>();
        routes.MapDelete("/{id:guid}", async (Guid id, uint version, TermsTemplateService service, CancellationToken ct) => (await service.DeleteAsync(id, version, ct)).ToHttpResult())
            .RequirePermission("settings.edit").WithName("DeleteTermsTemplate");
        return api;
    }
}
