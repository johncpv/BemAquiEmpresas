using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

/// <summary>
/// "Configurar" no item do orçamento (CFG-03b). Ver com <c>quotes.view</c>, aplicar/atualizar/desvincular com <c>quotes.edit</c>;
/// a permissão do configurador é conferida no serviço (a ação específica do módulo liberado), junto do 403 do módulo não liberado.
/// </summary>
internal static partial class CommercialEndpoints
{
    /// <summary>Corpo de calcular e aplicar: só o configurador e as respostas (até 16 KB; 413 acima).</summary>
    private const int ConfigurationBodyBytes = 16 * 1024;

    /// <summary>Mesmo limite de taxa do cálculo do configurador (nome da política registrada pelo módulo Configurator).</summary>
    private const string CalculatePolicy = "configurator-calculate";

    private static void MapConfiguration(RouteGroupBuilder quotes)
    {
        quotes.MapGet("/configurators", async (QuoteService service, CancellationToken ct) => Results.Ok(await service.ConfiguratorsAsync(ct)))
            .RequirePermission("quotes.view").WithName("ListQuoteConfigurators").Produces<IReadOnlyList<QuoteConfiguratorOption>>();
        quotes.MapGet("/configurators/{configuratorId:guid}", async (Guid configuratorId, QuoteService service, CancellationToken ct) =>
                (await service.ConfiguratorFormAsync(configuratorId, ct)).ToHttpResult())
            .RequirePermission("quotes.view").WithName("GetQuoteConfiguratorForm").Produces<QuoteConfiguratorForm>();
        quotes.MapPost("/{id:guid}/configuration/calculate", async (Guid id, QuoteConfigureInput input, QuoteService service, CancellationToken ct) =>
                (await service.CalculateConfigurationAsync(id, input, ct)).ToHttpResult())
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(ConfigurationBodyBytes))
            .RequirePermission("quotes.edit").RequireRateLimiting(CalculatePolicy)
            .WithName("CalculateQuoteConfiguration").Produces<QuoteConfigResult>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        quotes.MapPost("/{id:guid}/configuration/apply", async (Guid id, QuoteConfigureApplyInput input, QuoteService service, CancellationToken ct) =>
                (await service.ApplyConfigurationAsync(id, input, ct)).ToHttpResult())
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(ConfigurationBodyBytes))
            .RequirePermission("quotes.edit").RequireRateLimiting(CalculatePolicy).RequireIdempotencyKey()
            .WithName("ApplyQuoteConfiguration").Produces<QuoteDetail>().ProducesProblem(StatusCodes.Status429TooManyRequests);
        quotes.MapGet("/{id:guid}/items/{itemId:guid}/configuration/update-preview", async (Guid id, Guid itemId, QuoteService service, CancellationToken ct) =>
                (await service.ConfigurationUpdatePreviewAsync(id, itemId, ct)).ToHttpResult())
            .RequirePermission("quotes.view").WithName("PreviewQuoteConfigurationUpdate").Produces<QuoteConfigUpdatePreview>();
        quotes.MapPost("/{id:guid}/items/{itemId:guid}/configuration/update", async (Guid id, Guid itemId, VersionInput input, QuoteService service, CancellationToken ct) =>
                (await service.UpdateConfiguredItemAsync(id, itemId, input, ct)).ToHttpResult())
            .RequirePermission("quotes.edit").RequireIdempotencyKey().WithName("UpdateQuoteConfiguredItem").Produces<QuoteDetail>();
        quotes.MapPost("/{id:guid}/items/{itemId:guid}/configuration/unlink", async (Guid id, Guid itemId, VersionInput input, QuoteService service, CancellationToken ct) =>
                (await service.UnlinkConfigurationAsync(id, itemId, input, ct)).ToHttpResult())
            .RequirePermission("quotes.edit").RequireIdempotencyKey().WithName("UnlinkQuoteConfiguration").Produces<QuoteDetail>();
        quotes.MapPost("/{id:guid}/items/{itemId:guid}/configuration/request-validation", async (Guid id, Guid itemId, QuoteService service, CancellationToken ct) =>
                (await service.RequestConfigurationValidationAsync(id, itemId, ct)).ToHttpResult())
            .RequirePermission("quotes.edit").WithName("RequestQuoteConfigurationValidation").Produces<QuoteDetail>();
    }
}
