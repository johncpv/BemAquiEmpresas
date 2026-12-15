using System.Globalization;
using BemAqui.Finance.Domain;

namespace BemAqui.Finance.Application.PartnerHealth;

/// <summary>
/// Regras puras da saúde da integração (INT-15): o lote que falta (CA 2), a competência aberta e o fechamento atrasado (CA 1). Testadas por unidade; o serviço só lê o
/// banco e o calendário e chama estas funções.
/// </summary>
public static class PartnerHealthRules
{
    /// <summary>Prazo padrão para o lote de um dia chegar (CA 2): 2 dias úteis.</summary>
    public const int DefaultMissingBatchBusinessDays = 2;

    public const int MinMissingBatchBusinessDays = 1;

    public const int MaxMissingBatchBusinessDays = 10;

    /// <summary>Quantos dias para trás a saúde procura lote que falta e lote sem conciliar.</summary>
    public const int LookbackDays = 35;

    /// <summary>Conta que recebeu lote do aplicativo nos últimos <see cref="ActiveAccountDays"/> dias entra na conferência do lote que falta.</summary>
    public const int ActiveAccountDays = 90;

    /// <summary>Recusas de título contam nos últimos 7 dias (CA 1).</summary>
    public const int RefusedReceivablesDays = 7;

    /// <summary>Prefixo das rotas de título a receber do contrato <c>partner-finance-v1</c> (INT-08a): as recusas nelas são os "títulos recusados".</summary>
    public const string ReceivablesRoutePrefix = "/api/v1/integration/receivables";

    /// <summary>Prefixo das rotas do lote de liquidação (INT-14a).</summary>
    public const string SettlementRoutePrefix = "/api/v1/integration/settlement-batches";

    /// <summary>Alerta de cancelamentos e reduções de valor de títulos pelo aplicativo num dia (revisão de segurança da INT-08a, M2): a partir de tantos no dia.</summary>
    public const int MaxDailyChanges = 10;

    /// <summary>... ou a partir deste percentual dos títulos abertos do aplicativo.</summary>
    public const int MaxDailyChangesPct = 20;

    /// <summary>
    /// Cancelamentos e reduções de valor do dia passaram do limite? Padrão: 10 no dia ou 20% dos títulos abertos do aplicativo (os cancelados hoje contam na base, para
    /// o aplicativo que cancela tudo não escapar do percentual). Sem nenhuma mudança, nunca.
    /// </summary>
    public static bool TooManyChanges(int changesToday, int openTitles) =>
        changesToday > 0 && (changesToday >= MaxDailyChanges || changesToday * 100 >= MaxDailyChangesPct * (openTitles + changesToday));

    public static int DeadlineOf(int? configured) => configured is { } days ? Math.Clamp(days, MinMissingBatchBusinessDays, MaxMissingBatchBusinessDays) : DefaultMissingBatchBusinessDays;

    /// <summary>
    /// Dias úteis sem lote numa conta com extrato, já depois do prazo (CA 2). Um dia <c>d</c> falta quando: é dia útil, a conta tem linha de extrato nele (houve
    /// movimento: dia sem extrato não cobra lote), o aplicativo não mandou lote da conta nele, não é antes do primeiro lote do aplicativo na conta e já passaram mais de
    /// <paramref name="deadline"/> dias úteis depois dele até hoje. Em ordem crescente.
    /// </summary>
    /// <param name="workingDates">Dias úteis da janela até hoje, em ordem.</param>
    public static IReadOnlyList<DateOnly> MissingDates(
        IReadOnlyList<DateOnly> workingDates, IReadOnlySet<DateOnly> statementDates, IReadOnlySet<DateOnly> batchDates, DateOnly firstBatch, DateOnly today, int deadline)
    {
        ArgumentNullException.ThrowIfNull(workingDates);
        ArgumentNullException.ThrowIfNull(statementDates);
        ArgumentNullException.ThrowIfNull(batchDates);
        var missing = new List<DateOnly>();
        foreach (var day in workingDates)
        {
            if (day >= today || day < firstBatch || batchDates.Contains(day) || !statementDates.Contains(day))
            {
                continue;
            }

            // Dias úteis depois de "day" até hoje (inclusive).
            if (workingDates.Count(d => d > day && d <= today) > deadline)
            {
                missing.Add(day);
            }
        }

        return missing;
    }

    /// <summary>Dias úteis desde o último lote até hoje (exclusive o dia do lote); 0 se o lote é de hoje ou não há lote.</summary>
    public static int BusinessDaysSince(IReadOnlyList<DateOnly> workingDates, DateOnly? lastBatch, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(workingDates);
        return lastBatch is { } last ? workingDates.Count(d => d > last && d <= today) : 0;
    }

    /// <summary>
    /// Competência aberta (CA 1): o mês seguinte ao último fechamento aceito; sem aceite, o mês do primeiro fechamento recebido; sem nada, null. <c>Late</c> diz se o mês
    /// já acabou e ainda não há fechamento aguardando aceite para ele.
    /// </summary>
    public static (DateOnly? Competence, bool Late) OpenCompetence(IReadOnlyCollection<(DateOnly Competence, PartnerClosingStatus Status)> closings, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(closings);
        if (closings.Count == 0)
        {
            return (null, false);
        }

        var accepted = closings.Where(c => c.Status == PartnerClosingStatus.Accepted).Select(c => (DateOnly?)c.Competence).Max();
        var open = accepted is { } last ? last.AddMonths(1) : closings.Min(c => c.Competence);
        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        var awaiting = closings.Any(c => c.Competence == open && c.Status == PartnerClosingStatus.AwaitingAcceptance);
        return (open, open < currentMonth && !awaiting);
    }

    public static string DayLabel(DateOnly day) => day.ToString("dd/MM", CultureInfo.InvariantCulture);

    public static string MonthLabel(DateOnly month) => month.ToString("MM/yyyy", CultureInfo.InvariantCulture);
}
