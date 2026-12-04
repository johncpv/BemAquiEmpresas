using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>Editar os parâmetros da conta (MKT-00a CA 15). <c>Version</c> é a da conta lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelAccountParametersRequest(string? Label, Guid? StoreId, Guid? StockLocationId, uint Version)
{
    internal ChannelAccountParametersInput ToInput() => new(Label, StoreId, StockLocationId, Version);
}

/// <summary>Pausar ou retomar a conta (CA 16). <c>Version</c> é a da conta lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelAccountVersionRequest(uint Version)
{
    internal ChannelAccountVersionInput ToInput() => new(Version);
}

/// <summary>
/// Rotas de Canais de venda, todas com as três camadas (módulo liberado, módulo no grupo e ação marcada). Ver com <c>marketplaces.view</c>; parâmetros,
/// pausar e retomar com <c>marketplaces.edit</c>. A conta é conferida pelo id da URL no banco do tenant: de outro tenant ou inexistente, 404 (IDOR).
/// </summary>
internal static class MarketplacesEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesEndpoints(this IEndpointRouteBuilder api)
    {
        var accounts = api.MapGroup("/marketplaces/accounts").WithTags("Canais de venda").RequireModule("marketplaces");

        accounts.MapGet(string.Empty, async (ChannelAccountService service, CancellationToken ct) => Results.Ok(await service.ListAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("ListChannelAccounts").Produces<IReadOnlyList<ChannelAccountSummary>>();
        accounts.MapGet("/options", async (ChannelAccountService service, CancellationToken ct) => Results.Ok(await service.OptionsAsync(ct)))
            .RequirePermission("marketplaces.edit").WithName("ChannelAccountOptions").Produces<ChannelAccountOptions>();
        accounts.MapGet("/{id:guid}", async (Guid id, ChannelAccountService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelAccount").Produces<ChannelAccountDetail>();
        accounts.MapPut("/{id:guid}/parameters", async (Guid id, ChannelAccountParametersRequest request, ChannelAccountService service, CancellationToken ct) =>
                (await service.UpdateParametersAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("UpdateChannelAccountParameters").Produces<ChannelAccountDetail>();
        accounts.MapPost("/{id:guid}/pause", async (Guid id, ChannelAccountVersionRequest request, ChannelAccountService service, CancellationToken ct) =>
                (await service.PauseAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("PauseChannelAccount").Produces<ChannelAccountDetail>();
        accounts.MapPost("/{id:guid}/resume", async (Guid id, ChannelAccountVersionRequest request, ChannelAccountService service, CancellationToken ct) =>
                (await service.ResumeAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ResumeChannelAccount").Produces<ChannelAccountDetail>();
        return api;
    }
}
