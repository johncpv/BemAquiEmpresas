namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Prazo de guarda do dado do comprador (MKT-00o CA 6 e 7, fluxos §14, D-11): <b>um por empresa</b>, em dias (30 a 365, padrão 90), contado da data do fato
/// (cancelamento, entrega ou devolução lidos do canal). Pedido com ocorrência aberta (cancelado no canal depois do pedido de venda, estorno ou tarifa mudada
/// depois da baixa, nota bloqueada pelo produto genérico) <b>espera</b>: o prazo conta a partir de quando ela fecha. Pedido com nota guarda nome, documento e
/// endereço fiscal pela guarda fiscal; saem antes só o apelido, o id no canal e a entrega.
/// </summary>
public static class BuyerDataRetention
{
    public const int MinDays = 30;
    public const int MaxDays = 365;
    public const int DefaultDays = 90;

    public const string RangeMessage = "Informe de 30 a 365 dias.";

    /// <summary>ADR 0037, adendo S-7 item 4 (revisão M5): o pedido enviado e nunca lido como entregue conta como encerrado 90 dias depois do envio.</summary>
    public const int ShippedClosesAfterDays = 90;

    /// <summary>ADR 0037, adendo S-7 item 4 (revisão M5): o pedido parado (pago, separado, faturado ou aguardando pagamento) conta como encerrado 180 dias depois do último movimento.</summary>
    public const int StalledClosesAfterDays = 180;

    /// <summary>Situações finais no canal: a partir delas o prazo começa a contar.</summary>
    public static readonly IReadOnlySet<ChannelOrderStatus> Final = new HashSet<ChannelOrderStatus>
    {
        ChannelOrderStatus.Cancelled, ChannelOrderStatus.Delivered, ChannelOrderStatus.Returned,
    };

    /// <summary>Ocorrências que suspendem a eliminação enquanto abertas (a empresa precisa do dado para se defender ou para emitir a nota).</summary>
    public static readonly IReadOnlySet<string> HoldKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        ChannelOrderPendingKinds.CancelledInChannel, ChannelOrderPendingKinds.CancelledAfterSettlement, ChannelOrderPendingKinds.FeesChangedAfterSettlement,
        ChannelOrderPendingKinds.GenericLine,
        // MKT-00k1: as tarefas que substituem o "cancelado no canal" (confirmar a devolução, cancelar ou devolver a nota, cancelamento parcial).
        ChannelOrderPendingKinds.ConfirmCancellation, ChannelOrderPendingKinds.CancelOrReturnInvoice, ChannelOrderPendingKinds.PartialCancellation,
    };

    public static bool IsValidDays(int days) => days is >= MinDays and <= MaxDays;

    public static bool HasOpenOccurrence(ChannelOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.Pendings.Any(p => p.ResolvedAt is null && HoldKinds.Contains(p.Kind));
    }

    /// <summary>
    /// Pedido com nota: o dado fiscal segue a guarda fiscal (CA 7). Quem decide, na hora da eliminação, é o Fiscal (revisão M3: nota autorizada e não cancelada do
    /// pedido de venda ou da venda); este atalho só vale para quem já tem a nota ligada ao imposto.
    /// </summary>
    public static bool KeepsFiscal(ChannelOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.TaxInvoiceId is not null;
    }

    /// <summary>
    /// O fato que conta o prazo: a última leitura do canal (a que viu a situação final) ou o fechamento da última ocorrência, o que vier depois. Nulo quando o
    /// prazo ainda não conta (pedido em andamento, ocorrência aberta ou já eliminado).
    /// </summary>
    public static DateTimeOffset? FactAt(ChannelOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.BuyerDataPurgedAt is not null || HasOpenOccurrence(order))
        {
            return null;
        }

        // A última leitura que mudou o pedido (a reconsulta igual não grava) é o último movimento; no pedido final, é a leitura da situação final.
        var movedAt = order.LastFetchedAt;
        var closedAt = Final.Contains(order.Status) ? movedAt
            : order.Status == ChannelOrderStatus.Shipped ? movedAt.AddDays(ShippedClosesAfterDays)
            : movedAt.AddDays(StalledClosesAfterDays);
        var resolved = order.Pendings.Where(p => HoldKinds.Contains(p.Kind) && p.ResolvedAt is not null).Select(p => p.ResolvedAt!.Value).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        return resolved > closedAt ? resolved : closedAt;
    }

    /// <summary>Dia da eliminação: o dia do fato (já no fuso da empresa) mais o prazo.</summary>
    public static DateOnly PurgeAfter(DateOnly factDay, int days) => factDay.AddDays(IsValidDays(days) ? days : DefaultDays);

    /// <summary>
    /// Revisão M7: com o pedido do titular (<see cref="ChannelOrder.BuyerDataPurgeRequestedAt"/>), o dado sai no dia do fato, sem o prazo da empresa; sem ele,
    /// o dia do fato mais o prazo.
    /// </summary>
    public static DateOnly PurgeDay(ChannelOrder order, DateOnly factDay, int days)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.BuyerDataPurgeRequestedAt is not null ? factDay : PurgeAfter(factDay, days);
    }
}
