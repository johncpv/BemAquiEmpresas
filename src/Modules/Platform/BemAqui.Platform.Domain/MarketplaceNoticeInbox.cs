using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>Situação de um aviso na caixa de entrada do catálogo (MKT-00c2). Gravada como texto.</summary>
public enum MarketplaceNoticeStatus
{
    /// <summary>Esperando o job de entrega (também quando o banco da empresa estava fora: nunca se perde por indisponibilidade nossa).</summary>
    Pending,

    /// <summary>Entregue ao banco da empresa dona (linha em <c>shared.webhook_events</c> e mensagem do outbox).</summary>
    Delivered,

    /// <summary>Descartado pelo job: não é de ninguém (vendedor desconhecido ou inativo, empresa suspensa, canal sem conector).</summary>
    Discarded,
}

/// <summary>
/// Caixa de entrada dos avisos dos canais de venda (<c>catalog.marketplace_notice_inbox</c>, MKT-00c2, modelo §5.1): de cada aviso, <b>só os quatro campos
/// lidos</b> (canal, vendedor, tópico neutro e id do recurso), o instante de chegada, a situação e as tentativas. <b>Não existe coluna para o corpo</b>
/// (S-2): nada do que o canal mandou além disso é guardado, em lugar algum. Sem dado pessoal e sem dado de negócio. Único parcial
/// <c>(channel, seller_id, topic, resource_id) WHERE status = 'Pending'</c>: o mesmo aviso reentregue antes da entrega vira uma linha só.
/// </summary>
public sealed class MarketplaceNoticeInboxEntry : Entity
{
    public const string PendingIndex = "ux_marketplace_notice_inbox_pending";

    public const int ChannelMax = 32;
    public const int SellerIdMax = 40;
    public const int TopicMax = 32;
    public const int ResourceIdMax = 64;
    public const int ReasonMax = 40;
    public const int MissedKeyMax = 40;

    /// <summary>Único parcial <c>(channel, missed_key) WHERE missed_key IS NOT NULL</c>: o mesmo aviso perdido, visto em duas conferências, vira uma linha só (MKT-01b2).</summary>
    public const string MissedIndex = "ux_marketplace_notice_inbox_missed";

    /// <summary>Procura do mesmo recurso em qualquer situação (MKT-01b2): o aviso perdido que a rota já trouxe depois de enviado não entra de novo.</summary>
    public const string ResourceIndex = "ix_marketplace_notice_inbox_resource";

    public required string Channel { get; init; }

    public required string SellerId { get; init; }

    /// <summary>Tópico neutro (<c>order</c>, <c>listing</c>...), já traduzido pelo conector.</summary>
    public required string Topic { get; init; }

    /// <summary>Id do recurso no canal, conferido contra o formato declarado por tópico. Nunca é usado como endereço.</summary>
    public required string ResourceId { get; init; }

    public DateTimeOffset ReceivedAt { get; init; }

    public MarketplaceNoticeStatus Status { get; set; } = MarketplaceNoticeStatus.Pending;

    /// <summary>Tentativas de entrega que falharam por indisponibilidade nossa (banco da empresa fora ou schema defasado).</summary>
    public int Attempts { get; set; }

    /// <summary>Próxima tentativa (espera crescente) e, durante a entrega, o fim da reserva do trabalhador que pegou a linha.</summary>
    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary>Quando foi entregue ou descartado (o expurgo conta a partir daqui).</summary>
    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>Código do motivo do descarte (lista fixa), sem vendedor nem corpo.</summary>
    public string? Reason { get; set; }

    /// <summary>
    /// Impressão digital do aviso recuperado pela conferência dos perdidos do aplicativo (MKT-01b2); nulo no aviso que chegou pela rota. Separa "recuperado" de
    /// "recebido" na entrega e junta o mesmo aviso visto em duas conferências.
    /// </summary>
    public string? MissedKey { get; init; }
}
