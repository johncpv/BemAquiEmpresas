using System.Globalization;
using BemAqui.Finance.Domain;

namespace BemAqui.Finance.Application.PartnerLimits;

/// <summary>Teto efetivo do aplicativo: ligado e os três limites (inclusivos).</summary>
public sealed record PartnerLimitValues(bool Enabled, int DailyCount, decimal DailyAmount, decimal SingleAmount);

/// <summary>Estatística dos últimos 3 meses (CA 4): média diária, maior dia e p95, em quantidade e em valor, e o p95 das baixas individuais.</summary>
public sealed record PartnerLimitStats(
    int Days, decimal AverageCount, int MaxCount, decimal P95Count, decimal AverageAmount, decimal MaxAmount, decimal P95Amount, decimal P95Single);

/// <summary>Sugestão de teto ≈ 2 × p95, arredondada (CA 4).</summary>
public sealed record PartnerLimitSuggestion(int DailyCount, decimal DailyAmount, decimal SingleAmount);

/// <summary>
/// Regras puras do teto de baixas automáticas (INT-18): padrões (D8), estatística e sugestão (CA 4), conferência inclusiva (CA 15), afrouxar (CA 30), o resumo da
/// alteração (CA 11) e o aviso dos 80% (CA 19). Testadas por unidade.
/// </summary>
public static class PartnerLimitRules
{
    /// <summary>Dias de uso antes da sugestão aparecer (CA 5).</summary>
    public const int MinHistoryDays = 30;

    /// <summary>Janela da estatística (CA 4).</summary>
    public const int StatsMonths = 3;

    /// <summary>Uso acima de 80% do teto (CA 19)…</summary>
    public const decimal NearShare = 0.8m;

    /// <summary>…em 5 dias do mesmo mês avisa.</summary>
    public const int NearDaysPerMonth = 5;

    /// <summary>Fronteiras do que se digita na tela.</summary>
    public const int MaxDailyCount = 100_000;

    public const decimal MaxAmount = 100_000_000m;

    /// <summary>Aviso prévio para aplicativo já conectado (CA 31): o teto liga 15 dias depois da linha no CHANGELOG.</summary>
    public const int LegacyNoticeDays = 15;

    /// <summary>Padrões do tenant (D8/P2, pendentes de confirmação do PO): 10 baixas/dia, R$ 20.000,00/dia e R$ 5.000,00 por baixa.</summary>
    public static readonly PartnerLimitValues TenantDefaults = new(true, 10, 20_000m, 5_000m);

    /// <summary>Empresa de teste (sandbox, CA 31): teto baixo, para o cenário "acima do teto" aparecer cedo no teste do parceiro.</summary>
    public static readonly PartnerLimitValues SandboxDefaults = new(true, 3, 1_000m, 500m);

    /// <summary>p95 pelo método do posto mais próximo (sem interpolação): com poucos dias, o próprio maior valor.</summary>
    public static decimal Percentile95(IReadOnlyCollection<decimal> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return 0m;
        }

        var sorted = values.OrderBy(v => v).ToList();
        var rank = (int)Math.Ceiling(0.95m * sorted.Count);
        return sorted[Math.Clamp(rank, 1, sorted.Count) - 1];
    }

    /// <summary>
    /// Estatística dos dias da janela (CA 4). <paramref name="days"/> tem uma linha por dia de uso, inclusive os dias sem baixa (zero): o dia zero entra na média e no
    /// p95. <paramref name="singles"/> são os valores de cada baixa.
    /// </summary>
    public static PartnerLimitStats Stats(IReadOnlyList<(int Count, decimal Amount)> days, IReadOnlyCollection<decimal> singles)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentNullException.ThrowIfNull(singles);
        if (days.Count == 0)
        {
            return new PartnerLimitStats(0, 0m, 0, 0m, 0m, 0m, 0m, Percentile95(singles));
        }

        return new PartnerLimitStats(days.Count,
            Math.Round(days.Average(d => (decimal)d.Count), 2, MidpointRounding.AwayFromZero), days.Max(d => d.Count),
            Percentile95(days.Select(d => (decimal)d.Count).ToList()),
            Math.Round(days.Average(d => d.Amount), 2, MidpointRounding.AwayFromZero), days.Max(d => d.Amount), Percentile95(days.Select(d => d.Amount).ToList()),
            Percentile95(singles));
    }

    /// <summary>Sugestão (CA 4): quantidade 2 × p95 para cima ao inteiro (mínimo 1); valores 2 × p95 para cima ao múltiplo de R$ 100,00 (mínimo R$ 100,00).</summary>
    public static PartnerLimitSuggestion Suggest(PartnerLimitStats stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        return new PartnerLimitSuggestion(Math.Max(1, (int)Math.Ceiling(2m * stats.P95Count)), Math.Max(100m, RoundUp100(2m * stats.P95Amount)),
            Math.Max(100m, RoundUp100(2m * stats.P95Single)));
    }

    public static decimal RoundUp100(decimal value) => Math.Ceiling(value / 100m) * 100m;

    /// <summary>Revisão de segurança (B2): o teto inicial vindo do histórico nunca passa de 5 × o padrão do tenant (histórico inflado não abre o teto).</summary>
    public const int InitialCapFactor = 5;

    /// <summary>
    /// O teto com que o aplicativo nasce (CA 6 e 31, P2 e P3): os padrões do tenant; com histórico de 30 dias ou mais (aplicativo já conectado), o maior entre o padrão e
    /// a sugestão, limite a limite, nunca acima de 5 × o padrão (B2).
    /// </summary>
    public static PartnerLimitValues Initial(PartnerLimitValues defaults, PartnerLimitSuggestion? suggestion)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        return suggestion is null
            ? defaults
            : new PartnerLimitValues(true, Math.Min(Math.Max(defaults.DailyCount, suggestion.DailyCount), defaults.DailyCount * InitialCapFactor),
                Math.Min(Math.Max(defaults.DailyAmount, suggestion.DailyAmount), defaults.DailyAmount * InitialCapFactor),
                Math.Min(Math.Max(defaults.SingleAmount, suggestion.SingleAmount), defaults.SingleAmount * InitialCapFactor));
    }

    /// <summary>
    /// Por que a operação passaria do teto (CA 7 e 15, inclusivo): primeiro o valor da própria baixa, depois a contagem, depois o valor do dia; null = cabe. Com o
    /// teto desligado, sempre cabe.
    /// </summary>
    public static string? Exceeds(PartnerLimitValues limits, int usedCount, decimal usedAmount, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (!limits.Enabled)
        {
            return null;
        }

        if (amount > limits.SingleAmount)
        {
            return PartnerOperationReasons.SingleAmount;
        }

        if (usedCount + 1 > limits.DailyCount)
        {
            return PartnerOperationReasons.DailyCount;
        }

        return usedAmount + amount > limits.DailyAmount ? PartnerOperationReasons.DailyAmount : null;
    }

    /// <summary>Afrouxar (CA 30): desligar o teto ou subir qualquer limite. Exige também <c>finance.approve</c>.</summary>
    public static bool IsLoosening(PartnerLimitValues before, PartnerLimitValues after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return (before.Enabled && !after.Enabled) || after.DailyCount > before.DailyCount || after.DailyAmount > before.DailyAmount || after.SingleAmount > before.SingleAmount;
    }

    /// <summary>Resumo do aviso aos Proprietários (CA 11): "Limite de baixa do aplicativo X: de 20 baixas para 50 baixas por dia".</summary>
    public static string ChangeSummary(string appName, PartnerLimitValues before, PartnerLimitValues after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var prefix = "Limite de baixa do aplicativo " + appName + ": ";
        if (before.Enabled && !after.Enabled)
        {
            return prefix + "teto desligado (as baixas passam sem aprovação).";
        }

        if (!before.Enabled && after.Enabled)
        {
            return prefix + "teto ligado com " + Describe(after) + ".";
        }

        var parts = new List<string>();
        if (before.DailyCount != after.DailyCount)
        {
            parts.Add($"de {Count(before.DailyCount)} para {Count(after.DailyCount)} por dia");
        }

        if (before.DailyAmount != after.DailyAmount)
        {
            parts.Add($"valor do dia de {Money(before.DailyAmount)} para {Money(after.DailyAmount)}");
        }

        if (before.SingleAmount != after.SingleAmount)
        {
            parts.Add($"valor máximo de uma baixa de {Money(before.SingleAmount)} para {Money(after.SingleAmount)}");
        }

        return prefix + (parts.Count == 0 ? "sem mudança." : string.Join("; ", parts) + ".");
    }

    /// <summary>"10 baixas por dia, até R$ 20.000,00 por dia e R$ 5.000,00 por baixa".</summary>
    public static string Describe(PartnerLimitValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return $"{Count(values.DailyCount)} por dia, até {Money(values.DailyAmount)} por dia e {Money(values.SingleAmount)} por baixa";
    }

    /// <summary>Uso do dia acima de 80% do teto, em contagem ou em valor (CA 19).</summary>
    public static bool IsNear(PartnerLimitValues limits, int count, decimal amount)
    {
        ArgumentNullException.ThrowIfNull(limits);
        return limits.Enabled && (count >= NearShare * limits.DailyCount || amount >= NearShare * limits.DailyAmount);
    }

    /// <summary>Tendência do aviso dos 80% (CA 19): média diária dos últimos 3 meses e o crescimento do mês mais recente sobre o mais antigo.</summary>
    public static string Trend(IReadOnlyList<(DateOnly Month, decimal AverageCount)> months)
    {
        ArgumentNullException.ThrowIfNull(months);
        if (months.Count == 0)
        {
            return "Sem histórico para a tendência.";
        }

        var average = Math.Round(months.Average(m => m.AverageCount), 1, MidpointRounding.AwayFromZero);
        var first = months[0].AverageCount;
        var last = months[^1].AverageCount;
        var text = $"Média de {average.ToString("0.#", PtBr)} baixas por dia nos últimos {months.Count} meses";
        if (months.Count > 1 && first > 0)
        {
            var growth = Math.Round((last - first) / first * 100m, 0, MidpointRounding.AwayFromZero);
            text += growth >= 0 ? $", crescimento de {growth.ToString("0", PtBr)}%" : $", queda de {(-growth).ToString("0", PtBr)}%";
        }

        return text + ".";
    }

    /// <summary>Motivo do 202 em português, para a fila e a ajuda.</summary>
    public static string ReasonText(string reason) => reason switch
    {
        PartnerOperationReasons.DailyCount => "Passou da quantidade de baixas do dia",
        PartnerOperationReasons.DailyAmount => "Passou do valor total do dia",
        PartnerOperationReasons.SingleAmount => "Passou do valor máximo de uma baixa",
        PartnerOperationReasons.ApprovalThreshold => "Cancelamento acima da alçada",
        PartnerOperationReasons.TitlePending => "O título já tinha outra operação aguardando",
        PartnerOperationReasons.AfterRejection => "Nova tentativa depois de uma recusa",
        _ => reason,
    };

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static string Count(int n) => n == 1 ? "1 baixa" : n.ToString("N0", PtBr) + " baixas";

    private static string Money(decimal value) => value.ToString("C2", PtBr);
}
