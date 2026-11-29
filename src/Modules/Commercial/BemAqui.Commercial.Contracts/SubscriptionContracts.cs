using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Contracts;

/// <summary>
/// Assinatura ativada (REC-01a CA 8 e 9): na aprovação, na data de início ou no evento do projeto do contrato. Sem nome nem e-mail; o Finance passa a cobrar
/// pela REC-01b. Uma vez por assinatura.
/// </summary>
public sealed record SubscriptionActivated(Guid SubscriptionId, Guid ContractId, Guid PartyId, DateOnly StartedOn) : IIntegrationEvent;

/// <summary>
/// Assinatura que o Finance cobra (REC-01b): só as condições que a cobrança usa, sem nome nem e-mail do cliente. <c>MonthlyAmount</c> é o valor vigente hoje
/// (o reajuste e o aditivo da REC-01d/e mudam só daqui para a frente; os títulos já gerados não mudam). <c>BillFrom</c> é o piso da cobrança ("retomada em"):
/// reservado para a suspensão, a reativação e a migração (REC-01c/d/e), que o preenchem e o fazem valer no <c>SubscriptionSchedule.DueUntil</c>; hoje sempre
/// nulo e sem uso (revisão da REC-01b).
/// </summary>
public sealed record BillableSubscription(
    Guid Id, Guid ContractId, Guid PartyId, string PlanName, decimal MonthlyAmount, int DueDay, DateOnly StartedOn, int FreeMonths, bool ProratedFirstMonth,
    DateOnly? BillFrom = null);

/// <summary>Leitura das assinaturas para a cobrança mensal (REC-01b CA 2): o Finance nunca lê tabela do Commercial.</summary>
public interface ISubscriptionReader
{
    /// <summary>Assinaturas <c>Active</c> com início até <paramref name="until"/> (as que podem ter competência a cobrar).</summary>
    Task<IReadOnlyList<BillableSubscription>> ListDueAsync(DateOnly until, CancellationToken cancellationToken = default);
}
