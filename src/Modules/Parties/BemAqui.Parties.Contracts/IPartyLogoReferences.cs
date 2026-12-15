namespace BemAqui.Parties.Contracts;

/// <summary>
/// Módulo que congela o logo do terceiro em documento aprovado (CAD-07; revisão de segurança B3): o Parties pergunta antes de apagar o arquivo do
/// logo removido ou trocado. Cada módulo responde só pelas próprias tabelas (ADR 0006).
/// </summary>
public interface IPartyLogoReferences
{
    /// <summary>True quando algum documento do módulo guarda <paramref name="logoId"/> congelado.</summary>
    Task<bool> IsReferencedAsync(Guid logoId, CancellationToken cancellationToken = default);
}
