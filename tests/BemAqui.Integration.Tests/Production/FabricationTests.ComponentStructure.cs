using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Production;

/// <summary>
/// CFG-05b Parte A: estrutura padrão também para o item marcado Fabricado (conjunto), com o ciclo e a ficha de custo em dois níveis, o aviso ao item
/// que deixa de ser Fabricado e a regressão do produto acabado. Classe própria: a política de preço é uma por tenant.
/// </summary>
public sealed class FabricationComponentStructureTests(TenancyFixture tenancy) : FabricationTestBase(tenancy), IClassFixture<TenancyFixture>
{
    private const string Standard = "/api/v1/engineering/standard-boms";

    private async Task<Guid> MadeAsync(string name, ItemType type = ItemType.Component)
    {
        var id = await MaterialAsync(name, type, "UN");
        await SupplyAsync(id, SupplyMode.Make);
        return id;
    }

    private async Task SupplyAsync(Guid item, SupplyMode mode)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IInventoryDb>();
        await db.Items.Where(i => i.Id == item).ExecuteUpdateAsync(s => s.SetProperty(i => i.SupplyMode, mode));
    }

    private static async Task<JsonElement> ReleasedStandardAsync(HttpClient client, Guid item, params object[] lines)
    {
        var created = await client.SendAsync(Post(Standard, new { itemId = item, copyFromBomId = (Guid?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var bom = await JsonAsync(created);
        bom = await OkAsync(await client.PutAsJsonAsync($"{Standard}/{bom.GetProperty("id").GetGuid()}", new { lines, version = Version(bom) }));
        return await OkAsync(await client.PostAsJsonAsync($"{Standard}/{bom.GetProperty("id").GetGuid()}/release", new { version = Version(bom) }));
    }

    [Fact]
    public async Task Item_fabricado_tem_estrutura_e_item_comprado_que_nao_e_acabado_continua_recusado()
    {
        var (_, engineer) = await ActorAsync("engineering");
        var cabin = await MadeAsync("Cabine conjunto A1");
        var bought = await MaterialAsync("Chapa comprada A1", ItemType.Component, "UN");
        var service = await MaterialAsync("Serviço A1", ItemType.Service, "UN");
        await SupplyAsync(service, SupplyMode.Make);

        // A-1: o componente Fabricado aparece em "Nova estrutura padrão" e é aceito como o produto acabado.
        var options = await OkAsync(await engineer.GetAsync($"{Standard}/product-options?q=A1"));
        options.EnumerateArray().Select(o => o.GetProperty("id").GetGuid()).Should().Contain(cabin).And.NotContain(bought).And.NotContain(service);
        (await engineer.SendAsync(Post(Standard, new { itemId = cabin, copyFromBomId = (Guid?)null }))).StatusCode.Should().Be(HttpStatusCode.Created);

        foreach (var refused in new[] { bought, service })
        {
            var response = await engineer.SendAsync(Post(Standard, new { itemId = refused, copyFromBomId = (Guid?)null }));
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await response.Content.ReadAsStringAsync()).Should().Contain("Só item fabricado tem estrutura padrão");
        }

        // A-2: produto acabado Comprado (como ficaram as estruturas antigas pela migration da CFG-05a) é aceito pelo tipo.
        var product = await ProductAsync("Elevador A2");
        await SupplyAsync(product, SupplyMode.Buy);
        var steel = await MaterialAsync("Chapa A2");
        var released = await ReleasedStandardAsync(engineer, product, BomLine(steel, 1m));
        released.GetProperty("status").GetString().Should().Be("Released");
        (await engineer.GetAsync($"{Standard}/items/{product}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Ciclo_indireto_cobre_os_conjuntos_e_a_ficha_soma_o_conjunto_pela_estrutura_dele()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, engineer) = await ActorAsync("engineering");

        // A-3, ciclo: porta de cabine → elevador; cabine → porta; o elevador com a cabine leva de volta a ele mesmo.
        var top = await ProductAsync("Elevador ciclo A3");
        var cabin = await MadeAsync("Cabine ciclo A3");
        var door = await MadeAsync("Porta de cabine A3");
        await ReleasedStandardAsync(engineer, door, BomLine(top, 1m));
        await ReleasedStandardAsync(engineer, cabin, BomLine(door, 1m));
        var created = await engineer.SendAsync(Post(Standard, new { itemId = top, copyFromBomId = (Guid?)null }));
        var bom = await JsonAsync(created);
        bom = await OkAsync(await engineer.PutAsJsonAsync($"{Standard}/{bom.GetProperty("id").GetGuid()}", new { lines = new[] { BomLine(cabin, 1m) }, version = Version(bom) }));
        var cycle = await engineer.PostAsJsonAsync($"{Standard}/{bom.GetProperty("id").GetGuid()}/release", new { version = Version(bom) });
        cycle.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await cycle.Content.ReadAsStringAsync()).Should().Contain("leva de volta");

        // A-3, custo em dois níveis: a ficha do produto soma a cabine pela estrutura dela (2 × 50).
        var policy = await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
        {
            costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 0m, commissionPct = 0m, expensesPct = 0m, rounding = "Cent", minMarginPct = 15m,
            costAlertPct = 5m, version = (uint?)null,
        });
        policy.StatusCode.Should().Be(HttpStatusCode.OK, await policy.Content.ReadAsStringAsync());
        var steel = await MaterialAsync("Chapa custo A3");
        await ReceiveStockAsync(steel, 10m, 50m);
        var frame = await MadeAsync("Arcada custo A3");
        var product = await ProductAsync("Elevador custo A3");
        await ReleasedStandardAsync(engineer, frame, BomLine(steel, 2m));
        await ReleasedStandardAsync(engineer, product, BomLine(frame, 1m));

        var frameSheet = await OkAsync(await owner.PutAsJsonAsync($"/api/v1/pricing/items/{frame}/cost-sheet", new { lines = Array.Empty<object>(), useStandardBom = true }));
        frameSheet.GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(100m);
        var productSheet = await OkAsync(await owner.PutAsJsonAsync($"/api/v1/pricing/items/{product}/cost-sheet", new { lines = Array.Empty<object>(), useStandardBom = true }));
        productSheet.GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(100m, "o conjunto entra pela estrutura dele");
    }

    [Fact]
    public async Task Item_que_deixa_de_ser_fabricado_avisa_e_mantem_a_estrutura()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, engineer) = await ActorAsync("engineering");
        var panel = await MadeAsync("Quadro A4");
        var wire = await MaterialAsync("Cabo A4");
        await ReleasedStandardAsync(engineer, panel, BomLine(wire, 3m));

        var item = await WithScopeAsync(async sp => await sp.GetRequiredService<IInventoryDb>().Items.AsNoTracking().SingleAsync(i => i.Id == panel));
        var body = new
        {
            type = item.Type, code = item.Code, name = item.Name, unitId = item.UnitId, categoryId = item.CategoryId, ncm = item.Ncm, cest = item.Cest, origin = item.Origin,
            minStock = item.MinStock, tracksLot = item.TracksLot, tracksSerial = item.TracksSerial, warrantyMonths = item.WarrantyMonths, supplyMode = "Buy",
        };
        var saved = await owner.PutAsJsonAsync($"/api/v1/inventory/items/{panel}", body);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var detail = await JsonAsync(saved);
        detail.GetProperty("supplyMode").GetString().Should().Be("Buy");
        detail.GetProperty("notice").GetString().Should().StartWith("Este item tem estrutura padrão");

        // A estrutura fica e continua abrindo; o item só deixa de ser oferecido para estrutura nova.
        var view = await OkAsync(await engineer.GetAsync($"{Standard}/items/{panel}"));
        view.GetProperty("released").GetProperty("lines").GetArrayLength().Should().Be(1);
        var options = await OkAsync(await engineer.GetAsync($"{Standard}/product-options?q=A4"));
        options.EnumerateArray().Select(o => o.GetProperty("id").GetGuid()).Should().NotContain(panel);

        // Voltar a Comprado sem estrutura não avisa nada.
        var plain = await MadeAsync("Porta sem estrutura A4");
        var other = await WithScopeAsync(async sp => await sp.GetRequiredService<IInventoryDb>().Items.AsNoTracking().SingleAsync(i => i.Id == plain));
        var quiet = await JsonAsync(await owner.PutAsJsonAsync($"/api/v1/inventory/items/{plain}", body with { code = other.Code, name = other.Name }));
        (quiet.TryGetProperty("notice", out var none) ? none.ValueKind : JsonValueKind.Null).Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Regressao_sem_item_fabricado_a_busca_e_a_mensagem_sao_as_de_antes()
    {
        var (_, engineer) = await ActorAsync("engineering");
        var product = await ProductAsync("Elevador A5 regressão");
        var component = await MaterialAsync("Componente A5 comprado", ItemType.Component, "UN");

        var options = await OkAsync(await engineer.GetAsync($"{Standard}/product-options?q=A5"));
        options.EnumerateArray().Select(o => o.GetProperty("id").GetGuid()).Should().Contain(product).And.NotContain(component);
        (await engineer.GetAsync($"{Standard}/items/{component}")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await engineer.GetAsync($"{Standard}?q=A5")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
