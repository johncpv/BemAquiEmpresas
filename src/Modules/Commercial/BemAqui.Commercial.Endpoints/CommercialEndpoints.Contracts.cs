using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

internal static partial class CommercialEndpoints
{
    /// <summary>Aprovar e gerar contrato (COM-04a): no módulo <c>quotes</c>; o <c>projects</c> bloqueado não impede (CA 19).</summary>
    private static void MapApproval(RouteGroupBuilder quotes)
    {
        quotes.MapGet("/{id:guid}/approval", async (Guid id, QuoteApprovalService service, CancellationToken ct) => (await service.PreviewAsync(id, ct)).ToHttpResult())
            .RequirePermission("quotes.approve").WithName("GetQuoteApproval").Produces<ApprovalPreview>();
        quotes.MapGet("/{id:guid}/approval/costs", async (Guid id, QuoteApprovalService service, CancellationToken ct) => (await service.CostAlertsAsync(id, ct)).ToHttpResult())
            .RequirePermission("quotes.approve").WithName("GetQuoteApprovalCosts").Produces<ApprovalCostView>();
        quotes.MapPost("/{id:guid}/approve", async (Guid id, ApproveInput input, QuoteApprovalService service, CancellationToken ct) =>
                (await service.ApproveAsync(id, input, ct)).ToHttpResult(saved => Results.Created("/api/v1/contracts/" + saved.ContractId, saved)))
            .RequirePermission("quotes.approve").RequireIdempotencyKey().WithName("ApproveQuote").Produces<ApprovalResult>(StatusCodes.Status201Created);
        quotes.MapGet("/{id:guid}/contract", async (Guid id, ContractService service, CancellationToken ct) => Results.Ok(new QuoteContractRef(await service.ByQuoteAsync(id, ct))))
            .RequirePermission("quotes.view").WithName("GetQuoteContract").Produces<QuoteContractRef>();
    }

    /// <summary>Contratos e projetos (COM-04a CA 16, 17): módulo <c>projects</c>, só leitura.</summary>
    private static void MapContracts(IEndpointRouteBuilder api)
    {
        var contracts = api.MapGroup("/contracts").WithTags("Contratos e projetos").RequireModule("projects");
        contracts.MapGet(string.Empty, async (string? q, string? situation, int? page, int? pageSize, ContractService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(q, situation, new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), ct)))
            .RequirePermission("projects.view").WithName("ListContracts").Produces<ContractPage>();
        contracts.MapGet("/{id:guid}", async (Guid id, ContractService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetContract").Produces<ContractDetail>();
        // EXE-07: resultado do contrato; faturado e recebido são dado financeiro (finance.view na rota); custo com projects.view_cost e MRR com subscriptions.view no serviço.
        contracts.MapGroup(string.Empty).RequireModule("finance").RequirePermission("finance.view")
            .MapGet("/{id:guid}/result", async (Guid id, ContractResultService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetContractResult").Produces<ContractResultView>().ProducesProblem(StatusCodes.Status404NotFound);
        MapAmendments(contracts);
        contracts.MapPost("/{id:guid}/cancel", async (Guid id, ContractCancelInput input, ContractService service, CancellationToken ct) => (await service.CancelAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.approve").WithName("CancelContract").Produces<ContractDetail>();

        var projects = api.MapGroup("/projects").WithTags("Contratos e projetos").RequireModule("projects");
        MapContractDocuments(contracts, projects);
        projects.MapGet(string.Empty, async (string? q, string? situation, Guid? partyId, Guid? managerId, int? page, int? pageSize, string? kind, ProjectService service, CancellationToken ct) =>
                Results.Ok(await service.ListAsync(q, situation, partyId, managerId, new PageRequest(page ?? 1, pageSize ?? PageRequest.DefaultPageSize).Normalize(), kind, ct)))
            .RequirePermission("projects.view").WithName("ListProjects").Produces<ProjectListPage>();
        projects.MapGet("/margins", async (string ids, ProjectService service, CancellationToken ct) => (await service.MarginsAsync(ParseIds(ids), ct)).ToHttpResult())
            .RequirePermission("projects.view_cost").WithName("ListProjectMargins").Produces<IReadOnlyList<ProjectMargin>>();
        projects.MapGet("/received", async (string ids, ProjectService service, CancellationToken ct) => (await service.ReceivedAsync(ParseIds(ids), ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("ListProjectReceived").Produces<IReadOnlyList<ProjectReceived>>();
        projects.MapPut("/{id:guid}", async (Guid id, ProjectUpdateInput input, ProjectService service, CancellationToken ct) => (await service.UpdateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.edit").WithName("UpdateProject").Produces<ProjectDetail>();
        projects.MapGet("/{id:guid}/financial", async (Guid id, ProjectService service, CancellationToken ct) => (await service.FinancialAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProjectFinancial").Produces<ProjectFinancial>();
        MapMargins(projects);
        projects.MapGet("/{id:guid}/costs", async (Guid id, ProjectMarginService service, CancellationToken ct) => (await service.CostsAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view_cost").WithName("GetProjectCosts").Produces<ProjectCostView>();
        projects.MapGet("/{id:guid}/timeline", async (Guid id, ProjectService service, CancellationToken ct) => (await service.TimelineAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProjectTimeline").Produces<IReadOnlyList<ProjectTimelineEntry>>();
        projects.MapGet("/{id:guid}", async (Guid id, ProjectService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProject").Produces<ProjectDetail>();
        // CFG-04b CA 1, 7 e 8: o bloco "Especificação" (memorial validado por item, a faixa de aditivo pendente e o que a pessoa pode fazer); só leitura.
        projects.MapGet("/{id:guid}/specification", async (Guid id, ProjectSpecificationService service, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProjectSpecification").Produces<ProjectSpecification>();
        // EXP-05 CA 5: resumo do projeto em PDF; os blocos Custos e Financeiro saem só com a permissão de cada um (no serviço).
        projects.MapGet("/{id:guid}/pdf", async (Guid id, HttpContext http, BemAqui.Commercial.Application.Documents.ProjectSummaryDocumentService service, CancellationToken ct) =>
            {
                var result = await service.PdfAsync(id, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                BemAqui.BuildingBlocks.Attachments.AttachmentEndpoints.ApplyDownloadHeaders(http.Response);
                return Results.File(result.Value.Content, "application/pdf", result.Value.FileName);
            })
            .RequirePermission("projects.view").WithName("DownloadProjectSummaryPdf").Produces(StatusCodes.Status200OK, contentType: "application/pdf");
        projects.MapGet("/{id:guid}/budget", async (Guid id, ProjectService service, CancellationToken ct) => (await service.BudgetAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view_cost").WithName("GetProjectBudget").Produces<IReadOnlyList<ProjectBudgetLine>>();
        // COM-09: edição direta do custo orçado (ação própria; o serviço exige também projects.view_cost) e o histórico das edições.
        projects.MapPut("/{id:guid}/budget", async (Guid id, ProjectBudgetEditInput input, ProjectBudgetService service, CancellationToken ct) => (await service.EditAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.edit_budget").WithName("EditProjectBudget").Produces<IReadOnlyList<ProjectBudgetLine>>();
        projects.MapGet("/{id:guid}/budget/revisions", async (Guid id, ProjectBudgetService service, CancellationToken ct) => (await service.RevisionsAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view_cost").WithName("ListProjectBudgetRevisions").Produces<IReadOnlyList<ProjectBudgetRevisionView>>();
        projects.MapPost("/{id:guid}/fabrication", async (Guid id, ProjectEventInput input, ProjectService service, CancellationToken ct) => (await service.RegisterFabricationAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.edit").WithName("RegisterProjectFabrication").Produces<ProjectDetail>();
        // EXE-01a CA 11 e 23: o corpo novo vale para o serviço; o antigo (date, version) segue no projeto de fabricação. Idempotency-Key obrigatória.
        projects.MapPost("/{id:guid}/delivery", async (Guid id, ProjectDeliveryInput input, ProjectExecutionService service, CancellationToken ct) => (await service.RegisterDeliveryAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.approve").RequireIdempotencyKey().WithName("RegisterProjectDelivery").Produces<ProjectDetail>();
        MapServiceExecution(projects);
    }

    /// <summary>
    /// Projeto de serviço (EXE-01a CA 10, 13, 15, 22 e 23): iniciar, registrar e desfazer o aceite do cliente, só com o recurso por perfil
    /// <c>projects.service_execution</c> (403 <c>module_not_released</c> fora dele) e com <c>Idempotency-Key</c>. Desfazer exige o mesmo que registrar.
    /// </summary>
    private static void MapServiceExecution(RouteGroupBuilder projects)
    {
        var service = projects.MapGroup(string.Empty).RequireProfileFeature("projects", BemAqui.BuildingBlocks.Modules.BusinessProfileCatalog.ServiceExecutionFeature);
        // EXE-01b CA 7 e 9: prévia do efeito nas parcelas por passo (start, delivery, acceptance, revert); valores só com finance.view.
        service.MapGet("/{id:guid}/milestone-preview", async (Guid id, string? step, DateOnly? date, ProjectExecutionService execution, CancellationToken ct) =>
                (await execution.PreviewAsync(id, step, date, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProjectMilestonePreview").Produces<MilestonePreview>();
        service.MapPost("/{id:guid}/start", async (Guid id, ProjectStartInput input, ProjectExecutionService execution, CancellationToken ct) => (await execution.StartAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.edit").RequireIdempotencyKey().WithName("StartProject").Produces<ProjectDetail>();
        service.MapPost("/{id:guid}/acceptance", async (Guid id, ProjectAcceptanceInput input, ProjectExecutionService execution, CancellationToken ct) =>
                (await execution.RegisterAcceptanceAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.register_acceptance").RequireIdempotencyKey().WithName("RegisterProjectAcceptance").Produces<ProjectDetail>();
        service.MapPost("/{id:guid}/acceptance/revert", async (Guid id, ProjectAcceptanceRevertInput input, ProjectExecutionService execution, CancellationToken ct) =>
                (await execution.RevertAcceptanceAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.register_acceptance").RequireIdempotencyKey().WithName("RevertProjectAcceptance").Produces<ProjectDetail>();
        // EXE-06: termo de aceite (ver e gerar com projects.view; enviar com projects.approve, só ao contato do cliente) e recusa do cliente
        // (projects.register_acceptance na rota; o serviço exige também projects.approve). Id de outro tenant ou etapa de outro projeto, 404.
        service.MapGet("/{id:guid}/acceptance-term", async (Guid id, BemAqui.Commercial.Application.Documents.AcceptanceTermService terms, CancellationToken ct) =>
                (await terms.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProjectAcceptanceTerm").Produces<BemAqui.Commercial.Application.Documents.AcceptanceTermView>();
        service.MapPost("/{id:guid}/acceptance-term", async (Guid id, BemAqui.Commercial.Application.Documents.AcceptanceTermInput input, BemAqui.Commercial.Application.Documents.AcceptanceTermService terms, CancellationToken ct) =>
                (await terms.GenerateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GenerateProjectAcceptanceTerm").Produces<BemAqui.Commercial.Application.Documents.AcceptanceTermFile>();
        service.MapGet("/{id:guid}/acceptance-term/send-draft", async (Guid id, BemAqui.Commercial.Application.Documents.AcceptanceTermService terms, CancellationToken ct) =>
                (await terms.SendDraftAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.approve").WithName("GetProjectAcceptanceTermSendDraft").Produces<BemAqui.Commercial.Application.Documents.AcceptanceTermSendDraft>();
        service.MapPost("/{id:guid}/acceptance-term/send", async (Guid id, BemAqui.Commercial.Application.Documents.AcceptanceTermSendInput input, BemAqui.Commercial.Application.Documents.AcceptanceTermService terms, CancellationToken ct) =>
                (await terms.SendAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.approve").WithName("SendProjectAcceptanceTerm").Produces<BemAqui.Commercial.Application.Documents.AcceptanceTermView>();
        service.MapGet("/{id:guid}/refusals", async (Guid id, ProjectStageService stages, CancellationToken ct) => (await stages.RefusalOptionsAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProjectRefusals").Produces<ProjectRefusalOptions>();
        service.MapGet("/{id:guid}/refusal-preview", async (Guid id, Guid returnStageId, ProjectStageService stages, CancellationToken ct) =>
                (await stages.RefusalPreviewAsync(id, returnStageId, ct)).ToHttpResult())
            .RequirePermission("projects.register_acceptance").WithName("GetProjectRefusalPreview").Produces<ProjectStageReopenPreview>();
        service.MapPost("/{id:guid}/refusal", async (Guid id, ProjectRefusalInput input, ProjectStageService stages, CancellationToken ct) => (await stages.RefuseAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.register_acceptance").RequireIdempotencyKey().WithName("RegisterProjectRefusal").Produces<ProjectStagesView>();
        // EXE-03a CA 3 a 7: etapas do modelo no projeto de serviço (ler com projects.view; usar modelo e editar com projects.edit). Versão do projeto
        // (xmin) no corpo; etapa de outro projeto, 404.
        service.MapGet("/{id:guid}/stages", async (Guid id, ProjectStageService stages, CancellationToken ct) => (await stages.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProjectStages").Produces<ProjectStagesView>();
        service.MapPut("/{id:guid}/stages", async (Guid id, ProjectStagesInput input, ProjectStageService stages, CancellationToken ct) => (await stages.UpdateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.edit").WithName("UpdateProjectStages").Produces<ProjectStagesView>();
        service.MapPost("/{id:guid}/stages/apply-template", async (Guid id, ProjectStageTemplateInput input, ProjectStageService stages, CancellationToken ct) =>
                (await stages.ApplyTemplateAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("projects.edit").WithName("ApplyProjectStageTemplate").Produces<ProjectStagesView>();
        // EXE-03b: andamento da etapa, com Idempotency-Key e a versão do projeto (xmin) no corpo; o serviço trava a linha do projeto. Concluir aceita
        // quem edita, aprova ou registra o aceite; o serviço exige a ação certa pelo papel e pelo marco da etapa (CA 3, 4, 6 e 7).
        service.MapPost("/{id:guid}/stages/{stageId:guid}/start", async (Guid id, Guid stageId, ProjectStageStartInput input, ProjectStageService stages, CancellationToken ct) =>
                (await stages.StartStageAsync(id, stageId, input, ct)).ToHttpResult())
            .RequirePermission("projects.edit").RequireIdempotencyKey().WithName("StartProjectStage").Produces<ProjectStagesView>();
        service.MapPut("/{id:guid}/stages/{stageId:guid}/checklist/{n:int}", async (Guid id, Guid stageId, int n, ProjectStageCheckInput input, ProjectStageService stages, CancellationToken ct) =>
                (await stages.MarkAsync(id, stageId, n, input, ct)).ToHttpResult())
            .RequirePermission("projects.edit").RequireIdempotencyKey().WithName("MarkProjectStageCheck").Produces<ProjectStagesView>();
        service.MapPost("/{id:guid}/stages/{stageId:guid}/complete", async (Guid id, Guid stageId, ProjectStageCompleteInput input, ProjectStageService stages, CancellationToken ct) =>
                (await stages.CompleteStageAsync(id, stageId, input, ct)).ToHttpResult())
            .RequireAnyPermission("projects.edit", "projects.approve", "projects.register_acceptance").RequireIdempotencyKey().WithName("CompleteProjectStage")
            .Produces<ProjectStagesView>();
        service.MapPost("/{id:guid}/stages/{stageId:guid}/approve", async (Guid id, Guid stageId, ProjectStageApproveInput input, ProjectStageService stages, CancellationToken ct) =>
                (await stages.ApproveStageAsync(id, stageId, input, ct)).ToHttpResult())
            .RequirePermission("projects.approve").RequireIdempotencyKey().WithName("ApproveProjectStage").Produces<ProjectStagesView>();
        // EXE-03c: reabrir a etapa (e as seguintes) com projects.approve, Idempotency-Key, versão, situação vista e motivo; com o aceite vigente, o serviço
        // exige também projects.register_acceptance. A prévia mostra o que volta e o bloqueio (valores só com finance.view).
        service.MapGet("/{id:guid}/stages/{stageId:guid}/reopen-preview", async (Guid id, Guid stageId, ProjectStageService stages, CancellationToken ct) =>
                (await stages.ReopenPreviewAsync(id, stageId, ct)).ToHttpResult())
            .RequirePermission("projects.approve").WithName("GetProjectStageReopenPreview").Produces<ProjectStageReopenPreview>();
        service.MapPost("/{id:guid}/stages/{stageId:guid}/reopen", async (Guid id, Guid stageId, ProjectStageReopenInput input, ProjectStageService stages, CancellationToken ct) =>
                (await stages.ReopenStageAsync(id, stageId, input, ct)).ToHttpResult())
            .RequirePermission("projects.approve").RequireIdempotencyKey().WithName("ReopenProjectStage").Produces<ProjectStagesView>();
        MapTimeEntries(service);
    }
}

public sealed record QuoteContractRef(Guid? ContractId);
