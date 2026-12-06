using BemAqui.SharedKernel;

namespace BemAqui.Finance.Contracts;

/// <summary>
/// Fechamentos de competência dos aplicativos parceiros (INT-09a e INT-09b) para os outros módulos: o Commercial não encerra (<c>status: ended</c>) o contrato externo que
/// tem fechamento "Aguardando aceite" (INT-07b CA 4) e mostra, na aba Resultado do contrato (EXE-07), o que os fechamentos aceitos lançaram.
/// </summary>
public interface IPartnerClosings
{
    /// <summary>True se algum fechamento "Aguardando aceite" tem linha deste contrato do ERP.</summary>
    Task<bool> HasPendingClosingAsync(Guid contractId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resultado do contrato pelos fechamentos aceitos (INT-09b CA 6 e 7), um item por fechamento, do mais recente ao mais antigo. Só números e a competência: sem
    /// conta, centro de custo nem dado de cliente.
    /// </summary>
    Task<IReadOnlyList<ContractClosingResult>> ContractResultsAsync(Guid contractId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ContractClosingResult>>([]);
}

/// <summary>
/// O que um fechamento aceito lançou para um contrato (INT-09b CA 6): receita, deduções, custo de repasse, taxa e ajustes, com a origem "Fechamento {competência}" e,
/// nos ajustes, as competências corrigidas (CA 7). <c>Competence</c> no formato <c>AAAA-MM</c>.
/// </summary>
public sealed record ContractClosingResult(
    Guid ClosingId, string Competence, string AppName, decimal Revenue, decimal TaxDeductions, decimal PassThroughCosts, decimal Fees, decimal Adjustments, decimal Result,
    IReadOnlyList<string> AdjustsCompetences);

/// <summary>
/// Trava da competência do aplicativo (INT-09b CA 4, plano §4.3): com um fechamento aceito, o mês dele e os anteriores ficam fechados para o aplicativo — título, lote
/// (novo ou reenviado) e fechamento com data nele respondem 409 <c>period_closed</c>. O lançamento manual do tenant não passa por aqui (não é afetado).
/// </summary>
public interface IPartnerPeriodLocks
{
    /// <summary>True se a data cai numa competência já fechada para o aplicativo (<c>connected_apps.id</c>).</summary>
    Task<bool> IsClosedAsync(Guid appId, DateOnly date, CancellationToken cancellationToken = default);
}

/// <summary>
/// Fechamento de competência aceito (INT-09b CA 1): por pessoa ou automaticamente. Vira o aviso <c>period_closing.accepted</c> só para o aplicativo que enviou. Só
/// o <c>externalId</c> do aplicativo, a competência (<c>AAAA-MM</c>) e o resultado; nunca id, conta ou nome do ERP no aviso.
/// </summary>
public sealed record PartnerPeriodClosingAccepted(Guid ClosingId, Guid AppId, string ExternalId, string Competence, decimal Result, bool Automatically) : IIntegrationEvent;

/// <summary>
/// Fechamento de competência recusado por pessoa (INT-09b CA 2). Vira o aviso <c>period_closing.rejected</c>; o motivo (texto livre) não viaja no evento (ADR 0037 §2):
/// o consumidor lê do fechamento.
/// </summary>
public sealed record PartnerPeriodClosingRejected(Guid ClosingId, Guid AppId, string ExternalId, string Competence) : IIntegrationEvent;
