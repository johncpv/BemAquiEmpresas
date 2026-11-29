using BemAqui.BuildingBlocks.Modules;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Assinaturas do contrato (REC-01a CA 10 e 13), só leitura nesta story: a rota confere o contrato e a assinatura do contrato (outro contrato ou outro
/// tenant = 404). Também é o estado "aguardando configuração" do menu: o módulo <c>subscriptions</c> fica fora do menu até a primeira assinatura (CA 14).
/// </summary>
public sealed class ContractSubscriptionService(ICommercialDb db, MilestoneStages stages) : IModuleSetupState
{
    public string ModuleCode => QuoteSubscriptionPlans.ModuleCode;

    public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default) => await db.ContractSubscriptions.AnyAsync(cancellationToken);

    public async Task<Result<IReadOnlyList<ContractSubscriptionView>>> ListAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        if (!await db.Contracts.AnyAsync(c => c.Id == contractId, cancellationToken))
        {
            return ContractService.NotFound();
        }

        var rows = await db.ContractSubscriptions.AsNoTracking().Where(s => s.ContractId == contractId).OrderBy(s => s.CreatedAt).ToListAsync(cancellationToken);
        var context = await ContextAsync(contractId, cancellationToken);
        return rows.Select(s => View(s, context.Kind, context.Stages)).ToList();
    }

    public async Task<Result<ContractSubscriptionView>> GetAsync(Guid contractId, Guid id, CancellationToken cancellationToken = default)
    {
        var row = await db.ContractSubscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.ContractId == contractId, cancellationToken);
        if (row is null)
        {
            return Error.NotFound("subscription_not_found", "Assinatura não encontrada neste contrato.");
        }

        var context = await ContextAsync(contractId, cancellationToken);
        return View(row, context.Kind, context.Stages);
    }

    private async Task<(ExecutionKind Kind, IReadOnlyList<MilestoneStageOption> Stages)> ContextAsync(Guid contractId, CancellationToken ct)
    {
        var kind = await db.Projects.AsNoTracking().Where(p => p.ContractId == contractId).Select(p => (ExecutionKind?)p.ExecutionKind).FirstOrDefaultAsync(ct);
        return (kind ?? ExecutionKind.Service, await stages.ForContractAsync(contractId, ct));
    }

    internal static ContractSubscriptionView View(ContractSubscription s, ExecutionKind kind, IReadOnlyList<MilestoneStageOption> stages)
    {
        var terms = s.Terms;
        var stageName = MilestoneStages.NameOf(stages, s.TriggerStageCode);
        return new ContractSubscriptionView(
            s.Id, s.ContractId, s.ItemId, s.PlanName, s.MonthlyAmount, s.DueDay, s.StartMode, s.StartDate, s.TriggerEvent, s.TriggerStageCode, s.FidelityMonths, s.FreeMonths,
            s.FirstMonthMode, s.AdjustmentIndex, s.AdjustmentFixedPct, s.EarlyCancelFeePct, s.NoticeDays, s.Status, s.StartedOn, SubscriptionTexts.StartRule(terms, kind, stageName),
            SubscriptionTexts.Summary(terms, kind, stageName), s.Source, s.CreatedAt, s.BillingStartCompetence);
    }
}
