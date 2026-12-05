namespace BemAqui.Commercial.Contracts;

/// <summary>Contrato externo que o aplicativo da chamada ligou a um <c>externalId</c> (INT-07b), com o número legível, a situação e o projeto.</summary>
public sealed record PartnerContractLink(string ExternalId, Guid ContractId, Guid? ProjectId, string Number, ContractState Status, DateTimeOffset? CompletedAt);

/// <summary>
/// Ligações <c>externalId</c> ↔ contrato externo do aplicativo parceiro que está na chamada (INT-07b, usadas pelo fechamento de competência da INT-09a). O aplicativo
/// vem do token: quem chama nunca informa o aplicativo, e o contrato de outro aplicativo simplesmente não aparece no resultado, igual ao inexistente.
/// </summary>
public interface IPartnerContractLinks
{
    /// <summary>As ligações deste aplicativo para os <c>externalId</c> pedidos (até 5.000); os que não existem ficam fora do dicionário.</summary>
    Task<IReadOnlyDictionary<string, PartnerContractLink>> FindManyAsync(IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default);
}
