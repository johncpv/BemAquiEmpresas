using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.PartnerLimits;
using BemAqui.Finance.Application.PartnerReceivables;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// Título a receber do aplicativo parceiro (INT-08a, contrato <c>partner-finance-v1</c>): <c>PUT /integration/receivables/{externalId}</c> com
/// <c>finance.create</c> ou <c>finance.edit</c> na rota (o serviço exige <c>finance.create</c> para criar e <c>finance.edit</c> para alterar, revisão de segurança M2),
/// <c>POST …/cancel</c> com <c>finance.edit</c>, ambos com <c>Idempotency-Key</c>, e <c>GET …</c> e <c>GET …/pdf</c> com <c>finance.view</c>.
/// O título de outro aplicativo responde 404 igual ao inexistente. As recusas ficam na saúde da integração (INT-15, "títulos recusados").
/// </summary>
internal static class PartnerReceivableEndpoints
{
    public const int MaxBodyBytes = 64 * 1024;

    public static IEndpointRouteBuilder MapPartnerReceivables(this IEndpointRouteBuilder api)
    {
        var group = api.MapIntegrationGroup(AppContracts.PartnerFinanceV1).MapGroup("/receivables");
        group.MapPut("/{externalId}", async (string externalId, PartnerReceivableBody body, PartnerReceivableService service, CancellationToken ct) =>
            {
                var result = await service.UpsertAsync(externalId, body, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                var (outcome, view) = result.Value;
                view = view with { Result = PartnerReceivableOutcomes.Code(outcome) };
                return outcome switch
                {
                    PartnerReceivableOutcome.Created => Results.Created("/api/v1/integration/receivables/" + Uri.EscapeDataString(view.ExternalId), view),
                    PartnerReceivableOutcome.PendingApproval => Results.Accepted(PendingLocation(view), view),
                    _ => Results.Ok(view),
                };
            })
            .RequireAnyPermission("finance.create", "finance.edit").RequireIdempotencyKey().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
            .WithName("IntegrationPutReceivable").Produces<PartnerReceivableView>().Produces<PartnerReceivableView>(StatusCodes.Status201Created)
            .Produces<PartnerReceivableView>(StatusCodes.Status202Accepted);
        group.MapPost("/{externalId}/cancel", async (string externalId, PartnerReceivableCancelBody body, PartnerReceivableService service, CancellationToken ct) =>
            {
                var result = await service.CancelAsync(externalId, body, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                // INT-18: o cancelamento que espera aprovação responde 202 com o título (em aberto) e a operação; o recusado reenviado, 200 com result "rejected".
                var (outcome, view) = result.Value;
                return outcome switch
                {
                    PartnerReceivableOutcome.PendingApproval => Results.Accepted(PendingLocation(view), view with { Result = PartnerReceivableOutcomes.Code(outcome) }),
                    PartnerReceivableOutcome.Rejected => Results.Ok(view with { Result = PartnerReceivableOutcomes.Code(outcome) }),
                    _ => Results.Ok(view),
                };
            })
            .RequirePermission("finance.edit").RequireIdempotencyKey().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
            .WithName("IntegrationCancelReceivable").Produces<PartnerReceivableView>().Produces<PartnerReceivableView>(StatusCodes.Status202Accepted);
        group.MapGet("/{externalId}", async (string externalId, PartnerReceivableService service, CancellationToken ct) =>
                await service.FindAsync(externalId, ct) is { } view ? Results.Ok(view) : IntegrationApi.NotFound())
            .RequirePermission("finance.view").WithName("IntegrationGetReceivable").Produces<PartnerReceivableView>();
        group.MapGet("/{externalId}/pdf", async (string externalId, PartnerReceivableService service, AttachmentService attachments, IAuditWriter audit, HttpContext http,
                CancellationToken ct) =>
            {
                if (await service.PdfAsync(externalId, ct) is not { } pdf)
                {
                    return IntegrationApi.NotFound();
                }

                var file = await attachments.DownloadCheckedAsync(BillingSlipService.AttachmentOwner, pdf.SlipId, pdf.AttachmentId, ct);
                if (file.IsFailure)
                {
                    return file.Error!.ToProblem();
                }

                // O PDF tem os dados do pagador: a leitura vai para a auditoria com a origem do aplicativo (INT-03 CA 23).
                await audit.RecordReadAsync("Receivable", pdf.ReceivableId.ToString(), "slip-pdf", ct);
                AttachmentEndpoints.ApplyDownloadHeaders(http.Response);
                return Results.File(file.Value.Content, file.Value.ContentType, file.Value.FileName);
            })
            .RequirePermission("finance.view").WithName("IntegrationDownloadReceivablePdf").Produces(StatusCodes.Status200OK, contentType: "application/pdf");

        // INT-18 CA 9 (D14): a situação da operação aguardando, só da própria (de outro aplicativo, 404 igual).
        api.MapIntegrationGroup(AppContracts.PartnerFinanceV1).MapGroup("/pending-operations")
            .MapGet("/{id:guid}", async (Guid id, PartnerPendingOperationService service, CancellationToken ct) =>
                await service.GetForAppAsync(id, ct) is { } operation ? Results.Ok(operation) : IntegrationApi.NotFound())
            .RequirePermission("finance.view").WithName("IntegrationGetPendingOperation").Produces<PartnerPendingOperationView>();
        return api;
    }

    private static string PendingLocation(PartnerReceivableView view) => "/api/v1/integration/pending-operations/" + view.PendingOperationId;
}
