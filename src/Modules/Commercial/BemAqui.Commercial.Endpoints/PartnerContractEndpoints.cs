using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

/// <summary>Acordo comercial vigente do contrato (INT-07b CA 0): referência (código do aplicativo), início e fim.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerAgreementBody(string? Reference, DateOnly? StartsOn = null, DateOnly? EndsOn = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerSubscriptionItemBody(string? ItemCode, decimal? UnitPrice, int? Quantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerSubscriptionBody(string? ExternalId, int? BillingDay, DateOnly? StartsOn = null, List<PartnerSubscriptionItemBody>? Items = null, bool? BillingByErp = null);

/// <summary>
/// Contrato externo (INT-07b CA 1 e 3). Só estes campos existem: não há orçamento, marco, etapa, hora nem aditivo, e campo desconhecido é recusado. <c>Status</c>:
/// <c>active</c> (padrão) ou <c>ended</c>.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerContractBody(
    string? PartyExternalId, string? Title, DateOnly? StartsOn, DateOnly? EndsOn = null, string? Category = null, PartnerAgreementBody? Agreement = null, string? Status = null,
    List<PartnerSubscriptionBody>? Subscriptions = null);

/// <summary>
/// Contrato externo pela API dos aplicativos parceiros (INT-07b, contrato <c>partner-finance-v1</c>): <c>PUT /contracts/{externalId}</c> com
/// <c>projects.register_external</c> e <c>GET /contracts/{externalId}</c> com <c>projects.view</c>. O <c>externalId</c> é por aplicativo e empresa; o de outro aplicativo
/// responde 404 igual ao inexistente. Nunca devolve o id do ERP.
/// </summary>
internal static class PartnerContractEndpoints
{
    public static void MapPartnerContracts(this IEndpointRouteBuilder api)
    {
        var contracts = api.MapIntegrationGroup(AppContracts.PartnerFinanceV1).MapGroup("/contracts");
        contracts.MapPut("/{externalId}", PutAsync).RequirePermission("projects.register_external").RequireIdempotencyKey().WithName("IntegrationPutContract")
            .Produces<PartnerContractView>().Produces<PartnerContractView>(StatusCodes.Status201Created);
        contracts.MapGet("/{externalId}", GetAsync).RequirePermission("projects.view").WithName("IntegrationGetContract").Produces<PartnerContractView>();
    }

    private static async Task<IResult> PutAsync(string externalId, PartnerContractBody body, PartnerContractService service, CancellationToken ct)
    {
        if (PartnerContractService.ValidateExternalId(externalId) is { } invalidId)
        {
            return invalidId.ToProblem();
        }

        var input = new PartnerContractInput(
            body?.PartyExternalId, body?.Title, body?.StartsOn, body?.EndsOn, body?.Category,
            body?.Agreement is { } a ? new PartnerAgreementInput(a.Reference, a.StartsOn, a.EndsOn) : null, body?.Status,
            body?.Subscriptions?.Select(s => new PartnerSubscriptionInput(s?.ExternalId, s?.BillingDay, s?.StartsOn,
                s?.Items?.Select(i => new PartnerSubscriptionItemInput(i?.ItemCode, i?.UnitPrice, i?.Quantity)).ToList(), s?.BillingByErp)).ToList());
        var result = await service.UpsertAsync(externalId, input, ct);
        if (result.IsFailure)
        {
            return result.Error!.ToProblem();
        }

        var outcome = result.Value;
        if (await service.FindAsync(externalId, ct) is not { } found)
        {
            return IntegrationApi.NotFound();
        }

        var view = found.View with { Outcome = outcome.Status.ToString().ToLowerInvariant() };
        return outcome.Status == PartnerContractStatus.Created ? Results.Created("/api/v1/integration/contracts/" + Uri.EscapeDataString(externalId), view) : Results.Ok(view);
    }

    private static async Task<IResult> GetAsync(string externalId, PartnerContractService service, IAuditWriter audit, CancellationToken ct)
    {
        if (await service.FindAsync(externalId, ct) is not { } found)
        {
            return IntegrationApi.NotFound();
        }

        await audit.RecordReadAsync("Contract", found.ContractId.ToString(), ct);
        return Results.Ok(found.View);
    }
}
