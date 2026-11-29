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
/// preenchido pela migração (REC-01c: <c>billing_start_competence</c>, a primeira competência sem título) e, depois, pela suspensão e reativação
/// (REC-01d/e); vale no <c>SubscriptionSchedule.DueUntil</c> (nenhuma competência antes dele). Nulo nas assinaturas do orçamento.
/// </summary>
public sealed record BillableSubscription(
    Guid Id, Guid ContractId, Guid PartyId, string PlanName, decimal MonthlyAmount, int DueDay, DateOnly StartedOn, int FreeMonths, bool ProratedFirstMonth,
    DateOnly? BillFrom = null, IReadOnlyList<SubscriptionPriceStep>? PriceSteps = null)
{
    /// <summary>
    /// Mensalidade da competência (REC-01d): a do reajuste confirmado mais recente com vigência até ela; antes de qualquer reajuste, <c>MonthlyAmount</c>
    /// (o valor contratado). Assim o reajuste nunca alcança competência anterior à vigência, e o título já gerado não muda.
    /// </summary>
    public decimal AmountFor(DateOnly competence)
    {
        var month = new DateOnly(competence.Year, competence.Month, 1);
        var amount = MonthlyAmount;
        foreach (var step in (PriceSteps ?? []).OrderBy(s => s.EffectiveCompetence))
        {
            if (step.EffectiveCompetence <= month)
            {
                amount = step.MonthlyAmount;
            }
        }

        return amount;
    }
}

/// <summary>Novo valor da mensalidade a partir de uma competência (dia 1): o reajuste anual confirmado (REC-01d).</summary>
public sealed record SubscriptionPriceStep(DateOnly EffectiveCompetence, decimal MonthlyAmount);

/// <summary>
/// Reajuste anual confirmado (REC-01d CA 7): o novo valor vale a partir de <c>EffectiveCompetence</c>. Sem dado pessoal (só ids e valores); o aviso ao
/// cliente sai pela fila de e-mail na mesma transação.
/// </summary>
public sealed record SubscriptionAdjusted(Guid SubscriptionId, Guid ContractId, decimal OldAmount, decimal NewAmount, DateOnly EffectiveCompetence) : IIntegrationEvent;

/// <summary>Leitura das assinaturas para a cobrança mensal (REC-01b CA 2): o Finance nunca lê tabela do Commercial.</summary>
public interface ISubscriptionReader
{
    /// <summary>Assinaturas <c>Active</c> com início até <paramref name="until"/> (as que podem ter competência a cobrar).</summary>
    Task<IReadOnlyList<BillableSubscription>> ListDueAsync(DateOnly until, CancellationToken cancellationToken = default);

    /// <summary>Uma assinatura <c>Active</c> (REC-01c, "Gerar competência agora"); outra situação ou outro tenant: nulo.</summary>
    Task<BillableSubscription?> FindActiveAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>
/// Contrato com títulos lançados à mão convertido em assinatura (REC-01c): sem nome nem valor; <c>CoveredCompetences</c> = as competências já tituladas
/// que a cobrança respeita.
/// </summary>
public sealed record SubscriptionMigrated(Guid SubscriptionId, Guid ContractId, IReadOnlyList<DateOnly> CoveredCompetences) : IIntegrationEvent;
