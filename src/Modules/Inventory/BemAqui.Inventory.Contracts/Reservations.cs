using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Inventory.Contracts;

/// <summary>Situação da reserva (<c>inventory.reservations.status</c>, EST-02): ativa, consumida pela baixa (EST-03) ou liberada.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReservationState>))]
public enum ReservationState
{
    Active,
    Consumed,
    Released,
}

/// <summary>
/// Reserva de material de uma OS num local (EST-02 CA 16), sem custo: a necessidade daquele local (<c>Requested</c>), o reservado
/// (<c>Reserved</c>, que mora em <c>stock_positions.quantity_reserved</c>), o já baixado (<c>Issued</c>, EST-03) e a falta
/// (<c>Requested − Reserved − Issued</c>). Quantidades na unidade de estoque.
/// </summary>
public sealed record StockReservationInfo(
    Guid Id, Guid ProductionOrderId, Guid ItemId, Guid LocationId, Guid? BomLineId, int BomRevision, decimal Requested, decimal Reserved, decimal Issued, decimal Shortage,
    ReservationState Status, bool IsBackfill);

/// <summary>
/// Falta aberta de material de uma OS (EST-02 CA 16): por OS e item, somada nos locais, com a linha da BOM e quando a BOM foi
/// liberada (a ordem de atendimento). A CMP-01 recompõe as solicitações de compra a partir desta lista, não do evento.
/// </summary>
public sealed record StockShortageInfo(Guid ProductionOrderId, Guid ProjectId, Guid ItemId, Guid? BomLineId, decimal ShortQty, DateTimeOffset? BomReleasedAt);

/// <summary>
/// Reservas e faltas para a Produção, a EST-03 e a CMP-01 (EST-02 CA 16, ADR 0023 §6), em lote e sem custo. O reservado é
/// reconciliado a partir da fonte (a BOM liberada vigente e a situação da OS), nunca pelo delta dos eventos.
/// </summary>
public interface IStockReservations
{
    /// <summary>Reservas da OS (ativas, consumidas e liberadas), por item e local.</summary>
    Task<IReadOnlyList<StockReservationInfo>> ForOrderAsync(Guid productionOrderId, CancellationToken cancellationToken = default);

    /// <summary>Faltas abertas das OS (falta &gt; 0), por OS e item, da BOM liberada há mais tempo para a mais nova.</summary>
    Task<IReadOnlyList<StockShortageInfo>> OpenShortagesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// OS cujas faltas foram completadas pelas entradas dadas (CMP-04 CA 7: "Ver OS que receberam material"), pelo número dos movimentos.
    /// Lido na transação do chamador, logo depois do <see cref="IStockMovements.PostAsync"/>.
    /// </summary>
    Task<IReadOnlyList<Guid>> OrdersCompletedByEntriesAsync(IReadOnlyCollection<string> movementNumbers, CancellationToken cancellationToken = default);

    /// <summary>
    /// Libera, de forma síncrona, todas as reservas ativas da OS (a conclusão da PRD-06a2, ADR 0023 §1): o reservado da posição desce
    /// e as faltas zeram, na transação do chamador. Exige transação aberta (<see cref="InvalidOperationException"/> sem ela), como o
    /// <see cref="IStockMovements.PostAsync"/>. Idempotente: a segunda chamada não muda nada. <paramref name="alsoLock"/>: itens que a transação vai
    /// movimentar depois (o produto acabado), travados junto com os da reserva, numa só ordem crescente de id (ADR 0023 §3, adendo de 16/12/2026).
    /// </summary>
    Task ReleaseForOrderAsync(Guid productionOrderId, IReadOnlyCollection<Guid>? alsoLock = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Estorno da conclusão da OS do conjunto (CFG-05b, ADR 0061 §6): para a entrada do conjunto sair do local, libera da reserva da OS de origem
    /// no item e local só o que falta no disponível livre, até <paramref name="quantity"/>. Devolve o que não deu para liberar (0: a entrada pode
    /// sair). A falta volta para a OS de origem. Na transação do chamador.
    /// </summary>
    Task<decimal> ReleaseForEntryReversalAsync(Guid originOrderId, Guid itemId, Guid locationId, decimal quantity, CancellationToken cancellationToken = default) =>
        Task.FromResult(0m);
}

/// <summary>Linha de material da OS como a aba Material mostra (EXP-03 CA 12): item, necessidade, reservado, baixado, falta e locais. Sem custo.</summary>
public sealed record OrderMaterialItemInfo(
    string ItemCode, string ItemName, string UnitCode, decimal Required, decimal Reserved, decimal Issued, decimal Shortage, IReadOnlyList<string> Locations);

/// <summary>Material da OS para a ficha em PDF (EXP-03 CA 12): se a BOM está liberada e as linhas da aba Material.</summary>
public sealed record OrderMaterialInfo(bool BomReleased, IReadOnlyList<OrderMaterialItemInfo> Lines);

/// <summary>
/// O material da OS da aba Material para outros módulos (EXP-03: a ficha da OS em PDF), pelo mesmo cálculo da tela; null se a OS não
/// existe ou não é de fabricação. Sem custo.
/// </summary>
public interface IOrderMaterial
{
    Task<OrderMaterialInfo?> ForOrderAsync(Guid productionOrderId, CancellationToken cancellationToken = default);
}

/// <summary>
/// A falta de um item numa OS mudou (EST-02 CA 4, 9 e 11): <c>ShortQty</c> é a falta atual (0 quando zerou). <b>Só aviso</b> para a
/// CMP-01, que recompõe a solicitação a partir de <see cref="IStockReservations.OpenShortagesAsync"/>, não deste valor. Sem custo.
/// </summary>
public sealed record StockShortageChanged(Guid ItemId, Guid ProductionOrderId, Guid ProjectId, Guid? BomLineId, decimal ShortQty) : IIntegrationEvent;

/// <summary>Quanto o documento quer reservado de um item (VND-02a): a soma das linhas do item, na unidade de estoque.</summary>
public sealed record SourceReservationLine(Guid ItemId, decimal Quantity);

/// <summary>
/// Pedido de reserva de um documento (VND-02a CA 9 a 11; ECM-02 depois): tipo e id do documento, o local, as quantidades-alvo por item e a validade.
/// Item fora da lista tem alvo zero (a reserva dele é liberada).
/// </summary>
public sealed record SourceReservationRequest(string SourceType, Guid SourceId, Guid LocationId, IReadOnlyList<SourceReservationLine> Lines, DateTimeOffset? ExpiresAt, string Origin);

/// <summary>Item sem disponível para subir até o alvo: o que faltaria e o disponível do local (físico − reservado por outros).</summary>
public sealed record SourceReservationShortage(Guid ItemId, decimal Requested, decimal Available);

/// <summary>Resultado da reserva tudo ou nada: sem falta, tudo reservado; com falta, nada mudou.</summary>
public sealed record SourceReservationOutcome(IReadOnlyList<SourceReservationShortage> Shortages)
{
    public bool Reserved => Shortages.Count == 0;
}

/// <summary>
/// Reserva do disponível de um item (MKT-00i2 CA 3): o alvo pedido e o que ficou reservado no local depois da chamada. <see cref="Missing"/> é a falta
/// (pedido − reservado), nunca negativa.
/// </summary>
public sealed record SourceReservationGap(Guid ItemId, decimal Requested, decimal Reserved)
{
    public decimal Missing => Math.Max(0m, Requested - Reserved);
}

/// <summary>Reserva de um documento num item e local: reservado, já baixado pela venda, situação e validade.</summary>
public sealed record SourceReservationInfo(Guid ItemId, Guid LocationId, decimal Quantity, decimal Issued, ReservationState Status, DateTimeOffset? ExpiresAt);

/// <summary>
/// Reserva genérica de documento (VND-02a, ADR 0023): o pedido de venda segura o estoque sem OS. Tudo na transação de quem chama (exige transação
/// aberta, como o motor), com a trava por item em ordem crescente de <c>item_id</c>: dois documentos disputando a última unidade ficam em fila e só um
/// reserva. Idempotente: pedir o mesmo alvo de novo não muda nada. A baixa da venda consome a reserva pelo
/// <see cref="StockPosting.ReservationSourceType"/>/<see cref="StockPosting.ReservationSourceId"/>.
/// </summary>
public interface ISalesReservations
{
    /// <summary>Leva as reservas do documento até o alvo de cada item (sobe tudo ou nada; desce liberando).</summary>
    Task<SourceReservationOutcome> ReserveAsync(SourceReservationRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00i2 CA 3 (reserva do disponível): leva as reservas do documento até o alvo de cada item, mas, sem saldo, reserva o que houver (o mínimo entre o
    /// alvo e o disponível) e devolve a falta de cada item em vez de recusar. Mesmas travas por item em ordem crescente e mesma transação de
    /// <see cref="ReserveAsync"/>; idempotente pelo documento (o mesmo alvo de novo não reserva em dobro); recusa item de kit como ele. Só o pedido pago fora
    /// chama (o <see cref="ReserveAsync"/> continua tudo ou nada para todos os outros).
    /// </summary>
    Task<IReadOnlyList<SourceReservationGap>> ReserveAvailableAsync(SourceReservationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Libera tudo o que o documento ainda tem reservado (cancelamento, expiração). Idempotente.</summary>
    Task ReleaseAsync(string sourceType, Guid sourceId, string origin, CancellationToken cancellationToken = default);

    /// <summary>Troca a validade das reservas ativas do documento (nula = sem prazo, pedido pago).</summary>
    Task SetExpiryAsync(string sourceType, Guid sourceId, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default);

    /// <summary>As reservas do documento (ativas, consumidas e liberadas), por item e local.</summary>
    Task<IReadOnlyList<SourceReservationInfo>> ForSourceAsync(string sourceType, Guid sourceId, CancellationToken cancellationToken = default);
}
