using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>Situação da proposta de reajuste anual (REC-01d): pendente, confirmada, dispensada ou vencida sem confirmação (nada muda sozinho).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AdjustmentStatus>))]
public enum AdjustmentStatus
{
    Pending,
    Confirmed,
    Dismissed,
    Overdue,
}

/// <summary>Origem da variação mensal do índice: a série pública do Banco Central (SGS) ou digitada.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<IndexValueSource>))]
public enum IndexValueSource
{
    Bcb,
    Manual,
}

/// <summary>
/// Variação mensal de um índice (<c>commercial.index_values</c>, REC-01d CA 1): IPCA (SGS 433) ou IGP-M (SGS 189), em % do mês. Dado público, guardado por
/// tenant (o job roda com <c>tenantId</c> e evita tabela global). Único por índice e mês.
/// </summary>
public sealed class IndexValue : Entity, IAuditable
{
    public AdjustmentIndex Index { get; init; }

    /// <summary>Mês de referência (dia 1).</summary>
    public DateOnly ReferenceMonth { get; init; }

    public decimal MonthlyPct { get; init; }

    public IndexValueSource Source { get; init; }

    public DateTimeOffset FetchedAt { get; init; }
}

/// <summary>
/// Proposta de reajuste anual de uma assinatura (<c>commercial.subscription_adjustments</c>, REC-01d): uma por aniversário (índice único), com o percentual do
/// índice (nulo = "índice a informar"), o aplicado, o valor antes e depois e a competência de vigência. Confirmada, vira aditivo "Reajuste" no contrato e
/// o novo valor vale a partir da competência de vigência (os títulos já gerados nunca mudam).
/// </summary>
[DocumentName("O reajuste")]
public sealed class SubscriptionAdjustment : Entity, IAuditable, IConcurrencyVersioned
{
    public const int ReasonMaxLength = 500;

    public Guid SubscriptionId { get; init; }

    public Guid ContractId { get; init; }

    /// <summary>Aniversário da data-base (data-base + n anos).</summary>
    public DateOnly Anniversary { get; init; }

    public AdjustmentIndex Index { get; init; }

    /// <summary>Primeiro e último mês da janela de 12 meses do índice (nulos no % fixo).</summary>
    public DateOnly? IndexFrom { get; init; }

    public DateOnly? IndexTo { get; init; }

    /// <summary>Acumulado do índice já com a cláusula "sem deflação"; nulo = índice a informar (BCB fora do ar ou mês ainda não divulgado).</summary>
    public decimal? ComputedPct { get; private set; }

    public decimal? AppliedPct { get; private set; }

    public string? Reason { get; private set; }

    public decimal OldAmount { get; private set; }

    public decimal? NewAmount { get; private set; }

    /// <summary>Primeira competência (dia 1) com o novo valor; gravada na confirmação.</summary>
    public DateOnly? EffectiveCompetence { get; private set; }

    public AdjustmentStatus Status { get; private set; } = AdjustmentStatus.Pending;

    public DateTimeOffset? DecidedAt { get; private set; }

    public Guid? DecidedBy { get; private set; }

    /// <summary>Aditivo "Reajuste" do contrato (COM-07) criado na confirmação.</summary>
    public Guid? AmendmentId { get; private set; }

    /// <summary>Aviso ao cliente enfileirado (CA 9).</summary>
    public DateTimeOffset? NotifiedAt { get; private set; }

    /// <summary>Por que o aviso não foi (sem e-mail de cobrança, limite diário): a tela mostra "Aviso não enviado: Reenviar".</summary>
    public string? NoticeError { get; private set; }

    public DateTimeOffset CreatedAt { get; init; }

    public uint Version { get; set; }

    public bool IsOpen => Status is AdjustmentStatus.Pending or AdjustmentStatus.Overdue;

    public static SubscriptionAdjustment Propose(ContractSubscription subscription, DateOnly anniversary, decimal oldAmount, decimal? computedPct, DateOnly? indexFrom,
        DateOnly? indexTo, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        return new SubscriptionAdjustment
        {
            SubscriptionId = subscription.Id, ContractId = subscription.ContractId, Anniversary = anniversary, Index = subscription.AdjustmentIndex, IndexFrom = indexFrom,
            IndexTo = indexTo, ComputedPct = computedPct, OldAmount = oldAmount, CreatedAt = now,
        };
    }

    /// <summary>O índice chegou depois (BCB voltou ou divulgou o mês): preenche a proposta ainda aberta que estava "a informar".</summary>
    public bool FillComputed(decimal pct)
    {
        if (!IsOpen || ComputedPct is not null)
        {
            return false;
        }

        ComputedPct = pct;
        return true;
    }

    /// <summary>Valor proposto: o atual mais o percentual do índice (nulo enquanto o índice não chegou).</summary>
    public decimal? ProposedAmount => ComputedPct is { } pct ? AdjustmentRules.NewAmount(OldAmount, pct) : null;

    public void Confirm(decimal appliedPct, string? reason, decimal oldAmount, DateOnly effective, Guid? by, Guid amendmentId, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("Proposta já decidida.");
        }

        AppliedPct = appliedPct;
        Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        OldAmount = oldAmount;
        NewAmount = AdjustmentRules.NewAmount(oldAmount, appliedPct);
        EffectiveCompetence = effective;
        AmendmentId = amendmentId;
        Status = AdjustmentStatus.Confirmed;
        DecidedAt = now;
        DecidedBy = by;
    }

    public void Dismiss(string reason, Guid? by, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            throw new InvalidOperationException("Proposta já decidida.");
        }

        Reason = reason.Trim();
        Status = AdjustmentStatus.Dismissed;
        DecidedAt = now;
        DecidedBy = by;
    }

    /// <summary>Texto da dispensa automática da proposta antiga quando nasce a do aniversário seguinte.</summary>
    public static string SupersededReason(int year) => $"Substituída pelo reajuste de {year}";

    /// <summary>
    /// A proposta ainda aberta (pendente ou vencida) de um aniversário anterior vira <c>Dismissed</c> quando nasce a do aniversário seguinte: nunca há duas
    /// abertas na mesma assinatura (duas confirmações comporiam o reajuste). Sem usuário: é o job.
    /// </summary>
    public bool Supersede(int newAnniversaryYear, DateTimeOffset now)
    {
        if (!IsOpen)
        {
            return false;
        }

        Dismiss(SupersededReason(newAnniversaryYear), null, now);
        return true;
    }

    /// <summary>CA 10: passou do aniversário sem confirmação. Só o alerta; o valor não muda.</summary>
    public bool MarkOverdue(DateOnly today)
    {
        if (Status != AdjustmentStatus.Pending || today <= Anniversary)
        {
            return false;
        }

        Status = AdjustmentStatus.Overdue;
        return true;
    }

    public void NoticeQueued(DateTimeOffset now)
    {
        NotifiedAt = now;
        NoticeError = null;
    }

    public void NoticeFailed(string error) => NoticeError = error.Length > 300 ? error[..300] : error;
}

/// <summary>Campo e mensagem da recusa na confirmação; <c>NeedsTyped</c> = falta digitar "CONFIRMAR".</summary>
public sealed record AdjustmentViolation(string Field, string Message, bool NeedsTyped = false);

/// <summary>
/// Regras puras do reajuste anual (REC-01d CA 2, 3, 4 e 8): acumulado composto de 12 meses, "sem deflação", novo valor, aniversário, vigência com o prazo do
/// aviso e a trava de percentual fora do comum.
/// </summary>
public static class AdjustmentRules
{
    /// <summary>Códigos das séries do SGS do Banco Central (variação mensal, %).</summary>
    public const int IpcaSeries = 433;
    public const int IgpMSeries = 189;

    public const int DefaultLeadDays = 30;
    public const int MinLeadDays = 15;
    public const int MaxLeadDays = 90;

    /// <summary>Decisão do PO (29/11/2026): o novo valor só vale em competência que vence pelo menos 30 dias depois do aviso.</summary>
    public const int NoticeDays = 30;

    /// <summary>Decisão do PO (29/11/2026): acima de 30% ou de 2× o índice, exige digitar "CONFIRMAR".</summary>
    public const decimal TypedConfirmationAbovePct = 30m;
    public const decimal TypedConfirmationIndexFactor = 2m;
    public const string TypedConfirmationWord = "CONFIRMAR";

    public const decimal MinPct = -50m;
    public const decimal MaxPct = 100m;

    public static int? SeriesOf(AdjustmentIndex index) => index switch
    {
        AdjustmentIndex.Ipca => IpcaSeries,
        AdjustmentIndex.IgpM => IgpMSeries,
        _ => null,
    };

    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>Acumulado = Π(1 + variação mensal) − 1, em %, arredondado a 2 casas (meio para cima). Precisa dos 12 meses; faltando algum, nulo.</summary>
    public static decimal? Accumulated(IReadOnlyCollection<decimal> monthlyPcts)
    {
        ArgumentNullException.ThrowIfNull(monthlyPcts);
        if (monthlyPcts.Count != 12)
        {
            return null;
        }

        var factor = 1m;
        foreach (var pct in monthlyPcts)
        {
            factor *= 1m + pct / 100m;
        }

        return Math.Round((factor - 1m) * 100m, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Cláusula "sem deflação" (decisão do PO de 29/11/2026, padrão ligado): acumulado negativo vira 0.</summary>
    public static decimal WithClause(decimal accumulated, bool noDeflation) => noDeflation && accumulated < 0 ? 0m : accumulated;

    public static decimal NewAmount(decimal oldAmount, decimal pct) => Math.Round(oldAmount * (1m + pct / 100m), 2, MidpointRounding.AwayFromZero);

    /// <summary>Janela de 12 meses do índice: os 12 meses antes do mês da proposta.</summary>
    public static (DateOnly From, DateOnly To) IndexWindow(DateOnly proposalDay)
    {
        var to = MonthOf(proposalDay).AddMonths(-1);
        return (to.AddMonths(-11), to);
    }

    /// <summary>
    /// Aniversário em aberto (CA 3): o próximo (data-base + n anos, n ≥ 1) que ainda não passou, se já estiver dentro da antecedência; fora dela, nulo.
    /// Aniversário que já passou não gera proposta nova (sem reajuste retroativo).
    /// </summary>
    public static DateOnly? OpenAnniversary(DateOnly baseDate, DateOnly today, int leadDays)
    {
        var years = Math.Max(1, today.Year - baseDate.Year - 1);
        var anniversary = baseDate.AddYears(years);
        while (anniversary < today)
        {
            anniversary = baseDate.AddYears(++years);
        }

        return anniversary.AddDays(-leadDays) <= today ? anniversary : null;
    }

    public static DateOnly DueDate(DateOnly competence, int dueDay) => new(competence.Year, competence.Month, Math.Min(dueDay, DateTime.DaysInMonth(competence.Year, competence.Month)));

    /// <summary>
    /// Vigência (CA 8): a primeira competência, a partir do mês do aniversário, que ainda não tem cobrança (<paramref name="nextOpen"/>, dito pelo Finance) e
    /// que vence pelo menos <see cref="NoticeDays"/> dias depois do aviso.
    /// </summary>
    public static DateOnly EffectiveCompetence(DateOnly anniversary, DateOnly noticeOn, int dueDay, DateOnly nextOpen)
    {
        var competence = MonthOf(anniversary);
        if (MonthOf(nextOpen) > competence)
        {
            competence = MonthOf(nextOpen);
        }

        var earliestDue = noticeOn.AddDays(NoticeDays);
        while (DueDate(competence, dueDay) < earliestDue)
        {
            competence = competence.AddMonths(1);
        }

        return competence;
    }

    /// <summary>Último dia para confirmar e ainda valer em <paramref name="competence"/> (a tela avisa antes de confirmar).</summary>
    public static DateOnly ConfirmBy(DateOnly competence, int dueDay) => DueDate(competence, dueDay).AddDays(-NoticeDays);

    /// <summary>Teto sem a confirmação digitada: 30% ou 2× o índice, o menor (sem índice positivo, só os 30%).</summary>
    public static decimal TypedThreshold(decimal? computedPct) =>
        computedPct is > 0m ? Math.Min(TypedConfirmationAbovePct, computedPct.Value * TypedConfirmationIndexFactor) : TypedConfirmationAbovePct;

    /// <summary>
    /// Confere o percentual aplicado (CA 4): faixa, motivo quando difere do índice, "CONFIRMAR" acima do teto e negativo só com índice negativo e a cláusula
    /// permitindo.
    /// </summary>
    public static AdjustmentViolation? Check(decimal? appliedPct, decimal? computedPct, string? reason, string? typed, bool noDeflation)
    {
        if (appliedPct is not { } applied)
        {
            return new("appliedPct", "Informe o percentual do reajuste.");
        }

        if (decimal.Round(applied, 2) != applied)
        {
            return new("appliedPct", "Use no máximo 2 casas no percentual.");
        }

        if (applied is < MinPct or > MaxPct)
        {
            return new("appliedPct", $"O percentual vai de {MinPct}% a {MaxPct}%.");
        }

        if (applied < 0 && (noDeflation || computedPct is not < 0m || applied < computedPct))
        {
            return new("appliedPct", "Reajuste negativo só quando o índice do ano foi negativo e o contrato permite deflação.");
        }

        var hasReason = !string.IsNullOrWhiteSpace(reason);
        if (reason is { Length: > SubscriptionAdjustment.ReasonMaxLength })
        {
            return new("reason", $"O motivo tem até {SubscriptionAdjustment.ReasonMaxLength} caracteres.");
        }

        if (applied != computedPct && !hasReason)
        {
            return new("reason", computedPct is null
                ? "Informe o motivo: o índice não chegou e o percentual foi digitado."
                : "Informe o motivo: o percentual é diferente do índice.");
        }

        if (applied > TypedThreshold(computedPct) && !string.Equals(typed?.Trim(), TypedConfirmationWord, StringComparison.Ordinal))
        {
            return new("confirmation", $"Percentual fora do comum. Digite {TypedConfirmationWord} para seguir.", NeedsTyped: true);
        }

        return null;
    }
}
