using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>
/// Tipo da cobrança da competência (REC-01b): mensal, 1º mês proporcional, cortesia (carência), multa por rescisão (REC-01e), migrada (REC-01c) e diferença
/// da troca de plano (REC-01e, título avulso sobre a competência já titulada).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionInvoiceKind>))]
public enum SubscriptionInvoiceKind
{
    Regular,
    Prorated,
    Waived,
    Fee,
    Migrated,
    Difference,
}

/// <summary>
/// Situação da cobrança da competência (REC-01b CA 7 e 8): título gerado; boleto pendente (falhou ou o Inter não liberou: o título continua certo);
/// boleto emitido; cortesia; migrado (REC-01c). "Paga" e "Em atraso" vêm do título.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionInvoiceStatus>))]
public enum SubscriptionInvoiceStatus
{
    Generated,
    BillingPending,
    Billed,
    Waived,
    Migrated,

    /// <summary>Vínculo migrado desfeito (REC-01c): a linha fica como histórico, sem cobrir competência de assinatura viva; o título não muda.</summary>
    Unlinked,
}

/// <summary>
/// Cobrança de uma competência da assinatura (<c>finance.subscription_invoices</c>, REC-01b): única por (assinatura, competência, tipo), com o título
/// (<c>receivables.origin = Subscription</c>, <c>origin_id</c> = esta linha) e o estado do boleto. <c>subscription_id</c> sem FK (a assinatura é do
/// Commercial). Nunca é apagada.
/// </summary>
[DocumentName("A cobrança da assinatura")]
public sealed class SubscriptionInvoice : Entity, IAuditable, IConcurrencyVersioned
{
    public const int MaxAttempts = 3;

    /// <summary>
    /// Os tipos que cobrem a competência (revisão da REC-01e, A1): mensal, proporcional, cortesia e migrada. A multa (<c>Fee</c>) e a diferença
    /// (<c>Difference</c>) são avulsas sobre a competência e nunca contam como "já cobrada": o mesmo critério do índice
    /// <c>ux_subscription_invoices_covered_competence</c>.
    /// </summary>
    public static readonly SubscriptionInvoiceKind[] CoveringKinds =
        [SubscriptionInvoiceKind.Regular, SubscriptionInvoiceKind.Prorated, SubscriptionInvoiceKind.Waived, SubscriptionInvoiceKind.Migrated];

    public Guid SubscriptionId { get; init; }

    public Guid PartyId { get; init; }

    /// <summary>Mês a que a mensalidade se refere (dia 1).</summary>
    public DateOnly Competence { get; init; }

    public SubscriptionInvoiceKind Kind { get; init; }

    public decimal Amount { get; init; }

    public DateOnly DueDate { get; init; }

    public Guid? ReceivableId { get; set; }

    public SubscriptionInvoiceStatus Status { get; private set; } = SubscriptionInvoiceStatus.Generated;

    /// <summary>Motivo da última falha da emissão do boleto, em PT-BR (sem dado pessoal).</summary>
    public string? BillingError { get; private set; }

    /// <summary>Tentativas automáticas de emissão (até <see cref="MaxAttempts"/> em 24 h; "Tentar de novo" zera).</summary>
    public int Attempts { get; private set; }

    public DateTimeOffset? LastAttemptAt { get; private set; }

    /// <summary>"Enviar sem boleto" escolhido (com confirmação): quando e por quem.</summary>
    public DateTimeOffset? NoticeSentAt { get; private set; }

    public Guid? NoticeSentBy { get; private set; }

    public DateTimeOffset CreatedAt { get; init; }

    public uint Version { get; set; }

    /// <summary>
    /// REC-01c CA 5: competência migrada com "Manter e não enviar nada" — o financeiro segue manual para ela (a régua não lembra o cliente deste título).
    /// Falso = "Manter e cobrar pelo título existente" (padrão).
    /// </summary>
    public bool CollectManually { get; private set; }

    public bool Exhausted => Status == SubscriptionInvoiceStatus.BillingPending && Attempts >= MaxAttempts;

    public bool Settled => Status is SubscriptionInvoiceStatus.Billed or SubscriptionInvoiceStatus.Waived or SubscriptionInvoiceStatus.Migrated
        or SubscriptionInvoiceStatus.Unlinked;

    /// <summary>
    /// Vínculo de um título lançado à mão a uma competência (REC-01c CA 3): <c>kind = status = Migrated</c>, apontando o título existente, que não muda.
    /// Valor e vencimento são os do título (o que o cliente de fato paga naquela competência).
    /// </summary>
    public static SubscriptionInvoice Migrated(Guid subscriptionId, Guid partyId, DateOnly competence, Guid receivableId, decimal amount, DateOnly dueDate, bool collectManually,
        DateTimeOffset now) => new()
    {
        SubscriptionId = subscriptionId, PartyId = partyId, Competence = competence, Kind = SubscriptionInvoiceKind.Migrated, Amount = amount, DueDate = dueDate,
        ReceivableId = receivableId, Status = SubscriptionInvoiceStatus.Migrated, CollectManually = collectManually, CreatedAt = now,
    };

    /// <summary>Cobrança avulsa da assinatura (REC-01e): multa por rescisão ou diferença da troca de plano, com título.</summary>
    public static SubscriptionInvoice Extra(Guid subscriptionId, Guid partyId, DateOnly competence, bool isFee, decimal amount, DateOnly dueDate, DateTimeOffset now) => new()
    {
        SubscriptionId = subscriptionId, PartyId = partyId, Competence = competence, Kind = isFee ? SubscriptionInvoiceKind.Fee : SubscriptionInvoiceKind.Difference,
        Amount = amount, DueDate = dueDate, CreatedAt = now,
    };

    /// <summary>Desfazer a migração (REC-01c): o vínculo vira histórico; o título não muda. Só vale para a linha migrada.</summary>
    public bool Unlink()
    {
        if (Kind != SubscriptionInvoiceKind.Migrated || Status != SubscriptionInvoiceStatus.Migrated)
        {
            return false;
        }

        Status = SubscriptionInvoiceStatus.Unlinked;
        return true;
    }

    public void RecordAttempt(DateTimeOffset at)
    {
        Attempts++;
        LastAttemptAt = at;
    }

    public void MarkPending(string reason)
    {
        if (Settled)
        {
            return;
        }

        Status = SubscriptionInvoiceStatus.BillingPending;
        BillingError = reason.Length > 300 ? reason[..300] : reason;
    }

    public void MarkBilled()
    {
        if (Status is SubscriptionInvoiceStatus.Waived or SubscriptionInvoiceStatus.Migrated)
        {
            return;
        }

        Status = SubscriptionInvoiceStatus.Billed;
        BillingError = null;
    }

    /// <summary>"Tentar de novo" (CA 8): volta a contar as tentativas.</summary>
    public void ResetAttempts() => Attempts = 0;

    public void NoticeSent(Guid? by, DateTimeOffset at)
    {
        NoticeSentAt = at;
        NoticeSentBy = by;
    }
}

/// <summary>
/// Linha do título da assinatura por uso (<c>finance.subscription_invoice_lines</c>, REC-01g CA 2b): uma por item da assinatura, gravada junto com o título;
/// a soma é o valor da cobrança. <c>item_id</c> sem FK (o item é do Estoque). Nunca muda nem é apagada.
/// </summary>
public sealed class SubscriptionInvoiceLine : Entity, IAuditable
{
    public Guid InvoiceId { get; init; }

    public int Position { get; init; }

    public Guid? ItemId { get; init; }

    public string Description { get; init; } = string.Empty;

    public decimal Quantity { get; init; }

    public decimal UnitPrice { get; init; }

    public decimal Amount { get; init; }
}

/// <summary>Uma competência a cobrar: tipo, valor, vencimento e o número de dias do proporcional.</summary>
public sealed record SubscriptionCharge(DateOnly Competence, SubscriptionInvoiceKind Kind, decimal Amount, DateOnly DueDate, int? ProratedDays);

/// <summary>
/// Regras puras da cobrança mensal (REC-01b CA 1, 3, 4 e 5): competência = mês da mensalidade, vencimento no dia fixo daquele mês; 1º mês cheio ou
/// proporcional (dias de uso ÷ dias do mês, 2 casas, meio para cima); vencimento do 1º título nunca antes de início + 3 dias; carência vira cortesia.
/// Sem retroativo: a primeira competência é o mês do início.
/// </summary>
public static class SubscriptionSchedule
{
    /// <summary>Folga mínima entre o início e o vencimento do 1º título (decisão do maintainer, confirmar com o PO).</summary>
    public const int FirstDueMinDays = 3;

    public const int DefaultLeadDays = 10;
    public const int MinLeadDays = 1;
    public const int MaxLeadDays = 45;

    public static DateOnly CompetenceOf(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>Meses desde a competência do início (0 = o mês do início).</summary>
    public static int MonthIndex(DateOnly start, DateOnly competence) => (competence.Year - start.Year) * 12 + competence.Month - start.Month;

    public static decimal Prorated(decimal monthly, DateOnly start)
    {
        var days = DateTime.DaysInMonth(start.Year, start.Month);
        var used = days - start.Day + 1;
        return Math.Round(monthly * used / days, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>A cobrança da competência <paramref name="competence"/> (dia 1 do mês, a partir do mês do início).</summary>
    public static SubscriptionCharge ChargeFor(decimal monthly, int dueDay, DateOnly startedOn, int freeMonths, bool proratedFirstMonth, DateOnly competence)
    {
        var index = MonthIndex(startedOn, competence);
        if (index < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(competence), "Competência antes do início da assinatura.");
        }

        var due = new DateOnly(competence.Year, competence.Month, Math.Min(dueDay, DateTime.DaysInMonth(competence.Year, competence.Month)));
        if (index == 0 && due < startedOn.AddDays(FirstDueMinDays))
        {
            due = startedOn.AddDays(FirstDueMinDays);
        }

        if (index < freeMonths)
        {
            return new SubscriptionCharge(competence, SubscriptionInvoiceKind.Waived, 0m, due, null);
        }

        if (index == 0 && proratedFirstMonth && startedOn.Day > 1)
        {
            var days = DateTime.DaysInMonth(startedOn.Year, startedOn.Month) - startedOn.Day + 1;
            return new SubscriptionCharge(competence, SubscriptionInvoiceKind.Prorated, Prorated(monthly, startedOn), due, days);
        }

        return new SubscriptionCharge(competence, SubscriptionInvoiceKind.Regular, Math.Round(monthly, 2, MidpointRounding.AwayFromZero), due, null);
    }

    /// <summary>
    /// Competências com vencimento em até <paramref name="leadDays"/> dias de <paramref name="today"/>, do mês do início em diante (CA 1 e 5). REC-01c:
    /// <paramref name="billFrom"/> é o piso da cobrança (<c>billing_start_competence</c>): nenhuma competência antes dele.
    /// </summary>
    public static IEnumerable<SubscriptionCharge> DueUntil(decimal monthly, int dueDay, DateOnly startedOn, int freeMonths, bool proratedFirstMonth, DateOnly today, int leadDays,
        DateOnly? billFrom = null, DateOnly? billUntil = null) =>
        DueUntil(_ => monthly, dueDay, startedOn, freeMonths, proratedFirstMonth, today, leadDays, billFrom, billUntil);

    /// <summary>
    /// O mesmo, com a mensalidade de cada competência (REC-01d: o reajuste confirmado vale a partir da vigência; antes dela, o valor anterior). O título já
    /// gerado nunca é recalculado: o job pula a competência que já tem cobrança. REC-01e: <paramref name="billUntil"/> é a última competência (cancelada no
    /// aviso prévio ou com prazo final): nenhuma depois dela.
    /// </summary>
    public static IEnumerable<SubscriptionCharge> DueUntil(Func<DateOnly, decimal> monthlyFor, int dueDay, DateOnly startedOn, int freeMonths, bool proratedFirstMonth,
        DateOnly today, int leadDays, DateOnly? billFrom = null, DateOnly? billUntil = null)
    {
        ArgumentNullException.ThrowIfNull(monthlyFor);
        var first = CompetenceOf(startedOn);
        if (billFrom is { } floor && CompetenceOf(floor) > first)
        {
            first = CompetenceOf(floor);
        }

        for (var competence = first; ; competence = competence.AddMonths(1))
        {
            if (billUntil is { } until && competence > CompetenceOf(until))
            {
                yield break;
            }

            var charge = ChargeFor(monthlyFor(competence), dueDay, startedOn, freeMonths, proratedFirstMonth, competence);
            if (charge.DueDate.AddDays(-leadDays) > today)
            {
                yield break;
            }

            yield return charge;
        }
    }

    /// <summary>"Mensalidade {plano} {mm/aaaa}" (CA 1), com "proporcional a n dias" no 1º mês proporcional (CA 3); até 200 caracteres (o tamanho da descrição do título).</summary>
    public static string Description(string planName, SubscriptionCharge charge)
    {
        ArgumentNullException.ThrowIfNull(charge);
        var text = $"Mensalidade {planName.Trim()} {charge.Competence.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)}";
        if (charge.ProratedDays is { } days)
        {
            text += $" (proporcional a {days} {(days == 1 ? "dia" : "dias")})";
        }

        return text.Length > 200 ? text[..200] : text;
    }
}
