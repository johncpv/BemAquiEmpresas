namespace BemAqui.Commercial.Domain;

/// <summary>Situação de um título para o resultado do contrato (EXE-07): previsto (marco por evento sem data), emitido ou cancelado.</summary>
public enum ResultTitleState
{
    Planned,
    Issued,
    Cancelled,
}

/// <summary>Título do contrato visto pelo resultado (EXE-07): parcela de marco ou título da assinatura, sem cliente nem dado pessoal.</summary>
public sealed record ResultTitle(Guid Id, bool IsSubscription, ResultTitleState State, DateOnly? DueDate, decimal Amount, decimal PaidAmount);

/// <summary>Receita de uma origem (Marcos, Assinatura ou o total): contratada, faturada, recebida, a receber (faturada − recebida) e vencida (saldo vencido).</summary>
public sealed record ResultRevenue(decimal Contracted, decimal Billed, decimal Received, decimal Receivable, decimal Overdue)
{
    public static readonly ResultRevenue Zero = new(0, 0, 0, 0, 0);

    public ResultRevenue Plus(ResultRevenue other) =>
        new(Contracted + other.Contracted, Billed + other.Billed, Received + other.Received, Receivable + other.Receivable, Overdue + other.Overdue);
}

/// <summary>Custo do projeto do contrato pelo cálculo único do DSH-02: orçado, realizado e projetado; <c>NoCostBudget</c> = projeto sem orçamento de custo.</summary>
public sealed record ResultCost(decimal Budgeted, decimal Realized, decimal Projected, bool NoCostBudget)
{
    /// <summary>Contrato sem projeto (só assinatura): não há custo direto lançado (decisão 2 da EXE-07).</summary>
    public static readonly ResultCost None = new(0, 0, 0, false);
}

/// <summary>
/// Margem do contrato (EXE-07 CA 3): prevista = contratada − orçado (null sem orçamento de custo); atual = contratada − projetado; % sobre a contratada
/// (4 casas, contratada 0 → null) e o desvio em pontos percentuais (atual − prevista).
/// </summary>
public sealed record ResultMargin(decimal? Planned, decimal? PlannedPct, decimal Current, decimal? CurrentPct, decimal? DeviationPp);

/// <summary>Resultado do contrato (EXE-07): a receita por origem e no total e, com custo, a margem.</summary>
public sealed record ContractResultFigures(ResultRevenue Milestones, ResultRevenue Subscriptions, ResultRevenue Total, ResultMargin? Margin);

/// <summary>
/// Um cálculo só do resultado do contrato (EXE-07 CA 1 a 6), puro e testado uma vez:
/// <list type="bullet">
/// <item><b>Contratada</b>: marcos = valor vigente (contrato + aditivos aprovados); assinatura = títulos emitidos e não cancelados (mensalidades,
/// proporcional, migrada, multa e diferença; a cortesia não tem título).</item>
/// <item><b>Faturada</b>: títulos fora de previsto e cancelado; o marco recebido antes da implantação (sem título) conta como faturado e recebido.</item>
/// <item><b>Recebida</b>: soma do pago dos títulos não cancelados. <b>A receber</b> = faturada − recebida. <b>Vencida</b> = saldo dos títulos emitidos com
/// vencimento antes de hoje.</item>
/// <item>O mesmo título nos dois lados (título do contrato migrado para a assinatura, REC-01c) conta uma vez, como marco.</item>
/// </list>
/// </summary>
public static class ContractResultCalculator
{
    public static ContractResultFigures Compute(
        decimal milestonesContracted, decimal receivedBeforeOnboarding, IEnumerable<ResultTitle> titles, DateOnly today, ResultCost? cost)
    {
        ArgumentNullException.ThrowIfNull(titles);
        var unique = titles.GroupBy(t => t.Id).Select(g => g.OrderBy(t => t.IsSubscription).First()).ToList();
        var milestones = Revenue(unique.Where(t => !t.IsSubscription), today, milestonesContracted, receivedBeforeOnboarding);
        var subscriptionTitles = unique.Where(t => t.IsSubscription).ToList();
        var subscriptions = Revenue(subscriptionTitles, today, subscriptionTitles.Where(t => t.State != ResultTitleState.Cancelled).Sum(t => t.Amount), 0);
        var total = milestones.Plus(subscriptions);
        return new ContractResultFigures(milestones, subscriptions, total, cost is null ? null : Margin(total.Contracted, cost));
    }

    public static ResultMargin Margin(decimal contracted, ResultCost cost)
    {
        ArgumentNullException.ThrowIfNull(cost);
        // Receita sem custo orçado: a margem prevista seria 100%, o que é falta de orçamento (a mesma regra do DSH-02).
        decimal? planned = cost.NoCostBudget ? null : contracted - cost.Budgeted;
        var plannedPct = planned is { } p ? ProjectMarginCalculator.Pct(p, contracted) : null;
        var current = contracted - cost.Projected;
        var currentPct = ProjectMarginCalculator.Pct(current, contracted);
        return new ResultMargin(planned, plannedPct, current, currentPct, plannedPct is { } a && currentPct is { } b ? b - a : null);
    }

    private static ResultRevenue Revenue(IEnumerable<ResultTitle> titles, DateOnly today, decimal contracted, decimal receivedBefore)
    {
        decimal billed = receivedBefore, received = receivedBefore, overdue = 0;
        foreach (var t in titles)
        {
            if (t.State != ResultTitleState.Cancelled)
            {
                received += t.PaidAmount;
            }

            if (t.State != ResultTitleState.Issued)
            {
                continue;
            }

            billed += t.Amount;
            var balance = t.Amount - t.PaidAmount;
            if (balance > 0 && t.DueDate is { } due && due < today)
            {
                overdue += balance;
            }
        }

        return new ResultRevenue(contracted, billed, received, billed - received, overdue);
    }
}
