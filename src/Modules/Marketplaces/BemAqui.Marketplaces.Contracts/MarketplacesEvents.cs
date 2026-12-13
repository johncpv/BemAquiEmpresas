using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Contracts;

/// <summary>
/// A situação de uma conta do canal mudou (MKT-00a CA 16): pausar, retomar e, nas próximas histórias, acesso vencido, reautorizar e desconectar. Vai para o
/// outbox na mesma transação, só com ids e a situação; nada de apelido do vendedor, comprador nem credencial. Sem consumidor por ora. Mão única: nenhum
/// módulo referencia este projeto; quem precisar saber da conta escuta o evento pelo outbox.
/// </summary>
public sealed record ChannelAccountStatusChanged(Guid AccountId, string Channel, string Status) : IIntegrationEvent;

/// <summary>
/// Uma conta do canal foi conectada (MKT-00b1 CA 13): só o id da conta e o canal, na mesma transação da conta. Nada de apelido, vendedor ou credencial; o
/// e-mail aos Proprietários sai na mesma transação, pela fila de e-mail.
/// </summary>
public sealed record ChannelAccountConnected(Guid AccountId, string Channel) : IIntegrationEvent;

/// <summary>
/// Um pedido do canal foi importado (MKT-00j1 CA 15): virou pedido de venda (<see cref="SalesOrderId"/> preenchido) ou ficou só no espelho com as pendências.
/// Só ids e códigos: nada do comprador, valor ou texto do canal. Sem consumidor por ora (as saídas das pendências são da MKT-00j2).
/// </summary>
public sealed record ChannelOrderImported(Guid ChannelOrderId, Guid AccountId, string Channel, Guid? SalesOrderId, IReadOnlyList<string> Pending) : IIntegrationEvent;

/// <summary>
/// O pedido do canal ganhou uma pendência que pede ação ou ciência (MKT-00j2 CA 17): <c>Kind</c> é o código da pendência (<c>AwaitingLink</c>,
/// <c>SoldWithoutStock</c>, <c>SoldBelowMinimum</c>, <c>BuyerDataMissing</c>, <c>CartChanged</c>…). Só ids e códigos, nunca dado do comprador.
/// </summary>
public sealed record ChannelOrderNeedsAction(Guid ChannelOrderId, Guid? SalesOrderId, string Kind) : IIntegrationEvent;

/// <summary>
/// Repasse do canal importado (MKT-00m1 CA 11, U-6): as liberações foram casadas e o resultado dos pedidos passou a "Realizado". Só ids e o líquido do repasse; nada
/// do comprador nem do relatório. Nenhum título foi baixado e nenhuma despesa lançada (MKT-00m2). Sem consumidor por ora. <b>Sai de novo a cada substituição</b>
/// do repasse (relatório corrigido, ou a leitura da API que trocou as linhas de um repasse de arquivo; a releitura igual não emite): o consumidor deve ser idempotente
/// por <c>ImportId</c> e tratar <c>Net</c> como o valor atual do repasse, nunca somar.
/// </summary>
public sealed record ChannelPayoutImported(Guid ImportId, Guid AccountId, decimal Net) : IIntegrationEvent;

/// <summary>
/// Repasse do canal confirmado (MKT-00m2 CA 12): os títulos foram baixados e as tarifas lançadas como despesa, na mesma transação. Só ids e valores (o dinheiro da linha
/// do extrato e o total das despesas). Sem consumidor por ora; o consumidor deve ser idempotente por <c>ImportId</c> (uma confirmação desfeita pode ser refeita).
/// </summary>
public sealed record ChannelPayoutConfirmed(Guid ImportId, Guid AccountId, decimal Cash, decimal Expenses) : IIntegrationEvent;

/// <summary>A confirmação do repasse foi desfeita (MKT-00m2 CA 18): baixas e despesas estornadas no Financeiro. Só ids. Sem consumidor por ora.</summary>
public sealed record ChannelPayoutUnconfirmed(Guid ImportId, Guid AccountId) : IIntegrationEvent;
