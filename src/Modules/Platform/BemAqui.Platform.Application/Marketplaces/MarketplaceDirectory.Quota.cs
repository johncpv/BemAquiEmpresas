using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>
/// Cotas e pausa do aplicativo no catálogo (MKT-00d1 CA 11 e 12). A reserva trava a linha da janela (<c>FOR UPDATE</c>) numa transação curta, então a soma dos
/// blocos de todas as empresas nunca passa do limite, mesmo com muitos trabalhadores ao mesmo tempo. A pausa por credencial recusada só vale com corroboração
/// de empresas distintas (I-2) e é escalonada.
/// </summary>
public sealed partial class MarketplaceDirectory
{
    public async Task<int> ReserveQuotaAsync(string channel, int appLimit, int block, DateTimeOffset window, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (appLimit <= 0 || block <= 0 || await AppPausedUntilAsync(channel, now, cancellationToken) is not null)
        {
            return 0;
        }

        // O upsert fica dentro da transação: a linha da janela e a trava existem juntas, e sem tracker (não há linha velha em memória para a soma).
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await UpsertWindowAsync(channel, window, 0, cancellationToken);
        var rows = await db.Database
            .SqlQuery<int>($"SELECT reserved AS \"Value\" FROM catalog.marketplace_app_quotas WHERE channel = {channel} AND window_start = {window} FOR UPDATE")
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            // A linha sumiu (expurgo concorrente): nada reservado, quem chamou tenta de novo na próxima volta.
            await transaction.RollbackAsync(cancellationToken);
            return 0;
        }

        var granted = Math.Clamp(appLimit - rows[0], 0, block);
        if (granted > 0)
        {
            await db.Database.ExecuteSqlAsync(
                $"UPDATE catalog.marketplace_app_quotas SET reserved = reserved + {granted} WHERE channel = {channel} AND window_start = {window}", cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return granted;
    }

    public async Task ReleaseQuotaAsync(string channel, int amount, DateTimeOffset window, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (amount <= 0 || await AppPausedUntilAsync(channel, now, cancellationToken) is not null)
        {
            return;
        }

        await db.Database.ExecuteSqlAsync(
            $"UPDATE catalog.marketplace_app_quotas SET reserved = GREATEST(reserved - {amount}, 0) WHERE channel = {channel} AND window_start = {window}", cancellationToken);
    }

    public async Task<DateTimeOffset?> AppPausedUntilAsync(string channel, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        // Pausa da plataforma (MKT-00b2): vale até "Retomar"; para a fila, é uma pausa que se renova a cada consulta (horizonte de uma hora).
        if (await db.MarketplaceApps.AsNoTracking().AnyAsync(a => a.Channel == channel && a.PausedAt != null, cancellationToken))
        {
            return now + TimeSpan.FromHours(1);
        }

        var control = MarketplaceAppQuota.ControlWindow;
        var until = await db.MarketplaceAppQuotas.AsNoTracking().Where(q => q.Channel == channel && q.WindowStart == control).Select(q => q.PausedUntil).FirstOrDefaultAsync(cancellationToken);
        return until is { } value && value > now ? value : null;
    }

    public async Task PauseAppAsync(string channel, DateTimeOffset until, string reason, DateTimeOffset window, int appLimit, CancellationToken cancellationToken = default)
    {
        await UpsertWindowAsync(channel, MarketplaceAppQuota.ControlWindow, 0, cancellationToken);
        var control = MarketplaceAppQuota.ControlWindow;
        await db.Database.ExecuteSqlAsync(
            $"UPDATE catalog.marketplace_app_quotas SET paused_until = GREATEST(COALESCE(paused_until, {until}), {until}), pause_reason = {reason} WHERE channel = {channel} AND window_start = {control}", cancellationToken);
        await SaturateAsync(channel, window, appLimit, cancellationToken);
    }

    public async Task<AppRefusalOutcome> RecordAppRefusalAsync(
        string channel, Guid tenantId, int appLimit, DateTimeOffset window, DateTimeOffset now, AppRefusalPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var from = now - policy.Window;
        var recent = now - TimeSpan.FromSeconds(60);
        var id = Guid.CreateVersion7();
        // Uma recusa por empresa por minuto basta para a contagem (e limita o que uma empresa que repete consegue gravar).
        await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO catalog.marketplace_app_refusals (id, channel, tenant_id, occurred_at)
               SELECT {id}, {channel}, {tenantId}, {now}
               WHERE NOT EXISTS (SELECT 1 FROM catalog.marketplace_app_refusals WHERE channel = {channel} AND tenant_id = {tenantId} AND occurred_at > {recent})", cancellationToken);
        await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.marketplace_app_refusals WHERE channel = {channel} AND occurred_at < {from}", cancellationToken);
        var distinct = (await db.Database
            .SqlQuery<int>($"SELECT COUNT(DISTINCT tenant_id)::int AS \"Value\" FROM catalog.marketplace_app_refusals WHERE channel = {channel} AND occurred_at >= {from}")
            .ToListAsync(cancellationToken)).FirstOrDefault();
        if (distinct < Math.Max(1, policy.MinTenants))
        {
            return new AppRefusalOutcome(false, null, distinct, 0);
        }

        var (until, level) = await EscalatePauseAsync(channel, "unauthorized", now, window, appLimit, policy.FirstPause, policy.MaxPause,
            $"DELETE FROM catalog.marketplace_app_refusals WHERE channel = {channel}", cancellationToken);
        return new AppRefusalOutcome(true, until, distinct, level);
    }

    /// <summary>
    /// Pausa temporária escalonada na linha de controle do canal (MKT-00d1), usada pela recusa do aplicativo e pelo disjuntor de contas (MKT-00b2): já pausado,
    /// não escala de novo dentro da mesma pausa; repetição dentro do teto sobe um degrau (a pausa dobra até o teto); passado o teto sem repetir, volta ao início.
    /// </summary>
    private async Task<(DateTimeOffset Until, int Level)> EscalatePauseAsync(
        string channel, string reason, DateTimeOffset now, DateTimeOffset window, int appLimit, TimeSpan firstPause, TimeSpan maxPause, FormattableString clear,
        CancellationToken cancellationToken)
    {
        var control = MarketplaceAppQuota.ControlWindow;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await UpsertWindowAsync(channel, control, 0, cancellationToken);
        var rows = await db.MarketplaceAppQuotas
            .FromSql($"SELECT * FROM catalog.marketplace_app_quotas WHERE channel = {channel} AND window_start = {control} FOR UPDATE")
            .AsNoTracking().ToListAsync(cancellationToken);
        var row = rows[0];
        if (row.PausedUntil is { } already && already > now)
        {
            await transaction.CommitAsync(cancellationToken);
            return (already, row.PauseLevel);
        }

        var level = row.PausedUntil is { } previous && previous > now - maxPause ? row.PauseLevel + 1 : 0;
        var length = TimeSpan.FromTicks((long)Math.Min(maxPause.Ticks, firstPause.Ticks * Math.Pow(2, Math.Min(level, 30))));
        var until = now + length;
        await db.Database.ExecuteSqlAsync(
            $"UPDATE catalog.marketplace_app_quotas SET paused_until = {until}, pause_reason = {reason}, pause_level = {level} WHERE channel = {channel} AND window_start = {control}", cancellationToken);
        await db.Database.ExecuteSqlAsync(clear, cancellationToken);
        await SaturateAsync(channel, window, appLimit, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return (until, level);
    }

    public async Task<int> PurgeQuotasAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default)
    {
        var control = MarketplaceAppQuota.ControlWindow;
        var removed = await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.marketplace_app_quotas WHERE window_start < {olderThan} AND window_start <> {control}", cancellationToken);
        removed += await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.marketplace_account_failures WHERE occurred_at < {olderThan}", cancellationToken);
        // Segredo anterior com o prazo da troca vencido (MKT-00b2 CA 12): apagado sozinho.
        var now = clock.GetUtcNow();
        await db.MarketplaceApps.Where(a => a.PreviousCredentialsCipher != null && a.PreviousCredentialsExpiresAt <= now)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.PreviousCredentialsCipher, (string?)null).SetProperty(a => a.PreviousCredentialsExpiresAt, (DateTimeOffset?)null), cancellationToken);
        return removed + await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.marketplace_app_refusals WHERE occurred_at < {olderThan}", cancellationToken);
    }

    /// <summary>Cota da janela no limite do aplicativo (nunca abaixo do que já estava): o fim da pausa na mesma janela não libera o limite inteiro de novo.</summary>
    private async Task SaturateAsync(string channel, DateTimeOffset window, int appLimit, CancellationToken cancellationToken)
    {
        if (appLimit > 0)
        {
            await UpsertWindowAsync(channel, window, appLimit, cancellationToken);
        }
    }

    private async Task UpsertWindowAsync(string channel, DateTimeOffset window, int reserved, CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO catalog.marketplace_app_quotas (id, channel, window_start, reserved, pause_level) VALUES ({id}, {channel}, {window}, {reserved}, 0)
               ON CONFLICT (channel, window_start) DO UPDATE SET reserved = GREATEST(catalog.marketplace_app_quotas.reserved, EXCLUDED.reserved)", cancellationToken);
    }
}
