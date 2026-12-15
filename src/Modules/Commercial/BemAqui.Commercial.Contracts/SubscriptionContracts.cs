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
    DateOnly? BillFrom = null, IReadOnlyList<SubscriptionPriceStep>? PriceSteps = null, DateOnly? BillUntil = null,
    IReadOnlyList<SubscriptionChargeLine>? BaseLines = null, IReadOnlyList<DateOnly>? HeldCompetences = null)
{
    /// <summary>REC-01g: assinatura cobrada pelo uso (a do aplicativo parceiro): o título leva uma linha por item.</summary>
    public bool ByUsage => BaseLines is not null;

    /// <summary>
    /// REC-01g CA 5: a competência espera a confirmação de uma pessoa (variação acima do limite) — ela e as seguintes, para nunca cobrar um mês depois de
    /// outro que ainda não foi confirmado.
    /// </summary>
    public bool IsHeld(DateOnly competence)
    {
        var month = new DateOnly(competence.Year, competence.Month, 1);
        return (HeldCompetences ?? []).Any(h => new DateOnly(h.Year, h.Month, 1) <= month);
    }

    /// <summary>
    /// REC-01g CA 2b e 4: as linhas do título da competência (uma por item): as do uso mais recente com competência até ela; sem uso, as contratadas. Nula
    /// na assinatura que não é por uso (o título continua sem linhas).
    /// </summary>
    public IReadOnlyList<SubscriptionChargeLine>? LinesFor(DateOnly competence)
    {
        if (BaseLines is null)
        {
            return null;
        }

        var month = new DateOnly(competence.Year, competence.Month, 1);
        var lines = BaseLines;
        foreach (var step in (PriceSteps ?? []).Where(s => s.Lines is not null).OrderBy(s => s.EffectiveCompetence))
        {
            if (step.EffectiveCompetence <= month)
            {
                lines = step.Lines!;
            }
        }

        return lines;
    }

    /// <summary>
    /// REC-01e: a competência (dia 1) está dentro da janela que a assinatura cobra hoje: a partir do mês do início e do piso (<c>BillFrom</c>) e até o fim
    /// (<c>BillUntil</c>: cancelada no aviso prévio ou com prazo final).
    /// </summary>
    public bool Covers(DateOnly competence)
    {
        var month = new DateOnly(competence.Year, competence.Month, 1);
        return month >= new DateOnly(StartedOn.Year, StartedOn.Month, 1) && (BillFrom is not { } floor || month >= new DateOnly(floor.Year, floor.Month, 1))
            && (BillUntil is not { } until || month <= until);
    }

    /// <summary>Nome do plano na competência (REC-01e): o da troca de plano mais recente com vigência até ela; antes, <c>PlanName</c>.</summary>
    public string PlanNameFor(DateOnly competence)
    {
        var month = new DateOnly(competence.Year, competence.Month, 1);
        var name = PlanName;
        foreach (var step in (PriceSteps ?? []).Where(s => s.PlanName is not null).OrderBy(s => s.EffectiveCompetence))
        {
            if (step.EffectiveCompetence <= month)
            {
                name = step.PlanName!;
            }
        }

        return name;
    }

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

/// <summary>
/// Novo valor da mensalidade a partir de uma competência (dia 1): o reajuste anual confirmado (REC-01d) ou a troca de plano aprovada (REC-01e, com o nome
/// do plano novo). Os degraus valem em ordem de vigência: a troca substitui os reajustes anteriores e o reajuste seguinte incide sobre o valor da troca.
/// </summary>
public sealed record SubscriptionPriceStep(DateOnly EffectiveCompetence, decimal MonthlyAmount, string? PlanName = null, IReadOnlyList<SubscriptionChargeLine>? Lines = null);

/// <summary>
/// Linha do título da assinatura por uso (REC-01g CA 2b): o item (id do Estoque, sem nome do cliente), a descrição, a quantidade, o preço unitário e o valor
/// (quantidade × preço, 2 casas). A soma das linhas é o valor do título.
/// </summary>
public sealed record SubscriptionChargeLine(Guid? ItemId, string Description, decimal Quantity, decimal UnitPrice, decimal Amount);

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

    /// <summary>
    /// REC-01e: a assinatura que ainda cobra (ativa, ou cancelada no aviso prévio até o fim), lida de novo pelo job dentro da trava da assinatura
    /// (<see cref="SubscriptionLocks"/>), para nunca gerar título de competência que a suspensão, o cancelamento ou a troca já tiraram da janela.
    /// </summary>
    Task<BillableSubscription?> FindBillableAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>
/// Trava por assinatura (REC-01e, revisão de segurança: corrida com o job de cobrança): <c>pg_advisory_xact_lock</c> com a chave da assinatura, tomada na
/// transação do cancelamento, da suspensão e da troca (Commercial) e na gravação de cada título pelo job (Finance). Solta no fim da transação.
/// </summary>
public static class SubscriptionLocks
{
    /// <summary>Chave da trava: os 8 primeiros bytes do id, misturados com uma constante do recurso (não colide com outras travas consultivas).</summary>
    public static long KeyOf(Guid subscriptionId)
    {
        Span<byte> bytes = stackalloc byte[16];
        subscriptionId.TryWriteBytes(bytes);
        return BitConverter.ToInt64(bytes[..8]) ^ BitConverter.ToInt64(bytes[8..]) ^ 0x5265633031650000L;
    }
}

/// <summary>Assinatura suspensa (REC-01e CA 3): o job para de gerar títulos. Sem dado pessoal.</summary>
public sealed record SubscriptionSuspended(Guid SubscriptionId, Guid ContractId, DateOnly On) : IIntegrationEvent;

/// <summary>Assinatura retomada (CA 3): cobra a partir de <c>BillFrom</c>, sem retroativo.</summary>
public sealed record SubscriptionResumed(Guid SubscriptionId, Guid ContractId, DateOnly BillFrom) : IIntegrationEvent;

/// <summary>Assinatura cancelada (CA 8): fim e multa (0 = sem multa). Sem dado pessoal.</summary>
public sealed record SubscriptionCancelled(Guid SubscriptionId, Guid ContractId, DateOnly EndsOn, decimal FeeAmount) : IIntegrationEvent;

/// <summary>Cancelamento desfeito (CA 9): a assinatura volta a cobrar.</summary>
public sealed record SubscriptionCancellationUndone(Guid SubscriptionId, Guid ContractId) : IIntegrationEvent;

/// <summary>Assinatura encerrada ao fim do prazo (CA 10).</summary>
public sealed record SubscriptionEnded(Guid SubscriptionId, Guid ContractId, DateOnly EndsOn) : IIntegrationEvent;

/// <summary>Troca de plano aprovada (CA 2): o valor novo vale a partir de <c>EffectiveCompetence</c>. Sem nome do plano nem do cliente.</summary>
public sealed record SubscriptionPlanChanged(Guid SubscriptionId, Guid ContractId, decimal OldAmount, decimal NewAmount, DateOnly EffectiveCompetence) : IIntegrationEvent;

/// <summary>
/// Contrato com títulos lançados à mão convertido em assinatura (REC-01c): sem nome nem valor; <c>CoveredCompetences</c> = as competências já tituladas
/// que a cobrança respeita.
/// </summary>
public sealed record SubscriptionMigrated(Guid SubscriptionId, Guid ContractId, IReadOnlyList<DateOnly> CoveredCompetences) : IIntegrationEvent;
