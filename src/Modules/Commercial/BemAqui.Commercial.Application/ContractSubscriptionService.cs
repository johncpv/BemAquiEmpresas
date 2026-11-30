using BemAqui.BuildingBlocks.Modules;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Assinaturas do contrato (REC-01a CA 10 e 13), só leitura nesta story: a rota confere o contrato e a assinatura do contrato (outro contrato ou outro
/// tenant = 404). Também é o estado "aguardando configuração" do menu: o módulo <c>subscriptions</c> fica fora do menu até a primeira assinatura (CA 14).
/// </summary>
public sealed class ContractSubscriptionService(ICommercialDb db, MilestoneStages stages, IServiceProvider services) : IModuleSetupState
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
        var adjusted = await LatestAdjustmentsAsync(rows.Select(r => r.Id).ToList(), cancellationToken);
        var views = rows.Select(s => WithAdjustment(View(s, context.Kind, context.Stages), adjusted)).ToList();
        return (await Lifecycle().LifecycleAsync(views, rows, cancellationToken)).ToList();
    }

    public async Task<Result<ContractSubscriptionView>> GetAsync(Guid contractId, Guid id, CancellationToken cancellationToken = default)
    {
        var row = await db.ContractSubscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.ContractId == contractId, cancellationToken);
        if (row is null)
        {
            return Error.NotFound("subscription_not_found", "Assinatura não encontrada neste contrato.");
        }

        var context = await ContextAsync(contractId, cancellationToken);
        var view = WithAdjustment(View(row, context.Kind, context.Stages), await LatestAdjustmentsAsync([row.Id], cancellationToken));
        return (await Lifecycle().LifecycleAsync([view], [row], cancellationToken))[0];
    }

    /// <summary>REC-01e: o ciclo de vida (resolvido sob demanda: o estado do menu não precisa do Finance).</summary>
    private SubscriptionLifecycleService Lifecycle() => (SubscriptionLifecycleService)services.GetService(typeof(SubscriptionLifecycleService))!;

    /// <summary>REC-01d: o último reajuste confirmado de cada assinatura (novo valor e a competência em que passa a valer).</summary>
    private async Task<Dictionary<Guid, (decimal Amount, DateOnly From)>> LatestAdjustmentsAsync(List<Guid> ids, CancellationToken ct)
    {
        var rows = await db.SubscriptionAdjustments.AsNoTracking()
            .Where(a => ids.Contains(a.SubscriptionId) && a.Status == AdjustmentStatus.Confirmed && a.NewAmount != null && a.EffectiveCompetence != null)
            .Select(a => new { a.SubscriptionId, NewAmount = a.NewAmount!.Value, Effective = a.EffectiveCompetence!.Value }).ToListAsync(ct);
        return rows.GroupBy(r => r.SubscriptionId).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.Effective).Select(r => (r.NewAmount, r.Effective)).First());
    }

    private static ContractSubscriptionView WithAdjustment(ContractSubscriptionView view, Dictionary<Guid, (decimal Amount, DateOnly From)> adjusted) =>
        adjusted.TryGetValue(view.Id, out var a) ? view with { AdjustedAmount = a.Amount, AdjustedFrom = a.From } : view;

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
            SubscriptionTexts.Summary(terms, kind, stageName), s.Source, s.CreatedAt, s.BillingStartCompetence,
            AdjustmentNoDeflation: s.AdjustmentNoDeflation);
    }
}
