using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>Tipo do registro do histórico da assinatura (REC-01e, <c>commercial.subscription_changes</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionChangeKind>))]
public enum SubscriptionChangeKind
{
    PlanChange,
    Suspend,
    Resume,
    Cancel,
    CancelUndone,
    FeeWaived,
    End,
    OverdueRule,
}

/// <summary>Situação do registro: a troca de plano é proposta (<c>Pending</c>) e decidida; os demais nascem <c>Applied</c>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionChangeStatus>))]
public enum SubscriptionChangeStatus
{
    Pending,
    Approved,
    Rejected,
    Applied,
}

/// <summary>
/// Histórico da assinatura (REC-01e, <c>commercial.subscription_changes</c>): append-only. Troca de plano (de/para, vigência, aditivo), suspensão, retomada,
/// cancelamento (multa calculada e cobrada), multa dispensada, desfazer e encerramento, com motivo, quem e quando. Só a troca proposta muda uma vez (a
/// decisão). Auditado.
/// </summary>
[DocumentName("A alteração da assinatura")]
public sealed class SubscriptionChange : Entity, IAuditable, IConcurrencyVersioned
{
    public const int ReasonMaxLength = 500;

    /// <summary>Revisão da REC-01e (B5): o motivo livre digitado tem no máximo 200 caracteres (sem dado pessoal); a coluna guarda os prefixos do sistema.</summary>
    public const int ReasonInputMaxLength = 200;

    public Guid SubscriptionId { get; init; }

    public Guid ContractId { get; init; }

    public SubscriptionChangeKind Kind { get; init; }

    public SubscriptionChangeStatus Status { get; private set; } = SubscriptionChangeStatus.Applied;

    /// <summary>Data de negócio do fato: suspensão, retomada, pedido de cancelamento, encerramento.</summary>
    public DateOnly? On { get; init; }

    public SubscriptionStatus? FromStatus { get; init; }

    public DateOnly? FromEndsOn { get; init; }

    /// <summary>Revisão da REC-01e (M2): o piso da cobrança antes do fato (o cancelamento da suspensa o sobe; o desfazer o restaura).</summary>
    public DateOnly? FromBillingStart { get; init; }

    public DateOnly? ToEndsOn { get; init; }

    public Guid? FromItemId { get; init; }

    public Guid? ToItemId { get; init; }

    public string? FromPlanName { get; init; }

    public string? ToPlanName { get; init; }

    public decimal? FromAmount { get; private set; }

    public decimal? ToAmount { get; init; }

    public int? ToFidelityMonths { get; init; }

    public bool RestartFidelity { get; init; }

    public bool? ToAutoRenew { get; init; }

    /// <summary>Troca: "Cobrar a diferença proporcional da competência já titulada" (padrão desligada).</summary>
    public bool ChargeDifference { get; init; }

    /// <summary>Troca aprovada: a primeira competência sem título em que o valor novo vale.</summary>
    public DateOnly? EffectiveCompetence { get; private set; }

    public decimal? DifferenceAmount { get; private set; }

    public Guid? AmendmentId { get; private set; }

    /// <summary>Cancelamento: a multa calculada (<c>ComputedFee</c>) e a cobrada (<c>FeeAmount</c>).</summary>
    public decimal? ComputedFee { get; init; }

    public decimal? FeeAmount { get; init; }

    /// <summary>Cancelamento: quantos títulos de mensalidade posteriores ao fim ele cancelou (com algum, o desfazer não é permitido).</summary>
    public int? CancelledCharges { get; init; }

    public string? Reason { get; init; }

    public string? DecisionReason { get; private set; }

    public Guid? RequestedBy { get; init; }

    public Guid? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; init; }

    public uint Version { get; set; }

    public bool IsPending => Status == SubscriptionChangeStatus.Pending;

    /// <summary>Troca proposta (CA 1): fica pendente até a aprovação.</summary>
    public static SubscriptionChange ProposePlan(ContractSubscription s, Guid? toItemId, string toPlanName, decimal toAmount, int toFidelityMonths, bool restartFidelity, bool toAutoRenew,
        DateOnly? toEndsOn, bool chargeDifference, string reason, Guid? by, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(s);
        return new SubscriptionChange
        {
            SubscriptionId = s.Id, ContractId = s.ContractId, Kind = SubscriptionChangeKind.PlanChange, Status = SubscriptionChangeStatus.Pending, FromStatus = s.Status,
            FromItemId = s.ItemId, ToItemId = toItemId, FromPlanName = s.PlanName, ToPlanName = toPlanName, ToAmount = toAmount, ToFidelityMonths = toFidelityMonths,
            RestartFidelity = restartFidelity, ToAutoRenew = toAutoRenew, FromEndsOn = s.EndsOn, ToEndsOn = toAutoRenew ? null : toEndsOn, ChargeDifference = chargeDifference,
            Reason = reason, RequestedBy = by, CreatedAt = now,
        };
    }

    public void Approve(decimal fromAmount, DateOnly effective, decimal? difference, Guid amendmentId, Guid? by, DateTimeOffset now)
    {
        Status = SubscriptionChangeStatus.Approved;
        FromAmount = fromAmount;
        EffectiveCompetence = effective;
        DifferenceAmount = difference;
        AmendmentId = amendmentId;
        DecidedBy = by;
        DecidedAt = now;
    }

    public void Reject(string reason, Guid? by, DateTimeOffset now)
    {
        Status = SubscriptionChangeStatus.Rejected;
        DecisionReason = reason;
        DecidedBy = by;
        DecidedAt = now;
    }

    /// <summary>Um fato já aplicado (suspensão, retomada, cancelamento, dispensa, desfazer, encerramento, regra de atraso).</summary>
    public static SubscriptionChange Applied(ContractSubscription s, SubscriptionChangeKind kind, DateOnly? on, string? reason, Guid? by, DateTimeOffset now,
        DateOnly? toEndsOn = null, decimal? computedFee = null, decimal? fee = null, int? cancelledCharges = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        return new SubscriptionChange
        {
            SubscriptionId = s.Id, ContractId = s.ContractId, Kind = kind, On = on, FromStatus = s.Status, FromEndsOn = s.EndsOn, FromBillingStart = s.BillingStartCompetence,
            ToEndsOn = toEndsOn, Reason = reason,
            ComputedFee = computedFee, FeeAmount = fee, CancelledCharges = cancelledCharges, RequestedBy = by, DecidedBy = by, DecidedAt = now, CreatedAt = now,
        };
    }
}

/// <summary>Prévia (e base) do cancelamento (CA 5): última competência cobrada, fim, fidelidade restante e multa.</summary>
public sealed record CancellationTerms(DateOnly LastBilledCompetence, DateOnly EndsOn, int RemainingFidelityMonths, decimal MonthlyAmount, decimal FeePct, decimal Fee);

/// <summary>Regras puras do ciclo de vida da assinatura (REC-01e): cancelamento e multa, retomada sem retroativo, diferença da troca e máquina de estados.</summary>
public static class SubscriptionLifecycleRules
{
    public const string CancelTyped = "CANCELAR";
    public const int DefaultOverdueDays = 15;
    public const int MinOverdueDays = 5;
    public const int MaxOverdueDays = 90;

    /// <summary>Vencimento do título da multa: 10 dias depois do cancelamento (decisão do maintainer, confirmar com o PO).</summary>
    public const int FeeDueDays = 10;

    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    public static DateOnly MonthEnd(DateOnly date) => MonthOf(date).AddMonths(1).AddDays(-1);

    public static DateOnly Due(DateOnly competence, int dueDay) =>
        new(competence.Year, competence.Month, Math.Min(dueDay, DateTime.DaysInMonth(competence.Year, competence.Month)));

    /// <summary>Meses inteiros de <paramref name="from"/> até <paramref name="to"/> (competências, dia 1); negativo vira 0.</summary>
    public static int MonthsBetween(DateOnly from, DateOnly to) => Math.Max(0, ((to.Year - from.Year) * 12) + to.Month - from.Month);

    /// <summary>Última competência cobrada (CA 5): a que contém o fim do aviso prévio (pedido + <c>notice_days</c>).</summary>
    public static DateOnly LastBilledCompetence(DateOnly requestedOn, int noticeDays) => MonthOf(requestedOn.AddDays(Math.Max(0, noticeDays)));

    /// <summary>
    /// Meses de fidelidade depois da última competência cobrada: a fidelidade cobre as competências do mês do início (ou da troca que a reiniciou) até
    /// início + <paramref name="fidelityMonths"/> (exclusivo).
    /// </summary>
    public static int RemainingFidelityMonths(DateOnly? fidelityStart, int fidelityMonths, DateOnly lastBilledCompetence) =>
        fidelityStart is { } start && fidelityMonths > 0
            ? MonthsBetween(MonthOf(lastBilledCompetence).AddMonths(1), MonthOf(start).AddMonths(fidelityMonths))
            : 0;

    /// <summary>Multa (CA 5) = mensalidade vigente × meses restantes × %, 2 casas (meio para cima); sem fidelidade restante ou 0%: zero.</summary>
    public static decimal Fee(decimal monthlyAmount, int remainingMonths, decimal? feePct) =>
        remainingMonths > 0 && feePct is > 0 ? Math.Round(monthlyAmount * remainingMonths * feePct.Value / 100m, 2, MidpointRounding.AwayFromZero) : 0m;

    /// <summary>
    /// Termos do cancelamento: <paramref name="started"/> nulo (assinatura agendada) = sem cobrança e sem multa, fim no pedido. Da ativa ou suspensa, o fim é o
    /// último dia da última competência cobrada.
    /// </summary>
    public static CancellationTerms Cancellation(DateOnly requestedOn, int noticeDays, DateOnly? started, DateOnly? fidelityStart, int fidelityMonths, decimal monthlyAmount,
        decimal? feePct)
    {
        if (started is null)
        {
            return new CancellationTerms(MonthOf(requestedOn), requestedOn, 0, monthlyAmount, feePct ?? 0m, 0m);
        }

        var last = LastBilledCompetence(requestedOn, noticeDays);
        if (last < MonthOf(started.Value))
        {
            last = MonthOf(started.Value);
        }

        var remaining = RemainingFidelityMonths(fidelityStart, fidelityMonths, last);
        return new CancellationTerms(last, MonthEnd(last), remaining, monthlyAmount, feePct ?? 0m, Fee(monthlyAmount, remaining, feePct));
    }

    /// <summary>Retomada sem retroativo (CA 3): a primeira competência com vencimento depois do dia da retomada.</summary>
    public static DateOnly ResumeFloor(DateOnly resumedOn, int dueDay)
    {
        var month = MonthOf(resumedOn);
        return Due(month, dueDay) > resumedOn ? month : month.AddMonths(1);
    }

    /// <summary>
    /// Diferença da troca (CA 2, opcional): só no aumento. A competência de hoje entra proporcional aos dias que faltam (hoje incluído); as seguintes até a
    /// vigência (exclusiva), inteiras. Queda de plano não gera crédito. Revisão (M1): só as competências de <paramref name="billed"/> (título
    /// <c>Regular</c> ou <c>Prorated</c> não cancelado, lista do Finance) e nunca antes do piso da cobrança (<paramref name="floor"/>): mês suspenso,
    /// de cortesia, migrado ou sem título não entra.
    /// </summary>
    public static decimal Difference(decimal fromAmount, decimal toAmount, DateOnly today, DateOnly effective, IReadOnlyCollection<DateOnly> billed, DateOnly? floor = null)
    {
        ArgumentNullException.ThrowIfNull(billed);
        if (toAmount <= fromAmount)
        {
            return 0m;
        }

        var delta = toAmount - fromAmount;
        var total = 0m;
        for (var c = MonthOf(today); c < effective; c = c.AddMonths(1))
        {
            if (!billed.Contains(c) || (floor is { } f && c < MonthOf(f)))
            {
                continue;
            }

            if (c == MonthOf(today))
            {
                var days = DateTime.DaysInMonth(c.Year, c.Month);
                total += delta * (days - today.Day + 1) / days;
            }
            else
            {
                total += delta;
            }
        }

        return Math.Round(total, 2, MidpointRounding.AwayFromZero);
    }

    public static bool CanSuspend(SubscriptionStatus status) => status == SubscriptionStatus.Active;

    public static bool CanResume(SubscriptionStatus status) => status == SubscriptionStatus.Suspended;

    public static bool CanChangePlan(SubscriptionStatus status) => status is SubscriptionStatus.Active or SubscriptionStatus.Suspended;

    public static bool CanCancel(SubscriptionStatus status) => status is SubscriptionStatus.Active or SubscriptionStatus.Suspended or SubscriptionStatus.Scheduled;

    /// <summary>Desfazer (CA 9): cancelada por esta story (não pelo contrato nem pela migração), até o dia do fim.</summary>
    public static bool CanUndoCancel(ContractSubscription s, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.Status == SubscriptionStatus.Cancelled && s.CancelledAt is not null && s.EndsOn is { } end && today <= end;
    }
}
