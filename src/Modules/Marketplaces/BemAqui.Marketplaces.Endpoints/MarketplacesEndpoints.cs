using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Web;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Marketplaces.Application;
using BemAqui.Marketplaces.Application.Health;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Notices;
using BemAqui.Marketplaces.Application.Queue;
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

/// <summary>Avisos por e-mail da conta (MKT-00d2 CA 11). <c>Version</c> é a da conta lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelAccountEmailNoticesRequest(bool SoldWithoutStock, bool ShippingDeadline, uint Version)
{
    internal ChannelAccountEmailNoticesInput ToInput() => new(SoldWithoutStock, ShippingDeadline, Version);
}

/// <summary>MKT-01d: "Origem do estoque" no canal (vazio tira a escolha).</summary>
public sealed record ChannelAccountStockOriginRequest(string? StockOriginId, uint Version)
{
    internal ChannelAccountStockOriginInput ToInput() => new(StockOriginId, Version);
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
        accounts.MapPut("/{id:guid}/email-notices", async (Guid id, ChannelAccountEmailNoticesRequest request, ChannelAccountService service, CancellationToken ct) =>
                (await service.UpdateEmailNoticesAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("UpdateChannelAccountEmailNotices").Produces<ChannelAccountDetail>();
        accounts.MapPut("/{id:guid}/stock-origin", async (Guid id, ChannelAccountStockOriginRequest request, ChannelAccountService service, CancellationToken ct) =>
                (await service.UpdateStockOriginAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("UpdateChannelAccountStockOrigin").Produces<ChannelAccountDetail>();
        accounts.MapPost("/{id:guid}/pause", async (Guid id, ChannelAccountVersionRequest request, ChannelAccountService service, CancellationToken ct) =>
                (await service.PauseAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("PauseChannelAccount").Produces<ChannelAccountDetail>();
        accounts.MapPost("/{id:guid}/resume", async (Guid id, ChannelAccountVersionRequest request, ChannelAccountService service, CancellationToken ct) =>
                (await service.ResumeAsync(id, request.ToInput(), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("ResumeChannelAccount").Produces<ChannelAccountDetail>();

        // Anúncios (MKT-00e1): lista e detalhe com marketplaces.view; "Importar anúncios" com marketplaces.edit e limite de taxa por usuário (CA 9).
        // A conta e o anúncio vêm do id da URL, no banco do tenant: de outra empresa, de outra conta ou inexistente, 404 (IDOR).
        accounts.MapGet("/{id:guid}/listings", async (
                Guid id, string? q, string? status, bool? @new, bool? removed, string? tab, bool? adoptable, int? page, int? pageSize, ListingService service,
                CancellationToken ct) =>
                (await service.ListAsync(id, new ListingFilter(q, status, @new == true, removed == true, tab) { OnlyAdoptable = adoptable == true },
                    new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelListings").Produces<ListingsPageDto>();
        accounts.MapGet("/{id:guid}/listings/{listingId:guid}", async (Guid id, Guid listingId, ListingService service, CancellationToken ct) =>
                (await service.GetAsync(id, listingId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelListing").Produces<ListingDto>();
        accounts.MapPost("/{id:guid}/listings/import", async (Guid id, ListingService service, CancellationToken ct) => (await service.ImportAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesImportPolicy.Name).WithName("ImportChannelListings").Produces<ImportRequestedDto>();

        // Avisos da conta (MKT-00c2 CA 20): leitura própria do módulo, sem corpo (não há corpo guardado); "Processar de novo" do aviso parado com
        // marketplaces.edit. A conta vem do id da URL no banco do tenant: de outra empresa ou inexistente, 404 (IDOR). As rotas de Configurações não mudam.
        accounts.MapGet("/{id:guid}/notices", async (Guid id, int? page, int? pageSize, ChannelNoticeService service, CancellationToken ct) =>
                (await service.ListAsync(id, new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelAccountNotices").Produces<ChannelNoticesPageDto>();
        accounts.MapPost("/{id:guid}/notices/{noticeId:guid}/reprocess", async (Guid id, Guid noticeId, ChannelNoticeService service, CancellationToken ct) =>
                (await service.ReprocessAsync(id, noticeId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("ReprocessChannelAccountNotice");

        // Fila de chamadas (MKT-00d1): o detalhe e "Reenviar" do pedido e "Tentar agora" da conta; a tela é a Saúde da integração (MKT-00d2).
        var requests = api.MapGroup("/marketplaces/sync-requests").WithTags("Canais de venda").RequireModule("marketplaces");
        requests.MapGet("/{id:guid}", async (Guid id, SyncQueueService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetSyncRequest").Produces<SyncRequestDetail>();
        requests.MapPost("/{id:guid}/resend", async (Guid id, SyncQueueService service, CancellationToken ct) => (await service.ResendAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("ResendSyncRequest").Produces<SyncRequestDetail>();
        accounts.MapPost("/{id:guid}/sync-now", async (Guid id, SyncQueueService service, CancellationToken ct) => (await service.RunNowAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesRetryPolicy.Name).WithName("SyncChannelAccountNow").Produces<int>();
        // Saúde da integração (MKT-00d2): só lê, um bloco por rota (erro num não derruba os outros); só tipos, contagens, horários e códigos.
        var health = api.MapGroup("/marketplaces/health").WithTags("Canais de venda").RequireModule("marketplaces");
        health.MapGet(string.Empty, async (ChannelHealthReader reader, CancellationToken ct) => Results.Ok(await reader.SummaryAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelHealthSummary").Produces<IReadOnlyList<HealthSummaryItem>>();
        health.MapGet("/queue", async (ChannelHealthReader reader, CancellationToken ct) => Results.Ok(await reader.QueueAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelHealthQueue").Produces<IReadOnlyList<HealthQueueItem>>();
        health.MapGet("/failures", async (ChannelHealthReader reader, CancellationToken ct) => Results.Ok(await reader.FailuresAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelHealthFailures").Produces<IReadOnlyList<HealthFailureItem>>();
        health.MapGet("/access", async (ChannelHealthReader reader, CancellationToken ct) => Results.Ok(await reader.AccessAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelHealthAccess").Produces<IReadOnlyList<HealthAccessItem>>();
        // MKT-01b CA 13: "Números do dia", avisos recebidos e recuperados pela conferência (só contagens).
        health.MapGet("/notices", async (ChannelHealthReader reader, CancellationToken ct) => Results.Ok(await reader.NoticesTodayAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelHealthNotices").Produces<IReadOnlyList<HealthNoticesItem>>();
        api.MapMarketplacesAuthorizationEndpoints();
        api.MapMarketplacesLinkEndpoints();
        api.MapMarketplacesDraftEndpoints();
        api.MapMarketplacesListingEditEndpoints();
        api.MapMarketplacesAdoptionEndpoints();
        api.MapMarketplacesBatchEndpoints();
        api.MapMarketplacesOrderEndpoints();
        api.MapMarketplacesInvoiceEndpoints();
        api.MapMarketplacesAutoInvoiceEndpoints();
        api.MapMarketplacesStockEndpoints();
        api.MapMarketplacesStockSendEndpoints();
        api.MapMarketplacesPriceEndpoints();
        api.MapMarketplacesFeeEndpoints();
        api.MapMarketplacesResultEndpoints();
        api.MapMarketplacesPayoutEndpoints();
        return api;
    }
}
