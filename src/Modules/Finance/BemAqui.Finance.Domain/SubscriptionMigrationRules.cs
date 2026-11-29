namespace BemAqui.Finance.Domain;

/// <summary>O que a sugestão de vínculo precisa saber de um título (REC-01c CA 2).</summary>
public sealed record MigrationTitleFacts(Guid Id, DateOnly? DueDate, decimal Amount, bool Eligible);

/// <summary>
/// Regras puras da migração dos títulos lançados à mão para a assinatura (REC-01c): sugestão do vínculo pelo mês do vencimento e pelo valor, o padrão do
/// assistente (dia e valor mais comuns) e o piso da cobrança (<c>billing_start_competence</c>). A sugestão nunca decide sozinha: o usuário confirma cada vínculo.
/// </summary>
public static class SubscriptionMigrationRules
{
    /// <summary>Limite de vínculos por migração (10 anos de mensalidades).</summary>
    public const int MaxLinks = 120;

    /// <summary>
    /// Sugestão (CA 2): competência = mês do vencimento. Dois títulos no mesmo mês: fica o de valor mais próximo da mensalidade (empate: o que vence
    /// primeiro); o outro fica sem sugestão. Título inelegível (cancelado, implantação, já vinculado) ou sem vencimento nunca é sugerido.
    /// </summary>
    public static IReadOnlyDictionary<Guid, DateOnly> Suggest(IEnumerable<MigrationTitleFacts> titles, decimal monthly)
    {
        ArgumentNullException.ThrowIfNull(titles);
        var result = new Dictionary<Guid, DateOnly>();
        foreach (var month in titles.Where(t => t.Eligible && t.DueDate is not null).GroupBy(t => SubscriptionSchedule.CompetenceOf(t.DueDate!.Value)))
        {
            var best = month.OrderBy(t => Math.Abs(t.Amount - monthly)).ThenBy(t => t.DueDate).ThenBy(t => t.Id).First();
            result[best.Id] = month.Key;
        }

        return result;
    }

    /// <summary>Vencimento da competência no dia fixo, pela mesma função do job (<see cref="SubscriptionSchedule.ChargeFor"/>).</summary>
    public static DateOnly DueOf(int dueDay, DateOnly startedOn, DateOnly competence) =>
        SubscriptionSchedule.ChargeFor(1m, dueDay, startedOn, 0, false, competence).DueDate;

    /// <summary>
    /// Piso da cobrança (CA 4): a primeira competência, do mês do início em diante, sem título vinculado e com o vencimento de hoje em diante. Decisão sem o
    /// PO (a mais segura): o ERP nunca nasce título já vencido na migração; a competência passada sem título fica na prévia como "não será gerada" e quem
    /// quiser cobra por "Gerar competência agora".
    /// </summary>
    public static DateOnly BillingStart(DateOnly startedOn, int dueDay, IReadOnlyCollection<DateOnly> covered, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(covered);
        var competence = SubscriptionSchedule.CompetenceOf(startedOn);
        while (DueOf(dueDay, startedOn, competence) < today)
        {
            competence = competence.AddMonths(1);
        }

        while (covered.Contains(competence))
        {
            competence = competence.AddMonths(1);
        }

        return competence;
    }

    /// <summary>Competências sem título antes do piso: o ERP não as gera (a prévia mostra, CA 6).</summary>
    public static IReadOnlyList<DateOnly> Skipped(DateOnly startedOn, DateOnly billingStart, IReadOnlyCollection<DateOnly> covered)
    {
        ArgumentNullException.ThrowIfNull(covered);
        var result = new List<DateOnly>();
        for (var competence = SubscriptionSchedule.CompetenceOf(startedOn); competence < billingStart; competence = competence.AddMonths(1))
        {
            if (!covered.Contains(competence))
            {
                result.Add(competence);
            }
        }

        return result;
    }
}
