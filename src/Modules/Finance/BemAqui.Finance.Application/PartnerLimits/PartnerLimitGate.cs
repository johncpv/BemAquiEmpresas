using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerLimits;

/// <summary>Teto efetivo do aplicativo agora: os valores, se vale hoje e se acabou de nascer (para avisar os Proprietários depois do commit).</summary>
public sealed record PartnerLimitState(PartnerLimitValues Values, bool Active, bool Born, DateOnly? StartsOn);

/// <summary>Resultado da reserva: <c>Reason</c> nulo = passou (consumo reservado na transação); senão o motivo do aguardando.</summary>
public sealed record PartnerLimitReservation(string? Reason, int Count, decimal Amount, bool BecameNear);

/// <summary>
/// O teto de baixas automáticas do aplicativo (INT-18): o teto efetivo (falha fechada: sem configuração, ligado com os padrões, CA 6) e a reserva do consumo do dia
/// de São Paulo por contador transacional (CA 12, 13 e 15). Tudo roda na transação de quem chama (a do título): se a gravação falhar, a reserva volta.
/// </summary>
public sealed class PartnerLimitGate(IFinanceDb db, TenantContextHolder tenant, TimeProvider clock)
{
    public const string UsageTable = "partner_limit_usage";
    public const string UsageIndex = "ux_partner_limit_usage_day";
    public const string PendingIndex = "ux_partner_pending_operations_open";

    /// <summary>Padrões do tenant (D8, parâmetros <c>finance.partner_limit_default_*</c>); empresa de teste com teto baixo (CA 31).</summary>
    public async Task<PartnerLimitValues> DefaultsAsync(CancellationToken ct)
    {
        if (tenant.Resolved?.IsSandbox == true)
        {
            return PartnerLimitRules.SandboxDefaults;
        }

        var count = await FinanceParametersService.ValueAsync(db, FinanceParametersService.PartnerLimitDefaultCount, ct);
        var daily = await FinanceParametersService.ValueAsync(db, FinanceParametersService.PartnerLimitDefaultDailyAmount, ct);
        var single = await FinanceParametersService.ValueAsync(db, FinanceParametersService.PartnerLimitDefaultSingleAmount, ct);
        return new PartnerLimitValues(true, (int)Math.Max(1m, Math.Floor(count)), daily, single);
    }

    /// <summary>
    /// O teto do aplicativo para esta operação (CA 6 e 31). Sem a linha de configuração, ela nasce agora, ligada com os padrões. Com a linha sem valores (aplicativo
    /// já conectado antes da INT-18), os valores nascem no primeiro uso depois do aviso de 15 dias: o maior entre o padrão e 2 × p95 do histórico. A gravação é
    /// condicional (só quem acha vazio grava), na transação de quem chama.
    /// </summary>
    public async Task<PartnerLimitState> StateAsync(string clientId, CancellationToken ct)
    {
        var today = BusinessTime.Today(clock);
        var settings = await db.PartnerAccountSettings.AsNoTracking().Where(s => s.ClientId == clientId)
            .Select(s => new { s.LimitEnabled, s.LimitDailyCount, s.LimitDailyAmount, s.LimitSingleAmount, s.LimitStartsOn }).FirstOrDefaultAsync(ct);
        var defaults = await DefaultsAsync(ct);
        var born = false;
        if (settings is null)
        {
            born = await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO finance.partner_account_settings (id, client_id, limit_enabled, limit_daily_count, limit_daily_amount, limit_single_amount, updated_at) VALUES ({Guid.CreateVersion7()}, {clientId}, TRUE, {defaults.DailyCount}, {defaults.DailyAmount}, {defaults.SingleAmount}, {clock.GetUtcNow()}) ON CONFLICT (client_id) DO NOTHING",
                ct) == 1;
            settings = await db.PartnerAccountSettings.AsNoTracking().Where(s => s.ClientId == clientId)
                .Select(s => new { s.LimitEnabled, s.LimitDailyCount, s.LimitDailyAmount, s.LimitSingleAmount, s.LimitStartsOn }).FirstAsync(ct);
        }

        if (settings.LimitStartsOn is { } starts && starts > today)
        {
            // CA 31: aplicativo já conectado, ainda no aviso de 15 dias: vale o de antes (só o aviso do volume do dia).
            return new PartnerLimitState(defaults with { Enabled = false }, false, false, starts);
        }

        if (settings.LimitDailyCount is null || settings.LimitDailyAmount is null || settings.LimitSingleAmount is null)
        {
            var initial = PartnerLimitRules.Initial(defaults, settings.LimitStartsOn is null ? null : await SuggestionAsync(clientId, ct));
            born = await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE finance.partner_account_settings SET limit_daily_count = COALESCE(limit_daily_count, {initial.DailyCount}), limit_daily_amount = COALESCE(limit_daily_amount, {initial.DailyAmount}), limit_single_amount = COALESCE(limit_single_amount, {initial.SingleAmount}) WHERE client_id = {clientId} AND (limit_daily_count IS NULL OR limit_daily_amount IS NULL OR limit_single_amount IS NULL)",
                ct) == 1 || born;
            settings = await db.PartnerAccountSettings.AsNoTracking().Where(s => s.ClientId == clientId)
                .Select(s => new { s.LimitEnabled, s.LimitDailyCount, s.LimitDailyAmount, s.LimitSingleAmount, s.LimitStartsOn }).FirstAsync(ct);
        }

        var values = new PartnerLimitValues(settings.LimitEnabled, settings.LimitDailyCount!.Value, settings.LimitDailyAmount!.Value, settings.LimitSingleAmount!.Value);
        return new PartnerLimitState(values, values.Enabled, born, settings.LimitStartsOn);
    }

    /// <summary>
    /// Confere e reserva o consumo (CA 13 e 15): o valor da própria baixa primeiro; depois a linha do dia é atualizada só se a contagem e o valor continuam dentro do
    /// teto (<c>UPDATE … WHERE count + 1 &lt;= limite AND amount + valor &lt;= limite</c>). Corrida: o segundo <c>UPDATE</c> espera a trava da linha e reavalia o
    /// <c>WHERE</c> com o valor novo; nunca passa do teto. Na transação de quem chama.
    /// </summary>
    public async Task<PartnerLimitReservation> ReserveAsync(string clientId, PartnerLimitValues limits, decimal amount, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var day = BusinessTime.Today(clock);
        if (amount > limits.SingleAmount)
        {
            var used = await UsageAsync(clientId, day, ct);
            return new PartnerLimitReservation(PartnerOperationReasons.SingleAmount, used.Count, used.Amount, false);
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO finance.partner_limit_usage (id, client_id, day, count, amount, near) VALUES ({Guid.CreateVersion7()}, {clientId}, {day}, 0, 0, FALSE) ON CONFLICT (client_id, day) DO NOTHING",
            ct);
        var nearCount = PartnerLimitRules.NearShare * limits.DailyCount;
        var nearAmount = PartnerLimitRules.NearShare * limits.DailyAmount;
        var updated = await db.Database.SqlQuery<int>(
                $"UPDATE finance.partner_limit_usage SET count = count + 1, amount = amount + {amount}, near = near OR (count + 1 >= {nearCount} OR amount + {amount} >= {nearAmount}) WHERE client_id = {clientId} AND day = {day} AND count + 1 <= {limits.DailyCount} AND amount + {amount} <= {limits.DailyAmount} RETURNING count AS \"Value\"")
            .ToListAsync(ct);
        if (updated.Count == 1)
        {
            // A linha está travada por esta transação: a leitura vê o valor que acabou de gravar.
            var row = await db.PartnerLimitUsage.AsNoTracking().Where(u => u.ClientId == clientId && u.Day == day).Select(u => new { u.Count, u.Amount, u.Near }).FirstAsync(ct);
            var wasNear = PartnerLimitRules.IsNear(limits, row.Count - 1, row.Amount - amount);
            return new PartnerLimitReservation(null, row.Count, row.Amount, row.Near && !wasNear);
        }

        var current = await UsageAsync(clientId, day, ct);
        return new PartnerLimitReservation(PartnerLimitRules.Exceeds(limits, current.Count, current.Amount, amount) ?? PartnerOperationReasons.DailyAmount, current.Count,
            current.Amount, false);
    }

    /// <summary>Consumo do dia de São Paulo (sem trava): para a tela e a fila ("quanto falta do teto").</summary>
    public async Task<(int Count, decimal Amount)> UsageAsync(string clientId, DateOnly day, CancellationToken ct)
    {
        var row = await db.PartnerLimitUsage.AsNoTracking().Where(u => u.ClientId == clientId && u.Day == day).Select(u => new { u.Count, u.Amount }).FirstOrDefaultAsync(ct);
        return row is null ? (0, 0m) : (row.Count, row.Amount);
    }

    /// <summary>Dias do mês com uso acima de 80% do teto (CA 19).</summary>
    public Task<int> NearDaysAsync(string clientId, DateOnly today, CancellationToken ct)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        return db.PartnerLimitUsage.AsNoTracking().CountAsync(u => u.ClientId == clientId && u.Day >= first && u.Day <= today && u.Near, ct);
    }

    /// <summary>
    /// Estatística dos últimos 3 meses (CA 4 e 5): os recebimentos informados pelo aplicativo, por dia de São Paulo, de cada dia de uso (o dia sem baixa conta como
    /// zero), até ontem. Null com menos de 30 dias de uso.
    /// </summary>
    public async Task<PartnerLimitStats?> StatsAsync(string clientId, CancellationToken ct)
    {
        var today = BusinessTime.Today(clock);
        var firstUse = await db.PartnerReceivables.AsNoTracking().Where(p => p.ClientId == clientId).MinAsync(p => (DateTimeOffset?)p.CreatedAt, ct);
        if (firstUse is null)
        {
            return null;
        }

        var firstDay = DateOnly.FromDateTime(BusinessTime.ToBusiness(firstUse.Value).DateTime);
        var from = today.AddMonths(-PartnerLimitRules.StatsMonths);
        if (firstDay > from)
        {
            from = firstDay;
        }

        var to = today.AddDays(-1);
        if (today.DayNumber - firstDay.DayNumber < PartnerLimitRules.MinHistoryDays || to < from)
        {
            return null;
        }

        var since = BusinessTime.StartOfDayUtc(from);
        var until = BusinessTime.StartOfDayUtc(today);
        var settlements = await db.PartnerReceivables.AsNoTracking().Where(p => p.ClientId == clientId)
            .Join(db.ReceivableSettlements.AsNoTracking(), p => p.ReceivableId, s => s.ReceivableId, (p, s) => s)
            .Where(s => s.Source == SettlementSource.PartnerApp && s.CreatedAt >= since && s.CreatedAt < until)
            .Select(s => new { s.CreatedAt, s.Total }).ToListAsync(ct);
        var byDay = settlements.GroupBy(s => DateOnly.FromDateTime(BusinessTime.ToBusiness(s.CreatedAt).DateTime))
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Amount: g.Sum(s => s.Total)));
        var days = new List<(int Count, decimal Amount)>();
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            days.Add(byDay.TryGetValue(day, out var value) ? value : (0, 0m));
        }

        return PartnerLimitRules.Stats(days, settlements.Select(s => s.Total).ToList());
    }

    /// <summary>A sugestão (CA 4) ou null sem histórico suficiente.</summary>
    public async Task<PartnerLimitSuggestion?> SuggestionAsync(string clientId, CancellationToken ct) =>
        await StatsAsync(clientId, ct) is { } stats ? PartnerLimitRules.Suggest(stats) : null;

    /// <summary>Média diária de baixas por mês, dos últimos 3 meses (tendência do aviso dos 80%, CA 19), pelo contador do teto.</summary>
    public async Task<IReadOnlyList<(DateOnly Month, decimal AverageCount)>> MonthlyAveragesAsync(string clientId, DateOnly today, CancellationToken ct)
    {
        var from = new DateOnly(today.Year, today.Month, 1).AddMonths(-(PartnerLimitRules.StatsMonths - 1));
        var rows = await db.PartnerLimitUsage.AsNoTracking().Where(u => u.ClientId == clientId && u.Day >= from && u.Day <= today).Select(u => new { u.Day, u.Count })
            .ToListAsync(ct);
        return [.. rows.GroupBy(r => new DateOnly(r.Day.Year, r.Day.Month, 1)).OrderBy(g => g.Key)
            .Select(g => (g.Key, Math.Round((decimal)g.Sum(r => r.Count) / (g.Key.Year == today.Year && g.Key.Month == today.Month ? today.Day : DateTime.DaysInMonth(g.Key.Year, g.Key.Month)), 2)))];
    }
}
