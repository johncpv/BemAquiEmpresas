using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Pricing;

/// <summary>
/// CAT-09 (revisão de segurança): a ficha do kit tem as linhas "Do kit" (componentes, custo vivo) depois das digitadas; o custo do kit é a soma; a linha
/// "Do kit" nunca é gravada, nem se a tela a reenviar como material.
/// </summary>
public partial class PricingCostSheetTests
{
    /// <summary>Produto kit direto no banco (a gravação pelo Catálogo tem os próprios testes), com a marca no item.</summary>
    private async Task KitAsync(Guid kitItem, params (Guid Item, decimal Quantity)[] components)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var category = (await scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.CatalogDefaults>().GeneralCategoryAsync()).Id;
        var product = new BemAqui.Catalog.Domain.Product { ItemId = kitItem, CategoryId = category, SaleName = "Kit " + Guid.NewGuid().ToString("N")[..10], IsKit = true, CreatedAt = DateTimeOffset.UtcNow };
        db.Products.Add(product);
        db.KitComponents.AddRange(components.Select((c, i) => new BemAqui.Catalog.Domain.KitComponent
        {
            ProductId = product.Id, ItemId = c.Item, Quantity = c.Quantity, SortOrder = i + 1, CreatedAt = DateTimeOffset.UtcNow,
        }));
        await db.Items.Where(i => i.Id == kitItem).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsKit, true));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Kit_ficha_pelos_componentes_e_a_linha_do_kit_nunca_e_gravada()
    {
        await ResetAsync();
        var owner = await ClientAsync();
        await ConfigureAsync(owner);
        var motor = await ItemAsync(BemAqui.Inventory.Contracts.ItemType.Merchandise, 100m);
        var controle = await ItemAsync(BemAqui.Inventory.Contracts.ItemType.Merchandise, 10m);
        var kit = await ItemAsync(BemAqui.Inventory.Contracts.ItemType.Merchandise);
        await KitAsync(kit, (motor, 1m), (controle, 2m));

        // Sem ficha: só os componentes, custo = 100 + 2 × 10.
        var proposal = await JsonAsync(await owner.GetAsync(Sheet(kit)));
        proposal.GetProperty("lines").EnumerateArray().Should().HaveCount(2).And.OnlyContain(l => l.GetProperty("fromKit").GetBoolean());
        proposal.GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(120m);

        // A tela reenvia os componentes como material (sem custo digitado) e soma uma embalagem: grava só a embalagem; o custo não dobra.
        var saved = await SaveAsync(owner, kit, [Material(motor, 1m), Material(controle, 2m), Value("Other", 5m, "Embalagem")]);
        saved.GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(125m);
        saved.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("fromKit").GetBoolean()).Should().Equal(false, true, true);
        (await WithDbAsync(db => db.CostSheetLines.AsNoTracking().Where(l => db.CostSheets.Any(s => s.Id == l.CostSheetId && s.ItemId == kit)).Select(l => l.CostType).ToListAsync()))
            .Should().Equal(BemAqui.SharedKernel.CostType.Other);
    }
}
