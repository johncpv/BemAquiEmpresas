using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Contracts;

/// <summary>
/// Assinatura ativada (REC-01a CA 8 e 9): na aprovação, na data de início ou no evento do projeto do contrato. Sem nome nem e-mail; o Finance passa a cobrar
/// pela REC-01b. Uma vez por assinatura.
/// </summary>
public sealed record SubscriptionActivated(Guid SubscriptionId, Guid ContractId, Guid PartyId, DateOnly StartedOn) : IIntegrationEvent;
