using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>
/// Caixa de entrada dos avisos dos canais (MKT-00c2 CA 6 e 11): a rota grava só os quatro campos lidos, numa escrita só, e o índice único parcial das linhas
/// pendentes junta o mesmo aviso reentregue. Nada aqui lê o índice de vendedores nem abre banco de empresa (S-3).
/// </summary>
public sealed partial class MarketplaceDirectory
{
    /// <summary>MKT-00c3: recepção ligada na plataforma e o canal sem a lista de origens obrigatória. Nulo quando o catálogo não respondeu (sem informação).</summary>
    public async Task<bool?> NoticeReceptionOffAsync(string channel, CancellationToken cancellationToken = default)
    {
        try
        {
            return await sources.StateAsync(channel, cancellationToken) == NoticeReceptionStates.NoList;
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or TimeoutException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<bool> NoticeInboxFullAsync(int cap, CancellationToken cancellationToken = default)
    {
        var limit = Math.Max(1, cap);
        var counted = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM (SELECT 1 FROM catalog.marketplace_notice_inbox WHERE status = 'Pending' LIMIT {limit}) AS pending").FirstAsync(cancellationToken);
        return counted >= limit;
    }

    public async Task<bool> EnqueueNoticeAsync(string channel, string sellerId, string topic, string resourceId, DateTimeOffset receivedAt, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(channel);
        ArgumentException.ThrowIfNullOrEmpty(sellerId);
        ArgumentException.ThrowIfNullOrEmpty(topic);
        ArgumentException.ThrowIfNullOrEmpty(resourceId);
        if (channel.Length > MarketplaceNoticeInboxEntry.ChannelMax || sellerId.Length > MarketplaceNoticeInboxEntry.SellerIdMax
            || topic.Length > MarketplaceNoticeInboxEntry.TopicMax || resourceId.Length > MarketplaceNoticeInboxEntry.ResourceIdMax)
        {
            throw new ArgumentException("Campo do aviso acima do tamanho da caixa de entrada.");
        }

        var id = Guid.CreateVersion7();
        var rows = await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO catalog.marketplace_notice_inbox (id, channel, seller_id, topic, resource_id, received_at, status, attempts, next_attempt_at)
               VALUES ({id}, {channel}, {sellerId}, {topic}, {resourceId}, {receivedAt}, 'Pending', 0, {receivedAt})
               ON CONFLICT (channel, seller_id, topic, resource_id) WHERE status = 'Pending' DO NOTHING", cancellationToken);
        return rows == 1;
    }

    // ---- MKT-01b2: a conferência dos avisos perdidos, uma por aplicativo.

    public async Task<MissedNoticeRunClaim?> ClaimMissedNoticeRunAsync(string channel, TimeSpan interval, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(channel);
        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO catalog.marketplace_missed_notice_runs (id, channel, last_recovered, updated_at) VALUES ({id}, {channel}, 0, {now})
               ON CONFLICT (channel) DO NOTHING", cancellationToken);
        var dueBefore = now - interval;
        var until = now + lease;
        // Comparar e trocar numa escrita só: devida (nem conferência nem falha dentro do intervalo) e sem reserva válida.
        var claimed = await db.Database.ExecuteSqlAsync(
            $@"UPDATE catalog.marketplace_missed_notice_runs SET running_until = {until}, updated_at = {now}
               WHERE channel = {channel} AND (running_until IS NULL OR running_until <= {now})
                 AND (checked_at IS NULL OR checked_at <= {dueBefore}) AND (attempt_at IS NULL OR attempt_at <= {dueBefore})", cancellationToken);
        if (claimed != 1)
        {
            return null;
        }

        var cursor = await db.MarketplaceMissedNoticeRuns.AsNoTracking().Where(r => r.Channel == channel).Select(r => r.Cursor).FirstOrDefaultAsync(cancellationToken);
        return new MissedNoticeRunClaim(cursor);
    }

    public Task FinishMissedNoticeRunAsync(string channel, string? cursor, int recovered, DateTimeOffset startedAt, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var position = cursor is { Length: > 0 and <= MarketplaceMissedNoticeRun.CursorMax } ? cursor : null;
        return db.MarketplaceMissedNoticeRuns.Where(r => r.Channel == channel).ExecuteUpdateAsync(u => u
            .SetProperty(r => r.Cursor, position).SetProperty(r => r.CheckedAt, startedAt).SetProperty(r => r.LastRecovered, Math.Max(0, recovered))
            .SetProperty(r => r.LastError, (string?)null).SetProperty(r => r.RunningUntil, (DateTimeOffset?)null).SetProperty(r => r.UpdatedAt, now), cancellationToken);
    }

    public Task FailMissedNoticeRunAsync(string channel, string errorCode, bool resetCursor, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var code = string.IsNullOrEmpty(errorCode) ? "error" : errorCode.Length > MarketplaceMissedNoticeRun.ErrorMax ? errorCode[..MarketplaceMissedNoticeRun.ErrorMax] : errorCode;
        return db.MarketplaceMissedNoticeRuns.Where(r => r.Channel == channel).ExecuteUpdateAsync(u => u
            .SetProperty(r => r.AttemptAt, now).SetProperty(r => r.LastError, code).SetProperty(r => r.Cursor, r => resetCursor ? null : r.Cursor)
            .SetProperty(r => r.RunningUntil, (DateTimeOffset?)null).SetProperty(r => r.UpdatedAt, now), cancellationToken);
    }

    public async Task<MissedNoticeOutcome> EnqueueMissedNoticeAsync(
        string channel, string sellerId, string topic, string resourceId, string missedKey, DateTimeOffset since, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(channel);
        ArgumentException.ThrowIfNullOrEmpty(sellerId);
        ArgumentException.ThrowIfNullOrEmpty(topic);
        ArgumentException.ThrowIfNullOrEmpty(resourceId);
        ArgumentException.ThrowIfNullOrEmpty(missedKey);
        if (channel.Length > MarketplaceNoticeInboxEntry.ChannelMax || sellerId.Length > MarketplaceNoticeInboxEntry.SellerIdMax || topic.Length > MarketplaceNoticeInboxEntry.TopicMax
            || resourceId.Length > MarketplaceNoticeInboxEntry.ResourceIdMax || missedKey.Length > MarketplaceNoticeInboxEntry.MissedKeyMax)
        {
            throw new ArgumentException("Campo do aviso acima do tamanho da caixa de entrada.");
        }

        if (await db.MarketplaceNoticeInbox.AsNoTracking().AnyAsync(e => e.Channel == channel && e.MissedKey == missedKey, cancellationToken))
        {
            return MissedNoticeOutcome.Duplicate;
        }

        // A rota (ou outra conferência) já trouxe o mesmo recurso depois do envio: a reconsulta pedida então já leu o recurso como ficou depois deste aviso.
        if (await db.MarketplaceNoticeInbox.AsNoTracking().AnyAsync(e => e.Channel == channel && e.SellerId == sellerId && e.ResourceId == resourceId && e.Topic == topic
            && e.ReceivedAt >= since, cancellationToken))
        {
            return MissedNoticeOutcome.AlreadyReceived;
        }

        var id = Guid.CreateVersion7();
        // Sem alvo no ON CONFLICT: vale para a impressão digital repetida e para o mesmo recurso que já espera a entrega.
        var rows = await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO catalog.marketplace_notice_inbox (id, channel, seller_id, topic, resource_id, received_at, status, attempts, next_attempt_at, missed_key)
               VALUES ({id}, {channel}, {sellerId}, {topic}, {resourceId}, {now}, 'Pending', 0, {now}, {missedKey})
               ON CONFLICT DO NOTHING", cancellationToken);
        return rows == 1 ? MissedNoticeOutcome.Queued : MissedNoticeOutcome.Duplicate;
    }
}
