using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Infrastructure.Catalog;

/// <summary>
/// Cotas e pausa do aplicativo no catálogo (MKT-00d1 CA 11 e 12). A reserva trava a linha da janela (<c>FOR UPDATE</c>) numa transação curta, então a soma dos
/// blocos de todas as empresas nunca passa do limite, mesmo com muitos trabalhadores ao mesmo tempo.
/// </summary>
internal sealed class CatalogMarketplaceDirectory(CatalogDbContext db) : IMarketplaceDirectory
{
    public async Task<int> ReserveQuotaAsync(string channel, int appLimit, int block, DateTimeOffset window, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (appLimit <= 0 || block <= 0 || await AppPausedUntilAsync(channel, now, cancellationToken) is not null)
        {
            return 0;
        }

        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO catalog.marketplace_app_quotas (id, channel, window_start, reserved) VALUES ({id}, {channel}, {window}, 0) ON CONFLICT (channel, window_start) DO NOTHING", cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var row = (await db.MarketplaceAppQuotas
            .FromSql($"SELECT * FROM catalog.marketplace_app_quotas WHERE channel = {channel} AND window_start = {window} FOR UPDATE")
            .ToListAsync(cancellationToken)).Single();
        var granted = Math.Clamp(appLimit - row.Reserved, 0, block);
        if (granted > 0)
        {
            row.Reserved += granted;
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return granted;
    }

    public async Task<DateTimeOffset?> AppPausedUntilAsync(string channel, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var control = MarketplaceAppQuota.ControlWindow;
        var until = await db.MarketplaceAppQuotas.AsNoTracking().Where(q => q.Channel == channel && q.WindowStart == control).Select(q => q.PausedUntil).FirstOrDefaultAsync(cancellationToken);
        return until is { } value && value > now ? value : null;
    }

    public async Task PauseAppAsync(string channel, DateTimeOffset until, string reason, DateTimeOffset window, CancellationToken cancellationToken = default)
    {
        var id = Guid.CreateVersion7();
        var control = MarketplaceAppQuota.ControlWindow;
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO catalog.marketplace_app_quotas (id, channel, window_start, reserved) VALUES ({id}, {channel}, {control}, 0) ON CONFLICT (channel, window_start) DO NOTHING", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"UPDATE catalog.marketplace_app_quotas SET paused_until = GREATEST(COALESCE(paused_until, {until}), {until}), pause_reason = {reason} WHERE channel = {channel} AND window_start = {control}", cancellationToken);
        // Cotas da janela zeradas: nada mais é reservado até o fim da pausa (a reserva confere a pausa antes).
        await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.marketplace_app_quotas WHERE channel = {channel} AND window_start >= {window}", cancellationToken);
    }

    public async Task<int> PurgeQuotasAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default)
    {
        var control = MarketplaceAppQuota.ControlWindow;
        return await db.Database.ExecuteSqlAsync($"DELETE FROM catalog.marketplace_app_quotas WHERE window_start < {olderThan} AND window_start <> {control}", cancellationToken);
    }
}
