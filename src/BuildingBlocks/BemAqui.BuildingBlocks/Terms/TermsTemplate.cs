using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Terms;

/// <summary>
/// Modelo de termos e condições (<c>shared.terms_templates</c>, COM-10a): por tipo de documento e, opcionalmente, por perfil de negócio; um padrão
/// por tipo. O documento copia o texto ao escolher (o modelo pode mudar ou ser excluído sem mexer em documento nenhum).
/// </summary>
[DocumentName("O modelo de termos")]
public sealed class TermsTemplate : Entity, IAuditable, IConcurrencyVersioned, ISoftDeletable
{
    public string DocumentType { get; init; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Perfil de negócio (ADR 0046); nulo = todos.</summary>
    public string? Profile { get; set; }

    /// <summary>Texto na marcação do <see cref="TermsMarkup"/>, já validado.</summary>
    public string Text { get; set; } = string.Empty;

    public bool IsDefault { get; set; }

    /// <summary>Sobe a cada alteração do texto ou do nome; o documento guarda a revisão que copiou.</summary>
    public int Revision { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public uint Version { get; set; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
    }
}
