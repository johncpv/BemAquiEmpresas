using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>
/// Despesa sem ordem de pagamento do canal de venda (<c>finance.channel_expenses</c>, MKT-00m2 CA 4 a 6): a tarifa que o canal já descontou antes de repassar. É
/// <b>lançamento só de resultado</b>: entra no DRE pela data, na conta e no centro de custo da linha, e <b>não</b> cria transação nem muda o saldo de nenhuma conta
/// financeira (o que caiu foi o líquido, já contado na baixa do título). Uma por origem (o repasse) e tipo enquanto ativa: repetir devolve a existente. Nunca é
/// apagada, só estornada com motivo (o estorno a tira do DRE, como o do lançamento sem OP).
/// </summary>
[DocumentName("A despesa do canal")]
public sealed class ChannelExpense : Entity, IAuditable
{
    public const string ActiveIndex = "ux_channel_expenses_source_kind";
    public const int KindMax = 24;
    public const int SourceNumberMax = 30;
    public const int DescriptionMax = 200;

    /// <summary>O documento que originou (o repasse do canal). O Financeiro não conhece o módulo: só o id e o número.</summary>
    public Guid SourceId { get; init; }

    public string SourceNumber { get; init; } = string.Empty;

    /// <summary>Tipo neutro da tarifa (código do módulo de origem), parte da chave.</summary>
    public string Kind { get; init; } = string.Empty;

    public Guid AccountId { get; init; }

    public Guid? CostCenterId { get; init; }

    /// <summary>A conta "Onde o dinheiro cai" do repasse: referência, o saldo dela não muda.</summary>
    public Guid BankAccountId { get; init; }

    public DateOnly Date { get; init; }

    /// <summary>Sempre positivo: no DRE entra com sinal negativo (despesa).</summary>
    public decimal Amount { get; init; }

    public string Description { get; init; } = string.Empty;

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }

    public DateTimeOffset? ReversedAt { get; set; }

    public Guid? ReversedBy { get; set; }

    public string? ReversalReason { get; set; }

    public bool IsActive => ReversedAt is null;
}

/// <summary>
/// Confirmação de um repasse no Financeiro (<c>finance.channel_settlements</c>, MKT-00m2 CA 3 e 12): a linha do extrato, a conciliação que ela gerou, as baixas e as
/// despesas, para desfazer tudo junto. Uma ativa por origem (índice único parcial): a segunda confirmação do mesmo repasse, inclusive em outra réplica, é recusada
/// pelo banco. Nunca apagada; "Desfazer a confirmação" grava quem, quando e o motivo.
/// </summary>
[DocumentName("A confirmação do repasse")]
public sealed class ChannelSettlement : Entity, IAuditable, IConcurrencyVersioned
{
    public const string ActiveIndex = "ux_channel_settlements_source";

    public Guid SourceId { get; init; }

    public string SourceNumber { get; init; } = string.Empty;

    public Guid BankAccountId { get; init; }

    public Guid StatementLineId { get; init; }

    public Guid ReconciliationId { get; set; }

    public DateOnly Date { get; init; }

    /// <summary>O valor da linha do extrato: as baixas novas mais os recebimentos já lançados à mão que foram ligados a ela.</summary>
    public decimal Cash { get; init; }

    public decimal Expenses { get; init; }

    /// <summary>Confirmada por quem importou o extrato, dentro do parâmetro de autoconfirmação (FIN-10b).</summary>
    public bool SelfConfirmed { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }

    public DateTimeOffset? UndoneAt { get; set; }

    public Guid? UndoneBy { get; set; }

    public string? UndoReason { get; set; }

    public uint Version { get; set; }

    public bool IsActive => UndoneAt is null;
}

/// <summary>
/// Um título da confirmação (<c>finance.channel_settlement_items</c>): a tarifa e o líquido de antes (para desfazer), a tarifa final gravada, o dinheiro baixado e a
/// baixa criada. <see cref="LinkedOnly"/>: título já baixado à mão, cujo recebimento só foi ligado à linha do extrato (nada mudou nele).
/// </summary>
public sealed class ChannelSettlementItem : Entity
{
    public Guid ChannelSettlementId { get; init; }

    public Guid ReceivableId { get; init; }

    public decimal? PreviousExpectedFee { get; init; }

    public decimal? PreviousNet { get; init; }

    public decimal PreviousAmount { get; init; }

    public decimal ExpectedFee { get; init; }

    public decimal Cash { get; init; }

    public Guid? SettlementId { get; set; }

    public bool LinkedOnly { get; init; }
}
