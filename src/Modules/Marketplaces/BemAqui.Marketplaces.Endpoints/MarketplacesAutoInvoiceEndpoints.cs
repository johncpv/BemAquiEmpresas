using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Orders;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>Autorizar (ou renovar e retomar) a emissão sem clique da conta: os tetos do dia, as falhas seguidas que pausam, o aceite e a versão aberta.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelAutoInvoiceRequest(int DailyCount, decimal DailyAmount, int FailureLimit, bool Accepted, string? TermsHash, uint Version);

/// <summary>
/// Rotas da emissão sem clique por consentimento (MKT-00p2, U-9). Ver com <c>marketplaces.view</c>. Autorizar e retomar a pausa geral exigem <c>marketplaces.edit</c>,
/// <c>fiscal.approve</c> e o 2FA no ato (efeito fiscal sem clique). Pausar e desligar (por conta e geral) exigem só <c>marketplaces.edit</c> e não pedem 2FA: parar
/// tem de ser imediato. Conta pelo id, no banco do tenant: inexistente ou de outra empresa responde 404, igual.
/// </summary>
internal static class MarketplacesAutoInvoiceEndpoints
{
    public static IEndpointRouteBuilder MapMarketplacesAutoInvoiceEndpoints(this IEndpointRouteBuilder api)
    {
        var accounts = api.MapGroup("/marketplaces/accounts").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapGet("/{id:guid}/auto-invoice", async (Guid id, ChannelAutoInvoiceService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelAutoInvoice").Produces<ChannelAutoInvoiceView>();
        accounts.MapPut("/{id:guid}/auto-invoice", async (Guid id, ChannelAutoInvoiceRequest request, ChannelAutoInvoiceService service, CancellationToken ct) =>
                (await service.GrantAsync(id, new ChannelAutoInvoiceInput(request.DailyCount, request.DailyAmount, request.FailureLimit, request.Accepted, request.TermsHash, request.Version), ct))
                .ToHttpResult())
            .RequirePermission("marketplaces.edit").RequirePermission("fiscal.approve").RequireRecentTwoFactor()
            .WithName("AuthorizeChannelAutoInvoice").Produces<ChannelAutoInvoiceView>();
        accounts.MapPost("/{id:guid}/auto-invoice/pause", async (Guid id, ChannelAutoInvoiceService service, CancellationToken ct) => (await service.PauseAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("PauseChannelAutoInvoice").Produces<ChannelAutoInvoiceView>();
        accounts.MapPost("/{id:guid}/auto-invoice/revoke", async (Guid id, ChannelAutoInvoiceService service, CancellationToken ct) => (await service.RevokeAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("RevokeChannelAutoInvoice").Produces<ChannelAutoInvoiceView>();

        var general = api.MapGroup("/marketplaces/auto-invoice").WithTags("Canais de venda").RequireModule("marketplaces");
        general.MapGet("/", async (ChannelAutoInvoiceService service, CancellationToken ct) => Results.Ok(await service.GeneralAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelAutoInvoiceGeneral").Produces<ChannelAutoInvoiceGeneralView>();
        general.MapPost("/pause", async (ChannelAutoInvoiceService service, CancellationToken ct) => (await service.PauseAllAsync(ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("PauseAllChannelAutoInvoice").Produces<ChannelAutoInvoiceGeneralView>();
        general.MapPost("/resume", async (ChannelAutoInvoiceService service, CancellationToken ct) => (await service.ResumeAllAsync(ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequirePermission("fiscal.approve").RequireRecentTwoFactor()
            .WithName("ResumeAllChannelAutoInvoice").Produces<ChannelAutoInvoiceGeneralView>();
        return api;
    }
}
