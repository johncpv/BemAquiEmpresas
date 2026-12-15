using System.Globalization;
using System.Text.Json.Serialization;
using BemAqui.Commercial.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>
/// Item da assinatura (<c>commercial.subscription_items</c>, REC-01g CA 1): o item recorrente do Estoque, a descrição, o preço unitário e a quantidade contratada;
/// a mensalidade é a soma de quantidade × preço. A assinatura antiga ganhou um item (quantidade 1, preço = mensalidade) na migration.
/// </summary>
public sealed class SubscriptionItem : Entity, IAuditable
{
    public const int MaxDescriptionLength = 300;

    public Guid SubscriptionId { get; init; }

    public Guid? ItemId { get; init; }

    public string Description { get; init; } = string.Empty;

    public decimal UnitPrice { get; init; }

    /// <summary>Quantidade contratada: vale enquanto nenhum uso a substituir (REC-01g CA 4).</summary>
    public decimal Quantity { get; init; }

    public int Position { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public decimal Amount => SubscriptionUsageRules.Money(UnitPrice * Quantity);
}

/// <summary>Situação do uso da competência (REC-01g): informado, aguardando confirmação (variação acima do limite) ou confirmado por uma pessoa.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UsageStatus>))]
public enum UsageStatus
{
    Reported,
    PendingConfirmation,
    Confirmed,
}

/// <summary>Quem informou: o aplicativo parceiro (pela API) ou uma pessoa no ERP ("Informar quantidade").</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UsageSource>))]
public enum UsageSource
{
    App,
    Manual,
}

/// <summary>
/// Uso de uma competência da assinatura (<c>commercial.subscription_usages</c>, REC-01g CA 2 a 5): único por (assinatura, competência); o reenvio substitui
/// as linhas até o título da competência existir. Guarda o valor anterior e a variação, para a pauta e a auditoria. Sem dado pessoal.
/// </summary>
[DocumentName("O uso da assinatura")]
public sealed class SubscriptionUsage : Entity, IAuditable, IConcurrencyVersioned
{
    public Guid SubscriptionId { get; init; }

    public Guid ContractId { get; init; }

    /// <summary>Mês calendário (dia 1).</summary>
    public DateOnly Competence { get; init; }

    public UsageStatus Status { get; private set; }

    public UsageSource Source { get; private set; }

    /// <summary>Aplicativo que informou (<c>connected_apps.id</c>, do token); nulo quando foi à mão.</summary>
    public Guid? AppId { get; private set; }

    /// <summary>Pessoa que informou à mão; nulo quando foi o aplicativo.</summary>
    public Guid? ReportedBy { get; private set; }

    public DateTimeOffset ReportedAt { get; private set; }

    /// <summary>Valor do mês sem este uso (a última quantidade): a base da variação.</summary>
    public decimal PreviousAmount { get; private set; }

    public decimal Amount { get; private set; }

    /// <summary>Variação em % sobre o anterior; nula quando o anterior é zero.</summary>
    public decimal? VariationPct { get; private set; }

    public Guid? ConfirmedBy { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    public uint Version { get; set; }

    public static SubscriptionUsage Create(Guid subscriptionId, Guid contractId, DateOnly competence) =>
        new() { SubscriptionId = subscriptionId, ContractId = contractId, Competence = SubscriptionUsageRules.MonthOf(competence) };

    /// <summary>Informar ou substituir o uso (CA 2 e 5): acima do limite fica aguardando confirmação; a confirmação anterior não vale para o valor novo.</summary>
    public void Report(UsageSource source, Guid? appId, Guid? userId, decimal previousAmount, decimal amount, bool needsConfirmation, DateTimeOffset now)
    {
        Source = source;
        AppId = source == UsageSource.App ? appId : null;
        ReportedBy = source == UsageSource.Manual ? userId : null;
        ReportedAt = now;
        PreviousAmount = previousAmount;
        Amount = amount;
        VariationPct = SubscriptionUsageRules.VariationPct(previousAmount, amount);
        Status = needsConfirmation ? UsageStatus.PendingConfirmation : UsageStatus.Reported;
        ConfirmedBy = null;
        ConfirmedAt = null;
    }

    /// <summary>"Confirmar quantidade" (CA 5): só a pendente.</summary>
    public bool Confirm(Guid? by, DateTimeOffset now)
    {
        if (Status != UsageStatus.PendingConfirmation)
        {
            return false;
        }

        Status = UsageStatus.Confirmed;
        ConfirmedBy = by;
        ConfirmedAt = now;
        return true;
    }
}

/// <summary>Quantidade de um item da assinatura na competência (<c>commercial.subscription_usage_lines</c>), única por (uso, item).</summary>
public sealed class SubscriptionUsageLine : Entity, IAuditable
{
    public Guid UsageId { get; init; }

    public Guid SubscriptionItemId { get; init; }

    public decimal Quantity { get; init; }
}

/// <summary>Uso de uma competência lido para o cálculo: situação e a quantidade de cada item informado.</summary>
public sealed record UsagePeriod(DateOnly Competence, UsageStatus Status, IReadOnlyDictionary<Guid, decimal> Quantities);

/// <summary>Degraus de preço da assinatura por uso (para a cobrança e o painel): a mensalidade contratada, os degraus e as competências em espera.</summary>
public sealed record UsagePricing(decimal BaseAmount, IReadOnlyList<SubscriptionChargeLine> BaseLines, IReadOnlyList<SubscriptionPriceStep> Steps, IReadOnlyList<DateOnly> Held);

/// <summary>Regras puras do uso da assinatura (REC-01g), sem banco.</summary>
public static class SubscriptionUsageRules
{
    /// <summary>Limite padrão da variação que pede confirmação (CA 5).</summary>
    public const int DefaultVariationPct = 30;

    public const int MaxVariationPct = 1000;

    public const int MaxQuantity = 1_000_000;

    public const int MaxItems = 20;

    /// <summary>Competência mais adiante que o aplicativo pode informar, em meses a partir do mês corrente (revisão B2: até o mês seguinte).</summary>
    public const int MaxMonthsAhead = 1;

    /// <summary>Competências do uso mostradas na leitura (API e aba).</summary>
    public const int HistoryMonths = 12;

    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    public static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>"AAAA-MM" (mês calendário) → dia 1; outro formato, nulo.</summary>
    public static DateOnly? ParseCompetence(string? text) =>
        text is { Length: 7 } && DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) ? month : null;

    public static string FormatCompetence(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>Variação em % (2 casas); anterior zero, nula.</summary>
    public static decimal? VariationPct(decimal previous, decimal current) =>
        previous == 0m ? null : Math.Round(Math.Abs(current - previous) / previous * 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// CA 5: pede confirmação quando a variação passa do limite. Anterior zero e valor novo maior que zero também pede (crescimento sem base de comparação);
    /// limite 0 = toda mudança pede.
    /// </summary>
    public static bool NeedsConfirmation(decimal previous, decimal current, int limitPct)
    {
        if (previous == current)
        {
            return false;
        }

        if (previous == 0m)
        {
            return current > 0m;
        }

        return Math.Abs(current - previous) / previous * 100m > limitPct;
    }

    /// <summary>
    /// Quantidade de cada item na competência (CA 4): a do uso mais recente até ela que informou o item (pendente não conta); sem nenhum, a contratada.
    /// <paramref name="exceptCompetence"/>: ignora o uso dessa competência (o "valor anterior" da variação).
    /// </summary>
    public static Dictionary<Guid, decimal> QuantitiesAt(IReadOnlyList<SubscriptionItem> items, IReadOnlyList<UsagePeriod> usages, DateOnly competence, DateOnly? exceptCompetence = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(usages);
        var month = MonthOf(competence);
        var result = items.ToDictionary(i => i.Id, i => i.Quantity);
        foreach (var usage in usages.Where(u => u.Competence <= month && u.Status != UsageStatus.PendingConfirmation && u.Competence != exceptCompetence)
                     .OrderBy(u => u.Competence))
        {
            foreach (var (itemId, quantity) in usage.Quantities)
            {
                if (result.ContainsKey(itemId))
                {
                    result[itemId] = quantity;
                }
            }
        }

        return result;
    }

    /// <summary>As linhas (uma por item, na ordem da assinatura) e o valor: quantidade × preço de cada item, 2 casas; o valor é a soma das linhas.</summary>
    public static (IReadOnlyList<SubscriptionChargeLine> Lines, decimal Amount) LinesOf(IReadOnlyList<SubscriptionItem> items, IReadOnlyDictionary<Guid, decimal> quantities)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(quantities);
        var lines = items.OrderBy(i => i.Position).Select(i =>
        {
            var quantity = quantities.TryGetValue(i.Id, out var q) ? q : i.Quantity;
            return new SubscriptionChargeLine(i.ItemId, i.Description, quantity, i.UnitPrice, Money(quantity * i.UnitPrice));
        }).ToList();
        return (lines, lines.Sum(l => l.Amount));
    }

    /// <summary>
    /// Degraus da assinatura por uso (CA 4 e 6): cada competência com uso válido (informado ou confirmado) vira um degrau com o valor e as linhas do mês; as
    /// pendentes ficam em espera. Sem uso, só a contratada.
    /// </summary>
    public static UsagePricing Pricing(IReadOnlyList<SubscriptionItem> items, IReadOnlyList<UsagePeriod> usages)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(usages);
        var empty = new Dictionary<Guid, decimal>();
        var (baseLines, baseAmount) = LinesOf(items, empty);
        var steps = new List<SubscriptionPriceStep>();
        foreach (var usage in usages.Where(u => u.Status != UsageStatus.PendingConfirmation).OrderBy(u => u.Competence))
        {
            var (lines, amount) = LinesOf(items, QuantitiesAt(items, usages, usage.Competence));
            steps.Add(new SubscriptionPriceStep(usage.Competence, amount, null, lines));
        }

        var held = usages.Where(u => u.Status == UsageStatus.PendingConfirmation).Select(u => u.Competence).OrderBy(c => c).ToList();
        return new UsagePricing(baseAmount, baseLines, steps, held);
    }

    /// <summary>
    /// Piso da cobrança da assinatura do aplicativo criada com início no passado ou hoje (sem retroativo, decisão conservadora; revisão B5: começar hoje também
    /// segue a regra, para o primeiro título não nascer vencido): a primeira competência a partir do mês de hoje com vencimento a pelo menos
    /// <paramref name="minDays"/> dias. Início no futuro: nulo (vale a regra do 1º mês da REC-01b).
    /// </summary>
    public static DateOnly? BackdatedFloor(DateOnly startsOn, DateOnly today, int dueDay, int minDays) =>
        startsOn > today ? null : FirstBillableCompetence(today, dueDay, minDays);

    /// <summary>
    /// A primeira competência, a partir do mês de hoje, com vencimento a pelo menos <paramref name="minDays"/> dias (revisão A1: piso ao ligar a cobrança pelo
    /// ERP, para nada retroativo).
    /// </summary>
    public static DateOnly FirstBillableCompetence(DateOnly today, int dueDay, int minDays)
    {
        var month = MonthOf(today);
        var due = new DateOnly(month.Year, month.Month, Math.Min(dueDay, DateTime.DaysInMonth(month.Year, month.Month)));
        return due < today.AddDays(minDays) ? month.AddMonths(1) : month;
    }

    /// <summary>
    /// Revisão B2: a competência que serve de base da variação: a mais recente antes de <paramref name="competence"/> entre o último mês já faturado e o último
    /// uso confirmado por uma pessoa. Nula = nenhuma (a base é a quantidade contratada). Assim, envios seguidos abaixo do limite não sobem o valor sem
    /// confirmação: cada um é comparado com o que já foi cobrado ou confirmado, não com o envio anterior.
    /// </summary>
    public static DateOnly? BaselineCompetence(IReadOnlyList<UsagePeriod> usages, DateOnly competence, DateOnly? lastBilled)
    {
        ArgumentNullException.ThrowIfNull(usages);
        var month = MonthOf(competence);
        var confirmed = usages.Where(u => u.Status == UsageStatus.Confirmed && u.Competence < month).Select(u => (DateOnly?)u.Competence).Max();
        var billed = lastBilled is { } b && b < month ? b : (DateOnly?)null;
        return (confirmed, billed) switch
        {
            ({ } c, { } d) => c > d ? c : d,
            ({ } c, null) => c,
            (null, { } d) => d,
            _ => null,
        };
    }

    /// <summary>Revisão B2: as quantidades da base da variação (as da competência base, ou a contratada sem base).</summary>
    public static Dictionary<Guid, decimal> BaselineQuantities(IReadOnlyList<SubscriptionItem> items, IReadOnlyList<UsagePeriod> usages, DateOnly? baseline)
    {
        ArgumentNullException.ThrowIfNull(items);
        return baseline is { } b ? QuantitiesAt(items, usages, b) : items.ToDictionary(i => i.Id, i => i.Quantity);
    }

    /// <summary>Revisão M1/M2: as quantidades gravadas são as mesmas (todos os itens)?</summary>
    public static bool SameQuantities(IReadOnlyDictionary<Guid, decimal> stored, IReadOnlyDictionary<Guid, decimal> current)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(current);
        return stored.Count == current.Count && current.All(c => stored.TryGetValue(c.Key, out var q) && q == c.Value);
    }
}
