using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// PRC-03: o orçamento copia a ficha e o preço, no tenant A, que nasce só com o perfil <c>factory</c> (como a Konebras). A política é uma por tenant:
/// cada teste começa do zero (<see cref="ResetAsync"/>) e cria os próprios itens.
/// </summary>
public class QuoteCostSheetTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "a.localhost";
    private const string Base = "/api/v1/quotes";

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static uint Version(JsonElement quote) => quote.GetProperty("version").GetUInt32();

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

    private async Task<HttpClient> OwnerAsync()
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "prc03" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, Host, userId: id, stamp: stamp));
        return client;
    }

    /// <summary>Margem 40%, impostos 6 + comissão 3 + despesas 1 (10% por dentro): custo 100 → sugerido 200.</summary>
    private static async Task ConfigureAsync(HttpClient owner) => await JsonAsync(await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
    {
        costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 6m, commissionPct = 3m, expensesPct = 1m, rounding = "Cent", minMarginPct = (decimal?)null,
        costAlertPct = 5m, version = (uint?)null,
    }));

    private Task<Guid> ItemAsync(ItemType type, decimal averageCost) => WithDbAsync(async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        var item = new BemAqui.Inventory.Domain.Item
        {
            Type = type, Code = "PRC3-" + Guid.NewGuid().ToString("N")[..10], Name = "Item orçamento " + Guid.NewGuid().ToString("N")[..4], UnitId = unit, Ncm = "84313110",
            IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
        };
        item.ApplyAverageCost(averageCost);
        db.Items.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    });

    private Task<int> AverageCostAsync(Guid itemId, decimal averageCost) => WithDbAsync(async db =>
    {
        var item = await db.Items.SingleAsync(i => i.Id == itemId);
        item.ApplyAverageCost(averageCost);
        return await db.SaveChangesAsync();
    });

    /// <summary>Produto do Catálogo ligado ao item, com preço na tabela padrão.</summary>
    private async Task ListPriceAsync(Guid itemId, decimal price)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var defaults = scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.CatalogDefaults>();
        var product = new BemAqui.Catalog.Domain.Product { ItemId = itemId, CategoryId = (await defaults.GeneralCategoryAsync()).Id, SaleName = "Produto PRC-03", CreatedAt = DateTimeOffset.UtcNow };
        db.Products.Add(product);
        db.PriceListItems.Add(new BemAqui.Catalog.Domain.PriceListItem { PriceListId = (await defaults.DefaultPriceListAsync()).Id, ProductId = product.Id, Price = price, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
    }

    private Task<Guid> PositionAsync(decimal hourlyCost) => WithDbAsync(async db =>
    {
        var position = new BemAqui.HR.Domain.JobPosition { Name = "Técnico " + Guid.NewGuid().ToString("N")[..4], MonthlyHours = 220, HourlyCost = hourlyCost, HourlyCostManual = true, IsActive = true };
        db.JobPositions.Add(position);
        await db.SaveChangesAsync();
        return position.Id;
    });

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private static async Task<(Guid Id, JsonElement Quote)> QuoteAsync(HttpClient owner)
    {
        var party = await JsonAsync(await owner.PostAsJsonAsync("/api/v1/parties", new
        {
            kind = "PJ", document = (string?)null, legalName = "Cliente PRC-03 " + Guid.NewGuid().ToString("N")[..6], roles = new[] { "Customer" },
        }), HttpStatusCode.Created);
        var quote = await JsonAsync(await owner.SendAsync(Post(Base, new { partyId = party.GetProperty("id").GetGuid(), contactId = (Guid?)null, siteAddressId = (Guid?)null })),
            HttpStatusCode.Created);
        return (quote.GetProperty("id").GetGuid(), quote);
    }

    private static async Task<JsonElement> AddAsync(HttpClient owner, Guid quoteId, uint version, Guid itemId, decimal quantity = 1m, decimal? price = null) =>
        await JsonAsync(await owner.PostAsJsonAsync($"{Base}/{quoteId}/items", new
        {
            kind = "Product", itemId, description = "Linha PRC-03", quantity, unitPrice = price, resetPrice = false, version,
        }));

    private static JsonElement Last(JsonElement quote) => quote.GetProperty("items").EnumerateArray().Last();

    private static async Task<JsonElement> CostOfAsync(HttpClient owner, Guid quoteId, Guid quoteItemId) =>
        (await JsonAsync(await owner.GetAsync($"{Base}/{quoteId}/costs"))).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("itemId").GetGuid() == quoteItemId);

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact]
    public async Task Regressao_fabrica_sem_politica_o_orcamento_fica_como_antes()
    {
        await ResetAsync();
        var owner = await OwnerAsync();
        var item = await ItemAsync(ItemType.Merchandise, 100m);
        await ListPriceAsync(item, 250m);
        var (id, quote) = await QuoteAsync(owner);

        quote = await AddAsync(owner, id, Version(quote), item);
        var line = Last(quote);
        line.GetProperty("unitPrice").GetDecimal().Should().Be(0m, "sem política nada é copiado nem a tabela é lida (CA 1)");
        line.GetProperty("priceOverridden").GetBoolean().Should().BeFalse();
        Text(line, "priceSource").Should().BeNull();

        var cost = await CostOfAsync(owner, id, line.GetProperty("id").GetGuid());
        cost.GetProperty("unitCost").GetDecimal().Should().Be(0m);
        cost.GetProperty("lines").GetArrayLength().Should().Be(0);
        Text(cost, "costOrigin").Should().BeNull();
        cost.GetProperty("taxPct").ValueKind.Should().Be(JsonValueKind.Null);
        (await WithDbAsync(db => db.QuoteItemCosts.CountAsync(c => c.QuoteItemId == line.GetProperty("id").GetGuid()))).Should().Be(0);
        (await JsonAsync(await owner.GetAsync($"{Base}/{id}/refresh-costs"))).GetProperty("lines").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Copia_a_ficha_o_proprio_item_a_tabela_e_a_origem_do_preco()
    {
        await ResetAsync();
        var owner = await OwnerAsync();
        await ConfigureAsync(owner);
        var component = await ItemAsync(ItemType.Component, 100m);
        var finished = await ItemAsync(ItemType.Finished, 0m);
        var merchandise = await ItemAsync(ItemType.Merchandise, 50m);
        var position = await PositionAsync(50m);
        await ListPriceAsync(merchandise, 99.90m);
        await JsonAsync(await owner.PutAsJsonAsync($"/api/v1/pricing/items/{finished}/cost-sheet", new
        {
            lines = new object[]
            {
                new { costType = "Material", description = (string?)null, itemId = component, workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity = 2m, unitCost = (decimal?)null },
                new { costType = "Labor", description = (string?)null, itemId = (Guid?)null, workCenterId = (Guid?)null, positionId = position, partyId = (Guid?)null, quantity = 1m, unitCost = (decimal?)null },
                new { costType = "Freight", description = (string?)null, itemId = (Guid?)null, workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity = 1m, unitCost = (decimal?)10m },
            },
            version = (uint?)null,
        }));
        var (id, quote) = await QuoteAsync(owner);

        // CA 3: sem ficha, "o próprio item" pelo custo médio; sugerido com as despesas por dentro (100 ÷ (1 − 0,5) = 200).
        quote = await AddAsync(owner, id, Version(quote), component);
        var own = Last(quote);
        own.GetProperty("unitPrice").GetDecimal().Should().Be(200m);
        Text(own, "priceSource").Should().Be("Suggested");
        own.TryGetProperty("unitCost", out _).Should().BeFalse("a linha do orçamento não leva custo (CA 9)");
        var ownCost = await CostOfAsync(owner, id, own.GetProperty("id").GetGuid());
        Text(ownCost, "costOrigin").Should().Be("OwnItem");
        ownCost.GetProperty("pct").GetDecimal().Should().Be(40m);
        ownCost.GetProperty("taxPct").GetDecimal().Should().Be(6m);
        ownCost.GetProperty("lines")[0].GetProperty("itemId").GetGuid().Should().Be(component);
        Text(ownCost.GetProperty("lines")[0], "costSource").Should().Be("AverageCost");

        // CA 2: a ficha salva (versão 1) vira a composição: 2 × 100 + 1 h × 50 + 10 = 260 → 520.
        quote = await AddAsync(owner, id, Version(quote), finished);
        var copied = Last(quote);
        copied.GetProperty("unitPrice").GetDecimal().Should().Be(520m);
        var sheetCost = await CostOfAsync(owner, id, copied.GetProperty("id").GetGuid());
        Text(sheetCost, "costOrigin").Should().Be("CostSheet");
        sheetCost.GetProperty("costSheetRevision").GetInt32().Should().Be(1);
        sheetCost.GetProperty("unitCost").GetDecimal().Should().Be(260m);
        sheetCost.GetProperty("lines").EnumerateArray().Select(l => Text(l, "costSource")).Should().BeEquivalentTo("AverageCost", "HourlyCost", "Value");

        // CA 5 e 6: a tabela vence a ficha; salvar sem mudar o preço mantém a origem; "Usar sugerido" troca.
        quote = await AddAsync(owner, id, Version(quote), merchandise);
        var listed = Last(quote);
        listed.GetProperty("unitPrice").GetDecimal().Should().Be(99.90m);
        Text(listed, "priceSource").Should().Be("PriceList");
        (await CostOfAsync(owner, id, listed.GetProperty("id").GetGuid())).GetProperty("suggestedPrice").GetDecimal().Should().Be(100m);
        var listedId = listed.GetProperty("id").GetGuid();
        quote = await JsonAsync(await owner.PutAsJsonAsync($"{Base}/{id}/items/{listedId}", new
        {
            kind = "Product", itemId = merchandise, description = "Linha PRC-03 renomeada", quantity = 2m, unitPrice = 99.90m, resetPrice = false, version = Version(quote),
        }));
        Text(quote.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == listedId), "priceSource").Should().Be("PriceList");
        quote = await JsonAsync(await owner.PutAsJsonAsync($"{Base}/{id}/items/{listedId}", new
        {
            kind = "Product", itemId = merchandise, description = "Linha PRC-03", quantity = 2m, unitPrice = (decimal?)null, resetPrice = true, version = Version(quote),
        }));
        var reset = quote.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == listedId);
        reset.GetProperty("unitPrice").GetDecimal().Should().Be(100m);
        Text(reset, "priceSource").Should().Be("Suggested");

        // Preço digitado ao escolher o item: "Digitado à mão".
        quote = await AddAsync(owner, id, Version(quote), merchandise, price: 80m);
        Text(Last(quote), "priceSource").Should().Be("Manual");

        // CA 4: despesas % editáveis na composição; a soma que não deixa preço é recusada.
        var bad = await owner.PutAsJsonAsync($"{Base}/{id}/items/{own.GetProperty("id").GetGuid()}/costs", new
        {
            lines = Array.Empty<object>(), pct = 40m, version = Version(quote), taxPct = 30m, commissionPct = 20m, expensesPct = 10m,
        });
        bad.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await bad.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Atualizar_custos_olha_o_material_e_a_aprovacao_leva_as_despesas_ao_orcado()
    {
        await ResetAsync();
        var owner = await OwnerAsync();
        await ConfigureAsync(owner);
        var component = await ItemAsync(ItemType.Component, 100m);
        var merchandise = await ItemAsync(ItemType.Merchandise, 50m);
        await ListPriceAsync(merchandise, 99.90m);
        var (id, quote) = await QuoteAsync(owner);
        quote = await AddAsync(owner, id, Version(quote), component, quantity: 2m);
        quote = await AddAsync(owner, id, Version(quote), merchandise, quantity: 2m);

        // CA 7: o custo médio mudou; a prévia lista o material; o preço da tabela não muda e o sugerido acompanha.
        await AverageCostAsync(component, 120m);
        await AverageCostAsync(merchandise, 60m);
        var preview = await JsonAsync(await owner.GetAsync($"{Base}/{id}/refresh-costs"));
        preview.GetProperty("lines").EnumerateArray().Should().HaveCount(2).And.OnlyContain(l => l.GetProperty("costType").GetString() == "Material");
        await JsonAsync(await owner.SendAsync(Post($"{Base}/{id}/refresh-costs", new { version = Version(quote) })));
        quote = await JsonAsync(await owner.GetAsync($"{Base}/{id}"));
        var prices = quote.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("unitPrice").GetDecimal()).ToList();
        prices.Should().Equal(240m, 99.90m);

        // CA 8: aprovar leva as despesas ao orçado (impostos → Tax, comissão e despesas → Other); custo 360 + despesas 67,98.
        var conditions = await owner.PutAsJsonAsync($"{Base}/{id}/conditions", new
        {
            milestones = new[] { new { description = "Sinal", percent = 100m, trigger = "Event", triggerEvent = "Signature", dueDate = (string?)null, daysAfterEvent = 0 } },
            validUntil = Iso(Today.AddDays(15)), version = Version(quote),
        });
        conditions.StatusCode.Should().Be(HttpStatusCode.OK, await conditions.Content.ReadAsStringAsync());
        await WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE commercial.quotes SET delivery_days = 30 WHERE id = {id}"));
        quote = await JsonAsync(await owner.GetAsync($"{Base}/{id}"));
        quote = await JsonAsync(await owner.SendAsync(Post($"{Base}/{id}/send", new { version = Version(quote) })));
        var account = (await JsonAsync(await owner.GetAsync($"{Base}/{id}/approval"))).GetProperty("suggestedRevenueAccountId").GetGuid();
        var approved = await JsonAsync(await owner.SendAsync(Post($"{Base}/{id}/approve", new { signedAt = Iso(Today), revenueAccountId = account, version = Version(quote) })),
            HttpStatusCode.Created);
        var projectId = approved.GetProperty("projectId").GetGuid();
        var budget = (await WithDbAsync(db => db.ProjectBudgets.Where(b => b.ProjectId == projectId).ToListAsync())).ToDictionary(b => b.CostType.ToString(), b => b.BudgetedAmount);
        budget.Should().BeEquivalentTo(new Dictionary<string, decimal> { ["Material"] = 360m, ["Tax"] = 40.79m, ["Other"] = 27.19m });
        var contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{approved.GetProperty("contractId").GetGuid()}"));
        contract.GetProperty("totalValue").GetDecimal().Should().Be(679.80m, "o valor do contrato é o preço, sem mudança");
    }
}
