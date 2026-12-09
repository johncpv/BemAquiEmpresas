using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Application.Notices;

/// <summary>
/// Destino de verdade do aviso (MKT-01b CA 6): o tópico neutro vira <b>um pedido de reconsulta na fila</b>, com a chave de junção pelo id do recurso e a origem
/// <c>Webhook</c>. Nada do corpo do aviso é gravado: o pedido só diz o que reler, e o executor relê o canal com o token da conta dona. Tópico que o ERP não usa
/// (pergunta, mensagem, pagamento, reclamação, tópico novo) fica "Ignorado" com <see cref="TopicNotUsed"/>; tópico cujo executor ainda não existe nesta versão
/// (pedido e envio, marco M3), com <see cref="NoReconsultYet"/>. O teto de pendentes nascidos de aviso, a junção e o orçamento são da fila (MKT-00d1).
/// </summary>
public sealed class QueueNoticeSink(ISyncQueue queue, SyncKindCatalog kinds) : IChannelNoticeSink
{
    public const string TopicNotUsed = "Tópico não usado";
    public const string NoReconsultYet = "Sem reconsulta para este tópico nesta versão";
    public const string QueueRefused = "Fila da conta cheia: a varredura confere depois";

    /// <summary>Tópico neutro → tipo de pedido que relê o recurso. Lista fechada: o que não está aqui não pede reconsulta.</summary>
    public static IReadOnlyDictionary<string, string> TopicKinds { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ChannelNoticeTopics.Listing] = ListingSyncKinds.Fetch,
        [ChannelNoticeTopics.Order] = NoticeSyncKinds.FetchOrder,
        [ChannelNoticeTopics.Shipment] = NoticeSyncKinds.FetchShipment,
    };

    public string? ReconsultKind(string channel, string topic) => TopicKinds.GetValueOrDefault(topic);

    public async Task<WebhookHandling> DeliverAsync(ChannelNoticeDelivery notice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (ReconsultKind(notice.Channel, notice.Topic) is not { } kind)
        {
            return WebhookHandling.Ignored(TopicNotUsed);
        }

        if (kinds.Executor(kind) is null)
        {
            return WebhookHandling.Ignored(NoReconsultYet);
        }

        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(notice.AccountId, kind, notice.ResourceId, SyncRequestOrigin.Webhook, Subject: kind), cancellationToken);
        if (queued.IsSuccess)
        {
            return WebhookHandling.Processed();
        }

        if (kind == NoticeSyncKinds.FetchOrder && queued.Error!.Code is not (Error.Codes.ModuleNotReleased or Error.Codes.NotFound or Error.Codes.Validation))
        {
            // MKT-00j1 revisão M6: fila cheia para o aviso de pedido; a varredura de pedidos da conta junta com a que já estiver na fila e confere tudo depois.
            await queue.EnqueueAsync(new SyncEnqueueRequest(notice.AccountId, OrderSyncKinds.Sweep, OrderSyncKinds.SweepKey, SyncRequestOrigin.System), cancellationToken);
        }

        return queued.Error!.Code switch
        {
            Error.Codes.ModuleNotReleased => WebhookHandling.Ignored(ChannelNoticeHandler.ModuleNotReleased),
            Error.Codes.NotFound => WebhookHandling.Ignored(ChannelNoticeHandler.AccountNotFound),
            Error.Codes.Validation => WebhookHandling.Ignored(ChannelNoticeHandler.Illegible),
            _ => WebhookHandling.Ignored(QueueRefused),
        };
    }
}
