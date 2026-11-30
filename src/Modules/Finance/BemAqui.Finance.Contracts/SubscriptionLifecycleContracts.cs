using BemAqui.SharedKernel;

namespace BemAqui.Finance.Contracts;

/// <summary>
/// Título de mensalidade da assinatura visto pelo cancelamento e pela suspensão (REC-01e CA 3 e 7). <c>Blocker</c> diz por que o título não será cancelado
/// (baixa, boleto pago, já cancelado); nulo = pode ser cancelado.
/// </summary>
public sealed record SubscriptionChargeInfo(
    Guid ReceivableId, string Number, DateOnly Competence, decimal Amount, decimal Balance, DateOnly? DueDate, ReceivableStatus Status, bool HasBillingSlip, string? Blocker);

/// <summary>
/// Título avulso da assinatura (REC-01e): a multa por rescisão (<c>Fee</c>) ou a diferença da troca de plano (<c>Difference</c>), único por (assinatura,
/// competência, tipo), na conta de receita das assinaturas, com boleto e e-mail pelo mesmo caminho da mensalidade (REC-01b).
/// </summary>
public sealed record SubscriptionExtraCharge(
    Guid SubscriptionId, Guid PartyId, DateOnly Competence, bool IsFee, decimal Amount, DateOnly DueDate, string Description, Guid RevenueAccountId);

/// <summary>
/// Os títulos da assinatura do lado do Finance (REC-01e): o Commercial nunca lê nem grava <c>finance.*</c>. Roda no contexto do tenant e grava na transação
/// de quem chama (sem <c>SaveChanges</c> próprio). Nenhum método chama o Inter: o cancelamento do boleto é pedido ao job da BNK-01b.
/// </summary>
public interface ISubscriptionCharges
{
    /// <summary>Títulos de mensalidade (com título) das competências depois de <paramref name="afterCompetence"/> (exclusiva), em ordem.</summary>
    Task<IReadOnlyList<SubscriptionChargeInfo>> ChargesAfterAsync(Guid subscriptionId, DateOnly afterCompetence, CancellationToken cancellationToken = default);

    /// <summary>Títulos de mensalidade em aberto da assinatura (CA 3: a suspensão mostra os já gerados que seguem abertos).</summary>
    Task<IReadOnlyList<SubscriptionChargeInfo>> OpenChargesAsync(Guid subscriptionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancela (pelo fluxo da FIN-01, com o pedido de cancelamento do boleto da BNK-01b) os títulos sem baixa e sem boleto pago das competências depois de
    /// <paramref name="afterCompetence"/>; os com baixa ficam. Devolve os cancelados.
    /// </summary>
    Task<IReadOnlyList<SubscriptionChargeInfo>> CancelAfterAsync(Guid subscriptionId, DateOnly afterCompetence, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// A conta de receita das assinaturas (a mesma da mensalidade); nula = sem conta ativa, nenhum título avulso sai. Chamar ANTES da transação (na primeira
    /// vez ela cria a conta padrão numa transação própria).
    /// </summary>
    Task<Guid?> RevenueAccountAsync(CancellationToken cancellationToken = default);

    /// <summary>Já existe título avulso (multa ou diferença) desta competência? (multa idempotente, CA 8)</summary>
    Task<bool> HasExtraAsync(Guid subscriptionId, DateOnly competence, bool isFee, CancellationToken cancellationToken = default);

    /// <summary>Grava a cobrança avulsa e o título; o boleto e o e-mail saem pelo <c>SubscriptionInvoiceIssued</c>. Devolve o id do título.</summary>
    Task<Result<Guid>> IssueExtraAsync(SubscriptionExtraCharge charge, CancellationToken cancellationToken = default);

    /// <summary>
    /// Revisão da REC-01e (M1): as competências de <paramref name="from"/> até <paramref name="until"/> (exclusiva) com título de mensalidade
    /// (<c>Regular</c> ou <c>Prorated</c>) não cancelado: só elas entram na diferença da troca de plano.
    /// </summary>
    Task<IReadOnlyList<DateOnly>> BilledMonthsAsync(Guid subscriptionId, DateOnly from, DateOnly until, CancellationToken cancellationToken = default);

    /// <summary>Desfazer o cancelamento (CA 9): cancela o título da multa da competência, se ainda sem baixa; com baixa, falha (409).</summary>
    Task<Result> CancelFeeAsync(Guid subscriptionId, DateOnly competence, string reason, CancellationToken cancellationToken = default);
}

/// <summary>Atraso de uma assinatura (REC-01e CA 4): o título de mensalidade em aberto mais antigo vencido e quantos estão vencidos.</summary>
public sealed record SubscriptionOverdue(Guid SubscriptionId, DateOnly OldestDueDate, int Count, decimal Balance);

/// <summary>Títulos de assinatura em atraso (REC-01e CA 4), pelo contrato público: o Commercial sugere a suspensão, nunca suspende sozinho.</summary>
public interface IOverdueReader
{
    /// <summary>As assinaturas com título de mensalidade em aberto vencido antes de <paramref name="dueBefore"/>.</summary>
    Task<IReadOnlyList<SubscriptionOverdue>> OverdueAsync(IReadOnlyCollection<Guid> subscriptionIds, DateOnly dueBefore, CancellationToken cancellationToken = default);
}

/// <summary>
/// Título da assinatura para o resultado do contrato (EXE-07): id do título, assinatura, competência, tipo da cobrança (nome de <c>SubscriptionInvoiceKind</c>),
/// situação, vencimento, valor e pago. Sem cliente nem dado pessoal.
/// </summary>
public sealed record SubscriptionTitle(
    Guid ReceivableId, Guid SubscriptionId, DateOnly Competence, string Kind, ReceivableStatus Status, DateOnly? DueDate, decimal Amount, decimal PaidAmount);

/// <summary>Títulos das assinaturas (EXE-07), pelo contrato público: o Commercial nunca lê <c>finance.*</c>. Uma consulta para todas as assinaturas pedidas.</summary>
public interface ISubscriptionTitles
{
    /// <summary>
    /// Todas as cobranças com título das assinaturas (mensal, proporcional, migrada, multa e diferença), inclusive as canceladas; quem chama decide. Só as do
    /// cliente <paramref name="partyId"/>: id de assinatura de outro cliente volta vazio. No máximo 5.000 ids distintos e 5.000 títulos.
    /// </summary>
    Task<IReadOnlyList<SubscriptionTitle>> TitlesAsync(Guid partyId, IReadOnlyCollection<Guid> subscriptionIds, CancellationToken cancellationToken = default);
}
