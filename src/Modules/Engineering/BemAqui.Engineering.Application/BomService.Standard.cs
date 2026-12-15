using BemAqui.Engineering.Domain;
using BemAqui.Production.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Engineering.Application;

/// <summary>ENG-03 na BOM da OS: a estrutura padrão liberada do produto vira o ponto de partida (CA 5). Sem estrutura liberada, nada muda (CA 6).</summary>
public sealed partial class BomService
{
    /// <summary>
    /// "Copiar da estrutura padrão" para dentro do rascunho (CA 5): as linhas da estrutura substituem as do rascunho, com a necessidade desta OS. Só a
    /// revisão liberada vigente da estrutura do produto da OS (422 para rascunho, substituída ou de outro produto).
    /// </summary>
    public async Task<Result<BomDetail>> CopyStandardAsync(Guid id, BomCopyStandardInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (bom, order) = loaded.Value;
        var source = await StandardSourceAsync(order, input.StandardBomId, "standardBomId", cancellationToken);
        if (source.IsFailure)
        {
            return source.Error!;
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            db.Entry(bom).Property(b => b.Version).OriginalValue = input.Version;
            bom.CopiedFromBomId = null;
            bom.CopiedFromStandardBomId = input.StandardBomId;
            bom.CopiedFromConfigurationId = null;
            db.BomLines.RemoveRange(await db.BomLines.Where(l => l.BomId == id).ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
            await CopyLinesAsync(bom, order, source.Value, cancellationToken);
            db.Entry(bom).State = EntityState.Modified;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return await DetailAsync(bom, cancellationToken);
    }

    /// <summary>A estrutura liberada vigente do produto da OS, para a aba BOM (CA 5); nula sem produto ou sem estrutura liberada (CA 6).</summary>
    private async Task<StandardBomReference?> StandardReferenceAsync(Guid? productId, CancellationToken ct)
    {
        if (productId is not { } product)
        {
            return null;
        }

        var released = await db.StandardBoms.AsNoTracking().FirstOrDefaultAsync(b => b.ItemId == product && b.Status == BomStatus.Released, ct);
        return released is null
            ? null
            : new StandardBomReference(released.Id, released.Revision, released.ReleasedAt!.Value, await db.StandardBomLines.AsNoTracking().CountAsync(l => l.StandardBomId == released.Id, ct));
    }

    /// <summary>Linhas da estrutura como origem da cópia, depois de conferir que é a liberada vigente do produto desta OS (CA 5, IDOR).</summary>
    private async Task<Result<IReadOnlyList<BomLine>>> StandardSourceAsync(ProductionOrderInfo order, Guid standardBomId, string field, CancellationToken ct)
    {
        var standard = await db.StandardBoms.AsNoTracking().FirstOrDefaultAsync(b => b.Id == standardBomId, ct);
        if (standard is null || standard.Status != BomStatus.Released || order.ProductId != standard.ItemId)
        {
            return BomRules.Invalid(field, "Use a estrutura padrão liberada do produto desta OS. Recarregue a tela.");
        }

        return (await db.StandardBomLines.AsNoTracking().Where(l => l.StandardBomId == standardBomId).OrderBy(l => l.Sequence).ToListAsync(ct))
            .Select(l => new BomLine { ItemId = l.ItemId, Quantity = l.Quantity, UnitId = l.UnitId, ScrapPct = l.ScrapPct, Notes = l.Notes }).ToList();
    }
}
