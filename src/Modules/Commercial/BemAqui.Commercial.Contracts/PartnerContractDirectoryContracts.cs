namespace BemAqui.Commercial.Contracts;

/// <summary>Contrato externo de um aplicativo parceiro, achado pelo <c>externalId</c> dele (INT-07b): o id do contrato e a categoria padrão das linhas.</summary>
public sealed record PartnerContractRef(Guid ContractId, string? Category);

/// <summary>
/// Contratos externos de um aplicativo parceiro por <c>externalId</c> (ADR 0058 §8), para o Finance ligar as linhas do lote de liquidação (INT-14a) e do fechamento
/// (INT-09a) ao contrato. Só devolve contrato ativo e ligado ao <b>mesmo aplicativo</b> (<c>connected_apps.id</c>); o de outro aplicativo nunca aparece.
/// <para>Enquanto o Commercial não registra a implementação (INT-07b), vale <see cref="None"/>: nenhum contrato existe pela API, e a linha que cita contrato é
/// recusada com 422 <c>contract_not_found</c>.</para>
/// </summary>
public interface IPartnerContractDirectory
{
    Task<IReadOnlyDictionary<string, PartnerContractRef>> FindAsync(Guid appId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default);

    /// <summary>Nenhum contrato externo (antes da INT-07b registrar a implementação do Commercial).</summary>
    static IPartnerContractDirectory None { get; } = new NoPartnerContracts();

    private sealed class NoPartnerContracts : IPartnerContractDirectory
    {
        public Task<IReadOnlyDictionary<string, PartnerContractRef>> FindAsync(Guid appId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, PartnerContractRef>>(new Dictionary<string, PartnerContractRef>(StringComparer.Ordinal));
    }
}
