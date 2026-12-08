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
}
