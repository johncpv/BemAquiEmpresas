using BemAqui.SharedKernel;

namespace BemAqui.Finance.Contracts;

/// <summary>
/// Título a receber visto pelo assistente "Transformar em assinatura" (REC-01c CA 2): todos (abertos, pagos, com boleto), do contrato ou do cliente sem
/// contrato. <c>Blocker</c> diz por que não pode ser vinculado (cancelado, implantação, já ligado a outra assinatura); <c>SuggestedCompetence</c> é só a
/// sugestão (mês do vencimento e valor): nada é vinculado sem o usuário confirmar.
/// </summary>
public sealed record MigrationTitle(
    Guid ReceivableId, string Number, string Description, DocumentOrigin Origin, bool FromContract, ReceivableStatus Status, DateOnly? DueDate, decimal Amount, decimal Balance,
    bool HasBillingSlip, string? Blocker, DateOnly? SuggestedCompetence);

/// <summary>Vínculo confirmado de um título a uma competência (dia 1 do mês). <c>CollectManually</c>: "Manter e não enviar nada" (CA 5).</summary>
public sealed record MigrationLink(Guid ReceivableId, DateOnly Competence, bool CollectManually = false);

/// <summary>Condições da cobrança que a prévia usa (as mesmas do job): mensalidade, dia, início e os vínculos confirmados.</summary>
public sealed record MigrationPlanInput(Guid PartyId, Guid ContractId, decimal MonthlyAmount, int DueDay, DateOnly StartedOn, IReadOnlyList<MigrationLink> Links);

/// <summary>Competência já titulada à mão que o ERP vai respeitar (não gera de novo).</summary>
public sealed record MigrationCovered(DateOnly Competence, Guid ReceivableId, string Number, decimal Amount, DateOnly? DueDate, ReceivableStatus Status, bool CollectManually);

/// <summary>
/// Prévia (CA 6), calculada no servidor pela mesma função do job: o ERP gera a partir de <c>BillingStart</c>, todo mês no dia <c>DueDay</c>, pela
/// mensalidade; respeita <c>Covered</c>; <c>Skipped</c> são os meses passados sem título que o ERP não gera; <c>Upcoming</c>, as próximas que vai gerar.
/// </summary>
public sealed record MigrationPlan(
    DateOnly BillingStart, decimal MonthlyAmount, int DueDay, IReadOnlyList<MigrationCovered> Covered, IReadOnlyList<DateOnly> Skipped, IReadOnlyList<DateOnly> Upcoming,
    string Summary);

/// <summary>
/// Os títulos e os vínculos da migração (REC-01c), do lado do Finance: o Commercial nunca lê <c>finance.receivables</c> nem grava
/// <c>finance.subscription_invoices</c>. Roda no mesmo contexto do tenant (a transação do Commercial cobre a gravação).
/// </summary>
public interface ISubscriptionMigrationLedger
{
    /// <summary>Títulos do contrato (origem contrato ou ligados a ele) e do cliente sem contrato, com a sugestão de vínculo pela mensalidade.</summary>
    Task<IReadOnlyList<MigrationTitle>> TitlesAsync(Guid partyId, Guid contractId, decimal monthlyAmount, CancellationToken cancellationToken = default);

    /// <summary>Confere os vínculos (cliente, situação, origem, já ligado) e calcula a prévia; nada é gravado.</summary>
    Task<Result<MigrationPlan>> PlanAsync(MigrationPlanInput input, CancellationToken cancellationToken = default);

    /// <summary>Confere de novo e grava uma linha <c>Migrated</c> por vínculo (sem <c>SaveChanges</c>: quem chama grava na sua transação).</summary>
    Task<Result<MigrationPlan>> LinkAsync(Guid subscriptionId, MigrationPlanInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// Desfazer (sem <c>SaveChanges</c>): só antes da primeira cobrança gerada pelo ERP; as linhas migradas viram histórico e os títulos não mudam. Devolve
    /// quantos vínculos desfez.
    /// </summary>
    Task<Result<int>> UnlinkAsync(Guid subscriptionId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Calendário da cobrança visto pelo reajuste (REC-01d CA 8): o Commercial nunca lê <c>finance.subscription_invoices</c>. Devolve a primeira competência (dia 1)
/// que ainda não tem cobrança da assinatura e que o job ainda não alcança hoje (vencimento além da antecedência configurada), para o novo valor nunca cair
/// num mês já titulado ou prestes a ser.
/// </summary>
public interface ISubscriptionBillingCalendar
{
    Task<DateOnly> NextOpenCompetenceAsync(Guid subscriptionId, int dueDay, CancellationToken cancellationToken = default);

    /// <summary>A competência (dia 1) já tem cobrança da assinatura (fora a desvinculada da migração desfeita)? Conferido na confirmação, já com a trava.</summary>
    Task<bool> HasChargeAsync(Guid subscriptionId, DateOnly competence, CancellationToken cancellationToken = default);

    /// <summary>Revisão da REC-01g (B2): a última competência com cobrança da assinatura antes de <paramref name="before"/> (base da variação do uso); nula se nenhuma.</summary>
    Task<DateOnly?> LastChargedCompetenceAsync(Guid subscriptionId, DateOnly before, CancellationToken cancellationToken = default);
}
