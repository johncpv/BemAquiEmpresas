using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// CAT-09: kit do Catálogo. A venda baixa os componentes (mesma regra de saldo do item comum), a composição fica na linha, o cancelamento devolve os
/// componentes, o item do kit não tem estoque próprio e as regras da composição (kit dentro de kit, lote, item com saldo).
/// </summary>
public partial class SalesTests
{
    private async Task<HttpResponseMessage> SaveKitAsync(HttpClient client, Guid product, params (Guid Product, decimal Quantity)[] components)
    {
        var current = await client.GetAsync($"/api/v1/catalog/products/{product}/kit");
        current.StatusCode.Should().Be(HttpStatusCode.OK, await current.Content.ReadAsStringAsync());
        var version = (await JsonAsync(current)).GetProperty("version").GetUInt32();
        return await client.PutAsJsonAsync($"/api/v1/catalog/products/{product}/kit",
            new { isKit = components.Length > 0, components = components.Select(c => new { itemId = ItemOf(c.Product), quantity = c.Quantity }), version });
    }

    private static async Task<string> FieldErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, body);
        return body;
    }

    [Fact]
    public async Task Kit_venda_do_caixa_baixa_componentes_grava_composicao_e_cancelamento_devolve()
    {
        var (_, owner) = await OwnerAsync();
        var methods = await MethodsAsync(owner);
        var location = await LocationAsync();
        var motor = await ProductAsync(location, 10, 300m);
        var controle = await ProductAsync(location, 3, 25m);
        var instalacao = await ProductAsync(type: ItemType.Service);
        var avulso = await ProductAsync(location, 5, 4m);
        var kit = await ProductAsync();

        var saved = await SaveKitAsync(owner, kit, (motor, 1m), (controle, 2m), (instalacao, 1m));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var view = await JsonAsync(saved);
        view.GetProperty("isKit").GetBoolean().Should().BeTrue();
        view.GetProperty("components").GetArrayLength().Should().Be(3);
        // CA 4: o menor entre (10 ÷ 1) e (3 ÷ 2) = 1, limitado pelo controle; CA 8: custo = 300 + 2 × 25 (o serviço não tem custo médio).
        view.GetProperty("available").GetDecimal().Should().Be(1m);
        view.GetProperty("cost").GetDecimal().Should().Be(350m);

        // CA 3: o item do kit não tem estoque próprio.
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var refused = await scope.ServiceProvider.GetRequiredService<IStockMovements>()
                .PostAsync(new StockPosting(StockMovementType.Receipt, ItemOf(kit), location, null, 1m, 10m, StockSources.GoodsReceipt, Guid.NewGuid()));
            refused.IsFailure.Should().BeTrue();
            refused.Error!.Message.Should().Contain("Kit não tem estoque próprio");
        }

        // CA 5: 2 kits + 1 controle avulso no caixa: motor −2, controle −(4 + 1) com só 3 em saldo → sai 3 e a falta de 2 vira divergência.
        var request = Register(Today.AddDays(-35), location, [Line(kit, 2, 900m), Line(avulso, 1, 10m), Line(controle, 1, 50m)], [Paid(methods.Cash, 1860m)]);
        (await IngestAsync(request)).IsSuccess.Should().BeTrue();
        await DrainAsync();

        (await OnHandAsync(motor, location)).Should().Be(8m);
        (await OnHandAsync(controle, location)).Should().Be(0m);
        (await OnHandAsync(avulso, location)).Should().Be(4m);
        (await WithDbAsync(db => db.StockMovements.CountAsync(m => m.SourceId == request.SaleId && m.ItemId == ItemOf(kit)))).Should().Be(0);
        var shortfall = (await ShortfallsAsync(request.SaleId)).Should().ContainSingle().Subject;
        (shortfall.ItemId, shortfall.Quantity).Should().Be((ItemOf(controle), 2m));
        var lines = await WithDbAsync(db => db.SaleLines.AsNoTracking().Where(l => l.SaleId == request.SaleId).OrderBy(l => l.LineNumber).ToListAsync());
        lines[0].KitComponents.Should().BeEquivalentTo(new[] { new SaleLineKitComponent(ItemOf(motor), 1m), new SaleLineKitComponent(ItemOf(controle), 2m) });
        lines[0].UnitCost.Should().Be(350m);
        lines[1].KitComponents.Should().BeNull("linha comum não muda (regressão)");
        lines[1].UnitCost.Should().Be(4m);

        // CA 7: cancelar devolve cada componente que saiu e fecha a falta.
        (await CancelAsync(request.SaleId)).IsSuccess.Should().BeTrue();
        await DrainAsync();
        (await OnHandAsync(motor, location)).Should().Be(10m);
        (await OnHandAsync(controle, location)).Should().Be(3m);
        (await ShortfallsAsync(request.SaleId)).Single().Status.Should().Be(StockShortfallStatus.Cancelled);

        // CA 11: mudar a composição não muda a venda feita.
        (await SaveKitAsync(owner, kit, (motor, 1m))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await WithDbAsync(db => db.SaleLines.AsNoTracking().SingleAsync(l => l.Id == lines[0].Id))).KitComponents.Should().HaveCount(2);
    }

    [Fact]
    public async Task Kit_sem_caixa_sem_saldo_nada_sai_e_a_venda_fica_em_falta()
    {
        var (_, owner) = await OwnerAsync();
        var methods = await MethodsAsync(owner);
        var location = await LocationAsync();
        var motor = await ProductAsync(location, 5, 300m);
        var controle = await ProductAsync(location, 1, 25m);
        var kit = await ProductAsync();
        (await SaveKitAsync(owner, kit, (motor, 1m), (controle, 2m))).StatusCode.Should().Be(HttpStatusCode.OK);

        var request = Online(Today.AddDays(-36), location, [Line(kit, 1, 900m)], [Paid(methods.Pix, 900m)]);
        (await IngestAsync(request)).IsSuccess.Should().BeTrue();
        await DrainAsync();

        // A regra do item comum: sem saldo de um componente, nenhum componente sai.
        (await OnHandAsync(motor, location)).Should().Be(5m);
        (await OnHandAsync(controle, location)).Should().Be(1m);
        (await WithDbAsync(db => db.Sales.Where(s => s.Id == request.SaleId).Select(s => s.StockStatus).SingleAsync())).Should().Be(SaleStockStatus.Shortfall);
    }

    [Fact]
    public async Task Kit_regras_da_composicao_e_acesso()
    {
        var (_, owner) = await OwnerAsync();
        await CommerceAsync(true);
        var location = await LocationAsync();
        var motor = await ProductAsync(location, 5, 300m);
        var lote = await ProductAsync(tracksLot: true);
        var servico = await ProductAsync(type: ItemType.Service);
        var kit = await ProductAsync();
        var outro = await ProductAsync();

        // CA 2: lote, repetido, só serviço, o próprio item.
        // Revisão B4: mensagem única, sem o nome do item.
        (await FieldErrorAsync(await SaveKitAsync(owner, kit, (lote, 1m)))).Should().Contain("Componente inválido para kit.");
        (await FieldErrorAsync(await SaveKitAsync(owner, kit, (servico, 1m)))).Should().Contain("componente de estoque");
        (await FieldErrorAsync(await SaveKitAsync(owner, kit, (kit, 1m)))).Should().Contain("dele mesmo");
        (await FieldErrorAsync(await SaveKitAsync(owner, kit, (motor, 0m)))).Should().Contain("quantidade");

        // CA 2: kit dentro de kit, nos dois sentidos.
        (await SaveKitAsync(owner, kit, (motor, 1m))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await FieldErrorAsync(await SaveKitAsync(owner, outro, (kit, 1m)))).Should().Contain("Componente inválido para kit.");
        (await SaveKitAsync(owner, outro, (motor, 1m))).StatusCode.Should().Be(HttpStatusCode.OK);

        // CA 3: item com saldo não vira kit (409).
        var comSaldo = await SaveKitAsync(owner, motor, (outro, 1m));
        comSaldo.StatusCode.Should().BeOneOf(HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity);

        // CA 11: desligar tira a marca do item no Estoque.
        (await SaveKitAsync(owner, outro)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await WithDbAsync(db => db.Items.Where(i => i.Id == ItemOf(outro)).Select(i => i.IsKit).SingleAsync())).Should().BeFalse();
        (await WithDbAsync(db => db.Items.Where(i => i.Id == ItemOf(kit)).Select(i => i.IsKit).SingleAsync())).Should().BeTrue();

        // CA 11: versão antiga dá 409.
        var stale = await owner.PutAsJsonAsync($"/api/v1/catalog/products/{kit}/kit", new { isKit = true, components = new[] { new { itemId = ItemOf(motor), quantity = 2m } }, version = 1u });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Revisão B1: item de kit ou componente de kit não muda de tipo nem é inativado (409).
        var inactivate = await owner.PostAsJsonAsync($"/api/v1/inventory/items/{ItemOf(kit)}/inactivate", new { });
        (await inactivate.Content.ReadAsStringAsync()).Should().Contain("item_in_kit");

        // CA 12: produto inexistente 404.
        (await owner.GetAsync($"/api/v1/catalog/products/{Guid.NewGuid()}/kit")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Revisão M1: a gravação do kit trava a linha do item antes de conferir movimento e saldo. Uma entrada em andamento (com a trava do motor) deixa a
    /// gravação em fila; depois do commit dela, a conferência vê o movimento e recusa (409), em vez de marcar como kit um item com estoque.
    /// </summary>
    [Fact]
    public async Task Kit_gravacao_espera_a_trava_do_item_e_confere_o_movimento_depois()
    {
        var (_, owner) = await OwnerAsync();
        var location = await LocationAsync();
        var motor = await ProductAsync(location, 5, 300m);
        var kit = await ProductAsync();

        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        var transaction = await db.Database.BeginTransactionAsync();
        (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
            .PostAsync(new StockPosting(StockMovementType.Receipt, ItemOf(kit), location, null, 1m, 10m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();

        var saving = SaveKitAsync(owner, kit, (motor, 1m));
        (await Task.WhenAny(saving, Task.Delay(1500))).Should().NotBeSameAs(saving, "a gravação espera a trava do item");
        await transaction.CommitAsync();
        await transaction.DisposeAsync();

        var refused = await saving;
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
        (await refused.Content.ReadAsStringAsync()).Should().Contain("kit_item_has_stock");
        (await WithDbAsync(db => db.Items.Where(i => i.Id == ItemOf(kit)).Select(i => i.IsKit).SingleAsync())).Should().BeFalse();
    }
}
