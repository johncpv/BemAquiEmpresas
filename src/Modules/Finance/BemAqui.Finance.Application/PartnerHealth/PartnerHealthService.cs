using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Time;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Finance.Application.PartnerSettlement;
using BemAqui.Finance.Domain;
using BemAqui.Production.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerHealth;

/// <summary>
/// Saúde da integração de um aplicativo parceiro (INT-15): último lote por conta e o que falta (CA 2), títulos recusados, competência aberta e último fechamento,
/// avisos parados, chaves sem mapa, conferências do plano §5.3 (CA 5) e as últimas recusas da API (CA 4). Só leitura (não audita). O acesso é da rota
/// (<c>partner_apps.view</c>); os valores só saem com <c>finance.view</c>. Consultas por aplicativo com índice e janela curta (35 dias para lote, 90 para as contas):
/// o tempo não cresce com o histórico (CA 6).
/// </summary>
public sealed class PartnerHealthService(
    IFinanceDb db,
    IPartnerAppAccess access,
    IPartnerApiRefusals refusals,
    OutboundWebhooksAdmin webhooks,
    IBusinessCalendar calendar,
    ICurrentUser user,
    IPermissionService permissions,
    TimeProvider clock)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private const string LiquidationsLink = "/app/financeiro/liquidacoes";
    private const string ClosingsLink = "/app/financeiro/fechamentos";

    /// <summary>Quantas recusas aparecem em "Últimas recusas".</summary>
    public const int RecentRefusals = 20;

    /// <summary>Uma conta em que o aplicativo manda lote, já conferida (CA 2) e, com <c>reconciliation</c>, com os lotes sem conciliar da janela.</summary>
    internal sealed record AccountScan(
        string ClientId, string AppName, Guid BankAccountId, string AccountName, DateOnly LastDate, SettlementBatchStatus? LastStatus, decimal LastNet, int DaysWithout,
        IReadOnlyList<DateOnly> Missing, int BatchesInWindow, int Unreconciled, decimal UnreconciledAmount);

    public async Task<Result<PartnerHealthView>> GetAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is not { } app)
        {
            return PartnerAppErrors.NotFound;
        }

        var granted = user.UserId is { } id ? await permissions.GetAsync(id, cancellationToken) : null;
        var canValues = granted?.Has("finance.view") == true;
        var canEdit = granted?.Has("partner_apps.edit") == true && granted.Has("finance.edit");
        var now = clock.GetUtcNow();
        var today = BusinessTime.Today(clock);
        var settings = await db.PartnerAccountSettings.AsNoTracking().FirstOrDefaultAsync(s => s.ClientId == app.ClientId, cancellationToken);
        var deadline = PartnerHealthRules.DeadlineOf(settings?.MissingBatchBusinessDays);

        var accounts = await ScanAsync(app.ClientId, today, reconciliation: true, cancellationToken);
        var anyBatch = accounts.Count > 0 || await db.SettlementBatches.AsNoTracking().AnyAsync(b => b.ClientId == app.ClientId, cancellationToken);

        // Fechamentos: a lista (competência e situação) é curta, um por mês; o último inteiro, para as conferências.
        var closings = await db.PartnerPeriodClosings.AsNoTracking().Where(c => c.ClientId == app.ClientId)
            .Select(c => new { c.Id, c.Competence, c.Status }).ToListAsync(cancellationToken);
        var last = closings.Count == 0
            ? null
            : await db.PartnerPeriodClosings.AsNoTracking().Where(c => c.ClientId == app.ClientId).OrderByDescending(c => c.Competence).ThenByDescending(c => c.ReceivedAt)
                .FirstAsync(cancellationToken);
        var (open, late) = PartnerHealthRules.OpenCompetence(closings.Select(c => (c.Competence, c.Status)).ToList(), today);
        var since30 = now.AddDays(-30);
        var refusedClosings = await db.PartnerClosingRefusals.AsNoTracking().CountAsync(r => r.ClientId == app.ClientId && r.ReceivedAt >= since30, cancellationToken);
        var lastRefusal = await db.PartnerClosingRefusals.AsNoTracking().Where(r => r.ClientId == app.ClientId).OrderByDescending(r => r.ReceivedAt).FirstOrDefaultAsync(cancellationToken);

        var pendingKeys = await db.PartnerAccountPending.AsNoTracking().CountAsync(p => p.ClientId == app.ClientId, cancellationToken);
        var summary = await webhooks.SummaryAsync(OutboundAdminApp.Partner(app.ClientId, app.Name), cancellationToken);
        var recent = await refusals.RecentAsync(app.ClientId, RecentRefusals, cancellationToken);
        var refusedReceivables = await refusals.CountAsync(app.ClientId, PartnerHealthRules.ReceivablesRoutePrefix, now.AddDays(-PartnerHealthRules.RefusedReceivablesDays), null, cancellationToken);
        var refusedBatchTotals = await refusals.CountAsync(app.ClientId, PartnerHealthRules.SettlementRoutePrefix, since30, "totals_mismatch", cancellationToken);

        // Revisão de segurança da INT-08a (M2): cancelamentos, reduções de valor e (INT-08b, M1a) recebimentos de títulos feitos pelo aplicativo hoje, contra o limite do dia.
        var appTitles = db.PartnerReceivables.AsNoTracking().Where(p => p.ClientId == app.ClientId);
        var changesToday = await PartnerReceivables.PartnerReceivableService.CountChangesAsync(db, appTitles, BusinessTime.StartOfDayUtc(today), cancellationToken);
        var openTitles = changesToday == 0 ? 0 : await appTitles.Join(db.Receivables.AsNoTracking(), p => p.ReceivableId, r => r.Id, (p, r) => r)
            .CountAsync(r => r.Status == BemAqui.Finance.Contracts.ReceivableStatus.Open || r.Status == BemAqui.Finance.Contracts.ReceivableStatus.PartiallyPaid, cancellationToken);

        // INT-18 CA 21: operações do aplicativo aguardando aprovação há mais de 2 dias úteis.
        var agedPending = await AgedPendingAsync(app.ClientId, today, cancellationToken);

        var hasActivity = anyBatch || closings.Count > 0 || lastRefusal is not null || recent.Count > 0 || summary.LastSuccessAt is not null || pendingKeys > 0;
        var items = Items(app.ClientId, accounts, open, late, closings.FirstOrDefault(c => c.Status == PartnerClosingStatus.AwaitingAcceptance)?.Id,
            refusedClosings, lastRefusal is not null && (last is null || lastRefusal.ReceivedAt > last.ReceivedAt) ? RefusalCodes(lastRefusal.Reasons) : null, pendingKeys, summary,
            refusedReceivables, canValues, PartnerHealthRules.TooManyChanges(changesToday, openTitles) ? changesToday : 0, agedPending);
        var checks = Checks(accounts, anyBatch, refusedBatchTotals, last, canValues);
        var closing = new PartnerHealthClosing(
            open is { } o ? PartnerClosingRules.FormatCompetence(o) : null, late, last?.Id, last is null ? null : PartnerClosingRules.FormatCompetence(last.Competence),
            last?.Status.ToString(), last?.ReceivedAt, canValues ? last?.Result : null, refusedClosings, lastRefusal?.ReceivedAt);
        return new PartnerHealthView(
            hasActivity, canValues, canEdit, deadline, items,
            [.. accounts.Select(a => new PartnerHealthAccount(a.BankAccountId, a.AccountName, a.LastDate, a.LastStatus?.ToString(), canValues ? a.LastNet : null, a.DaysWithout,
                a.Missing, a.Unreconciled))],
            refusedReceivables, closing, new PartnerHealthWebhooks(summary.Connected, summary.DeadLettered, summary.FailingSince, summary.LastSuccessAt), pendingKeys, checks,
            [.. recent.Select(r => new PartnerHealthRefusal(r.At, r.Method, r.Route, r.Status, r.Code, r.Message))]);
    }

    /// <summary>Prazo do lote (CA 2): grava na linha do aplicativo do mapa de contas (auditada); cria a linha se ainda não existe.</summary>
    public async Task<Result<PartnerHealthView>> SaveSettingsAsync(string clientId, PartnerHealthSettingsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await access.FindVisibleAsync(clientId, cancellationToken) is not { } app)
        {
            return PartnerAppErrors.NotFound;
        }

        if (input.MissingBatchBusinessDays is < PartnerHealthRules.MinMissingBatchBusinessDays or > PartnerHealthRules.MaxMissingBatchBusinessDays)
        {
            return ReceivableService.Invalid("missingBatchBusinessDays", "Informe um prazo de 1 a 10 dias úteis.");
        }

        var settings = await db.PartnerAccountSettings.FirstOrDefaultAsync(s => s.ClientId == app.ClientId, cancellationToken);
        if (settings is null)
        {
            settings = new PartnerAccountSettings { ClientId = app.ClientId };
            db.PartnerAccountSettings.Add(settings);
        }

        settings.MissingBatchBusinessDays = input.MissingBatchBusinessDays;
        settings.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(clientId, cancellationToken);
    }

    /// <summary>
    /// Contas com lote do aplicativo (ou de todos os aplicativos, com <paramref name="clientId"/> nulo, para a pauta) nos últimos 90 dias: último lote, dias úteis sem
    /// lote e os dias que faltam depois do prazo de cada aplicativo (CA 2). Com <paramref name="reconciliation"/>, conta também os lotes da janela com extrato no dia
    /// e sem conciliar (conferência "Lote × extrato").
    /// </summary>
    internal async Task<List<AccountScan>> ScanAsync(string? clientId, DateOnly today, bool reconciliation, CancellationToken ct)
    {
        var activeSince = today.AddDays(-PartnerHealthRules.ActiveAccountDays);
        var window = today.AddDays(-PartnerHealthRules.LookbackDays);
        var query = db.SettlementBatches.AsNoTracking().Where(b => b.Date >= activeSince && b.Date <= today);
        if (clientId is not null)
        {
            query = query.Where(b => b.ClientId == clientId);
        }

        var batches = await query.Select(b => new { b.Id, b.ClientId, b.AppName, b.BankAccountId, b.Date, b.Revision, b.Net, b.CheckedWithoutStatementAt }).ToListAsync(ct);
        if (batches.Count == 0)
        {
            return [];
        }

        var accountIds = batches.Select(b => b.BankAccountId).Distinct().ToList();
        var names = await db.BankAccounts.AsNoTracking().IgnoreQueryFilters().Where(a => accountIds.Contains(a.Id)).Select(a => new { a.Id, a.Name, a.IsActive, a.IsDeleted })
            .ToListAsync(ct);
        var live = names.Where(a => a.IsActive && !a.IsDeleted).ToDictionary(a => a.Id, a => a.Name);
        var statement = (await db.BankStatementLines.AsNoTracking()
                .Where(l => accountIds.Contains(l.BankAccountId) && l.Date >= window && l.Date <= today && l.Status != StatementLineStatus.Undone)
                .Select(l => new { l.BankAccountId, l.Date }).Distinct().ToListAsync(ct))
            .GroupBy(l => l.BankAccountId).ToDictionary(g => g.Key, g => (IReadOnlySet<DateOnly>)g.Select(l => l.Date).ToHashSet());
        var working = await calendar.WorkingDatesAsync(window, today, ct);
        var clients = batches.Select(b => b.ClientId).Distinct().ToList();
        var deadlines = (await db.PartnerAccountSettings.AsNoTracking().Where(s => clients.Contains(s.ClientId)).Select(s => new { s.ClientId, s.MissingBatchBusinessDays })
            .ToListAsync(ct)).ToDictionary(s => s.ClientId, s => PartnerHealthRules.DeadlineOf(s.MissingBatchBusinessDays), StringComparer.Ordinal);

        // Linhas vigentes dos lotes da janela e do último lote de cada conta (situação e o que falta conciliar).
        var lastIds = batches.GroupBy(b => (b.ClientId, b.BankAccountId)).Select(g => g.MaxBy(b => b.Date)!.Id).ToHashSet();
        var needLines = reconciliation ? batches.Where(b => b.Date >= window || lastIds.Contains(b.Id)).ToList() : [];
        var lineIds = needLines.Select(b => b.Id).ToList();

        // Só a revisão vigente (filtrada no SQL) e só os campos usados; a linha leve serve a ReconciledAsync, que olha os ids do lançamento.
        var lines = lineIds.Count == 0
            ? []
            : (await db.SettlementBatchLines.AsNoTracking()
                .Join(db.SettlementBatches.AsNoTracking().Where(b => lineIds.Contains(b.Id)), l => l.BatchId, b => b.Id, (l, b) => new { Line = l, b.Revision })
                .Where(x => x.Line.Revision == x.Revision)
                .Select(x => new { x.Line.BatchId, x.Line.Effect, x.Line.BankEntryId, x.Line.TransferId })
                .ToListAsync(ct))
            .Select(x => new SettlementBatchLine { BatchId = x.BatchId, Effect = x.Effect, BankEntryId = x.BankEntryId, TransferId = x.TransferId }).ToList();
        var reconciled = new HashSet<SettlementBatchLine>();
        foreach (var account in needLines.Select(b => b.BankAccountId).Distinct())
        {
            var ofAccount = needLines.Where(b => b.BankAccountId == account).Select(b => b.Id).ToHashSet();
            reconciled.UnionWith(await SettlementBatchService.ReconciledAsync(db, account, [.. lines.Where(l => ofAccount.Contains(l.BatchId))], ct));
        }

        var linesByBatch = lines.GroupBy(l => l.BatchId).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<AccountScan>();
        foreach (var group in batches.Where(b => live.ContainsKey(b.BankAccountId)).GroupBy(b => (b.ClientId, b.BankAccountId)))
        {
            var lastBatch = group.MaxBy(b => b.Date)!;
            var dates = group.Select(b => b.Date).ToHashSet();
            var statementDates = statement.GetValueOrDefault(group.Key.BankAccountId) ?? new HashSet<DateOnly>();
            var deadline = deadlines.GetValueOrDefault(group.Key.ClientId, PartnerHealthRules.DefaultMissingBatchBusinessDays);
            var missing = PartnerHealthRules.MissingDates(working, statementDates, dates, group.Min(b => b.Date), today, deadline);

            SettlementBatchStatus? Status(Guid batchId, DateOnly date, DateTimeOffset? checkedAt)
            {
                if (!linesByBatch.TryGetValue(batchId, out var of))
                {
                    return null;
                }

                var done = of.Count(reconciled.Contains);
                return checkedAt is not null && done == 0 && !statementDates.Contains(date) ? SettlementBatchStatus.CheckedWithoutStatement : SettlementBatchRules.StatusOf(of.Count, done);
            }

            var unreconciled = 0;
            var amount = 0m;
            foreach (var batch in group.Where(b => b.Date >= window && statementDates.Contains(b.Date)))
            {
                if (!linesByBatch.TryGetValue(batch.Id, out var of))
                {
                    continue;
                }

                var open = of.Where(l => !reconciled.Contains(l)).ToList();
                if (open.Count > 0)
                {
                    unreconciled++;
                    amount += open.Sum(l => Math.Abs(l.Effect));
                }
            }

            result.Add(new AccountScan(group.Key.ClientId, lastBatch.AppName, group.Key.BankAccountId, live[group.Key.BankAccountId], lastBatch.Date,
                Status(lastBatch.Id, lastBatch.Date, lastBatch.CheckedWithoutStatementAt), lastBatch.Net, PartnerHealthRules.BusinessDaysSince(working, lastBatch.Date, today), missing,
                group.Count(b => b.Date >= window), unreconciled, amount));
        }

        return [.. result.OrderBy(a => a.AccountName, StringComparer.CurrentCulture)];
    }

    private static string Money(decimal value) => value.ToString("C", PtBr);

    private static List<PartnerHealthItem> Items(
        string clientId, List<AccountScan> accounts, DateOnly? open, bool late, Guid? awaitingId, int refusedClosings, IReadOnlyList<string>? lastRefusedCodes, int pendingKeys,
        OutboundWebhookSummary summary, int refusedReceivables, bool canFinance, int changesToday, int agedPending)
    {
        var appPath = PartnerAppRules.SettingsPathOf(clientId);
        string? Finance(string link) => canFinance ? link : null;
        var items = new List<PartnerHealthItem>();
        foreach (var account in accounts.Where(a => a.Missing.Count > 0))
        {
            var first = PartnerHealthRules.DayLabel(account.Missing[0]);
            var text = account.Missing.Count == 1
                ? $"Falta o lote de {first} na conta {account.AccountName}."
                : $"Falta o lote de {first} na conta {account.AccountName} e de mais {account.Missing.Count - 1} {(account.Missing.Count == 2 ? "dia" : "dias")}.";
            items.Add(new("batch_missing", PartnerHealthSeverity.Critical, text, Finance(LiquidationsLink), "Ver liquidações"));
        }

        foreach (var account in accounts.Where(a => a.Unreconciled > 0))
        {
            items.Add(new("batch_unreconciled", PartnerHealthSeverity.Warning,
                $"{account.Unreconciled} {(account.Unreconciled == 1 ? "lote com extrato ainda não conciliado" : "lotes com extrato ainda não conciliados")} na conta {account.AccountName}.",
                Finance("/app/financeiro/conciliacao?conta=" + account.BankAccountId), "Conciliar"));
        }

        if (pendingKeys > 0)
        {
            items.Add(new("keys_pending", PartnerHealthSeverity.Critical,
                pendingKeys == 1 ? "1 chave chegou sem mapa de contas." : $"{pendingKeys} chaves chegaram sem mapa de contas.", Finance(appPath + "?aba=mapa-de-contas"), "Abrir o mapa"));
        }

        if (awaitingId is { } awaiting)
        {
            items.Add(new("closing_awaiting", PartnerHealthSeverity.Warning, "Há fechamento de competência aguardando aceite.", Finance(ClosingsLink + "/" + awaiting), "Abrir o fechamento"));
        }

        if (open is { } month && late)
        {
            items.Add(new("closing_late", PartnerHealthSeverity.Warning, $"O fechamento de {PartnerHealthRules.MonthLabel(month)} ainda não chegou.", Finance(ClosingsLink), "Ver fechamentos"));
        }

        if (lastRefusedCodes is not null)
        {
            var why = lastRefusedCodes.Count > 0 ? " Motivo: " + string.Join(", ", lastRefusedCodes) + "." : string.Empty;
            items.Add(new("closing_refused", PartnerHealthSeverity.Critical,
                (refusedClosings <= 1 ? "O último envio de fechamento foi recusado." : $"O último envio de fechamento foi recusado ({refusedClosings} recusas em 30 dias).") + why,
                Finance(ClosingsLink), "Ver o motivo"));
        }

        if (summary.Connected && summary.DeadLettered > 0)
        {
            items.Add(new("webhooks_failed", PartnerHealthSeverity.Warning,
                summary.DeadLettered == 1 ? "1 aviso parou de tentar." : $"{summary.DeadLettered} avisos pararam de tentar.", appPath + "?aba=eventos-enviados&situacao=DeadLettered",
                "Ver eventos enviados"));
        }

        if (refusedReceivables > 0)
        {
            items.Add(new("receivables_refused", PartnerHealthSeverity.Warning,
                refusedReceivables == 1 ? "1 título recusado nos últimos 7 dias." : $"{refusedReceivables} títulos recusados nos últimos 7 dias.", "#ultimas-recusas", "Ver recusas"));
        }

        if (changesToday > 0)
        {
            items.Add(new("receivables_changed", PartnerHealthSeverity.Warning,
                $"O aplicativo cancelou, reduziu o valor ou informou o recebimento de {changesToday.ToString(CultureInfo.InvariantCulture)} títulos hoje: acima do limite do dia ({PartnerHealthRules.MaxDailyChanges} ou {PartnerHealthRules.MaxDailyChangesPct}% dos títulos abertos). Confira.",
                Finance("/app/financeiro/receber"), "Ver títulos"));
        }

        if (agedPending > 0)
        {
            items.Add(new("operations_pending", PartnerHealthSeverity.Warning,
                agedPending == 1 ? "1 baixa aguardando aprovação há mais de 2 dias úteis." : $"{agedPending.ToString(CultureInfo.InvariantCulture)} baixas aguardando aprovação há mais de 2 dias úteis.",
                Finance(PartnerReceivables.PartnerReceivableService.QueueLink + "?aplicativo=" + Uri.EscapeDataString(clientId)), "Abrir a fila"));
        }

        return items;
    }

    /// <summary>INT-18 CA 21: quantas operações do aplicativo aguardam aprovação há mais de 2 dias úteis (o pedido antes do 3º dia útil anterior a hoje, inclusive).</summary>
    private async Task<int> AgedPendingAsync(string clientId, DateOnly today, CancellationToken ct)
    {
        var requested = await db.PartnerPendingOperations.AsNoTracking()
            .Where(o => o.ClientId == clientId && o.Status == BemAqui.Finance.Domain.PartnerOperationStatuses.Pending).Select(o => o.RequestedAt).ToListAsync(ct);
        if (requested.Count == 0)
        {
            return 0;
        }

        var working = (await calendar.WorkingDatesAsync(today.AddDays(-30), today, ct)).OrderByDescending(d => d).ToList();
        if (working.Count < 3)
        {
            return 0;
        }

        var cutoff = working[2];
        return requested.Count(at => DateOnly.FromDateTime(BusinessTime.ToBusiness(at).DateTime) < cutoff);
    }

    /// <summary>Conferências do plano §5.3 (CA 5): as do lote, aqui, e as do último fechamento, como ficaram na chegada (INT-09a).</summary>
    private static List<PartnerHealthCheck> Checks(List<AccountScan> accounts, bool anyBatch, int refusedTotals, PartnerPeriodClosing? last, bool canValues)
    {
        var checks = new List<PartnerHealthCheck>();
        const string batchLabel = "Lote: soma das linhas e totais";
        checks.Add(!anyBatch
            ? new("batch_totals", batchLabel, PartnerHealthCheckState.Unavailable, "Nenhum lote recebido ainda.", null)
            : refusedTotals > 0
                ? new("batch_totals", batchLabel, PartnerHealthCheckState.Difference,
                    $"{refusedTotals} {(refusedTotals == 1 ? "envio de lote recusado" : "envios de lote recusados")} nos últimos 30 dias porque a soma das linhas não bateu com os totais. Nada deles foi gravado.", null)
                : new("batch_totals", batchLabel, PartnerHealthCheckState.Ok, "Confere: todo lote gravado fecha com os totais informados.", 0m));

        const string statementLabel = "Lote × extrato";
        var inWindow = accounts.Sum(a => a.BatchesInWindow);
        var open = accounts.Sum(a => a.Unreconciled);
        var amount = accounts.Sum(a => a.UnreconciledAmount);
        checks.Add(inWindow == 0
            ? new("batch_statement", statementLabel, PartnerHealthCheckState.Unavailable, $"Nenhum lote nos últimos {PartnerHealthRules.LookbackDays} dias.", null)
            : open > 0
                ? new("batch_statement", statementLabel, PartnerHealthCheckState.Difference,
                    $"{open} {(open == 1 ? "lote com extrato no dia ainda não conciliado" : "lotes com extrato no dia ainda não conciliados")}" + (canValues ? $": {Money(amount)} sem par no extrato." : "."),
                    canValues ? amount : null)
                : new("batch_statement", statementLabel, PartnerHealthCheckState.Ok, "Confere: os lotes com extrato no dia estão conciliados.", 0m));

        if (last is null)
        {
            checks.Add(new("closing", "Fechamento de competência", PartnerHealthCheckState.Unavailable, "Nenhum fechamento recebido ainda.", null));
            return checks;
        }

        var cash = PartnerClosingService.Warnings(last).Where(w => w.Code.StartsWith("cash_", StringComparison.Ordinal) && w.Amount is not null).ToList();
        foreach (var check in PartnerClosingService.Checks(last))
        {
            var state = check.State switch
            {
                PartnerClosingCheckState.Ok => PartnerHealthCheckState.Ok,
                PartnerClosingCheckState.Warning => PartnerHealthCheckState.Difference,
                PartnerClosingCheckState.NotSent => PartnerHealthCheckState.NotSent,
                _ => PartnerHealthCheckState.Unavailable,
            };
            var difference = state switch
            {
                PartnerHealthCheckState.Ok => 0m,
                PartnerHealthCheckState.Difference when check.Code == "cash" => cash.Sum(w => Math.Abs(w.Amount!.Value)),
                PartnerHealthCheckState.Difference when check.Code == "receivables" => last.TitlesRevenue, // INT-08a: fechamento × títulos
                _ => (decimal?)null,
            };
            var message = state == PartnerHealthCheckState.Difference && !canValues
                ? "Há diferença. O valor aparece para quem tem acesso ao Financeiro."
                : state == PartnerHealthCheckState.Ok ? "Confere: " + char.ToLower(check.Message[0], PtBr) + check.Message[1..] : check.Message;
            checks.Add(new(check.Code, check.Label, state, message, canValues ? difference : null));
        }

        return checks;
    }

    /// <summary>Códigos de uma recusa de fechamento (<c>Reasons</c> guarda só códigos e <c>externalId</c>).</summary>
    internal static IReadOnlyList<string> RefusalCodes(string reasons)
    {
        try
        {
            using var doc = JsonDocument.Parse(reasons);
            return [.. doc.RootElement.EnumerateArray().SelectMany(e => e.TryGetProperty("codes", out var codes) ? codes.EnumerateArray().Select(c => c.GetString() ?? string.Empty) : [])
                .Where(c => c.Length > 0).Distinct(StringComparer.Ordinal)];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
