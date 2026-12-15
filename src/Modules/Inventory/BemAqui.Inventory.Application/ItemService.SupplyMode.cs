using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Inventory.Application;

public sealed partial class ItemService
{
    /// <summary>Itens por vez na ação em lote "Marcar como fabricado / comprado" (CFG-05a CA 3).</summary>
    public const int MaxSupplyModeBatch = 500;

    /// <summary>Política de limite de uso da ação em lote (CFG-05a CA 12): por usuário e empresa.</summary>
    public const string SupplyModeRateLimitPolicy = "item-supply-mode";

    public const int SupplyModePerMinute = 20;

    /// <summary>
    /// Prévia do lote (CFG-05a CA 3): quantos itens mudam e, ao marcar como Fabricado, as linhas de solicitação de compra automática que saem
    /// (ou ficam por estarem editadas à mão ou já cotadas) e de quais solicitações. Não grava nada.
    /// </summary>
    public async Task<Result<SupplyModeBatchPreview>> PreviewSupplyModeAsync(SupplyModeBatchInput input, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadBatchAsync(input, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var items = loaded.Value;
        var changing = items.Where(i => i.SupplyMode != input.SupplyMode).ToList();
        var lines = new List<SupplyModeImpactDetail>();
        if (input.SupplyMode == SupplyMode.Make && changing.Count > 0)
        {
            var codes = changing.ToDictionary(i => i.Id, i => i.Code);
            foreach (var provider in impacts)
            {
                foreach (var line in await provider.ImpactOfMakeAsync(changing.Select(i => i.Id).ToList(), cancellationToken))
                {
                    lines.Add(new SupplyModeImpactDetail(line.ItemId, codes.GetValueOrDefault(line.ItemId, string.Empty), line.RequestId, line.RequestNumber, line.WillLeave));
                }
            }
        }

        var numbers = lines.Where(l => l.WillLeave).Select(l => l.RequestNumber).Distinct().Order().ToList();
        return new SupplyModeBatchPreview(input.SupplyMode, items.Count, changing.Count, items.Count - changing.Count, lines.Count(l => l.WillLeave), lines.Count(l => !l.WillLeave), numbers,
            lines.OrderBy(l => l.RequestNumber).ThenBy(l => l.ItemCode).ToList());
    }

    /// <summary>
    /// Aplica o lote (CFG-05a CA 3, 6 e 12): grava só os itens que mudam (a auditoria do item guarda antes e depois, item a item) e publica
    /// um evento com todos, para a Compras recompor as faltas e avisar quem compra.
    /// </summary>
    public async Task<Result<SupplyModeBatchResult>> ApplySupplyModeAsync(SupplyModeBatchInput input, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadBatchAsync(input, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var changing = loaded.Value.Where(i => i.SupplyMode != input.SupplyMode).ToList();
        foreach (var item in changing)
        {
            item.SupplyMode = input.SupplyMode;
        }

        if (changing.Count > 0)
        {
            PublishSupplyMode(changing.Select(i => i.Id).ToList(), input.SupplyMode);
            await db.SaveChangesAsync(cancellationToken);
        }

        return new SupplyModeBatchResult(input.SupplyMode, changing.Count, loaded.Value.Count - changing.Count);
    }

    /// <summary>Itens do lote rastreados; id inexistente ou excluído e Serviço marcado Fabricado voltam 422 com a lista (CA 12).</summary>
    private async Task<Result<IReadOnlyList<Item>>> LoadBatchAsync(SupplyModeBatchInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var ids = (input.ItemIds ?? []).Distinct().ToList();
        if (ids.Count == 0)
        {
            return ItemRules.Invalid("itemIds", "Escolha ao menos um item.");
        }

        if (ids.Count > MaxSupplyModeBatch)
        {
            return ItemRules.Invalid("itemIds", $"Escolha até {MaxSupplyModeBatch} itens por vez.");
        }

        if (!Enum.IsDefined(input.SupplyMode))
        {
            return ItemRules.Invalid("supplyMode", "Escolha Comprado ou Fabricado.");
        }

        var items = await db.Items.Where(i => ids.Contains(i.Id)).ToListAsync(cancellationToken);
        var missing = ids.Except(items.Select(i => i.Id)).ToList();
        if (missing.Count > 0)
        {
            var list = string.Join(", ", missing);
            var message = $"Item não encontrado ou excluído: {list}.";
            return Error.Validation("validation", message, new Dictionary<string, string[]> { ["itemIds"] = [message] });
        }

        if (input.SupplyMode == SupplyMode.Make && items.Where(i => i.Type == ItemType.Service).Select(i => i.Code).ToList() is { Count: > 0 } services)
        {
            var message = $"Serviço não é fabricado: {string.Join(", ", services)}.";
            return Error.Validation("validation", message, new Dictionary<string, string[]> { ["itemIds"] = [message] });
        }

        return items;
    }
}
