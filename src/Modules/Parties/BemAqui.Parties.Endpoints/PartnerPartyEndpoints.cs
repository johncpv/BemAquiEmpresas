using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Contracts;
using BemAqui.Parties.Application;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Parties.Endpoints;

/// <summary>Endereço de cobrança do cliente (INT-07a): o código IBGE o ERP completa.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerPartyAddressBody(string? ZipCode, string? Street, string? Number, string? Complement, string? District, string? City, string? State);

/// <summary>
/// Cliente pagador, PJ ou PF (INT-07a CA 1 e 8). Só estes campos existem: o papel é sempre cliente, e não há chave Pix, dado bancário nem papel de prestador. Campo
/// desconhecido é recusado, para ninguém mandar dado que o contrato não prevê.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PartnerPartyBody(
    string? Document, string? LegalName, string? TradeName = null, string? Email = null, string? Phone = null, PartnerPartyAddressBody? Address = null, string? MunicipalRegistration = null);

/// <summary>
/// Cliente visto pelo aplicativo que o ligou (INT-07a CA 5 e 7, LGPD): sem id do ERP, sem contato e sem endereço. CPF sempre mascarado; pessoa física com o primeiro nome e as
/// iniciais. <c>Status</c> só vem na resposta do PUT: <c>created</c>, <c>matched</c> ou <c>updated</c>. <c>CanBill</c>/<c>CanInvoice</c> dizem se o cadastro já cobra e fatura.
/// </summary>
public sealed record PartnerParty(
    string ExternalId,
    PartyKind Kind,
    string Name,
    string Document,
    bool CanBill,
    bool CanInvoice,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null);

/// <summary>
/// Cliente pagador pela API dos aplicativos parceiros (INT-07a, contrato <c>partner-finance-v1</c>): <c>PUT /parties/{externalId}</c> com <c>parties.create</c> (cadastro novo) ou
/// <c>parties.edit</c> (ligar a cadastro existente e completar contato) e <c>GET /parties/{externalId}</c> com <c>parties.view</c>. O <c>externalId</c> é por aplicativo
/// e empresa; o de outro aplicativo responde 404 igual ao inexistente.
/// </summary>
internal static class PartnerPartyEndpoints
{
    public static void MapPartnerParties(this IEndpointRouteBuilder api)
    {
        var parties = api.MapIntegrationGroup(AppContracts.PartnerFinanceV1).MapGroup("/parties");
        parties.MapPut("/{externalId}", PutAsync).RequireAnyPermission("parties.create", "parties.edit").RequireIdempotencyKey().WithName("IntegrationPutParty")
            .Produces<PartnerParty>().Produces<PartnerParty>(StatusCodes.Status201Created);
        parties.MapGet("/{externalId}", GetAsync).RequirePermission("parties.view").WithName("IntegrationGetParty").Produces<PartnerParty>();
    }

    private static async Task<IResult> PutAsync(string externalId, PartnerPartyBody body, PartnerPartyService service, IParties parties, IOrderCharges charges, IPermissionChecker permissions,
        IntegrationLookupService lookups, CancellationToken ct)
    {
        if (PartnerPartyService.ValidateExternalId(externalId) is { } invalidId)
        {
            return invalidId.ToProblem();
        }

        // O documento já existente só se descobre por aqui: cada ligação nova gasta uma consulta do limite do aplicativo (429 com Retry-After), auditada com o termo em hash.
        var document = BrazilianDocuments.Normalize(body?.Document);
        if (BrazilianDocuments.IsValid(document) && !await service.IsLinkedAsync(externalId, ct) && await lookups.BeginAsync("document", document, ct) is { } limited)
        {
            return limited;
        }

        var phone = body?.Phone is null ? null : IntegrationData.NationalPhone(body.Phone) ?? body.Phone;
        var address = body?.Address is { } a ? new PartnerPartyAddress(a.ZipCode, a.Street, a.Number, a.Complement, a.District, a.City, a.State) : null;
        var input = new PartnerPartyInput(body?.Document, body?.LegalName, body?.TradeName, body?.Email, phone, address, body?.MunicipalRegistration);
        var can = new PartnerPartyPermissions(await permissions.HasPermissionAsync("parties", StandardActions.Create, ct), await permissions.HasPermissionAsync("parties", StandardActions.Edit, ct));
        var result = await service.UpsertAsync(externalId, input, can, ct);
        if (result.IsFailure)
        {
            var error = result.Error!;
            return error is { Type: ErrorType.Forbidden, Code: PartnerPartyService.InsufficientScopeCode } && error.Data?.GetValueOrDefault("scope") is string scope
                ? ConnectedAppEndpoints.InsufficientScope(scope)
                : error.ToProblem();
        }

        var outcome = result.Value;
        var party = await parties.FindAsync(outcome.PartyId, ct);
        if (party is null)
        {
            return IntegrationApi.NotFound();
        }

        var view = await ViewAsync(externalId, party, parties, charges, ct) with { Status = outcome.Status.ToString().ToLowerInvariant() };
        return outcome.Status == PartnerPartyStatus.Created ? Results.Created("/api/v1/integration/parties/" + Uri.EscapeDataString(externalId), view) : Results.Ok(view);
    }

    private static async Task<IResult> GetAsync(string externalId, PartnerPartyService service, IParties parties, IOrderCharges charges, IAuditWriter audit, CancellationToken ct)
    {
        if (PartnerPartyService.ValidateExternalId(externalId) is not null || await service.FindAsync(externalId, ct) is not { } party)
        {
            return IntegrationApi.NotFound();
        }

        await audit.RecordReadAsync("Party", party.Id.ToString(), ct);
        return Results.Ok(await ViewAsync(externalId, party, parties, charges, ct));
    }

    /// <summary>LGPD (CA 7): CPF mascarado e pessoa física abreviada; CNPJ e razão social são dado da empresa, que o aplicativo mesmo enviou.</summary>
    private static async Task<PartnerParty> ViewAsync(string externalId, PartySummary party, IParties parties, IOrderCharges charges, CancellationToken ct)
    {
        var canBill = (await charges.ReadinessAsync(party.Id, ct)).CustomerBillable;
        var canInvoice = canBill && !string.IsNullOrWhiteSpace((await parties.DefaultAddressAsync(party.Id, AddressKind.Billing, ct))?.IbgeCode);
        return party.Kind == PartyKind.PF
            ? new PartnerParty(externalId, party.Kind, IntegrationData.AbbreviateName(party.LegalName), IntegrationData.MaskDocument(party.Document) ?? string.Empty, canBill, canInvoice)
            : new PartnerParty(externalId, party.Kind, party.TradeName ?? party.LegalName, BrazilianDocuments.Format(party.Document), canBill, canInvoice);
    }
}
