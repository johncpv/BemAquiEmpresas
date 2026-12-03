using BemAqui.BuildingBlocks.Web;
using BemAqui.Configurator.Domain.RuleKinds;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Configurator.Endpoints;

/// <summary>Rotas do Configurador de produto, todas com as três camadas de acesso (módulo liberado, módulo no grupo e ação marcada).</summary>
internal static class ConfiguratorEndpoints
{
    public static IEndpointRouteBuilder MapConfiguratorEndpoints(this IEndpointRouteBuilder api)
    {
        var configurator = api.MapGroup("/configurator").WithTags("Configurador").RequireModule("configurator");

        // CFG-01c CA 30: conteúdo estático do produto (igual para todo tenant), sem dado do tenant e sem custo; o front monta os formulários daqui.
        configurator.MapGet("/rule-kinds", (HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "private, max-age=600";
                return Results.Ok(RuleGeneratorRegistry.Default.Describe());
            })
            .RequirePermission("configurator.view").WithName("ListRuleKinds").Produces<RuleKindsDescription>();
        return api;
    }
}
