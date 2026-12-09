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
    };

    public static bool IsValidDays(int days) => days is >= MinDays and <= MaxDays;

    public static bool HasOpenOccurrence(ChannelOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.Pendings.Any(p => p.ResolvedAt is null && HoldKinds.Contains(p.Kind));
    }

    /// <summary>Pedido com nota (do sistema ou XML importado): o dado fiscal segue a guarda fiscal (CA 7).</summary>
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
        if (order.BuyerDataPurgedAt is not null || !Final.Contains(order.Status) || HasOpenOccurrence(order))
        {
            return null;
        }

        var closed = order.Pendings.Where(p => HoldKinds.Contains(p.Kind) && p.ResolvedAt is not null).Select(p => p.ResolvedAt!.Value).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        return closed > order.LastFetchedAt ? closed : order.LastFetchedAt;
    }

    /// <summary>Dia da eliminação: o dia do fato (já no fuso da empresa) mais o prazo.</summary>
    public static DateOnly PurgeAfter(DateOnly factDay, int days) => factDay.AddDays(IsValidDays(days) ? days : DefaultDays);
}
