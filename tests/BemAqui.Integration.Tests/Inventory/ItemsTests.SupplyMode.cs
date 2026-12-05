using System.Net;
using System.Net.Http.Json;
using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Inventory;

/// <summary>CFG-05a: "Como é suprido" no item (Comprado x Fabricado), filtro, lote com prévia e auditoria. Vale com o configurador desligado.</summary>
public partial class ItemsTests
{
    private const string ItemsUrl = "/api/v1/inventory/items";

    private async Task<T> WithTenantDbAsync<T>(Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync();
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    /// <summary>CA 1: item sem o campo nasce Comprado, de todos os tipos, e a coluna aceita só Buy ou Make; nada mais muda.</summary>
    [Fact]
    public async Task Todo_item_existente_fica_Comprado_e_a_coluna_tem_CHECK()
    {
        var unit = await UnitIdAsync();
        var ids = new List<Guid>();
        foreach (var type in new[] { "RawMaterial", "Component", "Finished", "Consumable", "Service", "Merchandise" })
        {
            var id = Guid.CreateVersion7();
            ids.Add(id);
            // Insert sem a coluna nova: é o que a migration faz com as linhas que já existem (DEFAULT 'Buy').
            await WithTenantDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO inventory.items (id, type, code, name, search_text, unit_id, origin, min_stock, tracks_lot, tracks_serial, average_cost, is_active, is_kit, is_recurring, created_at, is_deleted) VALUES ({id}, {type}, {Code("MIG")}, 'Item antigo', 'item antigo', {unit}, 0, 0, false, false, 0, true, false, false, now(), false)"));
        }

        var modes = await WithTenantDbAsync(db => db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => i.SupplyMode).ToListAsync());
        modes.Should().HaveCount(ids.Count).And.OnlyContain(m => m == SupplyMode.Buy, "o padrão não muda o comportamento de ninguém (opção B)");

        var bad = async () => await WithTenantDbAsync(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE inventory.items SET supply_mode = 'Other' WHERE id = {ids[0]}"));
        await bad.Should().ThrowAsync<Exception>("CHECK ck_items_supply_mode");
    }

    /// <summary>CA 2 e 4: o item novo sem o campo é Comprado; editar para Fabricado grava, audita antes e depois e o contrato devolve; Serviço não muda.</summary>
    [Fact]
    public async Task Editar_Como_e_suprido_grava_audita_e_o_contrato_devolve()
    {
        var warehouse = await ActorAsync("warehouse");
        var unit = await UnitIdAsync();
        var id = await CreatedAsync(await warehouse.PostAsJsonAsync(ItemsUrl, Item(unit, type: "Component")));
        (await JsonAsync(await warehouse.GetAsync($"{ItemsUrl}/{id}"))).GetProperty("supplyMode").GetString().Should().Be("Buy");

        var body = Item(unit, type: "Component");
        body["code"] = (await JsonAsync(await warehouse.GetAsync($"{ItemsUrl}/{id}"))).GetProperty("code").GetString();
        // Sem o campo no corpo (cliente antigo): fica como está.
        (await warehouse.PutAsJsonAsync($"{ItemsUrl}/{id}", body)).StatusCode.Should().Be(HttpStatusCode.OK);
        body["supplyMode"] = "Make";
        var saved = await warehouse.PutAsJsonAsync($"{ItemsUrl}/{id}", body);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await JsonAsync(saved)).GetProperty("supplyMode").GetString().Should().Be("Make");

        await using var scope = await ScopeAsync();
        (await scope.ServiceProvider.GetRequiredService<IItems>().FindAsync([id])).Single().SupplyMode.Should().Be(SupplyMode.Make);
        var audit = await WithTenantDbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == nameof(Item) && a.EntityId == id.ToString()).ToListAsync());
        audit.Should().Contain(a => a.Changes != null && a.Changes.Contains("supplyMode") && a.Changes.Contains("Make") && a.Changes.Contains("Buy"));
        (await WithTenantDbAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.Type == typeof(ItemSupplyModeChanged).FullName).ToListAsync())).Count(m => m.Payload.Contains(id.ToString())).Should().Be(1);

        var service = await CreatedAsync(await warehouse.PostAsJsonAsync(ItemsUrl, Item(unit, type: "Service", ncm: null)));
        var serviceBody = Item(unit, type: "Service", ncm: null);
        serviceBody["code"] = (await JsonAsync(await warehouse.GetAsync($"{ItemsUrl}/{service}"))).GetProperty("code").GetString();
        serviceBody["supplyMode"] = "Make";
        (await JsonAsync(await warehouse.PutAsJsonAsync($"{ItemsUrl}/{service}", serviceBody))).GetProperty("supplyMode").GetString().Should().Be("Buy", "Serviço não tem o campo");
    }

    /// <summary>CA 3 e 12: filtro, prévia sem gravar, lote que grava só o que muda, 422 com a lista de ids e limite de 500.</summary>
    [Fact]
    public async Task Lote_tem_previa_filtro_auditoria_item_a_item_e_recusa_id_invalido()
    {
        var warehouse = await ActorAsync("warehouse");
        var unit = await UnitIdAsync();
        var a = await CreatedAsync(await warehouse.PostAsJsonAsync(ItemsUrl, Item(unit, type: "Component")));
        var b = await CreatedAsync(await warehouse.PostAsJsonAsync(ItemsUrl, Item(unit, type: "Component")));

        var preview = await JsonAsync(await warehouse.PostAsJsonAsync($"{ItemsUrl}/supply-mode/preview", new { itemIds = new[] { a, b }, supplyMode = "Make" }));
        preview.GetProperty("willChange").GetInt32().Should().Be(2);
        preview.GetProperty("alreadyThere").GetInt32().Should().Be(0);
        (await JsonAsync(await warehouse.GetAsync($"{ItemsUrl}/{a}"))).GetProperty("supplyMode").GetString().Should().Be("Buy", "a prévia não grava");

        var applied = await JsonAsync(await warehouse.PostAsJsonAsync($"{ItemsUrl}/supply-mode", new { itemIds = new[] { a, b }, supplyMode = "Make" }));
        applied.GetProperty("changed").GetInt32().Should().Be(2);
        var again = await JsonAsync(await warehouse.PostAsJsonAsync($"{ItemsUrl}/supply-mode", new { itemIds = new[] { a, b }, supplyMode = "Make" }));
        again.GetProperty("changed").GetInt32().Should().Be(0);

        var entries = await WithTenantDbAsync(db => db.AuditEntries.AsNoTracking().Where(x => x.Entity == nameof(Item) && (x.EntityId == a.ToString() || x.EntityId == b.ToString())).ToListAsync());
        entries.Where(x => x.Changes != null && x.Changes.Contains("Make")).Select(x => x.EntityId).Distinct().Should().HaveCount(2, "a auditoria é item a item");

        var list = await JsonAsync(await warehouse.GetAsync($"{ItemsUrl}?supplyMode=Make&pageSize=100"));
        var listed = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        listed.Should().Contain([a, b]);
        list.GetProperty("items").EnumerateArray().Should().OnlyContain(i => i.GetProperty("supplyMode").GetString() == "Make");

        var missing = Guid.CreateVersion7();
        var bad = await warehouse.PostAsJsonAsync($"{ItemsUrl}/supply-mode", new { itemIds = new[] { a, missing }, supplyMode = "Buy" });
        bad.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await bad.Content.ReadAsStringAsync()).Should().Contain(missing.ToString());
        (await JsonAsync(await warehouse.GetAsync($"{ItemsUrl}/{a}"))).GetProperty("supplyMode").GetString().Should().Be("Make", "o lote com id inválido não grava nada");

        var tooMany = await warehouse.PostAsJsonAsync($"{ItemsUrl}/supply-mode/preview", new { itemIds = Enumerable.Range(0, 501).Select(_ => Guid.CreateVersion7()).ToArray(), supplyMode = "Make" });
        tooMany.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }
}
