using System.Globalization;
using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Export;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace BemAqui.Commercial.Application;

/// <summary>Situação da assinatura na tabela do painel (REC-01f CA 4).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RevenueSituation>))]
public enum RevenueSituation
{
    Active,
    Grace,
    Scheduled,
    Suspended,
    Cancelling,
    Cancelled,
    Ended,
}

/// <summary>
/// Cartões do painel (CA 1). Em atraso e inadimplência só com <c>finance.view</c> (os títulos são do Financeiro): sem ela, nulos. <c>ChurnPct</c> = MRR perdido
/// ÷ MRR do início do mês; <c>DelinquencyPct</c> = saldo vencido ÷ MRR.
/// </summary>
public sealed record RevenueCards(
    decimal Mrr, decimal Arr, int ActiveCount, decimal AverageTicket, int NewCount, decimal NewMrr, decimal ExpansionMrr, decimal ContractionMrr, int ChurnCount, decimal ChurnMrr,
    decimal? ChurnPct, decimal ReactivationMrr, decimal PausedMrr, decimal NetNewMrr, decimal PreviousMrr, int SuspendedCount, decimal SuspendedMrr, int StartingCount,
    decimal StartingMrr, int? OverdueCount, decimal? OverdueBalance, decimal? DelinquencyPct);

/// <summary>Uma competência da série (CA 2): MRR e composição em relação à anterior.</summary>
public sealed record MrrMonthView(
    DateOnly Competence, decimal Mrr, int ActiveCount, decimal New, decimal Expansion, decimal Contraction, decimal Churn, decimal Paused, decimal Reactivation, decimal? ChurnPct);

/// <summary>Linha da tabela (CA 4): só nome do cliente e valores (sem CPF/CNPJ nem e-mail).</summary>
public sealed record RevenueRowView(
    Guid SubscriptionId, Guid ContractId, Guid PartyId, string CustomerName, string PlanName, decimal MonthlyAmount, decimal Mrr, DateOnly? StartedOn, DateOnly? FidelityEndsOn,
    DateOnly? EndsOn, RevenueSituation Situation, DateOnly? NextCompetence, int? OverdueCount, decimal? OverdueBalance);

/// <summary>MRR por plano (na competência).</summary>
public sealed record RevenuePlanView(string PlanName, int ActiveCount, decimal Mrr);

/// <summary>Tipo do item de "Próximas renovações e reajustes" (CA 3).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RevenueUpcomingKind>))]
public enum RevenueUpcomingKind
{
    Adjustment,
    PlanChange,
    FidelityEnd,
    Ending,
    Overdue,
}

/// <summary>Item de "Próximas renovações e reajustes" (CA 3): leva direto à ação (<c>ActionLabel</c> e <c>Url</c>).</summary>
public sealed record RevenueUpcomingView(
    RevenueUpcomingKind Kind, DateOnly Date, Guid SubscriptionId, Guid ContractId, string CustomerName, string PlanName, decimal? Amount, string Detail, string ActionLabel,
    string Url);

/// <summary>
/// Painel "Receita recorrente" (REC-01f). <c>HasSubscriptions</c> falso = o tenant nunca teve assinatura (Konebras): a tela mostra o começo. <c>Total</c> e
/// <c>TotalMrr</c> são de todas as linhas do filtro (a página é só um pedaço): <c>TotalMrr</c> = <c>Cards.Mrr</c> (CA 4, os números fecham).
/// </summary>
public sealed record RecurringRevenueView(
    bool HasSubscriptions, DateOnly Competence, RevenueCards Cards, IReadOnlyList<MrrMonthView> Series, IReadOnlyList<RevenuePlanView> ByPlan,
    IReadOnlyList<RevenueUpcomingView> Upcoming, IReadOnlyList<RevenueRowView> Rows, int Page, int PageSize, int Total, decimal TotalMrr, IReadOnlyList<string> Plans,
    bool CanSeeOverdue, DateTimeOffset UpdatedAt);

/// <summary>Filtros do painel e da exportação: competência (<c>aaaa-mm</c>, padrão o mês atual), plano e cliente.</summary>
public sealed record RecurringRevenueFilter(string? Month, string? Plan, Guid? PartyId);

/// <summary>
/// Cache curto da lista de assinaturas do painel (REC-01f, revisão de segurança M2), por tenant. Invalidação só pelo prazo: o painel pode ficar até
/// <see cref="Seconds"/> atrás de uma mudança. 0 desliga (testes de integração).
/// </summary>
public sealed class RecurringRevenueCacheOptions
{
    public const string Section = "Commercial:RecurringRevenueCache";

    public int Seconds { get; set; } = 60;
}

/// <summary>Arquivo da exportação (CSV seguro, UTF-8 com BOM).</summary>
public sealed record RevenueExport(string FileName, string ContentType, byte[] Content);

/// <summary>
/// Painel de receita recorrente (REC-01f): lê as assinaturas do Commercial pelo <see cref="RecurringRevenueLoader"/> (três consultas, sem N+1), calcula tudo pela
/// função única <see cref="RecurringRevenue"/> e pega fora do Commercial só pelos contratos públicos: o atraso no Finance (<see cref="IOverdueReader"/>,
/// só para quem tem <c>finance.view</c>) e o nome do cliente no Parties (uma chamada por lista). A rota exige <c>subscriptions.view</c>.
/// </summary>
public sealed class RecurringRevenueService(
    ICommercialDb db, RecurringRevenueLoader loader, IOverdueReader overdue, IParties parties, IPermissionChecker permissions, IAuditWriter audit, TimeProvider clock,
    IMemoryCache cache, ITenantContext tenant, IOptions<RecurringRevenueCacheOptions> cacheOptions)
{
    public const int SeriesMonths = 12;
    public const int UpcomingDays = 60;
    public const int UpcomingMax = 50;
    public const string ExportEntity = "RecurringRevenue";
    public const string InvalidMonthCode = "revenue_month_invalid";
    public const string InvalidPlanCode = "revenue_plan_invalid";
    public const string ExportTooLargeCode = "revenue_export_too_large";

    /// <summary>Teto do filtro de plano (vai para a auditoria da exportação; revisão de segurança B2).</summary>
    public const int PlanMaxLength = 120;

    /// <summary>Teto de linhas da exportação síncrona (revisão de segurança M1): acima disso, refine o filtro.</summary>
    public const int ExportMaxRows = 50_000;

    /// <summary>Política nomeada de rate limit da exportação, por usuário dentro do tenant (revisão de segurança M1).</summary>
    public const string ExportRateLimitPolicy = "revenue-export";

    public const int ExportPerMinute = 10;

    public static readonly string[] CsvHeader = ["Cliente", "Plano", "Mensalidade", "MRR da competência", "Início", "Fim da fidelidade", "Situação", "Próxima competência"];

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private sealed record Computed(
        DateOnly Competence, DateOnly Today, IReadOnlyList<RevenueSource> Sources, IReadOnlyList<MrrMonth> Series, IReadOnlyDictionary<Guid, SubscriptionOverdue>? Overdue,
        List<(RevenueSource Source, RevenueRowView Row)> Rows, bool HasAny);

    public async Task<Result<RecurringRevenueView>> GetAsync(RecurringRevenueFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        var computed = await ComputeAsync(filter, cancellationToken);
        if (computed.IsFailure)
        {
            return computed.Error!;
        }

        var c = computed.Value;
        var now = clock.GetUtcNow();
        if (!c.HasAny)
        {
            return Empty(c.Competence, page, now);
        }

        var current = c.Series[^1];
        var revenues = c.Sources.Select(s => s.Revenue).ToList();
        var suspended = c.Sources.Where(s => s.Revenue.Status == SubscriptionStatus.Suspended).ToList();
        var starting = c.Sources.Where(s => IsStarting(s.Revenue, c.Competence)).ToList();
        decimal? overdueBalance = c.Overdue?.Values.Sum(o => o.Balance);
        var cards = new RevenueCards(
            current.Mrr, current.Mrr * 12m, current.ActiveCount, current.ActiveCount > 0 ? Math.Round(current.Mrr / current.ActiveCount, 2) : 0m, current.NewCount, current.New,
            current.Expansion, current.Contraction, current.ChurnCount, current.Churn, current.ChurnPct, current.Reactivation, current.Paused, current.NetNew, current.PreviousMrr,
            suspended.Count, suspended.Sum(s => s.Revenue.AmountFor(c.Competence)), starting.Count, starting.Sum(s => StartingAmount(s.Revenue, c.Competence)),
            c.Overdue?.Count, overdueBalance, overdueBalance is { } b && current.Mrr > 0 ? Math.Round(b / current.Mrr * 100m, 2) : null);

        var normalized = page.Normalize();
        var pageRows = c.Rows.Skip(normalized.Skip).Take(normalized.PageSize).ToList();
        var upcoming = await UpcomingAsync(c, cancellationToken);
        var names = await NamesAsync(pageRows.Select(r => r.Source.Revenue.PartyId).Concat(upcoming.Select(u => u.PartyId)), cancellationToken);
        var byPlan = revenues.Where(r => RecurringRevenue.HasRevenueIn(r, c.Competence)).GroupBy(r => r.PlanNameFor(c.Competence), StringComparer.Ordinal)
            .Select(g => new RevenuePlanView(g.Key, g.Count(), g.Sum(r => r.AmountFor(c.Competence)))).OrderByDescending(p => p.Mrr).ThenBy(p => p.PlanName, StringComparer.Ordinal).ToList();
        var plans = await PlansAsync(cancellationToken);
        return new RecurringRevenueView(
            true, c.Competence, cards, c.Series.Select(View).ToList(), byPlan,
            upcoming.Select(u => u.View with { CustomerName = names.GetValueOrDefault(u.PartyId, string.Empty) }).ToList(),
            pageRows.Select(r => r.Row with { CustomerName = names.GetValueOrDefault(r.Source.Revenue.PartyId, string.Empty) }).ToList(),
            normalized.Page, normalized.PageSize, c.Rows.Count, c.Rows.Sum(r => r.Row.Mrr), plans, c.Overdue is not null, now);
    }

    /// <summary>CA 4 e 6: CSV com as mesmas linhas do filtro (sem paginação), só nome do cliente e valores; a exportação vai para a auditoria com os filtros.</summary>
    public async Task<Result<RevenueExport>> ExportAsync(RecurringRevenueFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var computed = await ComputeAsync(filter, cancellationToken);
        if (computed.IsFailure)
        {
            return computed.Error!;
        }

        var c = computed.Value;
        if (c.Rows.Count > ExportMaxRows)
        {
            return Error.Validation(ExportTooLargeCode, "A exportação passa de 50.000 linhas: refine o filtro (plano ou cliente).");
        }

        var names = await NamesAsync(c.Rows.Select(r => r.Source.Revenue.PartyId), cancellationToken);
        var rows = c.Rows.Select(r => (IReadOnlyList<string?>)
        [
            names.GetValueOrDefault(r.Source.Revenue.PartyId, string.Empty), r.Row.PlanName, Money(r.Row.MonthlyAmount), Money(r.Row.Mrr), Date(r.Row.StartedOn),
            Date(r.Row.FidelityEndsOn), SituationLabel(r.Row.Situation), r.Row.NextCompetence is { } n ? n.ToString("MM/yyyy", PtBr) : null,
        ]).ToList();
        var content = SafeCsv.Bytes(SafeCsv.Text(CsvHeader, rows));
        await audit.RecordExportAsync(ExportEntity, "list", "csv", rows.Count, new Dictionary<string, string?>
        {
            ["Competência"] = c.Competence.ToString("MM/yyyy", PtBr), ["Plano"] = Clean(filter.Plan), ["Cliente"] = filter.PartyId?.ToString(),
        }, cancellationToken);
        return new RevenueExport($"receita-recorrente-{c.Competence:yyyy-MM}.csv", SafeCsv.ContentType, content);
    }

    public static string SituationLabel(RevenueSituation situation) => situation switch
    {
        RevenueSituation.Active => "Ativa",
        RevenueSituation.Grace => "Em carência",
        RevenueSituation.Scheduled => "A começar",
        RevenueSituation.Suspended => "Suspensa",
        RevenueSituation.Cancelling => "Cancelada (no aviso prévio)",
        RevenueSituation.Cancelled => "Cancelada",
        RevenueSituation.Ended => "Encerrada",
        _ => situation.ToString(),
    };

    /// <summary>Situação de hoje, para a tabela: a cancelada que ainda tem receita está "no aviso prévio".</summary>
    public static RevenueSituation SituationOf(RevenueSubscription s, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(s);
        var month = RecurringRevenue.MonthOf(today);
        return s.Status switch
        {
            SubscriptionStatus.Scheduled => RevenueSituation.Scheduled,
            SubscriptionStatus.Suspended => RevenueSituation.Suspended,
            SubscriptionStatus.Ended => RevenueSituation.Ended,
            SubscriptionStatus.Cancelled => s.LastCompetence is { } last && last >= month && s.RevenueStart is not null ? RevenueSituation.Cancelling : RevenueSituation.Cancelled,
            _ => s.RevenueStart is { } start && start > month ? RevenueSituation.Grace : RevenueSituation.Active,
        };
    }

    /// <summary>
    /// Próxima competência com receita depois do mês de hoje (até 3 anos à frente); nula sem próxima. Mesma regra do <see cref="RecurringRevenue.HasRevenueIn"/>,
    /// sem testar mês a mês: começa no maior entre o mês seguinte e o início da receita, para no fim da receita e só pula as competências suspensas.
    /// </summary>
    public static DateOnly? NextCompetence(RevenueSubscription s, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.RevenueStart is not { } start)
        {
            return null;
        }

        var month = RecurringRevenue.MonthOf(today);
        var limit = month.AddMonths(36);
        var next = month.AddMonths(1);
        if (start > next)
        {
            next = start;
        }

        for (; next <= limit; next = next.AddMonths(1))
        {
            if (s.LastCompetence is { } last && next > last)
            {
                return null;
            }

            if (!s.IsPausedIn(next))
            {
                return next;
            }
        }

        return null;
    }

    private static bool IsStarting(RevenueSubscription s, DateOnly competence) =>
        s.Status == SubscriptionStatus.Scheduled || (s.Status == SubscriptionStatus.Active && s.RevenueStart is { } start && start > competence);

    private static decimal StartingAmount(RevenueSubscription s, DateOnly competence) =>
        s.AmountFor(s.RevenueStart is { } start && start > competence ? start : competence);

    private async Task<Result<Computed>> ComputeAsync(RecurringRevenueFilter filter, CancellationToken ct)
    {
        var today = BusinessTime.Today(clock);
        var currentMonth = RecurringRevenue.MonthOf(today);
        DateOnly competence;
        if (string.IsNullOrWhiteSpace(filter.Month))
        {
            competence = currentMonth;
        }
        else if (DateOnly.TryParseExact(filter.Month.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) && parsed <= currentMonth
            && parsed >= currentMonth.AddYears(-10))
        {
            competence = parsed;
        }
        else
        {
            return Error.Validation(InvalidMonthCode, "Escolha um mês válido, até o mês atual.", new Dictionary<string, string[]> { ["month"] = ["Use aaaa-mm, até o mês atual."] });
        }

        var plan = Clean(filter.Plan);
        if (plan is { Length: > PlanMaxLength })
        {
            return Error.Validation(InvalidPlanCode, "Plano inválido: refine o filtro.", new Dictionary<string, string[]> { ["plan"] = [$"Use até {PlanMaxLength} caracteres."] });
        }

        var all = await SourcesAsync(ct);
        var sources = all.Where(s => (filter.PartyId is not { } party || s.Revenue.PartyId == party)
            && (plan is null || string.Equals(s.Revenue.PlanNameFor(competence), plan, StringComparison.Ordinal))).ToList();
        var revenues = sources.Select(s => s.Revenue).ToList();
        var series = RecurringRevenue.Series(revenues, competence, SeriesMonths);
        var overdueMap = all.Count == 0 ? null : await OverdueAsync(sources, today, ct);
        var rows = sources
            .Select(s => (Source: s, Mrr: RecurringRevenue.AmountIn(s.Revenue, competence), Before: RecurringRevenue.AmountIn(s.Revenue, competence.AddMonths(-1))))
            .Where(x => x.Mrr > 0 || x.Before > 0 || x.Source.Revenue.Status is not (SubscriptionStatus.Cancelled or SubscriptionStatus.Ended))
            .OrderByDescending(x => x.Mrr).ThenBy(x => x.Source.Revenue.PlanNameFor(competence), StringComparer.Ordinal).ThenBy(x => x.Source.Revenue.Id)
            .Select(x => (x.Source, Row: Row(x.Source, x.Mrr, competence, today, overdueMap))).ToList();
        return new Computed(competence, today, sources, series, overdueMap, rows, all.Count > 0);
    }

    /// <summary>
    /// Assinaturas do tenant com cache curto (revisão de segurança M2): chave com o tenant, invalidação só pelo prazo. A lista não depende do usuário; a
    /// checagem de <c>finance.view</c> fica fora do cache (<see cref="OverdueAsync"/>).
    /// </summary>
    private async Task<IReadOnlyList<RevenueSource>> SourcesAsync(CancellationToken ct)
    {
        var seconds = cacheOptions.Value.Seconds;
        if (seconds <= 0 || tenant.Tenant is not { } current)
        {
            return await loader.LoadAsync(null, ct);
        }

        var key = "commercial:revenue-sources:" + current.Id.ToString("N");
        if (cache.TryGetValue(key, out IReadOnlyList<RevenueSource>? cached) && cached is not null)
        {
            return cached;
        }

        var loaded = await loader.LoadAsync(null, ct);
        cache.Set(key, loaded, TimeSpan.FromSeconds(seconds));
        return loaded;
    }

    private static RevenueRowView Row(RevenueSource s, decimal mrr, DateOnly competence, DateOnly today, IReadOnlyDictionary<Guid, SubscriptionOverdue>? overdue)
    {
        var r = s.Revenue;
        var monthly = r.AmountFor(r.RevenueStart is { } start && start > competence ? start : competence);
        DateOnly? fidelityEnd = s.FidelityMonths > 0 && s.FidelityStart is { } f ? f.AddMonths(s.FidelityMonths) : null;
        var late = overdue?.GetValueOrDefault(r.Id);
        return new RevenueRowView(r.Id, r.ContractId, r.PartyId, string.Empty, r.PlanNameFor(competence), monthly, mrr, r.StartedOn, fidelityEnd, s.EndsOn, SituationOf(r, today),
            NextCompetence(r, today), overdue is null ? null : late?.Count ?? 0, overdue is null ? null : late?.Balance ?? 0m);
    }

    /// <summary>Atraso pelo contrato público do Finance, só para quem tem <c>finance.view</c> (CA 6: os títulos são do Financeiro).</summary>
    private async Task<IReadOnlyDictionary<Guid, SubscriptionOverdue>?> OverdueAsync(IReadOnlyList<RevenueSource> sources, DateOnly today, CancellationToken ct)
    {
        if (!await permissions.HasPermissionAsync("finance", StandardActions.View, ct))
        {
            return null;
        }

        var ids = sources.Where(s => s.Revenue.StartedOn is not null).Select(s => s.Revenue.Id).ToList();
        return ids.Count == 0 ? new Dictionary<Guid, SubscriptionOverdue>() : (await overdue.OverdueAsync(ids, today, ct)).ToDictionary(o => o.SubscriptionId);
    }

    private async Task<List<(Guid PartyId, RevenueUpcomingView View)>> UpcomingAsync(Computed c, CancellationToken ct)
    {
        var limit = c.Today.AddDays(UpcomingDays);
        var byId = c.Sources.ToDictionary(s => s.Revenue.Id);
        var month = RecurringRevenue.MonthOf(c.Today);
        var items = new List<(Guid PartyId, RevenueUpcomingView View)>();

        void Add(RevenueSource s, RevenueUpcomingKind kind, DateOnly date, decimal? amount, string detail, string action) =>
            items.Add((s.Revenue.PartyId, new RevenueUpcomingView(kind, date, s.Revenue.Id, s.Revenue.ContractId, string.Empty, s.Revenue.PlanNameFor(month), amount, detail, action,
                SubscriptionAdjustmentService.Link(s.Revenue.ContractId))));

        var adjustments = await db.SubscriptionAdjustments.AsNoTracking()
            .Where(a => (a.Status == AdjustmentStatus.Pending || a.Status == AdjustmentStatus.Overdue) && a.Anniversary <= limit)
            .Select(a => new { a.SubscriptionId, a.Anniversary, a.OldAmount, a.ComputedPct }).ToListAsync(ct);
        foreach (var a in adjustments.Where(a => byId.ContainsKey(a.SubscriptionId)))
        {
            var proposed = a.ComputedPct is { } pct ? AdjustmentRules.NewAmount(a.OldAmount, pct) : (decimal?)null;
            Add(byId[a.SubscriptionId], RevenueUpcomingKind.Adjustment, a.Anniversary, proposed ?? a.OldAmount,
                a.Anniversary < c.Today ? "Reajuste anual atrasado: confirme ou dispense." : "Reajuste anual a confirmar.", "Confirmar reajuste");
        }

        var pendingPlans = await db.SubscriptionChanges.AsNoTracking()
            .Where(x => x.Kind == SubscriptionChangeKind.PlanChange && x.Status == SubscriptionChangeStatus.Pending)
            .Select(x => new { x.SubscriptionId, x.CreatedAt, x.ToAmount, x.ToPlanName }).ToListAsync(ct);
        foreach (var p in pendingPlans.Where(p => byId.ContainsKey(p.SubscriptionId)))
        {
            Add(byId[p.SubscriptionId], RevenueUpcomingKind.PlanChange, DateOnly.FromDateTime(BusinessTime.ToBusiness(p.CreatedAt).DateTime), p.ToAmount,
                $"Troca para \"{p.ToPlanName}\" aguardando aprovação.", "Abrir assinatura");
        }

        foreach (var s in c.Sources)
        {
            var r = s.Revenue;
            if (r.Status is SubscriptionStatus.Active or SubscriptionStatus.Suspended && s.FidelityMonths > 0 && s.FidelityStart is { } f
                && f.AddMonths(s.FidelityMonths) is var end && end >= c.Today && end <= limit)
            {
                Add(s, RevenueUpcomingKind.FidelityEnd, end, r.AmountFor(month), "Fim da fidelidade: bom momento para renovar ou rever o plano.", "Abrir assinatura");
            }

            if (s.EndsOn is { } ends && ends >= c.Today && ends <= limit && (r.Status == SubscriptionStatus.Cancelled || !s.AutoRenew))
            {
                Add(s, RevenueUpcomingKind.Ending, ends, r.AmountFor(month),
                    r.Status == SubscriptionStatus.Cancelled ? "Cancelada: a receita termina nesta data." : "Prazo final sem renovação automática.", "Abrir assinatura");
            }

            if (c.Overdue?.GetValueOrDefault(r.Id) is { } late)
            {
                Add(s, RevenueUpcomingKind.Overdue, late.OldestDueDate, late.Balance,
                    late.Count == 1 ? "1 mensalidade vencida." : $"{late.Count} mensalidades vencidas.", "Abrir assinatura");
            }
        }

        return items.OrderBy(i => i.View.Date).ThenBy(i => i.View.Kind).Take(UpcomingMax).ToList();
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> partyIds, CancellationToken ct)
    {
        var ids = partyIds.Distinct().ToList();
        return ids.Count == 0 ? [] : (await parties.FindManyAsync(ids, ct)).ToDictionary(p => p.Id, p => p.TradeName ?? p.LegalName);
    }

    private async Task<IReadOnlyList<string>> PlansAsync(CancellationToken ct) =>
        await db.ContractSubscriptions.AsNoTracking().Select(s => s.PlanName).Distinct().OrderBy(p => p).ToListAsync(ct);

    private static RecurringRevenueView Empty(DateOnly competence, PageRequest page, DateTimeOffset now)
    {
        var normalized = page.Normalize();
        var cards = new RevenueCards(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0, 0, 0, 0, null, null, null);
        return new RecurringRevenueView(false, competence, cards, [], [], [], [], normalized.Page, normalized.PageSize, 0, 0, [], false, now);
    }

    private static MrrMonthView View(MrrMonth m) =>
        new(m.Competence, m.Mrr, m.ActiveCount, m.New, m.Expansion, m.Contraction, m.Churn, m.Paused, m.Reactivation, m.ChurnPct);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Money(decimal value) => value.ToString("0.00", PtBr);

    private static string? Date(DateOnly? value) => value?.ToString("dd/MM/yyyy", PtBr);
}
