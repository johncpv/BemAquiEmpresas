using BemAqui.Parties.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Purchasing.Application;

/// <summary>Logo do fornecedor congelado no pedido de compra aprovado (CAD-07; revisão de segurança B3).</summary>
public sealed class PurchasingPartyLogoReferences(IPurchasingDb db) : IPartyLogoReferences
{
    public Task<bool> IsReferencedAsync(Guid logoId, CancellationToken cancellationToken = default) =>
        db.PurchaseOrders.IgnoreQueryFilters().AnyAsync(o => o.PartyLogoId == logoId, cancellationToken);
}
