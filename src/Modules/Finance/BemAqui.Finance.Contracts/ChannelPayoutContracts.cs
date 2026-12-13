namespace BemAqui.Finance.Contracts;

/// <summary>Uma conta financeira para "Onde o dinheiro cai" (MKT-00m1): só id, nome e se está ativa.</summary>
public sealed record PayoutAccountOption(Guid Id, string Name, bool IsActive);

/// <summary>Uma linha do extrato que corresponde a um repasse (MKT-00m1 CA 14): data, valor e se já foi conciliada. Sem descrição nem contraparte (podem ter dado pessoal).</summary>
public sealed record PayoutStatementLine(Guid Id, DateOnly Date, decimal Amount, bool Reconciled);

/// <summary>O título contra o canal como o repasse precisa (MKT-00m1 CA 9): o líquido, o saldo e se já tem baixa ativa (feita à mão).</summary>
public sealed record ChannelReceivableState(Guid ReceivableId, decimal Net, decimal Balance, bool Settled);

/// <summary>
/// Leituras do Financeiro para a conferência do repasse (MKT-00m1). <b>Só leitura</b>: nada aqui baixa título, lança despesa ou cria lançamento (a confirmação é da
/// MKT-00m2). Mão única: o Financeiro não conhece o módulo de canais. Ids de outra empresa simplesmente não existem no banco do tenant.
/// </summary>
public interface IChannelPayoutReads
{
    /// <summary>As contas financeiras ativas (de qualquer tipo), por nome, para escolher "Onde o dinheiro cai".</summary>
    Task<IReadOnlyList<PayoutAccountOption>> AccountsAsync(CancellationToken cancellationToken = default);

    /// <summary>A conta pelo id (inclusive inativa); nula quando não existe no tenant.</summary>
    Task<PayoutAccountOption?> FindAccountAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Os títulos contra o canal (origem <c>MarketplaceOrder</c>) pelos ids; título de outra origem não volta.</summary>
    Task<IReadOnlyDictionary<Guid, ChannelReceivableState>> ReceivablesAsync(IReadOnlyCollection<Guid> receivableIds, CancellationToken cancellationToken = default);

    /// <summary>A primeira linha de entrada do extrato da conta entre as datas, com o valor exato (desfeita fica de fora); nula quando não há.</summary>
    Task<PayoutStatementLine?> StatementLineAsync(Guid bankAccountId, DateOnly from, DateOnly to, decimal amount, CancellationToken cancellationToken = default);
}
