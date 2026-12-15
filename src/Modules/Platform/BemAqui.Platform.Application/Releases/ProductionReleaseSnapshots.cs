using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Releases;

/// <summary>
/// Retrato da liberação do tenant do request para a Central de integrações (ITG-02): a mesma regra da tela da LIB-01 (<see cref="ProductionReleaseRules.StateOf"/>),
/// só leitura (não derruba pedido nem audita; isso continua na tela da liberação). O motivo é o que o BemAqui escreveu na recusa ou na suspensão.
/// </summary>
public sealed class ProductionReleaseSnapshots(IProductionReleasesDb db, TenantContextHolder tenant) : IProductionReleaseSnapshots
{
    public async Task<ProductionReleaseSnapshot> CurrentAsync(string kind, CancellationToken cancellationToken = default)
    {
        if (tenant.Resolved is not { } resolved || !ProductionReleaseKinds.IsKnown(kind))
        {
            return new ProductionReleaseSnapshot(kind, ProductionReleaseStateCodes.NotReleased, null, null);
        }

        var catalog = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == resolved.Tenant.Id, cancellationToken);
        var rows = await db.ProductionReleaseRequests.AsNoTracking().Where(r => r.TenantId == resolved.Tenant.Id && r.Kind == kind)
            .OrderByDescending(r => r.RequestedAt).Take(50).ToListAsync(cancellationToken);
        var (state, row) = ProductionReleaseRules.StateOf(ProductionReleaseRequests.IsReleased(catalog, kind), rows);
        return new ProductionReleaseSnapshot(kind, state, ProductionReleaseRules.ReasonOf(state, row), row is null ? null : ProductionReleaseRules.LastChange(row));
    }
}
