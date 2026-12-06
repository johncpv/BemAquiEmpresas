namespace BemAqui.Finance.Contracts;

/// <summary>
/// Fechamentos de competência dos aplicativos parceiros (INT-09a) para os outros módulos: o Commercial não encerra (<c>status: ended</c>) o contrato externo que tem
/// fechamento "Aguardando aceite" (INT-07b CA 4).
/// </summary>
public interface IPartnerClosings
{
    /// <summary>True se algum fechamento "Aguardando aceite" tem linha deste contrato do ERP.</summary>
    Task<bool> HasPendingClosingAsync(Guid contractId, CancellationToken cancellationToken = default);
}
