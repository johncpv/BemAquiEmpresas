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

    /// <summary>Gasta uma chamada da janela. Falso: o limite da conta (ou a fatia de aviso) já foi atingido, nada foi gasto.</summary>
    public async Task<bool> TryConsumeAsync(Guid accountId, DateTimeOffset window, int limit, int noticeAllowance, bool isNotice, CancellationToken cancellationToken = default)
    {
        await EnsureAsync(accountId, window, cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET window_start = {window}, calls_used = 0, notice_calls_used = 0 WHERE account_id = {accountId} AND window_start < {window}", cancellationToken);
        var notice = isNotice ? 1 : 0;
        var rows = await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET calls_used = calls_used + 1, notice_calls_used = notice_calls_used + {notice} WHERE account_id = {accountId} AND window_start = {window} AND calls_used < {limit} AND ({notice} = 0 OR notice_calls_used < {noticeAllowance})",
            cancellationToken);
        return rows == 1;
    }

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
        return await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.channel_throttle SET queued_until = {until} WHERE account_id = {accountId} AND (queued_until IS NULL OR queued_until <= {now})", cancellationToken) == 1;
    }

    public async Task ReleaseJobAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        await db.Database.ExecuteSqlAsync($"UPDATE marketplaces.channel_throttle SET queued_until = NULL WHERE account_id = {accountId}", cancellationToken);

    /// <summary>Renova a reserva do job que volta ao fim da vez (rodízio).</summary>
    public async Task ExtendJobAsync(Guid accountId, DateTimeOffset until, CancellationToken cancellationToken = default) =>
        await db.Database.ExecuteSqlAsync($"UPDATE marketplaces.channel_throttle SET queued_until = {until} WHERE account_id = {accountId}", cancellationToken);
}
