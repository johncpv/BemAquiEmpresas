using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Inventory.Application;

/// <summary>
/// Reserva genérica de documento para o pedido de venda (VND-02a, <see cref="ISalesReservations"/>): pede ao <see cref="ReservationAllocator"/>,
/// o único que escreve reserva (EST-02), na transação de quem chama, e grava. Exige transação aberta, como o motor.
/// </summary>
public sealed class SalesReservationsContract(IInventoryDb db, ReservationAllocator allocator) : ISalesReservations
{
    public async Task<SourceReservationOutcome> ReserveAsync(SourceReservationRequest request, CancellationToken cancellationToken = default)
    {
        await CheckAsync(request, cancellationToken);
        var outcome = await allocator.ReserveForSourceAsync(request, cancellationToken);
        if (outcome.Reserved)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return outcome;
    }

    /// <summary>MKT-00i2 CA 3: reserva o que houver e devolve as faltas; grava sempre (a parte reservada fica, mesmo com falta).</summary>
    public async Task<IReadOnlyList<SourceReservationGap>> ReserveAvailableAsync(SourceReservationRequest request, CancellationToken cancellationToken = default)
    {
        await CheckAsync(request, cancellationToken);
        var gaps = await allocator.ReserveAvailableForSourceAsync(request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return gaps;
    }

    private async Task CheckAsync(SourceReservationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireTransaction();
        if (string.IsNullOrWhiteSpace(request.SourceType) || request.SourceId == Guid.Empty || request.Lines.Any(l => l.Quantity < 0))
        {
            throw new ArgumentException("Reserva de documento precisa de tipo, id e quantidades não negativas.", nameof(request));
        }

        // CAT-09 (revisão M2): item de kit não tem estoque nem reserva própria; só o pedido de venda explode o kit nos componentes antes de chamar.
        var ids = request.Lines.Select(l => l.ItemId).Distinct().ToList();
        if (ids.Count > 0 && await db.Items.IgnoreQueryFilters().AsNoTracking().AnyAsync(i => ids.Contains(i.Id) && i.IsKit, cancellationToken))
        {
            throw new ArgumentException(StockLedger.KitHasNoStockMessage, nameof(request));
        }
    }

    public async Task ReleaseAsync(string sourceType, Guid sourceId, string origin, CancellationToken cancellationToken = default)
    {
        RequireTransaction();
        await allocator.ReleaseForSourceAsync(sourceType, sourceId, origin, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SetExpiryAsync(string sourceType, Guid sourceId, DateTimeOffset? expiresAt, CancellationToken cancellationToken = default)
    {
        await allocator.SetSourceExpiryAsync(sourceType, sourceId, expiresAt, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<SourceReservationInfo>> ForSourceAsync(string sourceType, Guid sourceId, CancellationToken cancellationToken = default) =>
        await db.Reservations.IgnoreQueryFilters().AsNoTracking().Where(r => r.SourceType == sourceType && r.SourceId == sourceId).OrderBy(r => r.ItemId)
            .Select(r => new SourceReservationInfo(r.ItemId, r.LocationId, r.Quantity, r.QuantityIssued, r.Status, r.ExpiresAt)).ToListAsync(cancellationToken);

    private void RequireTransaction()
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("ISalesReservations exige transação aberta: o chamador é dono da transação (ADR 0023 §3).");
        }
    }
}
