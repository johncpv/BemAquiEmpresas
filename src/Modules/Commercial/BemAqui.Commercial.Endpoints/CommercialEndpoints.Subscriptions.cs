using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

internal static partial class CommercialEndpoints
{
    /// <summary>
    /// Assinaturas (REC-01a): módulo <c>subscriptions</c>. As condições do plano no orçamento e as assinaturas do contrato; toda rota confere o orçamento ou o
    /// contrato da rota (outro = 404). Salvar as condições também exige <c>quotes.edit</c> (no serviço).
    /// </summary>
    private static void MapSubscriptions(IEndpointRouteBuilder api)
    {
        var quotes = api.MapGroup("/quotes/{id:guid}/items/{itemId:guid}/subscription").WithTags("Assinaturas").RequireModule("subscriptions");
        quotes.MapGet(string.Empty, async (Guid id, Guid itemId, QuoteService service, CancellationToken ct) => (await service.SubscriptionAsync(id, itemId, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("GetQuoteSubscription").Produces<QuoteSubscriptionView>();
        quotes.MapPut(string.Empty, async (Guid id, Guid itemId, QuoteSubscriptionInput input, QuoteService service, CancellationToken ct) =>
                (await service.SaveSubscriptionAsync(id, itemId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").WithName("SaveQuoteSubscription").Produces<QuoteSubscriptionView>();

        var contracts = api.MapGroup("/contracts/{id:guid}/subscriptions").WithTags("Assinaturas").RequireModule("subscriptions");
        contracts.MapGet(string.Empty, async (Guid id, ContractSubscriptionService service, CancellationToken ct) => (await service.ListAsync(id, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("ListContractSubscriptions").Produces<IReadOnlyList<ContractSubscriptionView>>();
        contracts.MapGet("/{subscriptionId:guid}", async (Guid id, Guid subscriptionId, ContractSubscriptionService service, CancellationToken ct) =>
                (await service.GetAsync(id, subscriptionId, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("GetContractSubscription").Produces<ContractSubscriptionView>();

        // REC-01c: "Transformar em assinatura". Proposta e prévia com subscriptions.edit; criar e desfazer com subscriptions.approve, 2FA recente e
        // Idempotency-Key (criar sem orçamento é decisão de aprovador). Os títulos são do Financeiro: finance.view no serviço.
        contracts.MapGet("/migration", async (Guid id, SubscriptionMigrationService service, CancellationToken ct) => (await service.ProposeAsync(id, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").WithName("GetSubscriptionMigration").Produces<SubscriptionMigrationProposal>();
        contracts.MapPost("/migration/preview", async (Guid id, SubscriptionMigrationInput input, SubscriptionMigrationService service, CancellationToken ct) =>
                (await service.PreviewAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").WithName("PreviewSubscriptionMigration").Produces<BemAqui.Finance.Contracts.MigrationPlan>();
        contracts.MapPost("/migration", async (Guid id, SubscriptionMigrationInput input, SubscriptionMigrationService service, CancellationToken ct) =>
                (await service.CreateAsync(id, input, ct)).ToHttpResult(saved => Results.Created($"/api/v1/contracts/{id}/subscriptions/{saved.Subscription.Id}", saved)))
            .RequirePermission("subscriptions.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("CreateSubscriptionMigration")
            .Produces<SubscriptionMigrationResult>(StatusCodes.Status201Created);
        contracts.MapPost("/{subscriptionId:guid}/migration/undo", async (Guid id, Guid subscriptionId, SubscriptionMigrationService service, CancellationToken ct) =>
                (await service.UndoAsync(id, subscriptionId, ct)).ToHttpResult())
            .RequirePermission("subscriptions.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("UndoSubscriptionMigration")
            .Produces<SubscriptionMigrationUndoResult>();

        // REC-01d: reajuste anual. Ver com subscriptions.view; confirmar e dispensar com subscriptions.approve, 2FA recente, Idempotency-Key e a versão;
        // reenviar o aviso com subscriptions.approve e Idempotency-Key. Toda rota confere o contrato (outro = 404).
        contracts.MapGet("/adjustments", async (Guid id, SubscriptionAdjustmentService service, CancellationToken ct) => (await service.ListAsync(id, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("ListSubscriptionAdjustments").Produces<IReadOnlyList<SubscriptionAdjustmentView>>();
        contracts.MapPost("/adjustments/{adjustmentId:guid}/confirm", async (Guid id, Guid adjustmentId, ConfirmAdjustmentInput input, SubscriptionAdjustmentService service,
                CancellationToken ct) => (await service.ConfirmAsync(id, adjustmentId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("ConfirmSubscriptionAdjustment")
            .Produces<AdjustmentActionResult>();
        contracts.MapPost("/adjustments/{adjustmentId:guid}/dismiss", async (Guid id, Guid adjustmentId, DismissAdjustmentInput input, SubscriptionAdjustmentService service,
                CancellationToken ct) => (await service.DismissAsync(id, adjustmentId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("DismissSubscriptionAdjustment")
            .Produces<AdjustmentActionResult>();
        contracts.MapPost("/adjustments/{adjustmentId:guid}/notice", async (Guid id, Guid adjustmentId, SubscriptionAdjustmentService service, CancellationToken ct) =>
                (await service.ResendNoticeAsync(id, adjustmentId, ct)).ToHttpResult())
            .RequirePermission("subscriptions.approve").RequireIdempotencyKey().WithName("ResendSubscriptionAdjustmentNotice").Produces<AdjustmentActionResult>();

        // REC-01e: ciclo de vida. Toda rota confere o contrato e a assinatura (outro = 404) e a versão (409). Efeito financeiro (suspender, retomar, cancelar,
        // desfazer, aprovar troca) pede 2FA recente e Idempotency-Key; dispensar ou reduzir a multa também exige subscriptions.approve (no serviço).
        contracts.MapGet("/{subscriptionId:guid}/history", async (Guid id, Guid subscriptionId, SubscriptionLifecycleService service, CancellationToken ct) =>
                (await service.HistoryAsync(id, subscriptionId, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("ListSubscriptionHistory").Produces<IReadOnlyList<SubscriptionChangeView>>();
        contracts.MapPost("/{subscriptionId:guid}/suspend", async (Guid id, Guid subscriptionId, SuspendSubscriptionInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.SuspendAsync(id, subscriptionId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("SuspendSubscription").Produces<SubscriptionActionResult>();
        contracts.MapPost("/{subscriptionId:guid}/resume", async (Guid id, Guid subscriptionId, ResumeSubscriptionInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.ResumeAsync(id, subscriptionId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("ResumeSubscription").Produces<SubscriptionActionResult>();
        contracts.MapPut("/{subscriptionId:guid}/overdue-rule", async (Guid id, Guid subscriptionId, OverdueRuleInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.SetOverdueRuleAsync(id, subscriptionId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").WithName("SetSubscriptionOverdueRule").Produces<ContractSubscriptionView>();
        contracts.MapPost("/{subscriptionId:guid}/cancel/preview", async (Guid id, Guid subscriptionId, CancelPreviewInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.PreviewCancelAsync(id, subscriptionId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.cancel").WithName("PreviewSubscriptionCancel").Produces<SubscriptionCancelPreview>();
        contracts.MapPost("/{subscriptionId:guid}/cancel", async (Guid id, Guid subscriptionId, CancelSubscriptionInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.CancelAsync(id, subscriptionId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.cancel").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("CancelSubscription").Produces<SubscriptionActionResult>();
        contracts.MapPost("/{subscriptionId:guid}/cancel/undo", async (Guid id, Guid subscriptionId, UndoCancelInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.UndoCancelAsync(id, subscriptionId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("UndoSubscriptionCancel").Produces<SubscriptionActionResult>();
        contracts.MapGet("/plans", async (Guid id, SubscriptionLifecycleService service, CancellationToken ct) => (await service.PlansAsync(id, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").WithName("ListSubscriptionPlans").Produces<IReadOnlyList<MigrationPlanOption>>();
        contracts.MapPost("/{subscriptionId:guid}/changes", async (Guid id, Guid subscriptionId, PlanChangeInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.ProposeChangeAsync(id, subscriptionId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").RequireIdempotencyKey().WithName("ProposeSubscriptionChange").Produces<PlanChangeResult>();
        contracts.MapPost("/changes/{changeId:guid}/approve", async (Guid id, Guid changeId, ApprovePlanChangeInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.ApproveChangeAsync(id, changeId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("ApproveSubscriptionChange").Produces<PlanChangeResult>();
        contracts.MapPost("/changes/{changeId:guid}/reject", async (Guid id, Guid changeId, RejectPlanChangeInput input, SubscriptionLifecycleService service,
                CancellationToken ct) => (await service.RejectChangeAsync(id, changeId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").RequireIdempotencyKey().WithName("RejectSubscriptionChange").Produces<PlanChangeResult>();

        // REC-01g: itens e uso por competência. Ver com subscriptions.view; informar à mão com subscriptions.edit e Idempotency-Key; confirmar a variação acima
        // do limite com subscriptions.approve, 2FA recente e Idempotency-Key. Toda rota confere o contrato e a assinatura (outro = 404).
        contracts.MapGet("/{subscriptionId:guid}/usage", async (Guid id, Guid subscriptionId, SubscriptionUsageService service, CancellationToken ct) =>
                (await service.OverviewAsync(id, subscriptionId, ct)).ToHttpResult())
            .RequirePermission("subscriptions.view").WithName("GetSubscriptionUsage").Produces<SubscriptionUsageOverview>();
        contracts.MapPut("/{subscriptionId:guid}/usage/{competence}", async (Guid id, Guid subscriptionId, string competence, ManualUsageInput input, SubscriptionUsageService service,
                CancellationToken ct) => (await service.ReportManuallyAsync(id, subscriptionId, competence, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").RequireIdempotencyKey().WithName("ReportSubscriptionUsage").Produces<UsageActionResult>();
        contracts.MapPost("/{subscriptionId:guid}/usage/{competence}/confirm", async (Guid id, Guid subscriptionId, string competence, ConfirmUsageInput input,
                SubscriptionUsageService service, CancellationToken ct) => (await service.ConfirmAsync(id, subscriptionId, competence, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.approve").RequireRecentTwoFactor().RequireIdempotencyKey().WithName("ConfirmSubscriptionUsage").Produces<UsageActionResult>();
        // Revisão A1: a cobrança pelo ERP da assinatura do aplicativo é opt-in; o financeiro liga ou desliga com subscriptions.edit (a assinatura é auditada).
        contracts.MapPut("/{subscriptionId:guid}/billing-by-erp", async (Guid id, Guid subscriptionId, BillingByErpInput input, SubscriptionUsageService service,
                CancellationToken ct) => (await service.SetBillingByErpAsync(id, subscriptionId, input, ct)).ToHttpResult())
            .RequirePermission("subscriptions.edit").WithName("SetSubscriptionBillingByErp").Produces<BillingByErpResult>();
    }
}
