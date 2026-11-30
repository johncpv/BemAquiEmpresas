using System.Globalization;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Inventory.Application;

/// <summary>
/// <see cref="IItemRegistration"/> (CAT-01 CA 3): o Catálogo cria a mercadoria pelas mesmas regras da tela de itens (<see cref="ItemService"/>).
/// Sem código, gera o próximo <c>MER-000001</c> (o maior <c>MER-</c> numérico + 1, inclusive dos excluídos); a gravação simultânea cai no
/// índice único do código e responde 409, como a tela.
/// </summary>
public sealed class ItemRegistrationContract(IInventoryDb db, ItemService items) : IItemRegistration
{
    public const string GeneratedPrefix = "MER-";

    public async Task<IReadOnlyList<UnitChoice>> UnitsAsync(CancellationToken cancellationToken = default) =>
        await db.Units.AsNoTracking().Where(u => u.IsActive).OrderBy(u => u.Code).Select(u => new UnitChoice(u.Id, u.Code, u.Name)).ToListAsync(cancellationToken);

    public async Task<Result<Guid>> CreateAsync(NewItemData data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        var code = string.IsNullOrWhiteSpace(data.Code) ? await NextCodeAsync(cancellationToken) : data.Code.Trim();
        var created = await items.CreateAsync(
            new ItemInput(data.Type, code, data.Name, data.UnitId, null, data.Ncm, null, 0, 0m, false, false, null), cancellationToken);
        return created.IsFailure ? created.Error! : created.Value.Id;
    }

    public async Task<Result> SetKitAsync(Guid itemId, bool isKit, CancellationToken cancellationToken = default)
    {
        var item = await db.Items.FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken);
        if (item is null)
        {
            return Error.Validation("validation_failed", "Item não encontrado.", new Dictionary<string, string[]> { ["itemId"] = ["Item não encontrado."] });
        }

        if (item.IsKit == isKit)
        {
            return Result.Success();
        }

        if (isKit)
        {
            const string invalid = "O item do kit precisa ser ativo, de estoque (sem Serviço) e sem lote nem série.";
            if (item.Type == ItemType.Service || item.TracksLot || item.TracksSerial || !item.IsActive)
            {
                return Error.Validation("validation_failed", invalid, new Dictionary<string, string[]> { ["isKit"] = [invalid] });
            }

            if (await db.StockMovements.AnyAsync(m => m.ItemId == itemId, cancellationToken)
                || await db.StockPositions.AnyAsync(p => p.ItemId == itemId && (p.QuantityOnHand != 0 || p.QuantityReserved != 0), cancellationToken))
            {
                return Error.Conflict(
                    "kit_item_has_stock", "Este item já tem saldo ou movimento de estoque, e kit não tem estoque próprio. Cadastre o kit num item novo.");
            }
        }

        item.IsKit = isKit;
        return Result.Success();
    }

    private async Task<string> NextCodeAsync(CancellationToken ct)
    {
        // O maior número tem mais dígitos ou, com o mesmo tamanho, vem por último na ordem do texto: uma linha só, pelo índice do código.
        var codes = await db.Items.IgnoreQueryFilters().AsNoTracking().Where(i => i.Code.StartsWith(GeneratedPrefix))
            .OrderByDescending(i => i.Code.Length).ThenByDescending(i => i.Code).Select(i => i.Code).Take(20).ToListAsync(ct);
        var last = codes.Select(c => long.TryParse(c[GeneratedPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        return GeneratedPrefix + (last + 1).ToString("000000", CultureInfo.InvariantCulture);
    }
}
