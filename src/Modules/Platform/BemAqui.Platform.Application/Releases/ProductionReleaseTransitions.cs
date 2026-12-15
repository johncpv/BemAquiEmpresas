using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Releases;

/// <summary>
/// Fechamento do pedido pendente (ADR 0063 §5): todo "Aprovar", "Recusar" e "caiu" é um UPDATE condicional <c>WHERE id = @id AND status = 'Pending'</c>.
/// Duas decisões ao mesmo tempo nunca se sobrescrevem: a que chega depois afeta 0 linhas e responde "não está mais aguardando".
/// </summary>
internal static class ProductionReleaseTransitions
{
    /// <summary>Recusa ou queda (<see cref="ProductionReleaseStatus.Refused"/> ou <see cref="ProductionReleaseStatus.Invalidated"/>); devolve as linhas afetadas (0 ou 1).</summary>
    public static Task<int> CloseAsync(IProductionReleasesDb db, Guid id, ProductionReleaseStatus to, DateTimeOffset at, Guid? adminId, string reason, CancellationToken cancellationToken) =>
        Pending(db, id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Status, to)
            .SetProperty(r => r.DecidedAt, at)
            .SetProperty(r => r.DecidedByAdminId, adminId)
            .SetProperty(r => r.DecisionReason, reason), cancellationToken);

    /// <summary>Aprovação, com o ambiente fiscal anterior (para a suspensão voltar a ele); devolve as linhas afetadas (0 ou 1).</summary>
    public static Task<int> ApproveAsync(IProductionReleasesDb db, Guid id, DateTimeOffset at, Guid adminId, string? previousValue, CancellationToken cancellationToken) =>
        Pending(db, id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Status, ProductionReleaseStatus.Approved)
            .SetProperty(r => r.DecidedAt, at)
            .SetProperty(r => r.DecidedByAdminId, adminId)
            .SetProperty(r => r.PreviousValue, previousValue), cancellationToken);

    private static IQueryable<ProductionReleaseRequest> Pending(IProductionReleasesDb db, Guid id) =>
        db.ProductionReleaseRequests.Where(r => r.Id == id && r.Status == ProductionReleaseStatus.Pending);
}
