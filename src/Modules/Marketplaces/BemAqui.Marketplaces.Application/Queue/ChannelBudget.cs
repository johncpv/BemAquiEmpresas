using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Queue;

/// <summary>Leitura do orçamento da conta na janela: o que já foi gasto e até quando a conta está pausada.</summary>
public sealed record ThrottleSnapshot(int CallsUsed, int NoticeCallsUsed, DateTimeOffset? PausedUntil);

/// <summary>
/// Orçamento da conta (<c>channel_throttle</c>, CA 10, 12 e 14). O gasto é um <c>UPDATE</c> atômico condicionado ao limite: dois trabalhadores da mesma conta nunca
/// passam dele. A janela vira sozinha (a primeira escrita da janela nova zera a contagem). O limite vem do <c>Limits</c> do conector, nunca daqui.
/// </summary>
public sealed class ChannelBudget(IMarketplacesDb db)
{
    public async Task EnsureAsync(Guid accountId, DateTimeOffset window, CancellationToken cancellationToken = default)
    {
        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO marketplaces.channel_throttle (id, account_id, window_start, calls_used, notice_calls_used) VALUES ({id}, {accountId}, {window}, 0, 0) ON CONFLICT (account_id) DO NOTHING",
            cancellationToken);
    }

    public async Task<ThrottleSnapshot> ReadAsync(Guid accountId, DateTimeOffset window, CancellationToken cancellationToken = default)
    {
        await EnsureAsync(accountId, window, cancellationToken);
        var row = await db.ChannelThrottles.AsNoTracking().FirstAsync(t => t.AccountId == accountId, cancellationToken);
        return row.WindowStart < window ? new ThrottleSnapshot(0, 0, row.PausedUntil) : new ThrottleSnapshot(row.CallsUsed, row.NoticeCallsUsed, row.PausedUntil);
    }

    /// <summary>
    /// Gasta <paramref name="cost"/> chamadas da janela de uma vez (a execução que faz mais de uma chamada desconta todas, M4 da MKT-01c). Falso: não cabe no limite
    /// da conta (ou na fatia de aviso), nada foi gasto.
    /// </summary>
    public async Task<bool> TryConsumeAsync(Guid accountId, DateTimeOffset window, int limit, int noticeAllowance, bool isNotice, int cost = 1, CancellationToken cancellationToken = default)
    {
        cost = Math.Max(1, cost);
        await EnsureAsync(accountId, window, cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET window_start = {window}, calls_used = 0, notice_calls_used = 0 WHERE account_id = {accountId} AND window_start < {window}", cancellationToken);
        var notice = isNotice ? cost : 0;
        var rows = await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET calls_used = calls_used + {cost}, notice_calls_used = notice_calls_used + {notice} WHERE account_id = {accountId} AND window_start = {window} AND calls_used + {cost} <= {limit} AND ({notice} = 0 OR notice_calls_used + {notice} <= {noticeAllowance})",
            cancellationToken);
        return rows == 1;
    }

    /// <summary>
    /// Cobra chamadas já feitas além do custo declarado (MKT-01e, revisão M4): soma na janela sem conferir o limite (elas aconteceram); a próxima execução da conta
    /// espera a janela se passou dele.
    /// </summary>
    public async Task ChargeAsync(Guid accountId, DateTimeOffset window, int calls, bool isNotice, CancellationToken cancellationToken = default)
    {
        if (calls <= 0)
        {
            return;
        }

        var notice = isNotice ? calls : 0;
        await EnsureAsync(accountId, window, cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET calls_used = calls_used + {calls}, notice_calls_used = notice_calls_used + {notice} WHERE account_id = {accountId} AND window_start = {window}",
            cancellationToken);
    }

    /// <summary>
    /// Devolve chamadas gastas na janela e não feitas (revisão M3 da MKT-00g2): nunca abaixo de zero e só na mesma janela (virou a janela, não há o que devolver).
    /// </summary>
    public async Task RefundAsync(Guid accountId, DateTimeOffset window, int calls, bool isNotice, CancellationToken cancellationToken = default)
    {
        if (calls <= 0)
        {
            return;
        }

        var notice = isNotice ? calls : 0;
        await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET calls_used = GREATEST(calls_used - {calls}, 0), notice_calls_used = GREATEST(notice_calls_used - {notice}, 0) WHERE account_id = {accountId} AND window_start = {window}",
            cancellationToken);
    }

    /// <summary>
    /// Reserva uma queda de preço no lote da conta (MKT-00h2 CA 2): um <c>UPDATE</c> atômico condicionado ao limite, então trabalhadores ao mesmo tempo nunca passam
    /// dele. Revisão B1: a contagem é deslizante, por duas janelas alinhadas de <paramref name="span"/> ponderadas (a anterior pesa o que falta dela dentro da
    /// janela móvel), então a virada da janela não deixa passar o dobro do lote. Devolve o início da janela usada (para <see cref="ReleasePriceDropAsync"/>) ou
    /// nulo: o lote está cheio, a queda fica retida.
    /// </summary>
    public Task<DateTimeOffset?> TryReservePriceDropAsync(Guid accountId, DateTimeOffset now, TimeSpan span, int limit, CancellationToken cancellationToken = default) =>
        AddPriceDropsAsync(accountId, now, span, 1, limit, cancellationToken);

    /// <summary>A conferência consome do mesmo lote as quedas que manda (revisão B2), sem limite: o lote dela já foi conferido por quem aprova.</summary>
    public async Task ConsumePriceDropsAsync(Guid accountId, DateTimeOffset now, TimeSpan span, int count, CancellationToken cancellationToken = default)
    {
        if (count > 0)
        {
            await AddPriceDropsAsync(accountId, now, span, count, null, cancellationToken);
        }
    }

    private async Task<DateTimeOffset?> AddPriceDropsAsync(Guid accountId, DateTimeOffset now, TimeSpan span, int count, int? limit, CancellationToken cancellationToken)
    {
        // A linha nasce com a janela de chamadas no passado, para o orçamento virar a janela na primeira chamada (nunca prende a janela de chamadas).
        await EnsureAsync(accountId, DateTimeOffset.UnixEpoch, cancellationToken);
        var ticks = Math.Max(TimeSpan.TicksPerMinute, span.Ticks);
        var offset = (now.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) % ticks;
        var current = new DateTimeOffset(now.UtcTicks - offset, TimeSpan.Zero);
        var previous = current.AddTicks(-ticks);
        var weight = Math.Round(1m - (decimal)offset / ticks, 6);
        var force = limit is null;
        var cap = limit ?? 0;
        var rows = await db.Database.SqlQuery<DateTimeOffset>($"""
            UPDATE marketplaces.channel_throttle
            SET price_drops_prev_window = CASE WHEN price_drop_window_start = {current} THEN price_drops_prev_window
                                               WHEN price_drop_window_start = {previous} THEN price_drops_in_window ELSE 0 END,
                price_drops_in_window = CASE WHEN price_drop_window_start = {current} THEN price_drops_in_window + {count} ELSE {count} END,
                price_drop_window_start = {current}
            WHERE account_id = {accountId}
              AND ({force} OR (CASE WHEN price_drop_window_start = {current} THEN price_drops_prev_window * {weight} + price_drops_in_window
                                    WHEN price_drop_window_start = {previous} THEN price_drops_in_window * {weight} ELSE 0 END) + {count} <= {cap})
            RETURNING price_drop_window_start AS "Value"
            """).ToListAsync(cancellationToken);
        return rows.Count == 1 ? rows[0] : null;
    }

    /// <summary>Devolve a queda reservada e não enviada: nunca abaixo de zero e só na mesma janela (virou a janela, não há o que devolver).</summary>
    public async Task ReleasePriceDropAsync(Guid accountId, DateTimeOffset windowStart, CancellationToken cancellationToken = default) =>
        await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET price_drops_in_window = GREATEST(price_drops_in_window - 1, 0) WHERE account_id = {accountId} AND price_drop_window_start = {windowStart}",
            cancellationToken);

    /// <summary>Pausa só a conta (CA 12) até <paramref name="until"/>; nunca encurta uma pausa que já vai mais longe.</summary>
    public async Task PauseAsync(Guid accountId, DateTimeOffset window, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        await EnsureAsync(accountId, window, cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET paused_until = GREATEST(COALESCE(paused_until, {until}), {until}) WHERE account_id = {accountId}", cancellationToken);
    }

    /// <summary>Reserva o lugar do job da conta na fila de jobs (um por conta por vez). Falso: já há um job esperando ou rodando.</summary>
    public async Task<bool> TryReserveJobAsync(Guid accountId, DateTimeOffset window, DateTimeOffset now, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        await EnsureAsync(accountId, window, cancellationToken);
        var reserved = until.ToUniversalTime();
        return await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET queued_until = {reserved} WHERE account_id = {accountId} AND (queued_until IS NULL OR queued_until <= {now})", cancellationToken) == 1;
    }

    /// <summary>Solta a reserva <b>própria</b> (<paramref name="mine"/>): se a reserva já é outra (venceu e outro job reservou), nada é solto.</summary>
    public async Task ReleaseJobAsync(Guid accountId, DateTimeOffset mine, CancellationToken cancellationToken = default)
    {
        var held = mine.ToUniversalTime();
        await db.Database.ExecuteSqlAsync($"UPDATE marketplaces.channel_throttle SET queued_until = NULL WHERE account_id = {accountId} AND queued_until = {held}", cancellationToken);
    }

    /// <summary>
    /// Troca a reserva <b>própria</b> (<paramref name="mine"/>) por <paramref name="until"/>: usada ao começar (confirma que o job ainda é o dono) e ao voltar ao fim da vez
    /// (rodízio). Falso: a reserva já não é a deste job (outro reservou depois do vencimento); quem chamou não solta nem renova a de outro.
    /// </summary>
    public async Task<bool> ExtendJobAsync(Guid accountId, DateTimeOffset mine, DateTimeOffset until, CancellationToken cancellationToken = default)
    {
        var held = mine.ToUniversalTime();
        var next = until.ToUniversalTime();
        return await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET queued_until = {next} WHERE account_id = {accountId} AND queued_until = {held}", cancellationToken) == 1;
    }
}
