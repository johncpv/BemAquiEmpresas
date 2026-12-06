using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Custo e margem do contrato (EXE-07 CA 3), só com <c>projects.view_cost</c>: o custo do projeto do contrato pelo cálculo único do DSH-02 (orçado, realizado,
/// projetado e as naturezas com valor) e a margem prevista × atual sobre a contratada. <c>HasProject</c> = false no contrato só de assinatura (custo 0).
/// </summary>
public sealed record ContractResultCost(
    decimal Budgeted, decimal Realized, decimal Projected, bool NoCostBudget, bool HasProject, IReadOnlyList<ProjectMarginLine> Lines, ResultMargin Margin);

/// <summary>MRR do contrato na competência (EXE-07 CA 5, REC-01f CA 9), só com <c>subscriptions.view</c>; ARR = MRR × 12.</summary>
public sealed record ContractResultMrr(DateOnly Competence, decimal Mrr, decimal Arr);

/// <summary>
/// Aba "Resultado" do contrato (EXE-07): a receita por origem (Marcos e Assinatura) e no total, o custo e a margem (nulo sem <c>projects.view_cost</c>) e o MRR
/// (nulo sem <c>subscriptions.view</c> ou sem assinatura). Sem <c>subscriptions.view</c>, a receita da assinatura também vem nula e <c>Subscriptions</c> é só a
/// contagem, como no <c>ContractService.GetAsync</c>; o total segue somando tudo, porque a rota já exige <c>finance.view</c>. Só números: sem documento, e-mail
/// nem nome de pessoa.
/// </summary>
public sealed record ContractResultView(
    Guid ContractId, string Number, Guid? ProjectId, string? ProjectNumber, ExecutionKind ExecutionKind, int Subscriptions, int Titles, ResultRevenue Milestones,
    ResultRevenue? SubscriptionRevenue, ResultRevenue Total, ContractResultCost? Cost, ContractResultMrr? Mrr, DateTimeOffset UpdatedAt, ContractResultClosings? Closings = null);

/// <summary>
/// O que um fechamento aceito do aplicativo parceiro lançou no contrato (INT-09b CA 6 e 7), com a origem "Fechamento {competência}": receita, deduções, custo de repasse,
/// taxa e ajustes (com as competências corrigidas). Custo de repasse, taxa e resultado só com <c>projects.view_cost</c> (nulos sem ela, como o custo do EXE-07).
/// </summary>
public sealed record ContractResultClosing(
    Guid ClosingId, string Competence, string AppName, decimal Revenue, decimal TaxDeductions, decimal? PassThroughCosts, decimal? Fees, decimal Adjustments, decimal? Result,
    IReadOnlyList<string> AdjustsCompetences);

/// <summary>Total dos fechamentos aceitos do contrato e um item por fechamento (o mais recente primeiro). Sem título a pagar ou a receber por trás.</summary>
public sealed record ContractResultClosings(
    decimal Revenue, decimal TaxDeductions, decimal? PassThroughCosts, decimal? Fees, decimal Adjustments, decimal? Result, IReadOnlyList<ContractResultClosing> Items);

/// <summary>
/// Resultado do contrato (EXE-07 CA 1 a 11). A rota exige <c>projects.view</c> e <c>finance.view</c>; o custo é conferido aqui (<c>projects.view_cost</c>) e
/// o MRR também (<c>subscriptions.view</c>). Fontes, num número fixo de consultas: o contrato, o projeto, os aditivos, os marcos e as assinaturas (Commercial);
/// as parcelas pelo <see cref="IReceivables.ForContractAsync"/> e os títulos da assinatura pelo <see cref="ISubscriptionTitles"/> (Finance); o custo pelo
/// <see cref="IProjectMargins"/>; o MRR pelo <see cref="IRecurringRevenueReader"/>. A soma é do <see cref="ContractResultCalculator"/>.
/// </summary>
public sealed class ContractResultService(
    ICommercialDb db, IReceivables receivables, ISubscriptionTitles subscriptionTitles, IProjectMargins margins, IRecurringRevenueReader recurring,
    IPermissionChecker permissions, TimeProvider clock, IPartnerClosings? closings = null)
{
    public async Task<Result<ContractResultView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var contract = await db.Contracts.AsNoTracking().Where(c => c.Id == id)
            .Select(c => new { c.Id, c.Number, c.TotalValue, c.PartyId }).FirstOrDefaultAsync(cancellationToken);
        if (contract is null)
        {
            return ContractService.NotFound();
        }

        var project = await db.Projects.AsNoTracking().Where(p => p.ContractId == id).Select(p => new { p.Id, p.Number, p.ExecutionKind }).FirstOrDefaultAsync(cancellationToken);
        var amendments = await db.ContractAmendments.Where(a => a.ContractId == id && a.Status == AmendmentStatus.Approved).SumAsync(a => a.ValueDelta, cancellationToken);
        var receivedBefore = await db.ContractMilestones.Where(m => m.ContractId == id && m.ReceivedBeforeOnboarding).SumAsync(m => m.Amount, cancellationToken);
        var subscriptionIds = await db.ContractSubscriptions.Where(s => s.ContractId == id).Select(s => s.Id).ToListAsync(cancellationToken);

        var parcels = await receivables.ForContractAsync(id, cancellationToken);
        var monthly = await subscriptionTitles.TitlesAsync(contract.PartyId, subscriptionIds, cancellationToken);
        var titles = parcels.Select(p => new ResultTitle(p.Id, false, State(p.Status), p.DueDate, p.Amount, p.Amount - p.Balance))
            .Concat(monthly.Select(t => new ResultTitle(t.ReceivableId, true, State(t.Status), t.DueDate, t.Amount, t.PaidAmount)))
            .ToList();

        var today = BusinessTime.Today(clock);
        var cost = await CostAsync(project?.Id, cancellationToken);
        if (cost.IsFailure)
        {
            return cost.Error!;
        }

        var figures = ContractResultCalculator.Compute(contract.TotalValue + amendments, receivedBefore, titles, today, cost.Value?.Cost);
        var costView = cost.Value is { } c
            ? new ContractResultCost(c.Cost.Budgeted, c.Cost.Realized, c.Cost.Projected, c.Cost.NoCostBudget, project is not null, c.Lines, figures.Margin!)
            : null;
        // Revisão de segurança EXE-07 (M1): sem subscriptions.view, da assinatura só sai a contagem (mesma regra do ContractService.GetAsync).
        var withSubscriptions = await permissions.HasPermissionAsync(QuoteSubscriptionPlans.ModuleCode, "view", cancellationToken);
        var mrr = withSubscriptions ? await MrrAsync(id, subscriptionIds.Count, today, cancellationToken) : null;
        return new ContractResultView(
            contract.Id, contract.Number, project?.Id, project?.Number, project?.ExecutionKind ?? ExecutionKind.Fabrication, subscriptionIds.Count,
            titles.Select(t => t.Id).Distinct().Count(), figures.Milestones, withSubscriptions ? figures.Subscriptions : null, figures.Total, costView, mrr, clock.GetUtcNow(),
            await ClosingsAsync(id, cost.Value is not null, cancellationToken));
    }

    /// <summary>Fechamentos aceitos dos aplicativos parceiros no contrato (INT-09b CA 6); null sem nenhum. Sem <c>projects.view_cost</c>, sem custo, taxa nem resultado.</summary>
    private async Task<ContractResultClosings?> ClosingsAsync(Guid contractId, bool withCost, CancellationToken ct)
    {
        if (closings is null)
        {
            return null;
        }

        var rows = await closings.ContractResultsAsync(contractId, ct);
        if (rows.Count == 0)
        {
            return null;
        }

        var items = rows.Select(r => new ContractResultClosing(r.ClosingId, r.Competence, r.AppName, r.Revenue, r.TaxDeductions, withCost ? r.PassThroughCosts : null,
            withCost ? r.Fees : null, r.Adjustments, withCost ? r.Result : null, r.AdjustsCompetences)).ToList();
        return new ContractResultClosings(rows.Sum(r => r.Revenue), rows.Sum(r => r.TaxDeductions), withCost ? rows.Sum(r => r.PassThroughCosts) : null,
            withCost ? rows.Sum(r => r.Fees) : null, rows.Sum(r => r.Adjustments), withCost ? rows.Sum(r => r.Result) : null, items);
    }

    /// <summary>Custo do projeto (DSH-02) só com <c>projects.view_cost</c>; sem ela, nulo (nenhum número de custo sai, nem zero). Sem projeto, custo 0.</summary>
    private async Task<Result<(ResultCost Cost, IReadOnlyList<ProjectMarginLine> Lines)?>> CostAsync(Guid? projectId, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync("projects", "view_cost", ct))
        {
            return Result.Success<(ResultCost, IReadOnlyList<ProjectMarginLine>)?>(null);
        }

        if (projectId is not { } pid)
        {
            return Result.Success<(ResultCost, IReadOnlyList<ProjectMarginLine>)?>((ResultCost.None, []));
        }

        var row = await margins.ForProjectAsync(pid, ct);
        if (row.IsFailure)
        {
            return row.Error!;
        }

        var f = row.Value.Figures;
        var lines = f.Lines.Where(l => l.Budgeted != 0 || l.Realized != 0 || l.Projected != 0).ToList();
        return Result.Success<(ResultCost, IReadOnlyList<ProjectMarginLine>)?>((new ResultCost(f.Total.Budgeted, f.Total.Realized, f.Total.Projected, f.NoCostBudget), lines));
    }

    /// <summary>MRR do contrato na competência do mês de hoje, pela função única da REC-01f; nulo sem assinatura. Quem chama já conferiu <c>subscriptions.view</c>.</summary>
    private async Task<ContractResultMrr?> MrrAsync(Guid contractId, int subscriptions, DateOnly today, CancellationToken ct)
    {
        if (subscriptions == 0)
        {
            return null;
        }

        var competence = new DateOnly(today.Year, today.Month, 1);
        var mrr = await recurring.ContractMrrAsync(contractId, competence, ct);
        return new ContractResultMrr(competence, mrr, mrr * 12);
    }

    private static ResultTitleState State(ReceivableStatus status) => status switch
    {
        ReceivableStatus.Planned => ResultTitleState.Planned,
        ReceivableStatus.Cancelled => ResultTitleState.Cancelled,
        _ => ResultTitleState.Issued,
    };
}
