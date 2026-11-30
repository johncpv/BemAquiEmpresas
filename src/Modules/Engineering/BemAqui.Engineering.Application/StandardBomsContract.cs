using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Engineering.Contracts;
using BemAqui.Engineering.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Engineering.Application;

/// <summary>
/// Implementação de <see cref="IStandardBoms"/> (ENG-03 CA 7): a revisão liberada vigente de cada item, lida só das tabelas do Engineering, com os
/// componentes na ordem da lista e a quantidade por unidade já na unidade de estoque e com a perda. Com o módulo <c>engineering</c> não liberado no
/// tenant, nada sai (a ficha e o orçamento seguem sem a estrutura, como o <c>EngineeringBomGate</c>).
/// </summary>
public sealed class StandardBomsContract(IEngineeringDb db, TenantContextHolder tenant) : IStandardBoms
{
    public async Task<IReadOnlyDictionary<Guid, ReleasedStandardBom>> ReleasedForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var ids = itemIds.Distinct().ToList();
        if (ids.Count == 0 || tenant.Resolved?.IsReleased("engineering") != true)
        {
            return new Dictionary<Guid, ReleasedStandardBom>();
        }

        var boms = await db.StandardBoms.AsNoTracking().Where(b => ids.Contains(b.ItemId) && b.Status == BomStatus.Released).ToListAsync(cancellationToken);
        var bomIds = boms.Select(b => b.Id).ToList();
        var lines = bomIds.Count == 0
            ? []
            : (await db.StandardBomLines.AsNoTracking().Where(l => bomIds.Contains(l.StandardBomId)).OrderBy(l => l.Sequence).ToListAsync(cancellationToken));
        var byBom = lines.ToLookup(l => l.StandardBomId);
        return boms.ToDictionary(b => b.ItemId, b => new ReleasedStandardBom(b.Id, b.ItemId, b.Revision, b.ReleasedAt!.Value,
            byBom[b.Id].Select(l => new StandardBomComponent(l.ItemId, l.QuantityPerUnit)).ToList()));
    }
}
