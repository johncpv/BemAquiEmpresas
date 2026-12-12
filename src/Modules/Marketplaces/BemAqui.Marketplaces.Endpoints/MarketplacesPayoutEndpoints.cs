using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Marketplaces.Application.Payouts;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Endpoints;

/// <summary>"Onde o dinheiro cai" e "Tolerância por pedido" (MKT-00m1 CA 10). <c>Version</c> é a da conta lida pela tela.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PayoutSettingsRequest(Guid? ReceivingAccountId, decimal TolerancePerOrder, uint Version);

/// <summary>
/// Rotas dos Repasses (MKT-00m1), todas com as três camadas. Ver com <c>marketplaces.view</c>; enviar o arquivo e pedir a leitura com <c>marketplaces.edit</c>; os
/// parâmetros com <c>marketplaces.edit</c> e <c>finance.edit</c> (decidido no serviço). Ids vêm da rota e são procurados no banco do tenant (404 fora dele). Nenhuma
/// rota aceita no corpo valor, tipo de liberação ou id de título: o casamento é sempre refeito na fonte (CA 18).
/// </summary>
internal static class MarketplacesPayoutEndpoints
{
    /// <summary>Teto do corpo do envio: o teto do arquivo da plataforma mais o envelope do multipart.</summary>
    private const long UploadLimit = 5L * 1024 * 1024 + 64 * 1024;

    public static IEndpointRouteBuilder MapMarketplacesPayoutEndpoints(this IEndpointRouteBuilder api)
    {
        var payouts = api.MapGroup("/marketplaces/payouts").WithTags("Canais de venda").RequireModule("marketplaces");
        payouts.MapGet("/overview", async (ChannelPayoutQueries queries, CancellationToken ct) => Results.Ok(await queries.OverviewAsync(ct)))
            .RequirePermission("marketplaces.view").WithName("GetChannelPayoutOverview").Produces<PayoutOverviewDto>();
        payouts.MapGet("/weeks", async (DateOnly? from, DateOnly? to, Guid? accountId, ChannelPayoutQueries queries, CancellationToken ct) =>
                (await queries.WeeksAsync(from, to, accountId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelPayoutWeeks").Produces<IReadOnlyList<PayoutWeekRow>>();
        payouts.MapGet(string.Empty, async (Guid? accountId, DateOnly? week, string? situation, int? page, int? pageSize, ChannelPayoutQueries queries, CancellationToken ct) =>
                (await queries.ListAsync(accountId, week, situation, new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize), ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelPayouts").Produces<PayoutListPage>();
        payouts.MapGet("/forecast", async (DateOnly? from, DateOnly? to, Guid? accountId, ChannelPayoutQueries queries, CancellationToken ct) =>
                (await queries.ForecastAsync(from, to, accountId, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("ListChannelPayoutForecast").Produces<IReadOnlyList<PayoutForecastRow>>();
        payouts.MapGet("/{id:guid}", async (Guid id, ChannelPayoutQueries queries, CancellationToken ct) => (await queries.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelPayout").Produces<PayoutDetailDto>();

        var accounts = api.MapGroup("/marketplaces/accounts").WithTags("Canais de venda").RequireModule("marketplaces");
        accounts.MapPost("/{id:guid}/payouts/file", async (Guid id, IFormFile file, ChannelPayoutUploads uploads, IOptions<PayoutOptions> options, CancellationToken ct) =>
                await ReadFileAsync(file, options.Value.MaxFileBytes, ct) is { } content
                    ? (await uploads.UploadAsync(id, file.FileName, content, ct)).ToHttpResult()
                    : TooLarge(options.Value.MaxFileBytes).ToProblem())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesSheetPolicy.Name).DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(UploadLimit), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = UploadLimit, ValueCountLimit = 8, MultipartHeadersLengthLimit = 8192 })
            .WithName("UploadChannelPayoutFile").Produces<PayoutImportResult>();
        accounts.MapPost("/{id:guid}/payouts/import", async (Guid id, ChannelPayoutQueries queries, CancellationToken ct) => (await queries.ImportNowAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").RequireRateLimiting(MarketplacesImportPolicy.Name).WithName("ImportChannelPayouts").Produces<PayoutImportRequestedDto>();
        accounts.MapGet("/{id:guid}/payout-settings", async (Guid id, ChannelPayoutQueries queries, CancellationToken ct) => (await queries.SettingsAsync(id, ct)).ToHttpResult())
            .RequirePermission("marketplaces.view").WithName("GetChannelPayoutSettings").Produces<PayoutSettingsDto>();
        accounts.MapPut("/{id:guid}/payout-settings", async (Guid id, PayoutSettingsRequest request, ChannelPayoutQueries queries, CancellationToken ct) =>
                (await queries.SaveSettingsAsync(id, new PayoutSettingsInput(request.ReceivingAccountId, request.TolerancePerOrder, request.Version), ct)).ToHttpResult())
            .RequirePermission("marketplaces.edit").WithName("SaveChannelPayoutSettings").Produces<PayoutSettingsDto>();
        return api;
    }

    private static Error TooLarge(long max) =>
        Error.Validation("payout_file_size", $"O arquivo precisa ter até {max / 1024 / 1024} MB e não pode estar vazio.");

    /// <summary>Lê o arquivo em memória até o teto; passou, nulo (o nome só vira o nome do anexo, já limpo pela triagem).</summary>
    private static async Task<byte[]?> ReadFileAsync(IFormFile file, long max, CancellationToken ct)
    {
        if (file.Length > max)
        {
            return null;
        }

        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > max)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
