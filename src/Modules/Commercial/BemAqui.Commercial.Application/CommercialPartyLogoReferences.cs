using BemAqui.Parties.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Logo do terceiro congelado no orçamento, no contrato ou no aditivo aprovados (CAD-07; revisão de segurança B3).</summary>
public sealed class CommercialPartyLogoReferences(ICommercialDb db) : IPartyLogoReferences
{
    public async Task<bool> IsReferencedAsync(Guid logoId, CancellationToken cancellationToken = default) =>
        await db.Quotes.IgnoreQueryFilters().AnyAsync(q => q.PartyLogoId == logoId, cancellationToken)
        || await db.Contracts.IgnoreQueryFilters().AnyAsync(c => c.PartyLogoId == logoId, cancellationToken)
        || await db.ContractAmendments.IgnoreQueryFilters().AnyAsync(a => a.PartyLogoId == logoId, cancellationToken);
}
