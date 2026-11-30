using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Pricing;

/// <summary>
/// PRC-02: ficha de custo do item no tenant A, que nasce só com o perfil <c>factory</c> (como a Konebras). A política é uma por tenant e a classe
/// divide o banco: cada teste começa do zero (<see cref="ResetAsync"/>) e cria os próprios itens.
/// </summary>
public partial class PricingCostSheetTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "a.localhost";
    private const string Policy = "/api/v1/pricing/policy";

    private static string Sheet(Guid item) => $"/api/v1/pricing/items/{item}/cost-sheet";

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<T> WithDbAsync<T>(Func<TenantDbContext, Task<T>> action)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private Task<int> ResetAsync() => WithDbAsync(async db =>
    {
        await db.ItemPrices.ExecuteDeleteAsync();
        await db.CostSheetLines.ExecuteDeleteAsync();
        await db.CostSheets.ExecuteDeleteAsync();
        await db.PricingCategoryRules.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.PricingPolicies.ExecuteDeleteAsync();
        return 0;
    });

    private async Task<HttpClient> ClientAsync(bool owner = true)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "prc02" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        if (owner)
        {
            var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
            await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, Host, userId: id, stamp: stamp));
        return client;
    }

    /// <summary>Margem 40%, impostos 6 + comissão 3 + despesas 1 (10% por dentro), margem mínima 15%: custo 100 → sugerido 200.</summary>
    private static async Task ConfigureAsync(HttpClient owner)
    {
        var saved = await owner.PutAsJsonAsync(Policy, new
        {
            costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 6m, commissionPct = 3m, expensesPct = 1m, rounding = "Cent", minMarginPct = 15m,
            costAlertPct = 5m, version = (uint?)null,
        });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }

    /// <summary>Item direto no banco (o cadastro tem os próprios testes), com o custo médio dado.</summary>
    private Task<Guid> ItemAsync(ItemType type, decimal averageCost = 0m, bool active = true) => WithDbAsync(async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        var item = new BemAqui.Inventory.Domain.Item
        {
            Type = type, Code = "PRC2-" + Guid.NewGuid().ToString("N")[..10], Name = "Item ficha " + Guid.NewGuid().ToString("N")[..4], UnitId = unit, Ncm = "84313110",
            IsActive = active, CreatedAt = DateTimeOffset.UtcNow,
        };
        item.ApplyAverageCost(averageCost);
        db.Items.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    });

    private Task<Guid> PositionAsync(decimal hourlyCost) => WithDbAsync(async db =>
    {
        var position = new BemAqui.HR.Domain.JobPosition { Name = "Técnico " + Guid.NewGuid().ToString("N")[..4], MonthlyHours = 220, HourlyCost = hourlyCost, HourlyCostManual = true, IsActive = true };
        db.JobPositions.Add(position);
        await db.SaveChangesAsync();
        return position.Id;
    });

    private static object Material(Guid item, decimal quantity = 1m, decimal? unitCost = null) =>
        new { costType = "Material", description = (string?)null, itemId = item, workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity, unitCost };

    private static object Labor(Guid position, decimal hours) =>
        new { costType = "Labor", description = (string?)null, itemId = (Guid?)null, workCenterId = (Guid?)null, positionId = position, partyId = (Guid?)null, quantity = hours, unitCost = (decimal?)null };

    private static object Value(string type, decimal value, string? description = null) =>
        new { costType = type, description, itemId = (Guid?)null, workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity = 1m, unitCost = value };

    private static async Task<JsonElement> SaveAsync(HttpClient client, Guid item, object[] lines, uint? version = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.PutAsJsonAsync(Sheet(item), new { lines, version });
        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    private static string? Field(JsonElement problem) => problem.TryGetProperty("errors", out var errors) ? errors.EnumerateObject().First().Name : null;

    [Fact]
    public async Task Regressao_fabrica_sem_politica_a_ficha_responde_409_e_nada_e_gravado()
    {
        await ResetAsync();
        var owner = await ClientAsync();
        var item = await ItemAsync(ItemType.Finished, 50m);
        var before = await (await owner.GetAsync($"/api/v1/inventory/items/{item}")).Content.ReadAsStringAsync();

        var get = await owner.GetAsync(Sheet(item));
        get.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(get)).GetProperty("code").GetString().Should().Be("pricing_not_configured");
        (await owner.PutAsJsonAsync(Sheet(item), new { lines = new[] { Material(item) } })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await owner.PostAsJsonAsync(Sheet(item) + "/preview", new { lines = new[] { Material(item) } })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await WithDbAsync(async db => await db.CostSheets.CountAsync() + await db.CostSheetLines.CountAsync() + await db.ItemPrices.CountAsync())).Should().Be(0);
        (await (await owner.GetAsync($"/api/v1/inventory/items/{item}")).Content.ReadAsStringAsync()).Should().Be(before, "o item do Estoque é o mesmo de antes");
        var me = await JsonAsync(await owner.GetAsync("/api/v1/me/permissions"));
        me.GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("code").GetString() == "pricing").GetProperty("setupPending").GetBoolean()
            .Should().BeTrue("sem política, a aba e o menu ficam fora");
    }

    [Fact]
    public async Task Ficha_proposta_pelo_tipo_sem_gravar_e_revenda_ja_tem_sugerido_pelo_custo_medio()
    {
        await ResetAsync();
        var owner = await ClientAsync();
        await ConfigureAsync(owner);
        var resale = await ItemAsync(ItemType.Merchandise, 100m);
        var service = await ItemAsync(ItemType.Service);

        var view = await JsonAsync(await owner.GetAsync(Sheet(resale)));
        view.GetProperty("saved").GetBoolean().Should().BeFalse();
        var line = view.GetProperty("lines").EnumerateArray().Single();
        line.GetProperty("self").GetBoolean().Should().BeTrue();
        line.GetProperty("source").GetString().Should().Be("AverageCost");
        var result = view.GetProperty("result");
        result.GetProperty("referenceCost").GetDecimal().Should().Be(100m);
        result.GetProperty("suggestedPrice").GetDecimal().Should().Be(200m, "custo 100 ÷ (1 − (10% + 40%))");
        result.GetProperty("marginPct").GetDecimal().Should().Be(40m);

        var labor = await JsonAsync(await owner.GetAsync(Sheet(service)));
        labor.GetProperty("lines").EnumerateArray().Single().GetProperty("costType").GetString().Should().Be("Labor");
        labor.GetProperty("result").GetProperty("referenceCost").ValueKind.Should().Be(JsonValueKind.Null, "sem cargo escolhido, sem custo");
        (await WithDbAsync(async db => await db.CostSheets.CountAsync() + await db.ItemPrices.CountAsync())).Should().Be(0, "ler não grava");
    }

    [Fact]
    public async Task Gravar_usa_custos_vivos_fixado_e_sem_custo_grava_item_prices_versao_auditoria_e_409()
    {
        await ResetAsync();
        var owner = await ClientAsync();
        await ConfigureAsync(owner);
        var finished = await ItemAsync(ItemType.Finished);
        var steel = await ItemAsync(ItemType.RawMaterial, 10m);
        var bolt = await ItemAsync(ItemType.Component);
        var position = await PositionAsync(50m);

        // Parafuso sem custo médio: a ficha fica sem custo de referência (nunca um sugerido baixo).
        var missing = await SaveAsync(owner, finished, [Material(steel, 2m), Material(bolt, 4m), Labor(position, 1.5m)]);
        missing.GetProperty("missingCostLines").GetInt32().Should().Be(1);
        missing.GetProperty("result").GetProperty("suggestedPrice").ValueKind.Should().Be(JsonValueKind.Null);

        // Fixar o custo do parafuso: 2 × 10 + 4 × 0,25 + 1,5 × 50 + frete 4 = 100.
        var saved = await SaveAsync(owner, finished, [Material(steel, 2m), Material(bolt, 4m, 0.25m), Labor(position, 1.5m), Value("Freight", 4m)],
            missing.GetProperty("version").GetUInt32());
        saved.GetProperty("revision").GetInt32().Should().Be(2);
        var lines = saved.GetProperty("lines").EnumerateArray().ToList();
        lines[0].GetProperty("source").GetString().Should().Be("AverageCost");
        lines[1].GetProperty("source").GetString().Should().Be("Fixed");
        lines[1].GetProperty("fixedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        lines[2].GetProperty("source").GetString().Should().Be("HourlyCost");
        saved.GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(100m);
        saved.GetProperty("result").GetProperty("suggestedPrice").GetDecimal().Should().Be(200m);

        var price = await WithDbAsync(db => db.ItemPrices.SingleAsync(p => p.ItemId == finished));
        (price.ReferenceCost, price.SuggestedPrice, price.MarginPct, price.SheetRevision).Should().Be((100m, 200m, 40m, 2));
        price.MinimumPrice.Should().NotBeNull();

        // Custo vivo: mudou o custo médio do aço, a ficha mostra na hora sem regravar.
        await WithDbAsync(db => db.Items.Where(i => i.Id == steel).ExecuteUpdateAsync(s => s.SetProperty(i => i.AverageCost, 12m)));
        (await JsonAsync(await owner.GetAsync(Sheet(finished)))).GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(104m);

        // Versão velha: 409.
        (await owner.PutAsJsonAsync(Sheet(finished), new { lines = new[] { Material(steel) }, version = missing.GetProperty("version").GetUInt32() }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var sheetId = saved.GetProperty("id").GetGuid();
        var history = await JsonAsync(await owner.GetAsync($"/api/v1/audit/CostSheet/{sheetId}"));
        history.GetProperty("items").GetArrayLength().Should().BeGreaterThanOrEqualTo(2, "criada e alterada");
    }

    [Fact]
    public async Task Componente_com_ficha_entra_pelo_custo_de_referencia_e_ciclo_e_recusado()
    {
        await ResetAsync();
        var owner = await ClientAsync();
        await ConfigureAsync(owner);
        var top = await ItemAsync(ItemType.Finished);
        var sub = await ItemAsync(ItemType.Component, 30m);
        var raw = await ItemAsync(ItemType.RawMaterial, 5m);

        await SaveAsync(owner, sub, [Material(raw, 2m), Value("Other", 3m, "Pintura")]); // 13
        var view = await SaveAsync(owner, top, [Material(sub, 2m)]);
        var line = view.GetProperty("lines").EnumerateArray().Single();
        line.GetProperty("source").GetString().Should().Be("Sheet", "o componente com ficha entra pelo custo de referência dele, não pelo custo médio");
        line.GetProperty("unitCost").GetDecimal().Should().Be(13m);
        view.GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(26m);

        var current = await JsonAsync(await owner.GetAsync(Sheet(sub)));
        var cycle = await SaveAsync(owner, sub, [Material(raw, 2m), Material(top, 1m)], current.GetProperty("version").GetUInt32(), HttpStatusCode.UnprocessableEntity);
        Field(cycle).Should().Be("lines[1].itemId");
    }

    [Fact]
    public async Task Seguranca_sem_pricing_view_403_item_de_outro_tenant_404_e_referencia_invalida_422()
    {
        await ResetAsync();
        var owner = await ClientAsync();
        await ConfigureAsync(owner);
        var item = await ItemAsync(ItemType.Finished);
        var inactive = await ItemAsync(ItemType.RawMaterial, 5m, active: false);

        var stranger = await ClientAsync(owner: false);
        (await stranger.GetAsync(Sheet(item))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await stranger.GetAsync("/api/v1/pricing/options/positions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var notFound = await owner.GetAsync(Sheet(Guid.NewGuid()));
        notFound.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await JsonAsync(notFound)).GetProperty("code").GetString().Should().Be("item_not_found");

        Field(await SaveAsync(owner, item, [Material(inactive)], expected: HttpStatusCode.UnprocessableEntity)).Should().Be("lines[0].itemId");
        Field(await SaveAsync(owner, item, [Labor(Guid.NewGuid(), 1m)], expected: HttpStatusCode.UnprocessableEntity)).Should().Be("lines[0].positionId");
        Field(await SaveAsync(owner, item, [Value("Other", 1m)], expected: HttpStatusCode.UnprocessableEntity)).Should().Be("lines[0].description");
        var badPct = await owner.PutAsJsonAsync(Sheet(item), new { lines = new[] { Value("Freight", 1m) }, pct = 95m });
        badPct.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "despesas 10% + margem 95% não deixam preço");
        Field(await JsonAsync(badPct)).Should().Be("pct");
        (await WithDbAsync(db => db.CostSheets.CountAsync())).Should().Be(0);
    }
}
