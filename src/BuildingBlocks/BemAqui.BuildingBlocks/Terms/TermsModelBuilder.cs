using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.BuildingBlocks.Terms;

/// <summary>Colunas de termos de um documento (COM-10b), iguais em todos os módulos: texto até 20.000 caracteres e o congelado em <c>jsonb</c>.</summary>
public static class TermsModelBuilder
{
    public static EntityTypeBuilder<T> HasTermsColumns<T>(this EntityTypeBuilder<T> b)
        where T : class, ITermsDocument
    {
        ArgumentNullException.ThrowIfNull(b);
        b.Property(e => e.TermsText).HasMaxLength(TermsMarkup.MaxLength);
        b.Property(e => e.TermsFrozen).HasColumnType("jsonb");
        return b;
    }
}
