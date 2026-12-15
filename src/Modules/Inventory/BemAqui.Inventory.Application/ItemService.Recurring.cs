using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Inventory.Application;

public sealed partial class ItemService
{
    public const string RecurringNotService = "Só item de Serviço pode ser plano de assinatura (cobrança recorrente).";

    /// <summary>
    /// "Cobrança recorrente (assinatura)" (REC-01a CA 1): só no item de Serviço e sem movimento de estoque (422 em PT-BR). Desmarcar não muda as assinaturas
    /// já criadas: o contrato guarda o snapshot das condições.
    /// </summary>
    public async Task<Result<ItemDetail>> SetRecurringAsync(Guid id, ItemRecurringInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var item = await db.Items.FirstOrDefaultAsync(i => i.Id == id, cancellationToken);
        if (item is null)
        {
            return NotFound();
        }

        if (input.IsRecurring && !item.IsRecurring)
        {
            if (item.Type != ItemType.Service)
            {
                return ItemRules.Invalid("isRecurring", RecurringNotService);
            }

            if (await AnyAsync((u, ct) => u.HasMovementAsync(id, ct), cancellationToken))
            {
                return ItemRules.Invalid("isRecurring", "Item com movimento de estoque não pode ser plano de assinatura.");
            }
        }

        item.IsRecurring = input.IsRecurring;
        await db.SaveChangesAsync(cancellationToken);
        return await DetailAsync(item, cancellationToken);
    }
}
