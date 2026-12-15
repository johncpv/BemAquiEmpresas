namespace BemAqui.Commercial.Contracts;

/// <summary>
/// Contrato externo de um aplicativo parceiro, achado pelo <c>externalId</c> dele (INT-07b): o id e o número legível do contrato, o projeto, a categoria padrão das
/// linhas, a situação no ERP e a vigência da ligação. Quem consome aplica a própria regra de vigência (o lote, a data do lote; o fechamento, a competência).
/// <see cref="PartyId"/> (INT-08a): o cliente do contrato, para o título pela API conferir que o contrato é do mesmo cliente.
/// </summary>
public sealed record PartnerContractRef(
    Guid ContractId, string? Category, string Number, Guid? ProjectId, ContractState Status, DateOnly StartsOn, DateOnly? EndsOn, DateTimeOffset? CompletedAt,
    Guid? PartyId = null);

/// <summary>
/// Contratos externos de um aplicativo parceiro por <c>externalId</c> (ADR 0058 §8), para o Finance ligar as linhas do lote de liquidação (INT-14a) e do fechamento
/// (INT-09a) ao contrato. Devolve só os ligados ao <b>mesmo aplicativo</b> (<c>connected_apps.id</c>, que quem chama tira da concessão do token), em qualquer
/// situação: o de outro aplicativo nunca aparece, igual ao inexistente. A implementação é a do Commercial (<c>PartnerContractDirectory</c>); <see cref="None"/> só
/// vale numa composição sem o Commercial (a linha que cita contrato é recusada com <c>contract_not_found</c>).
/// </summary>
public interface IPartnerContractDirectory
{
    /// <summary>Até <see cref="MaxPerCall"/> <c>externalId</c> por chamada; os que não existem para o aplicativo ficam fora do dicionário.</summary>
    Task<IReadOnlyDictionary<string, PartnerContractRef>> FindAsync(Guid appId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default);

    public const int MaxPerCall = 5_000;

    /// <summary>Nenhum contrato externo (composição sem o Commercial).</summary>
    static IPartnerContractDirectory None { get; } = new NoPartnerContracts();

    private sealed class NoPartnerContracts : IPartnerContractDirectory
    {
        public Task<IReadOnlyDictionary<string, PartnerContractRef>> FindAsync(Guid appId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, PartnerContractRef>>(new Dictionary<string, PartnerContractRef>(StringComparer.Ordinal));
    }
}

/// <summary>
/// Trava do contrato externo (<c>pg_advisory_xact_lock</c>, chave aplicativo + <c>externalId</c>): a mesma do <c>PUT /contracts/{externalId}</c> (INT-07b), do
/// fechamento de competência (INT-09a) e de quem muda a situação do contrato (conclusão, cancelamento). Assim o fechamento nunca confere um contrato que está
/// mudando no mesmo instante.
/// </summary>
public static class PartnerContractLocks
{
    public static string KeyOf(Guid appId, string externalId) => appId.ToString("N") + ":contract:" + externalId;
}
