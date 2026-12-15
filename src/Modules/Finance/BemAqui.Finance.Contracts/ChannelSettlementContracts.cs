using BemAqui.SharedKernel;

namespace BemAqui.Finance.Contracts;

/// <summary>O título contra o canal como a confirmação do repasse precisa (MKT-00m2): bruto, tarifa e líquido gravados, o já pago, o saldo e a versão.</summary>
public sealed record ChannelTitleState(Guid ReceivableId, Guid PartyId, decimal Gross, decimal ExpectedFee, decimal Net, decimal Paid, decimal Balance, bool Open, uint Version);

/// <summary>Uma linha do extrato ainda não conciliada, candidata ao repasse.</summary>
public sealed record ChannelLineState(Guid Id, DateOnly Date, decimal Amount);

/// <summary>
/// Um título na confirmação: <see cref="ExpectedFee"/> é a tarifa final que o título passa a ter (o líquido vira bruto − tarifa; a diferença aceita como tarifa entra
/// aqui) e <see cref="Cash"/> é o dinheiro da linha do extrato que baixa o título (zero = só a tarifa muda). <see cref="Version"/> é a lida na mesma confirmação.
/// </summary>
public sealed record ChannelSettlementItemInput(Guid ReceivableId, uint Version, decimal ExpectedFee, decimal Cash);

/// <summary>Uma despesa do canal: o tipo (código neutro do módulo), a conta do plano, o centro de custo e o valor (positivo).</summary>
public sealed record ChannelExpenseLine(string Kind, Guid AccountId, Guid? CostCenterId, decimal Amount);

/// <summary>As despesas de um repasse: a origem (id e número), a data do repasse, a conta "Onde o dinheiro cai" (só referência) e as linhas.</summary>
public sealed record ChannelExpensePost(Guid SourceId, string SourceNumber, DateOnly Date, Guid BankAccountId, IReadOnlyList<ChannelExpenseLine> Lines);

/// <summary>Uma despesa gravada (ou a que já existia com a mesma chave: <see cref="Existing"/>).</summary>
public sealed record ChannelExpenseRef(Guid Id, string Kind, decimal Amount, bool Existing);

/// <summary>
/// A confirmação de um repasse (MKT-00m2 CA 12): a origem, a conta e a linha do extrato, se a autoconfirmação da conciliação pode valer (repasse lido pelo sistema;
/// nunca o de arquivo enviado por pessoa, S-10), os títulos, os títulos já baixados à mão cujo recebimento entra na mesma linha, e as despesas.
/// </summary>
public sealed record ChannelSettlementRequest(
    Guid SourceId,
    string SourceNumber,
    Guid BankAccountId,
    Guid StatementLineId,
    bool AllowSelfConfirm,
    IReadOnlyList<ChannelSettlementItemInput> Items,
    IReadOnlyList<Guid> LinkReceiptsOf,
    IReadOnlyList<ChannelExpenseLine> Expenses);

public sealed record ChannelSettlementResult(Guid Id, Guid ReconciliationId, DateOnly Date, int Titles, decimal Cash, decimal Expenses, bool SelfConfirmed);

public sealed record ChannelUndoResult(Guid Id, int Settlements, int Expenses);

/// <summary>
/// Baixa dos títulos contra o canal por uma linha do extrato (MKT-00m2 CA 3 e 12). É o serviço da conciliação de vários títulos para um lançamento (o mesmo do depósito
/// da adquirente), com as mesmas conferências, aberto aos títulos do canal; títulos de cartão e de canal não se misturam. <b>Só numa requisição de pessoa</b>: nunca
/// em job nem em consumidor de evento (teste de arquitetura). Mão única: o Financeiro não conhece o módulo de canais, só a origem e os ids.
/// </summary>
public interface IChannelSettlements
{
    /// <summary>Os títulos contra o canal pelos ids (outra origem não volta).</summary>
    Task<IReadOnlyDictionary<Guid, ChannelTitleState>> TitlesAsync(IReadOnlyCollection<Guid> receivableIds, CancellationToken cancellationToken = default);

    /// <summary>Recebimentos à mão, ativos e não conciliados, dos títulos na conta: o que a linha do extrato pode ligar além das baixas novas.</summary>
    Task<IReadOnlyDictionary<Guid, decimal>> LinkableReceiptsAsync(Guid bankAccountId, IReadOnlyCollection<Guid> receivableIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// As linhas de entrada pendentes da conta entre as datas, com o valor exato (até 10), da mais perto de <paramref name="preferred"/> para a mais longe: as
    /// candidatas da confirmação. Com mais de uma, a pessoa escolhe (MKT-00m2, revisão M4).
    /// </summary>
    Task<IReadOnlyList<ChannelLineState>> PendingLinesAsync(Guid bankAccountId, DateOnly from, DateOnly to, decimal amount, DateOnly preferred, CancellationToken cancellationToken = default);

    /// <summary>A conciliação desta linha está em período fechado?</summary>
    Task<bool> IsClosedAsync(Guid bankAccountId, DateOnly date, CancellationToken cancellationToken = default);

    /// <summary>Baixa, ajusta as tarifas, concilia e lança as despesas, numa transação (a de quem chama, se houver).</summary>
    Task<Result<ChannelSettlementResult>> SettleAsync(ChannelSettlementRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Desfaz a confirmação ativa da origem: estorna as baixas e as despesas, volta as tarifas e desfaz a conciliação (nunca apaga). Período fechado: recusa. Recusa
    /// também quando uma confirmação posterior mexeu num dos mesmos títulos (desfazer em ordem inversa). <b>Só a "Desfazer a confirmação" do repasse chama</b>: o
    /// "Desfazer conciliação" comum recusa a conciliação de um repasse (<c>reconciliation_from_channel_payout</c>).
    /// </summary>
    Task<Result<ChannelUndoResult>> UndoAsync(Guid sourceId, string reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// Despesa sem ordem de pagamento do canal (MKT-00m2 CA 4 e 5): uma por origem e tipo, na conta e no centro de custo pedidos, na data da origem. Lançamento só de
/// resultado: entra no DRE e <b>não</b> muda o saldo de conta nenhuma. A mesma chave chamada de novo devolve a existente. Recusa conta inexistente, inativa, sintética,
/// de receita bruta ou Fora da DRE, valor zero ou negativo, data em período de conciliação fechado da conta e chamada fora de uma requisição de pessoa (job,
/// consumidor de evento, aplicativo conectado). O autor é a pessoa da requisição. Nunca apagada: o estorno é interno ao Financeiro e só sai pelo <see cref="IChannelSettlements.UndoAsync"/>.
/// </summary>
public interface IChannelExpenses
{
    Task<Result<IReadOnlyList<ChannelExpenseRef>>> PostAsync(ChannelExpensePost post, CancellationToken cancellationToken = default);
}
