using System.Text.Json;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Notices;

/// <summary>O aviso já na empresa, como o destino o recebe (MKT-00c2): a conta, o canal, o tópico neutro e o id do recurso. Nada mais.</summary>
public sealed record ChannelNoticeDelivery(Guid AccountId, string Channel, string Topic, string ResourceId);

/// <summary>
/// Destino do aviso (MKT-00c2, ADR 0060 §5): recebe a conta, o tópico neutro e o id do recurso e decide a reconsulta. <b>Nunca grava dado de negócio a partir do
/// aviso</b>: no máximo enfileira um pedido na fila de chamadas, que relê o recurso com a credencial da conta dona. O que cada tópico dispara é da história do
/// canal (MKT-01b); até lá vale o <see cref="NoReconsultNoticeSink"/>.
/// </summary>
public interface IChannelNoticeSink
{
    /// <summary>O tipo de pedido da fila que relê o recurso do tópico (é a chave da memória de recurso negado); nulo quando o tópico ainda não tem reconsulta.</summary>
    string? ReconsultKind(string channel, string topic);

    Task<WebhookHandling> DeliverAsync(ChannelNoticeDelivery notice, CancellationToken cancellationToken);
}

/// <summary>Sem reconsulta configurada (MKT-00c2, até a MKT-01b): o aviso fica registrado como processado e nada mais acontece; a varredura cobre.</summary>
public sealed class NoReconsultNoticeSink : IChannelNoticeSink
{
    public string? ReconsultKind(string channel, string topic) => null;

    public Task<WebhookHandling> DeliverAsync(ChannelNoticeDelivery notice, CancellationToken cancellationToken) => Task.FromResult(WebhookHandling.Processed());
}

/// <summary>
/// Handler dos avisos dos canais (MKT-00c2 CA 1, 14 a 16), no módulo Canais de venda. Roda no <c>ProcessWebhookEventJob</c> da empresa, que já confere o módulo
/// do canal (dono do provedor). Aqui: o módulo base liberado, a conta <b>desta empresa</b> com o mesmo canal e o mesmo vendedor do aviso, a situação da conta
/// e a memória de recurso negado; só então entrega ao destino a conta, o tópico e o id do recurso. Não decifra token, não chama o canal e não grava nada
/// além da situação do próprio evento.
/// </summary>
public sealed class ChannelNoticeHandler(IMarketplacesDb db, ConnectorResolver connectors, IDeniedResourceMemory denied, IChannelNoticeSink sink) : IWebhookHandler
{
    public const string Illegible = "Aviso ilegível";
    public const string ModuleNotReleased = "Módulo não liberado";
    public const string AccountNotFound = "Conta do canal não encontrada nesta empresa";
    public const string AccountPaused = "Conta pausada: a varredura confere depois de retomar";
    public const string AccountExpired = "Acesso vencido: a varredura confere depois de reautorizar";
    public const string AccountDisconnected = "Conta desconectada";
    public const string DeniedRecently = "Recurso negado pelo canal há pouco";
    public const string ImportDisabled = "Importação desligada";

    public async Task<WebhookHandling> HandleAsync(WebhookEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Read(context.Payload) is not { } notice || !string.Equals(notice.Channel, context.Provider, StringComparison.Ordinal))
        {
            return WebhookHandling.Ignored(Illegible);
        }

        if (connectors.Resolve(context.Provider).IsFailure)
        {
            return WebhookHandling.Ignored(ModuleNotReleased);
        }

        // CA 14: a conta vem do índice do catálogo (escopo do evento), e o handler confere que ela é desta empresa, deste canal e deste vendedor.
        var account = await db.ChannelAccounts.AsNoTracking()
            .Where(a => a.Id == context.ScopeId && a.Channel == context.Provider && a.SellerId == notice.SellerId)
            .Select(a => new { a.Id, a.Status, a.ImportOrdersEnabled }).FirstOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return WebhookHandling.Ignored(AccountNotFound);
        }

        switch (account.Status)
        {
            case ChannelAccountStatus.Paused:
                return WebhookHandling.Ignored(AccountPaused);
            case ChannelAccountStatus.AccessExpired:
                return WebhookHandling.Ignored(AccountExpired);
            case ChannelAccountStatus.Disconnected:
                return WebhookHandling.Ignored(AccountDisconnected);
        }

        // MKT-00j1 CA 3: com "Importar pedidos" desligada, aviso de pedido não relê nem grava nada.
        if (notice.Topic == ChannelNoticeTopics.Order && !account.ImportOrdersEnabled)
        {
            return WebhookHandling.Ignored(ImportDisabled);
        }

        if (sink.ReconsultKind(context.Provider, notice.Topic) is { } kind && await denied.IsDeniedAsync(account.Id, kind, notice.ResourceId, cancellationToken))
        {
            return WebhookHandling.Ignored(DeniedRecently);
        }

        return await sink.DeliverAsync(new ChannelNoticeDelivery(account.Id, context.Provider, notice.Topic, notice.ResourceId), cancellationToken);
    }

    /// <summary>O conteúdo do evento é o que o job de entrega gravou: os quatro campos. Mesmo assim é conferido de novo (nada é verdade só por estar gravado).</summary>
    public static NoticeContent? Read(ReadOnlyMemory<byte> payload)
    {
        try
        {
            var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(payload.Span);
            if (fields is null || !fields.TryGetValue("channel", out var channel) || !fields.TryGetValue("sellerId", out var seller)
                || !fields.TryGetValue("topic", out var topic) || !fields.TryGetValue("resourceId", out var resource))
            {
                return null;
            }

            return ChannelValues.IsChannelCode(channel) && ChannelValues.IsExternalId(seller) && ChannelNoticeTopics.IsTopic(topic) && ChannelNoticeValues.IsResourceId(resource)
                ? new NoticeContent(channel, seller, topic, resource)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Os quatro campos do aviso gravado na empresa.</summary>
public sealed record NoticeContent(string Channel, string SellerId, string Topic, string ResourceId);
