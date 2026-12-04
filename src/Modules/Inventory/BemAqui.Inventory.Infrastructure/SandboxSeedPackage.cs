using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Inventory.Infrastructure;

/// <summary>Pacote de exemplo da empresa de teste no Estoque (INT-12a CA 8): o item de serviço recorrente "Serviço de exemplo (mensal)", pelo código.</summary>
public sealed class InventorySandboxSeedPackage : ISandboxSeedPackage
{
    public const string ItemCode = "EXEMPLO-SERVICO";
    public const string ItemName = "Serviço de exemplo (mensal)";

    public int Order => 40;

    public async Task<string> SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var db = services.GetRequiredService<IInventoryDb>();
        if (await db.Items.IgnoreQueryFilters().AnyAsync(i => i.Code == ItemCode, cancellationToken))
        {
            return "item de exemplo já existe";
        }

        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => (Guid?)u.Id).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException("Unidade UN ausente: o semeador de unidades roda antes.");
        db.Items.Add(new Item
        {
            Type = ItemType.Service, Code = ItemCode, Name = ItemName, UnitId = unit, IsRecurring = true,
            CreatedAt = services.GetRequiredService<TimeProvider>().GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken);
        return "item de exemplo";
    }
}
