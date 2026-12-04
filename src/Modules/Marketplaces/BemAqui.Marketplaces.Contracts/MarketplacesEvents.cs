using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Contracts;

/// <summary>
/// A situação de uma conta do canal mudou (MKT-00a CA 16): pausar, retomar e, nas próximas histórias, acesso vencido, reautorizar e desconectar. Vai para o
/// outbox na mesma transação, só com ids e a situação; nada de apelido do vendedor, comprador nem credencial. Sem consumidor por ora. Mão única: nenhum
/// módulo referencia este projeto; quem precisar saber da conta escuta o evento pelo outbox.
/// </summary>
public sealed record ChannelAccountStatusChanged(Guid AccountId, string Channel, string Status) : IIntegrationEvent;
