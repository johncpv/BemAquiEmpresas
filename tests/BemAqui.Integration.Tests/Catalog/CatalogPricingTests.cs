using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Catalog;

/// <summary>
/// CAT-08: o produto do Catálogo usa a formação de preço da Precificação. O tenant A recebe o perfil Comércio (o catálogo é oculto para a
/// fábrica). A política é uma por tenant e a classe divide o banco: cada teste começa sem política (<see cref="ResetAsync"/>) e cria os próprios
/// produtos.
/// </summary>
public class CatalogPricingTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "a.localhost";
    private const string Products = "/api/v1/catalog/products";
    private bool _retail;

    private static string Suggestion(Guid product) => $"{Products}/{product}/price-suggestion";

    private static string Apply(Guid product) => $"{Products}/{product}/apply-suggested";

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> WithDbAsync<T>(Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync();
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    /// <summary>Sem política (e sem o que ela gravou): o estado da Konebras e do PDV antes de configurar.</summary>
    private Task<int> ResetAsync() => WithDbAsync(async db =>
    {
        await db.ItemPrices.ExecuteDeleteAsync();
        await db.CostSheetLines.ExecuteDeleteAsync();
        await db.CostSheets.ExecuteDeleteAsync();
        await db.PricingCategoryRules.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.PricingPolicies.ExecuteDeleteAsync();
        return 0;
    });

    private async Task RetailAsync()
    {
        if (_retail)
        {
            return;
        }

        await using var scope = tenancy.Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>();
        (await service.ApplyProfileAsync(tenancy.TenantA.Id, BusinessProfileCatalog.Retail, "counter", null)).IsSuccess.Should().BeTrue();
        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        _retail = true;
    }

    /// <summary>Proprietário (<c>owner</c>) ou um grupo com as permissões dadas ("catalog.view,pricing.view").</summary>
    private async Task<HttpClient> ActorAsync(string grants)
    {
        await RetailAsync();
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "cat08" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            Guid groupId;
            if (grants == "owner")
            {
                groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var group = new Group { Name = "CAT-08 " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(group);
                var pairs = grants.Split(',').Select(g => g.Split('.')).ToList();
                db.GroupModules.AddRange(pairs.Select(p => p[0]).Distinct().Select(m => new GroupModule { GroupId = group.Id, ModuleCode = m, Enabled = true }));
                db.GroupPermissions.AddRange(pairs.Select(p => new GroupGrant { GroupId = group.Id, ModuleCode = p[0], Action = p[1] }));
                groupId = group.Id;
            }

            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, Host, userId: id, stamp: stamp));
        return client;
    }

    /// <summary>Margem 40%, despesas 10% por dentro, margem mínima 15%: custo 100 → sugerido 200 (como na PRC-02).</summary>
    private static async Task ConfigureAsync(HttpClient owner)
    {
        var saved = await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
        {
            costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 6m, commissionPct = 3m, expensesPct = 1m, rounding = "Cent", minMarginPct = 15m,
            costAlertPct = 5m, version = (uint?)null,
        });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }

    /// <summary>Produto novo (item de revenda criado junto) com o preço dado e o custo médio do item ajustado no banco.</summary>
    private async Task<(Guid Id, Guid ItemId)> ProductAsync(HttpClient owner, decimal? price, decimal averageCost, Guid? categoryId = null)
    {
        var unit = (await owner.GetFromJsonAsync<JsonElement>("/api/v1/catalog/units")).EnumerateArray().First(u => u.GetProperty("code").GetString() == "UN").GetProperty("id").GetGuid();
        var created = await owner.PostAsJsonAsync(Products, new
        {
            saleName = "Produto CAT-08 " + Guid.NewGuid().ToString("N")[..6], categoryId, itemId = (Guid?)null, newItem = new { code = (string?)null, unitId = unit, ncm = (string?)null },
            plu = (string?)null, isWeighable = false, sellablePos = true, sellableOnline = false, price, barcodes = Array.Empty<object>(),
        });
        var body = await created.Content.ReadAsStringAsync();
        created.StatusCode.Should().Be(HttpStatusCode.Created, body);
        var product = JsonDocument.Parse(body).RootElement;
        var itemId = product.GetProperty("itemId").GetGuid();
        await WithDbAsync(async db =>
        {
            var item = await db.Items.SingleAsync(i => i.Id == itemId);
            item.ApplyAverageCost(averageCost);
            return await db.SaveChangesAsync();
        });
        return (product.GetProperty("id").GetGuid(), itemId);
    }

    private Task<(long Version, int Changes)> PriceStateAsync(Guid product) => WithDbAsync(async db =>
        (await db.PriceLists.Where(l => l.IsDefault).Select(l => l.Version).SingleAsync(), await db.PriceChanges.CountAsync(c => c.ProductId == product)));

    [Fact]
    public async Task Regressao_sem_politica_o_catalogo_funciona_como_hoje()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var category = await owner.PostAsJsonAsync("/api/v1/catalog/categories", new
        {
            name = "Bebidas CAT-08 " + Guid.NewGuid().ToString("N")[..4], parentId = (Guid?)null, sortOrder = 0, defaultMarginPercent = 50m, defaultMarkupPercent = (decimal?)null,
        });
        category.IsSuccessStatusCode.Should().BeTrue(await category.Content.ReadAsStringAsync());
        var (product, _) = await ProductAsync(owner, 10m, 4m, (await JsonAsync(category)).GetProperty("id").GetGuid());
        var before = await PriceStateAsync(product);

        var get = await owner.GetAsync(Suggestion(product));
        get.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(get)).Should().Be("pricing_not_configured");
        var apply = await owner.PostAsJsonAsync(Apply(product), new { priceListId = (Guid?)null, expectedPrice = 8m });
        apply.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(apply)).Should().Be("pricing_not_configured");

        (await PriceStateAsync(product)).Should().Be(before, "nada de preço, versão ou histórico sem política");
        var detail = await owner.GetFromJsonAsync<JsonElement>($"{Products}/{product}");
        detail.GetProperty("price").GetDecimal().Should().Be(10m);
        detail.GetProperty("cost").GetProperty("suggestedPrice").GetDecimal().Should().Be(8m, "sem política, o sugerido pela margem da categoria continua (4 ÷ 0,5)");
    }

    [Fact]
    public async Task Ficha_no_produto_e_aplicar_sugerido_grava_pela_tabela_com_versao_historico_e_evento()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var category = await owner.PostAsJsonAsync("/api/v1/catalog/categories", new
        {
            name = "Mercearia CAT-08 " + Guid.NewGuid().ToString("N")[..4], parentId = (Guid?)null, sortOrder = 0, defaultMarginPercent = 30m, defaultMarkupPercent = (decimal?)null,
        });
        category.IsSuccessStatusCode.Should().BeTrue(await category.Content.ReadAsStringAsync());
        var (product, itemId) = await ProductAsync(owner, 120m, 100m, (await JsonAsync(category)).GetProperty("id").GetGuid());
        await ConfigureAsync(owner);

        var view = await owner.GetFromJsonAsync<JsonElement>(Suggestion(product));
        view.GetProperty("itemId").GetGuid().Should().Be(itemId);
        view.GetProperty("currentPrice").GetDecimal().Should().Be(120m);
        view.GetProperty("referenceCost").GetDecimal().Should().Be(100m, "revenda sem ficha entra pelo próprio custo médio");
        view.GetProperty("suggestedPrice").GetDecimal().Should().Be(200m);
        view.GetProperty("sheetRevision").ValueKind.Should().Be(JsonValueKind.Null);
        var minimum = view.GetProperty("minimumPrice").GetDecimal();
        minimum.Should().BeInRange(120.01m, 199.99m);
        view.GetProperty("currentMarginPct").GetDecimal().Should().Be(6.6667m, "(120 − 100 − 12) ÷ 120");
        view.GetProperty("suggestedMarginPct").GetDecimal().Should().Be(40m);
        view.GetProperty("variablePct").GetDecimal().Should().Be(10m);
        view.GetProperty("marginTone").GetString().Should().Be("Crit", "120 está abaixo do mínimo");

        var detail = await owner.GetStringAsync($"{Products}/{product}");
        var cost = JsonDocument.Parse(detail).RootElement.GetProperty("cost");
        (!cost.TryGetProperty("suggestedPrice", out var byCategory) || byCategory.ValueKind == JsonValueKind.Null)
            .Should().BeTrue("com a política, a margem da categoria do Catálogo deixa de calcular");

        var before = await PriceStateAsync(product);
        var stale = await owner.PostAsJsonAsync(Apply(product), new { priceListId = (Guid?)null, expectedPrice = 199m });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(stale);
        Code(problem).Should().Be("suggested_price_changed");
        problem.GetProperty("detail").GetString().Should().Contain("R$ 200,00");
        (await PriceStateAsync(product)).Should().Be(before);

        var applied = await owner.PostAsJsonAsync(Apply(product), new { priceListId = (Guid?)null, expectedPrice = 200m });
        applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        var after = await JsonAsync(applied);
        after.GetProperty("price").GetDecimal().Should().Be(200m);
        after.GetProperty("priceListVersion").GetInt64().Should().Be(before.Version + 1);
        (await PriceStateAsync(product)).Should().Be((before.Version + 1, before.Changes + 1));
        var last = (await owner.GetFromJsonAsync<JsonElement>($"{Products}/{product}/price-history"))[0];
        (last.GetProperty("previousPrice").GetDecimal(), last.GetProperty("newPrice").GetDecimal()).Should().Be((120m, 200m));

        await using (var scope = await ScopeAsync())
        {
            var outbox = (await scope.ServiceProvider.GetRequiredService<BemAquiDbContext>().OutboxMessages.AsNoTracking()
                .Where(m => m.Type.EndsWith(nameof(PriceChanged))).ToListAsync()).Where(m => m.Payload.Contains(product.ToString(), StringComparison.Ordinal)).ToList();
            outbox.Select(m => JsonDocument.Parse(m.Payload).RootElement).Should().ContainSingle(p => p.GetProperty("NewPrice").GetDecimal() == 200m);
        }

        var again = await owner.PostAsJsonAsync(Apply(product), new { priceListId = (Guid?)null, expectedPrice = 200m });
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        (await PriceStateAsync(product)).Should().Be((before.Version + 1, before.Changes + 1), "o mesmo preço não gera versão nova");
        var now = await owner.GetFromJsonAsync<JsonElement>(Suggestion(product));
        now.GetProperty("marginTone").GetString().Should().Be("Ok");
    }

    [Fact]
    public async Task Sem_custo_de_referencia_nao_ha_sugerido_nem_aplicar()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var (product, _) = await ProductAsync(owner, 15m, 0m);
        await ConfigureAsync(owner);

        var view = await owner.GetFromJsonAsync<JsonElement>(Suggestion(product));
        view.GetProperty("referenceCost").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("suggestedPrice").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("currentMarginPct").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("marginTone").GetString().Should().Be("None");

        var before = await PriceStateAsync(product);
        var apply = await owner.PostAsJsonAsync(Apply(product), new { priceListId = (Guid?)null, expectedPrice = 15m });
        apply.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Code(await JsonAsync(apply)).Should().Be("no_suggested_price");
        (await PriceStateAsync(product)).Should().Be(before);
    }

    [Fact]
    public async Task Seguranca_custo_so_com_pricing_view_aplicar_so_com_edit_price_e_idor()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var (product, _) = await ProductAsync(owner, 120m, 100m);
        await ConfigureAsync(owner);
        var before = await PriceStateAsync(product);

        var noPricing = await ActorAsync("catalog.view,catalog.view_cost,catalog.edit_price");
        var hidden = await noPricing.GetAsync(Suggestion(product));
        hidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(hidden)).Should().Be("forbidden");
        (await noPricing.GetAsync(Suggestion(Guid.NewGuid()))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "sem permissão, nem se sabe se o produto existe");
        (await noPricing.PostAsJsonAsync(Apply(product), new { priceListId = (Guid?)null, expectedPrice = 200m })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var viewer = await ActorAsync("catalog.view,pricing.view");
        (await viewer.GetAsync(Suggestion(product))).StatusCode.Should().Be(HttpStatusCode.OK);
        var denied = await viewer.PostAsJsonAsync(Apply(product), new { priceListId = (Guid?)null, expectedPrice = 200m });
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PriceStateAsync(product)).Should().Be(before, "ninguém sem as duas permissões grava");

        var missing = await owner.GetAsync(Suggestion(Guid.NewGuid()));
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Code(await JsonAsync(missing)).Should().Be("product_not_found");
        var badList = await owner.GetAsync($"{Suggestion(product)}?priceListId={Guid.NewGuid()}");
        badList.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(badList)).GetProperty("errors").TryGetProperty("priceListId", out _).Should().BeTrue();
    }
}
