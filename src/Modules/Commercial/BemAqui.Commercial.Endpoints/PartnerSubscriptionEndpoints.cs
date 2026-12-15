using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerUsageItemBody(string? ItemCode, int? Quantity);

/// <summary>
/// Uso da assinatura no mês calendário (REC-01g CA 2): <c>competence</c> <c>AAAA-MM</c>, <c>items[]</c> com <c>itemCode</c> e a quantidade inteira e, quando o código
/// da assinatura se repete em mais de um contrato do aplicativo, o <c>contractExternalId</c>. Campo desconhecido é recusado.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerUsageBody(string? Competence, List<PartnerUsageItemBody>? Items, string? ContractExternalId = null);

/// <summary>
/// Uso da assinatura pela API dos aplicativos parceiros (REC-01g, contrato <c>partner-finance-v1</c>): <c>POST /subscriptions/{externalId}/usage</c> com
/// <c>subscriptions.edit</c> e <c>Idempotency-Key</c>; <c>GET /subscriptions/{externalId}</c> com <c>subscriptions.view</c>. Só assinatura de contrato do próprio
/// aplicativo (o de outro responde o mesmo 404). Nunca devolve o id do ERP.
/// </summary>
internal static class PartnerSubscriptionEndpoints
{
    public static void MapPartnerSubscriptions(this IEndpointRouteBuilder api)
    {
        var subscriptions = api.MapIntegrationGroup(AppContracts.PartnerFinanceV1).MapGroup("/subscriptions");
        subscriptions.MapPost("/{externalId}/usage", PostUsageAsync).RequirePermission("subscriptions.edit").RequireIdempotencyKey().WithName("IntegrationPostSubscriptionUsage")
            .Produces<PartnerUsageView>();
        subscriptions.MapGet("/{externalId}", GetAsync).RequirePermission("subscriptions.view").WithName("IntegrationGetSubscription").Produces<PartnerSubscriptionDetailView>();
    }

    private static async Task<IResult> PostUsageAsync(string externalId, PartnerUsageBody body, SubscriptionUsageService service, CancellationToken ct)
    {
        var input = new PartnerUsageInput(body?.ContractExternalId, body?.Competence, body?.Items?.Select(i => new PartnerUsageItemInput(i?.ItemCode, i?.Quantity)).ToList());
        var result = await service.ReportFromAppAsync(externalId, input, ct);
        return result.IsFailure ? result.Error!.ToProblem() : Results.Ok(result.Value);
    }

    private static async Task<IResult> GetAsync(string externalId, string? contractExternalId, SubscriptionUsageService service, IAuditWriter audit, CancellationToken ct)
    {
        var found = await service.FindForAppAsync(externalId, contractExternalId, ct);
        if (found.IsFailure)
        {
            // Revisão B1: o código repetido em mais de um contrato responde o 422 do contractExternalId; o resto, o 404 de sempre.
            return found.Error!.Type == BemAqui.SharedKernel.ErrorType.Validation ? found.Error.ToProblem() : IntegrationApi.NotFound();
        }

        await audit.RecordReadAsync("ContractSubscription", found.Value.SubscriptionId.ToString(), ct);
        return Results.Ok(found.Value.View);
    }
}
