namespace BemAqui.Parties.Contracts;

/// <summary>
/// Logo do terceiro para os documentos de outros módulos (CAD-07, ADR 0006): o id do logo atual, para congelar na aprovação, e o conteúdo de um logo
/// <b>daquele</b> terceiro, só quando limpo pelo antivírus (de outro terceiro, pendente, infectado ou removido = null).
/// </summary>
public interface IPartyLogos
{
    /// <summary>Id do logo atual (qualquer situação da varredura); null sem logo.</summary>
    Task<Guid?> CurrentAsync(Guid partyId, CancellationToken cancellationToken = default);

    /// <summary>Conteúdo do logo <paramref name="logoId"/> do terceiro, só limpo; null em qualquer outro caso.</summary>
    Task<byte[]?> ContentAsync(Guid partyId, Guid logoId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Logo para o PDF: o congelado quando o documento já foi aprovado (<paramref name="frozen"/>; null congelado = sem logo, como o aprovado antes da
    /// CAD-07), senão o atual.
    /// </summary>
    async Task<byte[]?> ForDocumentAsync(Guid partyId, bool frozen, Guid? frozenLogoId, CancellationToken cancellationToken = default)
    {
        var id = frozen ? frozenLogoId : await CurrentAsync(partyId, cancellationToken);
        return id is { } logo ? await ContentAsync(partyId, logo, cancellationToken) : null;
    }
}
