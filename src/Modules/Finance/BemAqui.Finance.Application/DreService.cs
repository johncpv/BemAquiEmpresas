using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>Valor com sinal de uma conta num dia, de qualquer fonte do DRE, com o centro de custo do documento (FIN-11; nulo = sem centro).</summary>
internal sealed record DreLedgerEntry(Guid AccountId, DateOnly Date, decimal Value, Guid? CostCenterId = null);

/// <summary>
/// DRE gerencial mensal (FIN-08, R-FIN-13, P-17 competência), calculado na leitura, sem tabela de saldos: consultas do EF
/// agregadas no banco por conta e dia (sempre com parâmetros, ADR 0006), montagem pura no <see cref="DreBuilder"/>.
/// <list type="bullet">
/// <item>Receita: <see cref="RevenueRecognitionRouter"/> (pelo título, "provisório", até as notas reais; o sinal como adiantamento).</item>
/// <item>Títulos a pagar não cancelados, não previstos e fora da implantação, pelo valor bruto, na competência ou na data do documento.</item>
/// <item>Lançamentos bancários sem OP não estornados, pela data e com o sinal do tipo; transferências não entram.</item>
/// <item>Juros, multa e descontos das baixas não estornadas, nas contas dos parâmetros, no mês da baixa.</item>
/// </list>
/// Cada entrada leva o centro de custo do documento (o do título; na baixa, o do título baixado): o filtro por centro (FIN-11) é sobre as
/// somas já agregadas no banco, sem carregar documento.
/// </summary>
public sealed partial class DreService(
    IFinanceDb db, RevenueRecognitionRouter revenue, DreParametersService parameters, IParties parties, IPermissionChecker permissions, ICurrentUser currentUser, TimeProvider clock,
    CostCenterFilterReader costCenters)
{
    public const int MaxMonths = 24;
    public const string ViewMarkIndex = "ix_dre_view_marks_user_id";

    /// <summary>Contas "A classificar" do seed (CA 10, R-PRP-5).</summary>
    public static readonly string[] ClassifyCodes = ["1.9", "3.9"];

    public async Task<Result<DreReport>> BuildAsync(DreQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var period = Period(query.From, query.To);
        if (period.Error is { } error)
        {
            return error;
        }

        var filtered = await costCenters.ReadAsync(query.CostCenters, cancellationToken);
        if (filtered.IsFailure)
        {
            return filtered.Error!;
        }

        var filter = filtered.Value;
        var (from, to, months) = (period.From, period.To, period.Months);
        var (accounts, classify) = await AccountsAsync(cancellationToken);
        var (all, routed) = await LedgerAsync(from, to, cancellationToken);
        var entries = filter is null ? all : all.Where(e => filter.Matches(e.CostCenterId)).ToList();
        var partnerAdvances = await PartnerAdvancesAsync(to, cancellationToken);
        var advances = months.Select(m => routed.AdvanceBalance(m, filter is null ? null : filter.Matches) + partnerAdvances.Balance(m, filter is null ? null : filter.Matches)).ToList();
        var statement = DreBuilder.Build(months, accounts, entries.Select(e => new DreAmount(e.AccountId, DreBuilder.MonthOf(e.Date), e.Value)), advances);

        DateTimeOffset? lastViewed = currentUser.UserId is { } me
            ? await db.DreViewMarks.AsNoTracking().Where(m => m.UserId == me).Select(m => (DateTimeOffset?)m.ViewedAt).FirstOrDefaultAsync(cancellationToken)
            : null;
        DreChangeSummary? changes = null;
        if (lastViewed is { } since)
        {
            var found = await ChangeListAsync(since, from, to, cancellationToken);
            if (found.Count > 0)
            {
                changes = new DreChangeSummary(since, found.Count, found.Months);
            }
        }

        var changed = changes?.Months.ToHashSet() ?? [];
        var monthViews = months.Select(m => new DreMonth(m, routed.IsProvisional(m), changed.Contains(m))).ToList();
        var notices = classify.Select(id => (Id: id, Row: statement.Rows.FirstOrDefault(r => r.Key == DreBuilder.AccountKey(id))))
            .Where(x => x.Row is { Total: not 0 }).Select(x => new DreClassifyNotice(x.Id, x.Row!.Code ?? string.Empty, x.Row.Label, x.Row.Total)).ToList();
        return new DreReport(from, to, monthViews, statement.Rows, monthViews.Any(m => m.IsProvisional), entries.Any(e => e.Value != 0) || advances.Any(a => a != 0),
            notices, changes, lastViewed, await parameters.PendingCountAsync(cancellationToken), filter?.Label);
    }

    /// <summary>"A marca da consulta é atualizada ao abrir" (CA 9): a tela chama depois de mostrar o aviso da consulta anterior.</summary>
    public async Task MarkViewedAsync(CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var mark = await db.DreViewMarks.FirstOrDefaultAsync(m => m.UserId == me, cancellationToken);
        if (mark is null)
        {
            db.DreViewMarks.Add(new DreViewMark { UserId = me, ViewedAt = now });
        }
        else
        {
            mark.ViewedAt = now;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ViewMarkIndex))
        {
            // Duas abas abriram juntas: a outra já gravou a marca, que vale igual.
        }
    }

    internal sealed record PeriodResult(DateOnly From, DateOnly To, IReadOnlyList<DateOnly> Months, Error? Error);

    /// <summary>Meses inteiros (CA 2): padrão os 12 meses até o mês corrente; de 1 a 24 meses.</summary>
    internal PeriodResult Period(DateOnly? fromQuery, DateOnly? toQuery)
    {
        var today = BusinessTime.Today(clock);
        var toMonth = DreBuilder.MonthOf(toQuery ?? today);
        var from = DreBuilder.MonthOf(fromQuery ?? toMonth.AddMonths(-11));
        if (from > toMonth)
        {
            return new PeriodResult(from, toMonth, [], ReceivableService.Invalid("from", "O início do período precisa ser antes do fim."));
        }

        var months = DreBuilder.MonthsBetween(from, toMonth);
        if (months.Count > MaxMonths)
        {
            return new PeriodResult(from, toMonth, [], ReceivableService.Invalid("from", $"Escolha um período de até {MaxMonths} meses."));
        }

        return new PeriodResult(from, toMonth.AddMonths(1).AddDays(-1), months, null);
    }

    /// <summary>Plano de contas inteiro (inclusive inativas e excluídas: o documento antigo fica no mês dele) e as contas "A classificar".</summary>
    internal async Task<(List<DreAccount> Accounts, List<Guid> Classify)> AccountsAsync(CancellationToken ct)
    {
        var rows = await db.Accounts.IgnoreQueryFilters().AsNoTracking().Select(a => new { a.Id, a.Code, a.Name, a.ParentId, a.DreGroup, a.SeedKey, a.IsDeleted }).ToListAsync(ct);
        var accounts = rows.Select(a => new DreAccount(a.Id, a.Code, a.Name, a.ParentId, a.DreGroup)).ToList();
        var classify = rows.Where(a => a.SeedKey is { } key ? ClassifyCodes.Contains(key) : !a.IsDeleted && ClassifyCodes.Contains(a.Code)).Select(a => a.Id).ToList();
        return (accounts, classify);
    }

    /// <summary>Todas as entradas do DRE de <paramref name="from"/> a <paramref name="to"/>, agregadas por conta e dia.</summary>
    internal async Task<(List<DreLedgerEntry> Entries, RoutedRevenue Revenue)> LedgerAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var routed = await revenue.RecognizeAsync(from, to, null, ct);
        var entries = routed.Amounts.Select(a => new DreLedgerEntry(a.AccountId, a.Date, a.Amount, a.CostCenterId)).ToList();

        // Títulos a pagar (CA 6): valor bruto, na competência (recorrente) ou na data do documento; dois ramos para usar os índices.
        var payables = await db.Payables.AsNoTracking()
            .Where(p => !DreRules.ExcludedPayableStatuses.Contains(p.Status) && p.Origin != DocumentOrigin.Opening
                && ((p.Competence != null && p.Competence >= from && p.Competence <= to) || (p.Competence == null && p.IssueDate >= from && p.IssueDate <= to)))
            .GroupBy(p => new { p.AccountId, Date = p.Competence ?? p.IssueDate, p.CostCenterId })
            .Select(g => new { g.Key.AccountId, g.Key.Date, g.Key.CostCenterId, Sum = g.Sum(p => p.Amount) }).ToListAsync(ct);
        entries.AddRange(payables.Select(p => new DreLedgerEntry(p.AccountId, p.Date, -p.Sum, p.CostCenterId)));

        // Lançamentos bancários sem OP (CA 7): o valor já tem o sinal do tipo; estornados não entram.
        var bank = await db.BankEntries.AsNoTracking().Where(e => e.ReversedAt == null && e.Date >= from && e.Date <= to)
            .GroupBy(e => new { e.AccountId, e.Date, e.CostCenterId }).Select(g => new { g.Key.AccountId, g.Key.Date, g.Key.CostCenterId, Sum = g.Sum(e => e.Amount) }).ToListAsync(ct);
        entries.AddRange(bank.Select(e => new DreLedgerEntry(e.AccountId, e.Date, e.Sum, e.CostCenterId)));

        // MKT-00m2: despesas do canal (tarifas do repasse confirmado), lançamento só de resultado, pela data do repasse; estornadas não entram.
        var channel = await db.ChannelExpenses.AsNoTracking().Where(e => e.ReversedAt == null && e.Date >= from && e.Date <= to)
            .GroupBy(e => new { e.AccountId, e.Date, e.CostCenterId }).Select(g => new { g.Key.AccountId, g.Key.Date, g.Key.CostCenterId, Sum = g.Sum(e => e.Amount) }).ToListAsync(ct);
        entries.AddRange(channel.Select(e => new DreLedgerEntry(e.AccountId, e.Date, -e.Sum, e.CostCenterId)));

        // Baixas (CA 8): juros, multa e descontos, no mês da baixa; estornadas não entram. O centro é o do título baixado (FIN-11).
        var accounts = await parameters.SettlementAccountsAsync(ct);
        var received = await db.ReceivableSettlements.AsNoTracking()
            .Where(s => s.ReversedAt == null && s.Date >= from && s.Date <= to && (s.Interest != 0 || s.Fine != 0 || s.Discount != 0))
            .Join(db.Receivables.AsNoTracking(), s => s.ReceivableId, r => r.Id, (s, r) => new { s.Date, r.CostCenterId, s.Interest, s.Fine, s.Discount })
            .GroupBy(s => new { s.Date, s.CostCenterId })
            .Select(g => new { g.Key.Date, g.Key.CostCenterId, Charges = g.Sum(s => s.Interest + s.Fine), Discount = g.Sum(s => s.Discount) }).ToListAsync(ct);
        foreach (var s in received)
        {
            entries.AddRange(DreRules.ReceivableSettlement(s.Charges, s.Discount, accounts).Select(x => new DreLedgerEntry(x.AccountId, s.Date, x.Value, s.CostCenterId)));
        }

        var paid = await db.PayableSettlements.AsNoTracking()
            .Where(s => s.ReversedAt == null && s.Date >= from && s.Date <= to && (s.Interest != 0 || s.Fine != 0 || s.Discount != 0))
            .Join(db.Payables.AsNoTracking(), s => s.PayableId, p => p.Id, (s, p) => new { s.Date, p.CostCenterId, s.Interest, s.Fine, s.Discount })
            .GroupBy(s => new { s.Date, s.CostCenterId })
            .Select(g => new { g.Key.Date, g.Key.CostCenterId, Charges = g.Sum(s => s.Interest + s.Fine), Discount = g.Sum(s => s.Discount) }).ToListAsync(ct);
        foreach (var s in paid)
        {
            entries.AddRange(DreRules.PayableSettlement(s.Charges, s.Discount, accounts).Select(x => new DreLedgerEntry(x.AccountId, s.Date, x.Value, s.CostCenterId)));
        }

        // Fechamentos aceitos dos aplicativos parceiros (INT-09b CA 5): os lançamentos de resultado na competência do fechamento, na conta e no centro do mapa. O lote de
        // liquidação (INT-14a) só entra em conta Fora da DRE: o resultado vem só daqui, sem dupla contagem (plano §5.1).
        var closings = await db.PartnerClosingEntries.AsNoTracking()
            .Where(e => e.Kind == PartnerClosingEntryKind.Result && e.AccountId != null && e.Competence >= from && e.Competence <= to)
            .GroupBy(e => new { e.AccountId, e.Competence, e.CostCenterId })
            .Select(g => new { g.Key.AccountId, g.Key.Competence, g.Key.CostCenterId, Sum = g.Sum(e => e.Amount) }).ToListAsync(ct);
        entries.AddRange(closings.Select(e => new DreLedgerEntry(e.AccountId!.Value, e.Competence, e.Sum, e.CostCenterId)));

        return (entries, routed);
    }

    /// <summary>
    /// Adiantamentos de clientes dos aplicativos parceiros (INT-09b CA 1b): o saldo de abertura anterior à integração, as recargas dos lotes (<c>adiantamento_cliente</c>,
    /// só as linhas vigentes) e o consumo dos fechamentos aceitos (negativo). O consumo baixa o passivo; a receita dele já está nas linhas do fechamento.
    /// O saldo de abertura não tem centro próprio: usa o do consumo do mesmo contrato (o mais antigo) ou, antes de qualquer consumo, o da recarga mais recente do
    /// contrato (a mesma regra do consumo no aceite). Assim o filtro por centro de custo não deixa a linha negativa (revisão B4); sem consumo nem recarga, fica sem centro.
    /// </summary>
    internal async Task<PartnerAdvanceLedger> PartnerAdvancesAsync(DateOnly to, CancellationToken ct)
    {
        var topups = await (from l in db.SettlementBatchLines.AsNoTracking()
                            join b in db.SettlementBatches.AsNoTracking() on l.BatchId equals b.Id
                            where l.SupersededAt == null && l.Type == SettlementBatchRules.CustomerAdvance && b.Date <= to
                            group l by new { b.Date, l.CostCenterId } into g
                            select new { g.Key.Date, g.Key.CostCenterId, Sum = g.Sum(x => x.Amount) }).ToListAsync(ct);
        var openings = await db.PartnerAdvanceOpenings.AsNoTracking().Where(o => o.AsOf <= to).Select(o => new { o.AsOf, o.Amount, o.ContractId }).ToListAsync(ct);
        var centers = new Dictionary<Guid, Guid?>();
        if (openings.Count > 0)
        {
            var ids = openings.Select(o => o.ContractId).Distinct().ToList();
            var fromConsumption = await db.PartnerClosingEntries.AsNoTracking()
                .Where(e => e.Kind == PartnerClosingEntryKind.AdvanceConsumption && ids.Contains(e.ContractId))
                .OrderBy(e => e.Competence).ThenBy(e => e.CreatedAt).Select(e => new { e.ContractId, e.CostCenterId }).ToListAsync(ct);
            var fromTopups = await (from l in db.SettlementBatchLines.AsNoTracking()
                                    join b in db.SettlementBatches.AsNoTracking() on l.BatchId equals b.Id
                                    where l.SupersededAt == null && l.Type == SettlementBatchRules.CustomerAdvance && l.ContractId != null && ids.Contains(l.ContractId.Value)
                                    orderby b.Date descending, l.CreatedAt descending
                                    select new { ContractId = l.ContractId!.Value, l.CostCenterId }).ToListAsync(ct);
            foreach (var c in fromConsumption.Concat(fromTopups))
            {
                centers.TryAdd(c.ContractId, c.CostCenterId);
            }
        }

        var consumed = await db.PartnerClosingEntries.AsNoTracking().Where(e => e.Kind == PartnerClosingEntryKind.AdvanceConsumption && e.Competence <= to)
            .GroupBy(e => new { e.Competence, e.CostCenterId }).Select(g => new { g.Key.Competence, g.Key.CostCenterId, Sum = g.Sum(e => e.Amount) }).ToListAsync(ct);
        return new PartnerAdvanceLedger(
            [.. topups.Select(t => (t.Date, t.Sum, t.CostCenterId)), .. openings.Select(o => (o.AsOf, o.Amount, centers.GetValueOrDefault(o.ContractId))), .. consumed.Select(c => (c.Competence, c.Sum, c.CostCenterId))]);
    }

    private static string Month(DateOnly month) => month.ToString("MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Movimentos dos adiantamentos dos aplicativos parceiros (data, valor com sinal e centro de custo): o saldo no fim de cada mês do DRE (INT-09b CA 1b).</summary>
internal sealed record PartnerAdvanceLedger(IReadOnlyList<(DateOnly Date, decimal Amount, Guid? CostCenterId)> Movements)
{
    /// <summary>Saldo no fim do mês; <paramref name="costCenter"/> nulo = todos os centros (FIN-11).</summary>
    public decimal Balance(DateOnly month, Func<Guid?, bool>? costCenter)
    {
        var end = DreBuilder.MonthOf(month).AddMonths(1).AddDays(-1);
        return Movements.Where(m => m.Date <= end && (costCenter is null || costCenter(m.CostCenterId))).Sum(m => m.Amount);
    }
}
