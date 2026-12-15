using System.Text.Json.Serialization;
using BemAqui.Commercial.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>
/// Período sem receita da assinatura (REC-01f): da suspensão à retomada. <c>From</c> é a primeira competência sem receita; <c>Until</c>, a primeira com
/// receita de novo (nula enquanto suspensa). As duas pela mesma regra do piso da retomada (REC-01e: a primeira competência com vencimento depois do dia).
/// </summary>
public sealed record RevenuePause(DateOnly From, DateOnly? Until);

/// <summary>
/// Assinatura vista pela receita recorrente (REC-01f): o que a reconstrução precisa, lido do Commercial (assinatura, reajustes confirmados, trocas aprovadas
/// e suspensões do histórico). <c>LastCompetence</c> é a última competência com receita (cancelada, encerrada ou com prazo final); nula = sem fim.
/// </summary>
public sealed record RevenueSubscription(
    Guid Id, Guid ContractId, Guid PartyId, string PlanName, decimal ContractedAmount, SubscriptionStatus Status, DateOnly? StartedOn, int FreeMonths,
    DateOnly? LastCompetence, IReadOnlyList<SubscriptionPriceStep> Steps, IReadOnlyList<RevenuePause> Pauses)
{
    /// <summary>Preço e plano por competência: o mesmo cálculo da cobrança (<see cref="BillableSubscription.AmountFor"/>), nunca outro.</summary>
    private BillableSubscription Pricing =>
        new BillableSubscription(Id, ContractId, PartyId, PlanName, ContractedAmount, 1, StartedOn ?? DateOnly.MinValue, FreeMonths, false, PriceSteps: Steps);

    /// <summary>Primeira competência com receita: o mês do início depois da carência (os meses de cortesia "ainda vão começar").</summary>
    public DateOnly? RevenueStart => StartedOn is { } s ? RecurringRevenue.MonthOf(s).AddMonths(FreeMonths) : null;

    // Sem degraus, o preço e o plano são os contratados (o mesmo resultado do BillableSubscription), sem montar o objeto a cada competência: o painel chama
    // isto dezenas de vezes por assinatura (REC-01f CA 5, carga de 10 mil).
    public decimal AmountFor(DateOnly competence) => Steps.Count == 0 ? ContractedAmount : Pricing.AmountFor(competence);

    public string PlanNameFor(DateOnly competence) => Steps.Count == 0 ? PlanName : Pricing.PlanNameFor(competence);

    public bool IsPausedIn(DateOnly competence)
    {
        foreach (var p in Pauses)
        {
            if (competence >= p.From && (p.Until is not { } until || competence < until))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Movimento da assinatura de uma competência para a seguinte (benchmark: ChartMogul e Baremetrics).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RevenueMovement>))]
public enum RevenueMovement
{
    None,
    New,
    Expansion,
    Contraction,
    Churn,
    Paused,
    Reactivation,
}

/// <summary>
/// MRR de uma competência e a composição em relação à anterior. Fecha sempre: <c>Mrr</c> = MRR anterior + novo + reativação + expansão − contração − churn −
/// suspensão.
/// </summary>
public sealed record MrrMonth(
    DateOnly Competence, decimal Mrr, int ActiveCount, decimal PreviousMrr, decimal New, int NewCount, decimal Expansion, decimal Contraction, decimal Churn, int ChurnCount,
    decimal Paused, decimal Reactivation)
{
    /// <summary>Churn de receita: MRR perdido ÷ MRR do início do mês (o fim do mês anterior). Sem MRR no início, nulo.</summary>
    public decimal? ChurnPct => PreviousMrr > 0 ? Math.Round(Churn / PreviousMrr * 100m, 2) : null;

    public decimal NetNew => New + Reactivation + Expansion - Contraction - Churn - Paused;
}

/// <summary>
/// Receita recorrente (REC-01f CA 1, 2 e 9; decisão do PO: por competência). Função única: o painel, a projeção diária (<c>mrr_snapshots</c>) e a aba
/// "Resultado" do contrato (EXE-07) usam só ela. A receita da competência é a mensalidade daquele mês (degraus de reajuste e troca de plano) de cada assinatura
/// que tem receita nela: depois do início e da carência, fora da suspensão e até a última competência cobrada. Reconstruída do histórico, nunca do estado de hoje.
/// </summary>
public static class RecurringRevenue
{
    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>A assinatura tem receita na competência?</summary>
    public static bool HasRevenueIn(RevenueSubscription s, DateOnly competence)
    {
        ArgumentNullException.ThrowIfNull(s);
        var month = MonthOf(competence);
        return s.RevenueStart is { } start && month >= start && (s.LastCompetence is not { } last || month <= last) && !s.IsPausedIn(month);
    }

    /// <summary>Contribuição da assinatura para o MRR da competência (0 sem receita nela).</summary>
    public static decimal AmountIn(RevenueSubscription s, DateOnly competence) => HasRevenueIn(s, competence) ? s.AmountFor(MonthOf(competence)) : 0m;

    /// <summary>MRR da competência (por exemplo, o de um contrato na EXE-07).</summary>
    public static decimal MrrOf(IEnumerable<RevenueSubscription> subscriptions, DateOnly competence) => subscriptions.Sum(s => AmountIn(s, competence));

    /// <summary>Movimento da assinatura da competência anterior para esta.</summary>
    public static (RevenueMovement Movement, decimal Delta) MovementOf(RevenueSubscription s, DateOnly competence)
    {
        ArgumentNullException.ThrowIfNull(s);
        var month = MonthOf(competence);
        return Classify(s, month, AmountIn(s, month.AddMonths(-1)), AmountIn(s, month));
    }

    /// <summary>Movimento com as receitas do mês anterior e do mês já calculadas (a série reaproveita as contas de cada competência).</summary>
    private static (RevenueMovement Movement, decimal Delta) Classify(RevenueSubscription s, DateOnly month, decimal before, decimal now)
    {
        if (before == 0m && now > 0m)
        {
            return (s.RevenueStart < month ? RevenueMovement.Reactivation : RevenueMovement.New, now);
        }

        if (before > 0m && now == 0m)
        {
            // Suspensa que nunca voltou e depois foi cancelada ou encerrada: a perda é churn, no mês em que a receita parou.
            var paused = s.IsPausedIn(month) && !(s.Status is SubscriptionStatus.Cancelled or SubscriptionStatus.Ended && s.Pauses.Any(p => p.Until is null && month >= p.From));
            return (paused ? RevenueMovement.Paused : RevenueMovement.Churn, before);
        }

        if (before > 0m && now != before)
        {
            return (now > before ? RevenueMovement.Expansion : RevenueMovement.Contraction, Math.Abs(now - before));
        }

        return (RevenueMovement.None, 0m);
    }

    /// <summary>MRR e composição de uma competência.</summary>
    public static MrrMonth Month(IReadOnlyCollection<RevenueSubscription> subscriptions, DateOnly competence) => Series(subscriptions, competence, 1)[0];

    /// <summary>
    /// Série de <paramref name="months"/> competências terminando em <paramref name="until"/> (inclusiva), da mais antiga para a mais nova. Uma passada por
    /// assinatura: a receita de cada competência (e da anterior à primeira) é calculada uma vez só e serve ao MRR, ao MRR anterior e ao movimento.
    /// </summary>
    public static IReadOnlyList<MrrMonth> Series(IReadOnlyCollection<RevenueSubscription> subscriptions, DateOnly until, int months = 12)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        if (months <= 0)
        {
            return [];
        }

        var first = MonthOf(until).AddMonths(1 - months);
        // competences[0] é o mês anterior à primeira competência da série.
        var competences = new DateOnly[months + 1];
        for (var i = 0; i <= months; i++)
        {
            competences[i] = first.AddMonths(i - 1);
        }

        var totals = new MonthTotals[months];
        for (var i = 0; i < months; i++)
        {
            totals[i] = new MonthTotals();
        }

        var amounts = new decimal[months + 1];
        foreach (var s in subscriptions)
        {
            for (var i = 0; i <= months; i++)
            {
                amounts[i] = AmountIn(s, competences[i]);
            }

            for (var i = 0; i < months; i++)
            {
                totals[i].Add(s, competences[i + 1], amounts[i], amounts[i + 1]);
            }
        }

        var series = new List<MrrMonth>(months);
        for (var i = 0; i < months; i++)
        {
            series.Add(totals[i].ToMonth(competences[i + 1]));
        }

        return series;
    }

    /// <summary>
    /// Suspensões do histórico em períodos sem receita: cada suspensão até a retomada seguinte (ou em aberto). <paramref name="events"/> são os fatos da
    /// assinatura, em ordem: (dia, true = suspensão / false = retomada).
    /// </summary>
    public static IReadOnlyList<RevenuePause> Pauses(IEnumerable<(DateOnly On, bool Suspend)> events, int dueDay)
    {
        ArgumentNullException.ThrowIfNull(events);
        var pauses = new List<RevenuePause>();
        DateOnly? from = null;
        foreach (var (on, suspend) in events)
        {
            if (suspend && from is null)
            {
                from = Floor(on, dueDay);
            }
            else if (!suspend && from is { } start)
            {
                var until = Floor(on, dueDay);
                if (until > start)
                {
                    pauses.Add(new RevenuePause(start, until));
                }

                from = null;
            }
        }

        if (from is { } open)
        {
            pauses.Add(new RevenuePause(open, null));
        }

        return pauses;
    }

    /// <summary>A primeira competência com vencimento depois do dia (a mesma regra do piso da retomada da REC-01e).</summary>
    public static DateOnly Floor(DateOnly on, int dueDay) => SubscriptionLifecycleRules.ResumeFloor(on, dueDay);

    /// <summary>Somatório de uma competência: MRR, MRR anterior e a composição pelo movimento de cada assinatura.</summary>
    private sealed class MonthTotals
    {
        private decimal mrr, previous, added, expansion, contraction, churn, paused, reactivation;
        private int active, newCount, churnCount;

        public void Add(RevenueSubscription s, DateOnly month, decimal before, decimal now)
        {
            if (now > 0)
            {
                mrr += now;
                active++;
            }

            previous += before;
            var (movement, delta) = Classify(s, month, before, now);
            switch (movement)
            {
                case RevenueMovement.New:
                    added += delta;
                    newCount++;
                    break;
                case RevenueMovement.Expansion:
                    expansion += delta;
                    break;
                case RevenueMovement.Contraction:
                    contraction += delta;
                    break;
                case RevenueMovement.Churn:
                    churn += delta;
                    churnCount++;
                    break;
                case RevenueMovement.Paused:
                    paused += delta;
                    break;
                case RevenueMovement.Reactivation:
                    reactivation += delta;
                    break;
                case RevenueMovement.None:
                default:
                    break;
            }
        }

        public MrrMonth ToMonth(DateOnly month) =>
            new(month, mrr, active, previous, added, newCount, expansion, contraction, churn, churnCount, paused, reactivation);
    }
}

/// <summary>
/// Projeção diária da receita recorrente (<c>commercial.mrr_snapshots</c>, REC-01f CA 5): uma linha por dia, gravada pelo job do tenant e idempotente por
/// <c>snapshot_date</c> (a segunda rodada do dia sobrescreve). Só números, sem cliente.
/// </summary>
public sealed class MrrSnapshot : Entity
{
    public DateOnly SnapshotDate { get; init; }

    public DateOnly Competence { get; init; }

    public decimal Mrr { get; init; }

    public int ActiveCount { get; init; }

    public decimal NewMrr { get; init; }

    public decimal ExpansionMrr { get; init; }

    public decimal ContractionMrr { get; init; }

    public decimal ChurnMrr { get; init; }

    public decimal PausedMrr { get; init; }

    public decimal ReactivationMrr { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}
