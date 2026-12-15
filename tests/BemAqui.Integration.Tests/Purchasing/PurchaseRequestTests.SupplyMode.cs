using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.Purchasing.Application;
using BemAqui.Purchasing.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Purchasing;

/// <summary>CFG-05a: item Fabricado sai da solicitação de compra automática, com aviso; sem item marcado, tudo igual a antes. Sem o módulo configurador.</summary>
public partial class PurchaseRequestTests
{
    private async Task SetModuleReleasedAsync(string code, bool released)
    {
        var tenantId = tenancy.TenantA.Id;
        await using (var scope = tenancy.Factory.Services.CreateAsyncScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().TenantModules
                .Where(m => m.TenantId == tenantId && m.ModuleCode == code).ExecuteUpdateAsync(s => s.SetProperty(m => m.Enabled, released));
            rows.Should().Be(1, "o módulo " + code + " existe no catálogo do tenant de teste");
        }

        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private Task<int> SetSupplyModeAsync(Guid item, SupplyMode mode) => WithDbAsync(async db =>
    {
        var row = await db.Items.SingleAsync(i => i.Id == item);
        row.SupplyMode = mode;
        return await db.SaveChangesAsync();
    });

    /// <summary>Entrega o evento de mudança como a inbox o faz: uma transação, o consumidor real e o commit.</summary>
    private async Task DeliverSupplyChangeAsync(Guid changedBy, params Guid[] items)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<ItemSupplyModeChangedHandler>().HandleAsync(new ItemSupplyModeChanged(items, SupplyMode.Make, changedBy), CancellationToken.None);
        await transaction.CommitAsync();
    }

    /// <summary>CA 5 e 6: a falta de Fabricado não entra; a de Comprado segue igual; a linha aberta sai com aviso, a editada e a cotada ficam com aviso.</summary>
    [Fact]
    public async Task Fabricado_nao_entra_na_solicitacao_e_a_linha_existente_sai_ou_fica_com_aviso()
    {
        await SetReleasedAsync(true);
        await SetModuleReleasedAsync("production", true);
        var (buyerId, _) = await ActorAsync(Buyer);
        var order = Order();
        var made = await ItemAsync();
        var bought = await ItemAsync();
        var edited = await ItemAsync();
        var quoted = await ItemAsync();
        foreach (var item in new[] { made, bought, edited, quoted })
        {
            Short(order, item, 5m);
            await DeliverAsync(order, item, 5m);
        }

        var before = await LinesOfOrderAsync(order);
        before.Should().HaveCount(4);
        await WithDbAsync(async db =>
        {
            (await db.PurchaseRequestLines.SingleAsync(l => l.ItemId == edited)).ManuallyEdited = true;
            return await db.SaveChangesAsync();
        });
        await SetLineStatusAsync(before.Single(l => l.ItemId == quoted).Id, PurchaseRequestStatus.Quoting);

        foreach (var item in new[] { made, edited, quoted })
        {
            await SetSupplyModeAsync(item, SupplyMode.Make);
        }

        await DeliverSupplyChangeAsync(buyerId, made, edited, quoted);

        var lines = await LinesOfOrderAsync(order);
        var madeLine = lines.Single(l => l.ItemId == made);
        madeLine.Status.Should().Be(PurchaseRequestStatus.Cancelled);
        madeLine.CancelReason.Should().Be("Item passou a Fabricado");
        lines.Single(l => l.ItemId == bought).Status.Should().Be(PurchaseRequestStatus.Open, "item Comprado segue exatamente como antes");
        lines.Single(l => l.ItemId == edited).Status.Should().Be(PurchaseRequestStatus.Open, "linha editada à mão não é tocada");
        lines.Single(l => l.ItemId == quoted).Status.Should().Be(PurchaseRequestStatus.Quoting, "linha cotada não é tocada");

        var number = await WithDbAsync(db => db.PurchaseRequests.AsNoTracking().Where(r => r.Id == madeLine.RequestId).Select(r => r.Number).SingleAsync());
        var madeName = await WithDbAsync(db => db.Items.Where(i => i.Id == made).Select(i => i.Code + " " + i.Name).SingleAsync());
        var notices = await WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == buyerId && (n.Type == ShortageRecomposer.MakeLeftNoticeType || n.Type == ShortageRecomposer.MakeStaysNoticeType)).ToListAsync());
        notices.Should().Contain(n => n.Type == ShortageRecomposer.MakeLeftNoticeType && n.Title.StartsWith($"O item {madeName} passou a Fabricado e saiu da solicitação {number}."));
        notices.Where(n => n.Type == ShortageRecomposer.MakeStaysNoticeType).Should().ContainSingle("um aviso por solicitação, agrupando os itens do lote")
            .Which.Title.Should().Contain("continuam na solicitação").And.Contain("decida se compra ou cancela");
        var audit = await WithDbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == nameof(BemAqui.Purchasing.Domain.PurchaseRequestLine) && a.EntityId == madeLine.Id.ToString()).ToListAsync());
        audit.Should().Contain(a => a.Origin == ShortageRecomposer.MakeLabel);

        // A falta nova de Fabricado, depois, também não vira linha.
        var other = Order();
        Short(other, made, 3m);
        await DeliverAsync(other, made, 3m);
        (await LinesOfOrderAsync(other)).Should().BeEmpty();
    }

    /// <summary>CA 10 (regressão): sem item Fabricado, as linhas geradas são as mesmas com a regra ativa (Produção liberada) e sem ela.</summary>
    [Fact]
    public async Task Sem_item_fabricado_as_solicitacoes_sao_identicas()
    {
        await SetReleasedAsync(true);
        var items = new[] { await ItemAsync(), await ItemAsync(), await ItemAsync(ItemType.Finished) };

        async Task<List<(int Index, decimal Quantity, DateOnly NeededBy, PurchaseRequestStatus Status)>> RunAsync(bool productionReleased)
        {
            await SetModuleReleasedAsync("production", productionReleased);
            var project = Project(promised: Today.AddDays(30));
            var order = Order(project);
            for (var i = 0; i < items.Length; i++)
            {
                Short(order, items[i], 2m + i);
                await DeliverAsync(order, items[i], 1m);
            }

            return (await LinesOfOrderAsync(order)).Select(l => (Array.IndexOf(items, l.ItemId), l.Quantity, l.NeededBy, l.Status)).OrderBy(l => l.Item1).ToList();
        }

        var withRule = await RunAsync(true);
        var withoutRule = await RunAsync(false);
        withRule.Should().HaveCount(3);
        withRule.Should().Equal(withoutRule);
    }

    /// <summary>Premissa da história: sem o módulo Produção liberado, a regra não se aplica e a falta de Fabricado segue para a compra.</summary>
    [Fact]
    public async Task Sem_o_modulo_Producao_a_falta_de_fabricado_segue_para_a_compra()
    {
        await SetReleasedAsync(true);
        await SetModuleReleasedAsync("production", false);
        var item = await ItemAsync();
        await SetSupplyModeAsync(item, SupplyMode.Make);
        var order = Order();
        Short(order, item, 4m);
        await DeliverAsync(order, item, 4m);
        (await LinesOfOrderAsync(order)).Should().ContainSingle().Which.Quantity.Should().Be(4m);
        await SetModuleReleasedAsync("production", true);
    }

    /// <summary>CA 3: a prévia do lote conta as linhas abertas que saem e as que ficam, com os números das solicitações.</summary>
    /// <summary>A prévia não promete cancelamento quando a regra não se aplica (sem o módulo Produção).</summary>
    [Fact]
    public async Task Previa_do_lote_fica_vazia_sem_o_modulo_Producao()
    {
        await SetReleasedAsync(true);
        var order = Order();
        var item = await ItemAsync();
        Short(order, item, 2m);
        await DeliverAsync(order, item, 2m);
        await SetModuleReleasedAsync("production", false);
        try
        {
            await using var scope = await ScopeAsync();
            (await scope.ServiceProvider.GetRequiredService<IEnumerable<IItemSupplyImpactProvider>>().Single().ImpactOfMakeAsync([item])).Should().BeEmpty();
        }
        finally
        {
            await SetModuleReleasedAsync("production", true);
        }
    }

    [Fact]
    public async Task Previa_do_lote_informa_as_linhas_de_compra_que_saem()
    {
        await SetReleasedAsync(true);
        await SetModuleReleasedAsync("production", true);
        var order = Order();
        var open = await ItemAsync();
        var quoted = await ItemAsync();
        foreach (var item in new[] { open, quoted })
        {
            Short(order, item, 2m);
            await DeliverAsync(order, item, 2m);
        }

        await SetLineStatusAsync((await LinesOfOrderAsync(order)).Single(l => l.ItemId == quoted).Id, PurchaseRequestStatus.Quoting);
        await using var scope = await ScopeAsync();
        var impact = await scope.ServiceProvider.GetRequiredService<IEnumerable<IItemSupplyImpactProvider>>().Single().ImpactOfMakeAsync([open, quoted]);
        impact.Should().HaveCount(2);
        impact.Single(i => i.ItemId == open).WillLeave.Should().BeTrue();
        impact.Single(i => i.ItemId == quoted).WillLeave.Should().BeFalse();
        impact.Select(i => i.RequestNumber).Distinct().Should().ContainSingle().Which.Should().StartWith("SC-");
    }
}
