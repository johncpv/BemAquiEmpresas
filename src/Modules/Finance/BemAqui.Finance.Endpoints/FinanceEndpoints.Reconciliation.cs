using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application.Reconciliation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// Conciliação bancária (BNK-03b CA 13): ver com <c>finance.view</c>; conciliar, desfazer, baixar recebimento e editar regras com
/// <c>finance.edit</c>; lançar sem OP com <c>finance.pay</c> e, a partir de saída, o 2FA de novo (D6); fechar com <c>finance.approve</c>.
/// O período fechado, o teto do OFX e a segregação de quem importou ficam no serviço. Linha ou conciliação de outra conta: 404;
/// transação de outra conta: 422.
/// </summary>
internal static partial class FinanceEndpoints
{
    private static void MapReconciliation(RouteGroupBuilder finance)
    {
        // CX-03 CA 8: um depósito da adquirente baixa vários recebíveis de cartão (só nos perfis que vendem, como o filtro "Origem: Vendas").
        var cards = finance.MapGroup("/bank-accounts/{id:guid}/reconciliation")
            .RequireProfileFeature("finance", BemAqui.BuildingBlocks.Modules.BusinessProfileCatalog.SaleReceivablesFeature);
        cards.MapGet("/card-receivables", async (Guid id, DateOnly? until, ReconciliationService service, CancellationToken ct) =>
                (await service.CardCandidatesAsync(id, until, ct)).ToHttpResult())
            .RequirePermission("finance.view").WithName("ListCardReceivablesToSettle").Produces<IReadOnlyList<CardReceivableCandidate>>();
        cards.MapPost("/lines/{lineId:guid}/settle-cards", async (Guid id, Guid lineId, LineCardSettlementInput input, ReconciliationService service, CancellationToken ct) =>
                (await service.SettleCardsAsync(id, lineId, input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("SettleCardsFromLine").Produces<CardSettlementResult>();

        // CX-03: o que o fechamento de uma sessão de caixa lançou no Financeiro (seção "No financeiro" da sessão).
        finance.MapGroup("/cash-sessions").RequireProfileFeature("finance", BemAqui.BuildingBlocks.Modules.BusinessProfileCatalog.SaleReceivablesFeature)
            .MapGet("/{sessionId:guid}", async (Guid sessionId, BemAqui.Finance.Application.CashSessionFinanceService service, CancellationToken ct) =>
                Results.Ok(await service.ViewAsync(sessionId, ct)))
            .RequirePermission("finance.view").WithName("GetCashSessionFinance").Produces<BemAqui.Finance.Application.CashSessionFinanceView>();

        var account = finance.MapGroup("/bank-accounts/{id:guid}");
        account.MapGet("/reconciliation", async (Guid id, DateOnly? from, DateOnly? to, ReconciliationService service, CancellationToken ct) =>
                (await service.ViewAsync(id, from, to, ct)).ToHttpResult())
            .RequirePermission("finance.view").WithName("GetReconciliation").Produces<ReconciliationView>();
        account.MapGet("/reconciliation/candidates", async (Guid id, DateOnly date, bool outflow, bool? paymentsOnly, ReconciliationService service, CancellationToken ct) =>
                (await service.CandidatesAsync(id, date, outflow, paymentsOnly == true, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("ListReconciliationCandidates").Produces<IReadOnlyList<ReconTransaction>>();
        account.MapGet("/reconciliation/pending-lines", async (Guid id, DateOnly date, bool outflow, ReconciliationService service, CancellationToken ct) =>
                (await service.PendingLinesAsync(id, date, outflow, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("ListReconciliationPendingLines").Produces<IReadOnlyList<ReconLine>>();
        account.MapPost("/reconciliations", async (Guid id, ReconcileInput input, ReconciliationService service, CancellationToken ct) => (await service.ReconcileAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("Reconcile").Produces<ReconcileResult>();
        account.MapPost("/reconciliations/accept-high", async (Guid id, AcceptHighInput input, ReconciliationService service, CancellationToken ct) =>
                (await service.AcceptHighAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("AcceptHighReconciliations").Produces<AcceptHighResult>();
        // BNK-05a (revisão de segurança M1): desfazer estornando o título e a transação mexe em dinheiro: pede o 2FA de novo e, no serviço, finance.approve.
        account.MapPost("/reconciliations/{rid:guid}/undo", async (Guid id, Guid rid, UndoReconciliationInput input, ReconciliationService service, HttpContext http, TimeProvider clock,
                CancellationToken ct) =>
            {
                if (input?.ReverseLaunch == true && !RecentTwoFactorEndpoints.IsSatisfied(http, clock.GetUtcNow()))
                {
                    return RecentTwoFactorEndpoints.Refused(http.User);
                }

                return (await service.UndoAsync(id, rid, input!, ct)).ToHttpResult();
            })
            .RequirePermission("finance.edit").WithName("UndoReconciliation").Produces<ReconcileResult>();

        // INT-14b: várias linhas do extrato com um lançamento resumido do lote de liquidação (completo ou parcial); desfazer é o de cima.
        account.MapPost("/reconciliations/settlement-group", async (Guid id, ReconcileGroupInput input, ReconciliationService service, CancellationToken ct) =>
                (await service.ReconcileGroupAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("ReconcileSettlementGroup").Produces<ReconcileGroupResult>();
        account.MapPost("/reconciliation/lines/{lineId:guid}/bank-entry", async (Guid id, Guid lineId, LineBankEntryInput input, ReconciliationService service, HttpContext http, TimeProvider clock,
                CancellationToken ct) =>
            {
                // D6: lançar sem OP a partir de uma saída pede a prova recente do 2FA; a entrada não.
                if (await service.IsDebitAsync(id, lineId, ct) == true && !RecentTwoFactorEndpoints.IsSatisfied(http, clock.GetUtcNow()))
                {
                    return RecentTwoFactorEndpoints.Refused(http.User);
                }

                return (await service.BankEntryAsync(id, lineId, input, ct)).ToHttpResult();
            })
            .RequirePermission("finance.pay").WithName("CreateBankEntryFromLine").Produces<ReconcileResult>();
        // BNK-05b: resgate de aplicação (transferência + rendimento sem OP), a mesma permissão das duas; só entrada, sem o 2FA de novo (D6).
        account.MapPost("/reconciliation/lines/{lineId:guid}/redemption", async (Guid id, Guid lineId, LineRedemptionInput input, ReconciliationService service, CancellationToken ct) =>
                (await service.RedemptionAsync(id, lineId, input, ct)).ToHttpResult())
            .RequirePermission("finance.pay").WithName("CreateRedemptionFromLine").Produces<ReconcileResult>();
        // BNK-05a: "Lançar despesa" (saída) ou "Lançar receita" (entrada) a partir da linha sem par; a saída pede o 2FA de novo, como o lançamento sem OP (D6).
        account.MapPost("/reconciliation/lines/{lineId:guid}/launch", async (Guid id, Guid lineId, LineLaunchInput input, ReconciliationService service, HttpContext http, TimeProvider clock,
                CancellationToken ct) =>
            {
                if (await service.IsDebitAsync(id, lineId, ct) == true && !RecentTwoFactorEndpoints.IsSatisfied(http, clock.GetUtcNow()))
                {
                    return RecentTwoFactorEndpoints.Refused(http.User);
                }

                return (await service.LaunchAsync(id, lineId, input, ct)).ToHttpResult();
            })
            .RequirePermission("finance.pay").WithName("CreateLaunchFromLine").Produces<ReconcileResult>();
        // BNK-05c: aplicação financeira (transferência para a conta de aplicação), a mesma permissão do resgate e sem o 2FA de novo (a transferência não pede).
        // Revisão de segurança M6: a aplicação é saída de dinheiro; pede o 2FA de novo como o lançamento de saída.
        account.MapPost("/reconciliation/lines/{lineId:guid}/application", async (Guid id, Guid lineId, LineApplicationInput input, ReconciliationService service, HttpContext http, TimeProvider clock,
                CancellationToken ct) =>
            {
                if (await service.IsDebitAsync(id, lineId, ct) == true && !RecentTwoFactorEndpoints.IsSatisfied(http, clock.GetUtcNow()))
                {
                    return RecentTwoFactorEndpoints.Refused(http.User);
                }

                return (await service.ApplicationAsync(id, lineId, input, ct)).ToHttpResult();
            })
            .RequirePermission("finance.pay").WithName("CreateApplicationFromLine").Produces<ReconcileResult>();
        account.MapPost("/reconciliation/lines/{lineId:guid}/settle", async (Guid id, Guid lineId, LineSettlementInput input, ReconciliationService service, CancellationToken ct) =>
                (await service.SettleAsync(id, lineId, input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("SettleFromLine").Produces<ReconcileResult>();
        account.MapGet("/reconciliation/lines/{lineId:guid}/history", async (Guid id, Guid lineId, ReconciliationService service, CancellationToken ct) =>
                (await service.LineHistoryAsync(id, lineId, ct)).ToHttpResult())
            .RequirePermission("finance.view").WithName("GetStatementLineHistory").Produces<ReconHistory>();
        account.MapGet("/reconciliation/transactions/{transactionId:guid}/history", async (Guid id, Guid transactionId, ReconciliationService service, CancellationToken ct) =>
                (await service.TransactionHistoryAsync(id, transactionId, ct)).ToHttpResult())
            .RequirePermission("finance.view").WithName("GetTransactionReconciliationHistory").Produces<ReconHistory>();
        account.MapGet("/reconciliation/closing-preview", async (Guid id, DateOnly until, ReconciliationService service, CancellationToken ct) =>
                (await service.ClosingPreviewAsync(id, until, ct)).ToHttpResult())
            .RequirePermission("finance.view").WithName("GetReconciliationClosingPreview").Produces<ClosingPreview>();
        account.MapPost("/reconciliation/close", async (Guid id, CloseReconciliationInput input, ReconciliationService service, CancellationToken ct) => (await service.CloseAsync(id, input, ct)).ToHttpResult())
            .RequirePermission("finance.approve").WithName("CloseReconciliation").Produces<ReconciliationClosingView>();

        finance.MapGet("/bank-statement-rules", async (ReconciliationService service, CancellationToken ct) => Results.Ok(await service.RulesAsync(ct)))
            .RequirePermission("finance.view").WithName("ListBankStatementRules").Produces<IReadOnlyList<BankStatementRuleView>>();
        // BNK-05a: a fila do aprovador, os lançamentos a partir do extrato acima da alçada de quem lançou, e o "Revisado".
        finance.MapGet("/reconciliations/to-review", async (ReconciliationService service, CancellationToken ct) => Results.Ok(await service.ToReviewAsync(ct)))
            .RequirePermission("finance.approve").WithName("ListLaunchesToReview").Produces<IReadOnlyList<LaunchReviewItem>>();
        finance.MapPost("/reconciliations/{reconciliationId:guid}/reviewed", async (Guid reconciliationId, ReconciliationService service, CancellationToken ct) =>
                (await service.MarkReviewedAsync(reconciliationId, ct)).ToHttpResult())
            .RequirePermission("finance.approve").WithName("MarkLaunchReviewed").Produces<ReconcileResult>();
        finance.MapPost("/bank-statement-rules", async (BankStatementRuleInput input, ReconciliationService service, CancellationToken ct) => (await service.CreateRuleAsync(input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("CreateBankStatementRule").Produces<BankStatementRuleView>();
        finance.MapPut("/bank-statement-rules/{ruleId:guid}", async (Guid ruleId, BankStatementRuleInput input, ReconciliationService service, CancellationToken ct) =>
                (await service.UpdateRuleAsync(ruleId, input, ct)).ToHttpResult())
            .RequirePermission("finance.edit").WithName("UpdateBankStatementRule").Produces<BankStatementRuleView>();
    }
}
