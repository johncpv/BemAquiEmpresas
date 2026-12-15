using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Contracts;

/// <summary>
/// O título contra o canal de um pedido (MKT-00l CA 8 e 9): <see cref="SalesOrderId"/> é o pedido de venda (<c>origin_id</c>); o devedor é o terceiro do canal; o
/// bruto vem do pedido de venda; a tarifa esperada é a do canal (cobranças menos créditos, comissão incluída); o líquido é o bruto menos a tarifa e é o valor do
/// título. <see cref="SettlementDate"/> é a data prevista do repasse (vencimento e liquidação). Só ids e valores: sem dado pessoal.
/// </summary>
public sealed record ChannelReceivablePost(
    Guid SalesOrderId, Guid PartyId, string Description, decimal Gross, decimal ExpectedFee, DateOnly IssueDate, DateOnly SettlementDate, Guid? CostCenterId);

/// <summary>O que aconteceu com o título: criado, regravado, igual, já com baixa (não muda) ou cancelado.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChannelReceivableOutcome>))]
public enum ChannelReceivableOutcome
{
    Created,
    Updated,
    Unchanged,

    /// <summary>O título tem baixa ativa: nada muda (CA 12 e 13). Os valores devolvidos são os do título.</summary>
    AlreadySettled,

    Cancelled,
}

/// <summary>O título depois da escrita, com os valores gravados nele.</summary>
public sealed record ChannelReceivableWrite(Guid ReceivableId, string Number, ChannelReceivableOutcome Outcome, decimal Gross, decimal ExpectedFee, decimal Net);

/// <summary>O título contra o canal para o bloco "Financeiro" do pedido (só para quem tem <c>finance.view</c>).</summary>
public sealed record ChannelReceivableView(
    Guid Id, string Number, ReceivableStatus Status, decimal Gross, decimal ExpectedFee, decimal Net, decimal Balance, DateOnly? DueDate, bool HasSettlement);

/// <summary>
/// Escrita do título contra o canal (MKT-00l, origem <see cref="DocumentOrigin.MarketplaceOrder"/>), usada só pelo módulo de canais (mão única: o Financeiro não
/// conhece o módulo). <b>Grava o valor, não soma</b>: repetir não cria segundo título (índice único por origem e pedido). Título com baixa ativa não muda. Grava
/// sozinho (fora da transação de quem chama).
/// </summary>
public interface IChannelReceivables
{
    Task<Result<ChannelReceivableWrite>> PostAsync(ChannelReceivablePost post, CancellationToken cancellationToken = default);

    /// <summary>Pedido cancelado (CA 13): cancela o título sem baixa; com baixa, devolve <see cref="ChannelReceivableOutcome.AlreadySettled"/> e não muda nada.</summary>
    Task<Result<ChannelReceivableWrite>> CancelAsync(Guid salesOrderId, CancellationToken cancellationToken = default);

    Task<ChannelReceivableView?> FindAsync(Guid salesOrderId, CancellationToken cancellationToken = default);
}
