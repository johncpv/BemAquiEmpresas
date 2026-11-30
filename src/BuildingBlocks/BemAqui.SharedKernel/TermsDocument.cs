namespace BemAqui.SharedKernel;

/// <summary>
/// Documento com termos e condições (COM-10b): o modelo e a revisão de onde o texto veio, o texto ajustável (marcação do <c>TermsMarkup</c>) e o
/// texto montado e congelado (JSON dos blocos). Cada módulo guarda as quatro colunas na própria tabela; o tratamento é o do
/// <c>DocumentTermsHandler</c> do BuildingBlocks. Tudo nulo = documento sem termos (sai como antes).
/// </summary>
public interface ITermsDocument
{
    Guid? TermsTemplateId { get; set; }

    int? TermsTemplateRevision { get; set; }

    string? TermsText { get; set; }

    string? TermsFrozen { get; set; }
}
