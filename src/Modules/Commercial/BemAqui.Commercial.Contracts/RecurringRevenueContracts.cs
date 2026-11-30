namespace BemAqui.Commercial.Contracts;

/// <summary>Fotografia diária da receita recorrente (REC-01f CA 5): só números, sem cliente.</summary>
public sealed record RecurringRevenueSnapshot(DateOnly SnapshotDate, DateOnly Competence, decimal Mrr, int ActiveCount, decimal ChurnMrr, DateTimeOffset UpdatedAt);

/// <summary>
/// Receita recorrente para outros módulos (REC-01f CA 9): o cartão "MRR" do painel do proprietário e a aba "Resultado" do contrato (EXE-07) leem por aqui,
/// com o mesmo cálculo do painel (<c>RecurringRevenue</c>). Quem chama confere <c>subscriptions.view</c>.
/// </summary>
public interface IRecurringRevenueReader
{
    /// <summary>A projeção mais recente; nula para o tenant sem assinatura (Konebras): nada aparece.</summary>
    Task<RecurringRevenueSnapshot?> LatestAsync(CancellationToken cancellationToken = default);

    /// <summary>MRR do contrato na competência (dia 1 do mês): a soma das assinaturas dele com receita naquele mês; contrato sem assinatura, 0.</summary>
    Task<decimal> ContractMrrAsync(Guid contractId, DateOnly competence, CancellationToken cancellationToken = default);
}
