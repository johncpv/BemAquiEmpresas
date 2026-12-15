using BemAqui.Inventory.Contracts;
using BemAqui.Production.Application;
using BemAqui.Production.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Purchasing;

/// <summary>CFG-05a CA 7 e 9: lista "Fabricados em falta" da Produção e o aviso ao PCP, lidos da mesma fonte de falta da recomposição.</summary>
public partial class PurchaseRequestTests
{
    private async Task<Guid> OpenFabricationOrderOfAsync(Guid item) => await WithDbAsync(async db =>
    {
        var order = new ProductionOrder
        {
            Number = "OSF-" + Guid.NewGuid().ToString("N")[..8], Type = ProductionOrderType.Fabrication, ProjectId = Guid.CreateVersion7(), ContractId = Guid.CreateVersion7(),
            ProjectItemId = Guid.CreateVersion7(), ProductId = item, Quantity = 1m, Status = ProductionOrderStatus.Open,
        };
        db.ProductionOrders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    });

    [Fact]
    public async Task Fabricados_em_falta_lista_so_Fabricado_e_diz_se_ja_existe_OS_aberta()
    {
        await SetModuleReleasedAsync("production", true);
        var withoutOrder = await ItemAsync();
        var withOrder = await ItemAsync();
        var bought = await ItemAsync();
        foreach (var item in new[] { withoutOrder, withOrder })
        {
            await SetSupplyModeAsync(item, SupplyMode.Make);
        }

        var order = Order();
        foreach (var item in new[] { withoutOrder, withOrder, bought })
        {
            Short(order, item, 3m);
        }

        var maker = await OpenFabricationOrderOfAsync(withOrder);
        await using var scope = await ScopeAsync();
        var view = await scope.ServiceProvider.GetRequiredService<MakeShortageService>().ListAsync();
        view.Rows.Select(r => r.ItemId).Should().Contain([withoutOrder, withOrder]).And.NotContain(bought);
        var free = view.Rows.Single(r => r.ItemId == withoutOrder);
        free.HasOpenFabricationOrder.Should().BeFalse();
        free.ShortQty.Should().Be(3m);
        free.Orders.Should().ContainSingle().Which.OrderId.Should().Be(order);
        var covered = view.Rows.Single(r => r.ItemId == withOrder);
        covered.HasOpenFabricationOrder.Should().BeTrue();
        covered.OpenFabricationOrders.Should().ContainSingle().Which.OrderId.Should().Be(maker);
    }

    [Fact]
    public async Task Fabricados_em_falta_vazio_sem_item_Fabricado_e_sem_o_modulo_Producao()
    {
        await SetModuleReleasedAsync("production", true);
        var item = await ItemAsync();
        Short(Order(), item, 2m);
        await using (var scope = await ScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<MakeShortageService>().ListAsync()).Rows.Should().NotContain(r => r.ItemId == item);
        }

        await SetSupplyModeAsync(item, SupplyMode.Make);
        await SetModuleReleasedAsync("production", false);
        try
        {
            await using var scope = await ScopeAsync();
            (await scope.ServiceProvider.GetRequiredService<MakeShortageService>().ListAsync()).Rows.Should().BeEmpty();
        }
        finally
        {
            await SetModuleReleasedAsync("production", true);
        }
    }

    [Fact]
    public async Task PCP_recebe_o_aviso_de_fabricados_em_falta_uma_vez_por_OS()
    {
        await SetModuleReleasedAsync("production", true);
        var (pcpId, _) = await ActorAsync("owner");
        var first = await ItemAsync();
        var second = await ItemAsync();
        foreach (var item in new[] { first, second })
        {
            await SetSupplyModeAsync(item, SupplyMode.Make);
        }

        var order = Order();
        Short(order, first, 2m);
        Short(order, second, 1m);
        for (var i = 0; i < 2; i++)
        {
            await using var scope = await ScopeAsync();
            await scope.ServiceProvider.GetRequiredService<MakeShortageNoticeHandler>().HandleAsync(new BemAqui.Inventory.Contracts.StockShortageChanged(first, order, Orders[order].ProjectId, null, 2m), CancellationToken.None);
        }

        var notices = await WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == pcpId && n.Type == MakeShortageNoticeHandler.NoticeType).ToListAsync());
        notices.Should().ContainSingle("uma vez por OS de origem").Which.Title.Should().StartWith("2 itens fabricados em falta");
    }
}
