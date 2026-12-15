using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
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
/// CAT-03a: tabelas por canal, cliente e promoção, derivadas, pelo custo e o resolvedor. O tenant A nasce com a Fábrica e recebe o perfil Comércio
/// (Catálogo e Vendas), então orçamento, pedido e Catálogo convivem. A classe divide o banco: cada teste desativa as tabelas que não são a padrão e
/// desfaz a política (<see cref="ResetAsync"/>), e cria os próprios produtos e clientes.
/// </summary>
public class PriceListsTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "a.localhost";
    private const string Lists = "/api/v1/catalog/price-lists";
    private const string Products = "/api/v1/catalog/products";
    private bool _retail;

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static string Suffix() => Guid.NewGuid().ToString("N")[..6];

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

    /// <summary>Só a "Balcão" ativa, nenhum cliente vinculado e sem política: o estado de quem nunca usou a CAT-03a.</summary>
    private Task<int> ResetAsync() => WithDbAsync(async db =>
    {
        await db.CustomerPriceLists.ExecuteDeleteAsync();
        await db.PriceLists.Where(l => !l.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsActive, false));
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

    /// <summary>Proprietário (<c>owner</c>) ou um grupo com as permissões dadas ("catalog.view,catalog.edit_price").</summary>
    private async Task<HttpClient> ActorAsync(string grants)
    {
        await RetailAsync();
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "cat03a" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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
                var group = new Group { Name = "CAT-03a " + Suffix(), Description = "Teste" };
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

    /// <summary>Margem 40%, despesas 10% por dentro: custo 100 → 200.</summary>
    private static async Task ConfigureAsync(HttpClient owner) => await JsonAsync(await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
    {
        costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 6m, commissionPct = 3m, expensesPct = 1m, rounding = "Cent", minMarginPct = (decimal?)null,
        costAlertPct = 5m, version = (uint?)null,
    }));

    /// <summary>Produto novo (item de revenda criado junto) com o preço na "Balcão" e o custo médio dado.</summary>
    private async Task<(Guid Id, Guid ItemId)> ProductAsync(HttpClient owner, decimal price, decimal averageCost = 0m)
    {
        var unit = (await owner.GetFromJsonAsync<JsonElement>("/api/v1/catalog/units")).EnumerateArray().First(u => u.GetProperty("code").GetString() == "UN").GetProperty("id").GetGuid();
        var product = await JsonAsync(await owner.PostAsJsonAsync(Products, new
        {
            saleName = "Produto CAT-03a " + Suffix(), categoryId = (Guid?)null, itemId = (Guid?)null, newItem = new { code = (string?)null, unitId = unit, ncm = (string?)null },
            plu = (string?)null, isWeighable = false, sellablePos = true, sellableOnline = false, price, barcodes = Array.Empty<object>(),
        }), HttpStatusCode.Created);
        var itemId = product.GetProperty("itemId").GetGuid();
        if (averageCost > 0m)
        {
            await AverageCostAsync(itemId, averageCost);
        }

        return (product.GetProperty("id").GetGuid(), itemId);
    }

    private Task<int> AverageCostAsync(Guid itemId, decimal averageCost) => WithDbAsync(async db =>
    {
        var item = await db.Items.SingleAsync(i => i.Id == itemId);
        item.ApplyAverageCost(averageCost);
        return await db.SaveChangesAsync();
    });

    private static async Task<Guid> PartyAsync(HttpClient owner, string role = "Customer") =>
        (await JsonAsync(await owner.PostAsJsonAsync("/api/v1/parties", new
        {
            kind = "PJ", document = (string?)null, legalName = "Cliente CAT-03a " + Suffix(), roles = new[] { role },
        }), HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static object ListInput(string name, string kind, string ruleKind = "Fixed", string? channel = "DirectSale", Guid? baseListId = null, decimal? adjustPct = null,
        decimal? adjustAmount = null, decimal? marginPct = null, bool allChannels = false, DateOnly? validFrom = null, DateOnly? validTo = null) => new
    {
        name, kind, channel, allChannels, appId = (Guid?)null, validFrom, validTo, ruleKind, baseListId, adjustPct, adjustAmount, marginPct, rounding = "Cent",
    };

    private static async Task<JsonElement> CreateListAsync(HttpClient owner, object input) =>
        await JsonAsync(await owner.PostAsJsonAsync(Lists, input), HttpStatusCode.Created);

    private static async Task<Guid> DefaultListAsync(HttpClient owner) =>
        (await owner.GetFromJsonAsync<JsonElement>(Lists)).EnumerateArray().First(l => l.GetProperty("isDefault").GetBoolean()).GetProperty("id").GetGuid();

    private async Task<IReadOnlyDictionary<Guid, ResolvedPrice>> ResolveAsync(Guid product, PriceContext context)
    {
        await using var scope = await ScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<IPriceResolver>().ResolveAsync([product], context);
    }

    private static async Task<JsonElement> ItemOfAsync(HttpClient owner, Guid list, Guid product) =>
        (await owner.GetFromJsonAsync<JsonElement>($"{Lists}/{list}/items?pageSize=100")).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == product);

    private Task<long> VersionAsync(Guid list) => WithDbAsync(db => db.PriceLists.Where(l => l.Id == list).Select(l => l.Version).SingleAsync());

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private Task<Guid> LocationAsync() => WithDbAsync(async db =>
    {
        var location = new BemAqui.Inventory.Domain.Location { Code = "TP-" + Suffix(), Name = "Loja CAT-03a", CreatedAt = DateTimeOffset.UtcNow };
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    });

    private static async Task<JsonElement> OrderDraftAsync(HttpClient owner, Guid customer, Guid location, Guid product) =>
        await JsonAsync(await owner.SendAsync(Post("/api/v1/sales/orders", new
        {
            customerId = customer, stockLocationId = location, lines = new[] { new { productId = product, quantity = 1m, discount = 0m, unitPrice = 1m } },
        })), HttpStatusCode.Created);

    private static async Task<(Guid Id, JsonElement Quote)> QuoteAsync(HttpClient owner, Guid party)
    {
        var quote = await JsonAsync(await owner.SendAsync(Post("/api/v1/quotes", new { partyId = party, contactId = (Guid?)null, siteAddressId = (Guid?)null })), HttpStatusCode.Created);
        return (quote.GetProperty("id").GetGuid(), quote);
    }

    private static async Task<JsonElement> QuoteLineAsync(HttpClient owner, Guid quoteId, JsonElement quote, Guid itemId) =>
        (await JsonAsync(await owner.PostAsJsonAsync($"/api/v1/quotes/{quoteId}/items", new
        {
            kind = "Product", itemId, description = "Linha CAT-03a", quantity = 1m, unitPrice = (decimal?)null, resetPrice = false, version = quote.GetProperty("version").GetUInt32(),
        }))).GetProperty("items").EnumerateArray().Last();

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact]
    public async Task Regressao_so_com_a_balcao_o_preco_e_o_de_hoje_no_resolvedor_orcamento_pedido_e_caixa()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var (product, itemId) = await ProductAsync(owner, 10m, 4m);
        var balcao = await DefaultListAsync(owner);
        var version = await VersionAsync(balcao);
        var customer = await PartyAsync(owner);

        foreach (var context in new[]
        {
            new PriceContext(SalesChannel.DirectSale), new PriceContext(SalesChannel.DirectSale, customer), new PriceContext(SalesChannel.Pos, customer),
            new PriceContext(SalesChannel.ConnectedApp, AppId: Guid.NewGuid()), new PriceContext(SalesChannel.Online),
        })
        {
            var resolved = (await ResolveAsync(product, context))[product];
            (resolved.Price, resolved.PriceListId, resolved.PriceListVersion, resolved.IsDefaultList, resolved.Origin).Should().Be((10m, balcao, version, true, PriceOrigin.Default));
        }

        // Caixa (OFF-01): o feed da "Balcão" é o de antes.
        await using (var scope = await ScopeAsync())
        {
            var feed = (await scope.ServiceProvider.GetRequiredService<IPosCatalogFeed>().FindAsync([product], [balcao])).Single();
            feed.Prices.Should().ContainSingle().Which.Should().Be(new PosFeedPrice(balcao, 10m, version));
        }

        // Orçamento com política: "Da tabela", o preço da padrão e nenhum nome de tabela (o chip é o de hoje).
        await ConfigureAsync(owner);
        var (quoteId, quote) = await QuoteAsync(owner, customer);
        var line = await QuoteLineAsync(owner, quoteId, quote, itemId);
        line.GetProperty("unitPrice").GetDecimal().Should().Be(10m);
        Text(line, "priceSource").Should().Be("PriceList");
        Text(line, "priceListName").Should().BeNull();

        // Pedido de venda: o preço e a versão da padrão; nenhum nome de tabela.
        var order = await OrderDraftAsync(owner, customer, await LocationAsync(), product);
        var orderLine = order.GetProperty("lines")[0];
        orderLine.GetProperty("unitPrice").GetDecimal().Should().Be(10m);
        orderLine.GetProperty("priceListVersion").GetInt64().Should().Be(version);
        Text(orderLine, "priceListName").Should().BeNull();
        (await WithDbAsync(db => db.PriceLists.CountAsync(l => l.IsActive)))
            .Should().Be(1, "nada além da padrão foi criado pelo resolvedor, pelo orçamento ou pelo pedido");
    }

    [Fact]
    public async Task Derivada_acompanha_a_base_com_versao_historico_e_evento_e_a_excecao_vence_a_regra()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var (product, _) = await ProductAsync(owner, 100m);
        var balcao = await DefaultListAsync(owner);
        var derived = (await CreateListAsync(owner, ListInput("Atacado " + Suffix(), "Channel", "BaseList", baseListId: balcao, adjustPct: -10m))).GetProperty("id").GetGuid();

        var row = await ItemOfAsync(owner, derived, product);
        (row.GetProperty("price").GetDecimal(), row.GetProperty("basePrice").GetDecimal(), row.GetProperty("hasOwnPrice").GetBoolean()).Should().Be((90m, 100m, false));
        var resolved = (await ResolveAsync(product, new PriceContext(SalesChannel.DirectSale)))[product];
        (resolved.Price, resolved.PriceListId, resolved.Origin).Should().Be((90m, derived, PriceOrigin.Channel));

        // A base muda: a derivada sobe a versão, grava o histórico e publica PriceChanged com o preço derivado.
        var before = await VersionAsync(derived);
        await JsonAsync(await owner.PutAsJsonAsync($"{Products}/{product}/price", new { price = 200m, priceListId = (Guid?)null, applyToVariants = false }));
        (await VersionAsync(derived)).Should().Be(before + 1);
        (await ItemOfAsync(owner, derived, product)).GetProperty("price").GetDecimal().Should().Be(180m);
        (await WithDbAsync(db => db.PriceChanges.Where(c => c.PriceListId == derived && c.ProductId == product).Select(c => new { c.PreviousPrice, c.NewPrice }).SingleAsync()))
            .Should().BeEquivalentTo(new { PreviousPrice = (decimal?)90m, NewPrice = 180m });
        await using (var scope = await ScopeAsync())
        {
            var payloads = (await scope.ServiceProvider.GetRequiredService<BemAquiDbContext>().OutboxMessages.AsNoTracking()
                .Where(m => m.Type.EndsWith(nameof(PriceChanged))).Select(m => m.Payload).ToListAsync()).Where(p => p.Contains(derived.ToString(), StringComparison.Ordinal)).ToList();
            payloads.Select(p => JsonDocument.Parse(p).RootElement).Should().ContainSingle(p => p.GetProperty("NewPrice").GetDecimal() == 180m);
        }

        // Exceção: preço fixo vence a regra e a base não a muda; "Voltar à regra" devolve o preço da base.
        (await owner.PutAsJsonAsync($"{Lists}/{derived}/items/{product}", new { price = 150m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var exception = await ItemOfAsync(owner, derived, product);
        (exception.GetProperty("price").GetDecimal(), exception.GetProperty("isException").GetBoolean()).Should().Be((150m, true));
        await JsonAsync(await owner.PutAsJsonAsync($"{Products}/{product}/price", new { price = 300m, priceListId = (Guid?)null, applyToVariants = false }));
        (await ItemOfAsync(owner, derived, product)).GetProperty("price").GetDecimal().Should().Be(150m);
        (await owner.DeleteAsync($"{Lists}/{derived}/items/{product}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ItemOfAsync(owner, derived, product)).GetProperty("price").GetDecimal().Should().Be(270m);

        // Mudar a regra (−10% → +R$ 5) muda o preço efetivo com versão nova.
        var ruleBefore = await VersionAsync(derived);
        var updated = await JsonAsync(await owner.PutAsJsonAsync($"{Lists}/{derived}", ListInput("Atacado mais " + Suffix(), "Channel", "BaseList", baseListId: balcao, adjustAmount: 5m)));
        updated.GetProperty("adjustAmount").GetDecimal().Should().Be(5m);
        (await VersionAsync(derived)).Should().Be(ruleBefore + 1);
        (await ItemOfAsync(owner, derived, product)).GetProperty("price").GetDecimal().Should().Be(305m);

        // A base de uma derivada ativa não é desativada; a padrão nunca.
        var other = (await CreateListAsync(owner, ListInput("Delivery " + Suffix(), "Channel", channel: "Delivery"))).GetProperty("id").GetGuid();
        await CreateListAsync(owner, ListInput("Delivery promo " + Suffix(), "Promotion", "BaseList", channel: "Delivery", baseListId: other, adjustPct: -5m, validFrom: Today, validTo: Today));
        Code(await JsonAsync(await owner.PostAsync($"{Lists}/{other}/inactivate", null), HttpStatusCode.Conflict)).Should().Be("price_list_in_use");
        (await owner.PostAsync($"{Lists}/{balcao}/inactivate", null)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var nested = await owner.PostAsJsonAsync(Lists, ListInput("Derivada da derivada " + Suffix(), "Channel", "BaseList", channel: "Online", baseListId: derived, adjustPct: 1m));
        nested.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "derivada só de tabela que não é derivada");
        var duplicate = await owner.PostAsJsonAsync(Lists, ListInput("Outra venda direta " + Suffix(), "Channel"));
        duplicate.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "uma tabela de canal ativa por canal");
    }

    [Fact]
    public async Task Cliente_promocao_e_ordem_da_resolucao_no_orcamento_e_no_pedido()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (product, itemId) = await ProductAsync(owner, 100m);
        var customer = await PartyAsync(owner);
        var listName = "Construtora " + Suffix();
        var customerList = (await CreateListAsync(owner, ListInput(listName, "Customer", channel: null))).GetProperty("id").GetGuid();
        var direct = (await CreateListAsync(owner, ListInput("Venda direta " + Suffix(), "Channel"))).GetProperty("id").GetGuid();
        (await owner.PutAsJsonAsync($"{Lists}/{customerList}/items/{product}", new { price = 80m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await owner.PutAsJsonAsync($"{Lists}/{direct}/items/{product}", new { price = 95m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{customerList}/customers", new { partyId = customer, replace = false }))).GetArrayLength().Should().Be(1);

        (await ResolveAsync(product, new PriceContext(SalesChannel.DirectSale)))[product].Price.Should().Be(95m);
        var forCustomer = (await ResolveAsync(product, new PriceContext(SalesChannel.DirectSale, customer)))[product];
        (forCustomer.Price, forCustomer.Origin, forCustomer.PriceListName).Should().Be((80m, PriceOrigin.Customer, listName));
        (await ResolveAsync(product, new PriceContext(SalesChannel.Pos)))[product].Price.Should().Be(100m, "sem tabela do canal PDV, a padrão");

        // Orçamento do cliente: "Da tabela <nome>".
        var (quoteId, quote) = await QuoteAsync(owner, customer);
        var line = await QuoteLineAsync(owner, quoteId, quote, itemId);
        (line.GetProperty("unitPrice").GetDecimal(), Text(line, "priceSource"), Text(line, "priceListName")).Should().Be((80m, "PriceList", listName));
        (await WithDbAsync(db => db.QuoteItems.Where(i => i.Id == line.GetProperty("id").GetGuid()).Select(i => i.PriceListId).SingleAsync())).Should().Be(customerList);

        // Pedido do cliente: a tabela do cliente, e a confirmação relê pelo mesmo resolvedor.
        var order = await OrderDraftAsync(owner, customer, await LocationAsync(), product);
        var orderLine = order.GetProperty("lines")[0];
        (orderLine.GetProperty("unitPrice").GetDecimal(), Text(orderLine, "priceListName")).Should().Be((80m, listName));
        (await owner.PutAsJsonAsync($"{Lists}/{customerList}/items/{product}", new { price = 85m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var confirm = await owner.PostAsJsonAsync($"/api/v1/sales/orders/{order.GetProperty("id").GetGuid()}/confirm", new { version = order.GetProperty("version").GetUInt32(), acceptNewPrices = false });
        var changed = await JsonAsync(confirm, HttpStatusCode.Conflict);
        Code(changed).Should().Be("price_changed");
        changed.GetProperty("detail").GetString().Should().Contain("85,00");

        // Promoção vigente vence o cliente; fora da vigência, não vale.
        var promo = (await CreateListAsync(owner, ListInput("Black Friday " + Suffix(), "Promotion", channel: null, allChannels: true, validFrom: Today, validTo: Today))).GetProperty("id").GetGuid();
        (await owner.PutAsJsonAsync($"{Lists}/{promo}/items/{product}", new { price = 70m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var promoted = (await ResolveAsync(product, new PriceContext(SalesChannel.DirectSale, customer)))[product];
        (promoted.Price, promoted.Origin).Should().Be((70m, PriceOrigin.Promotion));
        (await ResolveAsync(product, new PriceContext(SalesChannel.DirectSale, customer, On: Today.AddDays(1))))[product].Price.Should().Be(85m);
        var simulated = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/catalog/price-resolution?productId={product}&channel=DirectSale&customerId={customer}");
        (simulated.GetProperty("price").GetDecimal(), simulated.GetProperty("origin").GetString()).Should().Be((70m, "Promotion"));

        // Um cliente, uma tabela: em outra, 409 até "Mover para esta"; terceiro sem o papel Cliente, 422.
        var second = (await CreateListAsync(owner, ListInput("Revenda " + Suffix(), "Customer", channel: null))).GetProperty("id").GetGuid();
        Code(await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{second}/customers", new { partyId = customer, replace = false }), HttpStatusCode.Conflict))
            .Should().Be("customer_has_price_list");
        await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{second}/customers", new { partyId = customer, replace = true }));
        (await WithDbAsync(db => db.CustomerPriceLists.Where(c => c.PartyId == customer).Select(c => c.PriceListId).SingleAsync())).Should().Be(second);
        var supplier = await PartyAsync(owner, "Supplier");
        (await owner.PostAsJsonAsync($"{Lists}/{second}/customers", new { partyId = supplier, replace = false })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PostAsJsonAsync($"{Lists}/{second}/customers", new { partyId = Guid.NewGuid(), replace = false })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Tabela_pelo_custo_gera_so_quando_alguem_confirma_e_nao_muda_sozinha()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var (product, itemId) = await ProductAsync(owner, 120m, 100m);
        Code(await JsonAsync(await owner.PostAsJsonAsync(Lists, ListInput("Pelo custo " + Suffix(), "Channel", "ReferenceCost", channel: "Online", marginPct: 40m)), HttpStatusCode.Conflict))
            .Should().Be("pricing_not_configured");
        await ConfigureAsync(owner);
        var list = (await CreateListAsync(owner, ListInput("Pelo custo " + Suffix(), "Channel", "ReferenceCost", channel: "Online", marginPct: 40m))).GetProperty("id").GetGuid();

        var preview = await owner.GetFromJsonAsync<JsonElement>($"{Lists}/{list}/cost-preview");
        var row = preview.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("productId").GetGuid() == product);
        row.GetProperty("newPrice").GetDecimal().Should().Be(200m, "100 ÷ (1 − (40% + 10%))");
        Code(await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{list}/cost-apply", new { version = preview.GetProperty("version").GetInt64(), lines = new[] { new { productId = product, expectedPrice = 199m } } }), HttpStatusCode.Conflict))
            .Should().Be("suggested_price_changed");
        (await ItemsCountAsync(list)).Should().Be(0, "a prévia velha não grava nada");

        var applied = await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{list}/cost-apply", new { version = preview.GetProperty("version").GetInt64(), lines = new[] { new { productId = product, expectedPrice = 200m } } }));
        applied.GetProperty("changed").GetInt32().Should().Be(1);
        var generated = await ItemOfAsync(owner, list, product);
        (generated.GetProperty("price").GetDecimal(), generated.GetProperty("isException").GetBoolean()).Should().Be((200m, false));

        await AverageCostAsync(itemId, 150m);
        (await ItemOfAsync(owner, list, product)).GetProperty("price").GetDecimal().Should().Be(200m, "a tabela pelo custo não muda sozinha");
        (await owner.GetFromJsonAsync<JsonElement>($"{Lists}/{list}/cost-preview")).GetProperty("rows").EnumerateArray()
            .Single(r => r.GetProperty("productId").GetGuid() == product).GetProperty("newPrice").GetDecimal().Should().Be(300m);
    }

    private Task<int> ItemsCountAsync(Guid list) => WithDbAsync(db => db.PriceListItems.CountAsync(i => i.PriceListId == list));

    [Fact]
    public async Task Seguranca_permissoes_idor_e_tabela_da_loja()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (product, _) = await ProductAsync(owner, 50m, 10m);
        var costList = (await CreateListAsync(owner, ListInput("Custo seg " + Suffix(), "Channel", "ReferenceCost", channel: "Online", marginPct: 30m))).GetProperty("id").GetGuid();
        var customerList = (await CreateListAsync(owner, ListInput("Cliente seg " + Suffix(), "Customer", channel: null))).GetProperty("id").GetGuid();

        var viewer = await ActorAsync("catalog.view");
        (await viewer.GetAsync(Lists)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.PostAsJsonAsync(Lists, ListInput("Sem permissão " + Suffix(), "Customer", channel: null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.PutAsJsonAsync($"{Lists}/{customerList}/items/{product}", new { price = 1m })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync($"{Lists}/{customerList}/customers", new { partyId = Guid.NewGuid(), replace = false })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var pricer = await ActorAsync("catalog.view,catalog.edit_price");
        (await pricer.PostAsJsonAsync(Lists, ListInput("Custo sem ver " + Suffix(), "Channel", "ReferenceCost", channel: "Delivery", marginPct: 30m)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "tabela pelo custo exige pricing.view");
        (await pricer.GetAsync($"{Lists}/{costList}/cost-preview")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await pricer.PutAsJsonAsync($"{Lists}/{customerList}/items/{product}", new { price = 45m })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        Code(await JsonAsync(await owner.GetAsync($"{Lists}/{Guid.NewGuid()}"), HttpStatusCode.NotFound)).Should().Be("price_list_not_found");
        Code(await JsonAsync(await owner.PutAsJsonAsync($"{Lists}/{customerList}/items/{Guid.NewGuid()}", new { price = 1m }), HttpStatusCode.NotFound)).Should().Be("product_not_found");
        (await owner.PutAsJsonAsync($"{Lists}/{customerList}/items/{product}", new { price = 0m })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PostAsJsonAsync(Lists, ListInput("Marketplace " + Suffix(), "Channel", channel: "Marketplace"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PostAsJsonAsync(Lists, ListInput("Promo sem fim " + Suffix(), "Promotion", validFrom: Today))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // A loja do PDV só aceita a padrão e as tabelas de canal de loja (CA 11).
        await using var scope = await ScopeAsync();
        var lists = scope.ServiceProvider.GetRequiredService<IPriceLists>();
        (await lists.ActiveAsync()).Select(l => l.Id).Should().NotContain(customerList);
        (await lists.FindAsync([customerList])).Single().ForStores.Should().BeFalse();
        (await lists.FindAsync([costList])).Single().ForStores.Should().BeTrue("canal Loja virtual serve de tabela da loja");
    }

    // ---------- revisão de segurança da CAT-03a ----------

    /// <summary>Tabelas gravadas direto no banco (cliente, regra fixa ou derivada da base dada), para chegar aos limites sem 30 requisições.</summary>
    private Task<List<Guid>> SeedListsAsync(int count, Guid? baseId = null, bool active = true) => WithDbAsync(async db =>
    {
        var lists = Enumerable.Range(0, count).Select(_ => new BemAqui.Catalog.Domain.PriceList
        {
            Name = "Semeada " + Suffix(), Kind = BemAqui.Catalog.Domain.PriceListKind.Customer, Channel = BemAqui.Catalog.Domain.PriceChannel.DirectSale,
            RuleKind = baseId is null ? BemAqui.Catalog.Domain.PriceRuleKind.Fixed : BemAqui.Catalog.Domain.PriceRuleKind.BaseList, BaseListId = baseId,
            AdjustPct = baseId is null ? null : 1m, IsActive = active, CreatedAt = DateTimeOffset.UtcNow,
        }).ToList();
        db.PriceLists.AddRange(lists);
        await db.SaveChangesAsync();
        return lists.Select(l => l.Id).ToList();
    });

    /// <summary>Eventos do outbox do tipo dado que citam a tabela.</summary>
    private async Task<List<JsonElement>> OutboxAsync(string type, Guid listId)
    {
        await using var scope = await ScopeAsync();
        var payloads = await scope.ServiceProvider.GetRequiredService<BemAquiDbContext>().OutboxMessages.AsNoTracking()
            .Where(m => m.Type.EndsWith(type)).Select(m => m.Payload).ToListAsync();
        return payloads.Where(p => p.Contains(listId.ToString(), StringComparison.Ordinal)).Select(p => JsonDocument.Parse(p).RootElement.Clone()).ToList();
    }

    private static bool NoMargin(JsonElement list) => !list.TryGetProperty("marginPct", out var margin) || margin.ValueKind == JsonValueKind.Null;

    [Fact]
    public async Task Volume_limite_de_tabelas_ativas_e_de_derivadas_por_base()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var balcao = await DefaultListAsync(owner);

        // 10 derivadas ativas da "Balcão": a 11ª é recusada; a padrão não conta no limite das 30.
        await SeedListsAsync(PriceListRulesMaxDerived, balcao);
        Code(await JsonAsync(await owner.PostAsJsonAsync(Lists, ListInput("Derivada 11 " + Suffix(), "Customer", "BaseList", channel: null, baseListId: balcao, adjustPct: 5m)),
            HttpStatusCode.UnprocessableEntity)).Should().Be("derived_limit");

        // 30 ativas: a 31ª não é criada nem reativada.
        var inactive = (await SeedListsAsync(1, active: false)).Single();
        await SeedListsAsync(30 - PriceListRulesMaxDerived);
        var refused = await JsonAsync(await owner.PostAsJsonAsync(Lists, ListInput("Tabela 31 " + Suffix(), "Customer", channel: null)), HttpStatusCode.UnprocessableEntity);
        Code(refused).Should().Be("price_list_limit");
        refused.GetProperty("detail").GetString().Should().Contain("30 tabelas ativas");
        Code(await JsonAsync(await owner.PostAsync($"{Lists}/{inactive}/reactivate", null), HttpStatusCode.UnprocessableEntity)).Should().Be("price_list_limit");
    }

    private const int PriceListRulesMaxDerived = 10;

    [Fact]
    public async Task Reprecificacao_em_massa_publica_um_evento_por_tabela_e_regra_igual_nao_reprecifica()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (p1, _) = await ProductAsync(owner, 120m, 100m);
        var (p2, _) = await ProductAsync(owner, 60m, 50m);
        var cost = (await CreateListAsync(owner, ListInput("Custo massa " + Suffix(), "Channel", "ReferenceCost", channel: "Online", marginPct: 40m))).GetProperty("id").GetGuid();
        var name = "Derivada massa " + Suffix();
        var derived = (await CreateListAsync(owner, ListInput(name, "Customer", "BaseList", channel: null, baseListId: cost, adjustPct: -10m))).GetProperty("id").GetGuid();

        // Geração pelo custo de 2 produtos: histórico por produto, um PriceListRepriced por tabela (a pelo custo e a derivada), nenhum PriceChanged.
        var preview = await owner.GetFromJsonAsync<JsonElement>($"{Lists}/{cost}/cost-preview");
        var lines = preview.GetProperty("rows").EnumerateArray().Where(r => r.GetProperty("productId").GetGuid() == p1 || r.GetProperty("productId").GetGuid() == p2)
            .Select(r => new { productId = r.GetProperty("productId").GetGuid(), expectedPrice = r.GetProperty("newPrice").GetDecimal() }).ToArray();
        lines.Should().HaveCount(2);
        (await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{cost}/cost-apply", new { version = preview.GetProperty("version").GetInt64(), lines })))
            .GetProperty("changed").GetInt32().Should().Be(2);
        (await OutboxAsync(nameof(PriceChanged), cost)).Should().BeEmpty();
        (await OutboxAsync(nameof(PriceChanged), derived)).Should().BeEmpty();
        (await OutboxAsync(nameof(PriceListRepriced), cost)).Should().ContainSingle().Which.GetProperty("Version").GetInt64().Should().Be(await VersionAsync(cost));
        (await OutboxAsync(nameof(PriceListRepriced), derived)).Should().ContainSingle().Which.GetProperty("Version").GetInt64().Should().Be(await VersionAsync(derived));
        (await WithDbAsync(db => db.PriceChanges.CountAsync(c => c.PriceListId == derived && (c.ProductId == p1 || c.ProductId == p2)))).Should().Be(2);
        (await WithDbAsync(db => db.PriceChanges.CountAsync(c => c.PriceListId == cost && (c.ProductId == p1 || c.ProductId == p2)))).Should().Be(2);

        // Mesma regra (só o nome muda, e −10 = −10,0000): nem versão nem evento.
        var version = await VersionAsync(derived);
        await JsonAsync(await owner.PutAsJsonAsync($"{Lists}/{derived}", ListInput(name + " B", "Customer", "BaseList", channel: null, baseListId: cost, adjustPct: -10.0000m)));
        (await VersionAsync(derived)).Should().Be(version);
        (await OutboxAsync(nameof(PriceListRepriced), derived)).Should().ContainSingle();

        // Regra nova: versão nova e um evento só.
        await JsonAsync(await owner.PutAsJsonAsync($"{Lists}/{derived}", ListInput(name + " B", "Customer", "BaseList", channel: null, baseListId: cost, adjustPct: -20m)));
        (await VersionAsync(derived)).Should().Be(version + 1);
        (await OutboxAsync(nameof(PriceListRepriced), derived)).Should().HaveCount(2);
        (await OutboxAsync(nameof(PriceChanged), derived)).Should().BeEmpty();
    }

    [Fact]
    public async Task Geracao_pelo_custo_pagina_limite_versao_e_excecao()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (p1, _) = await ProductAsync(owner, 120m, 100m);
        var (p2, _) = await ProductAsync(owner, 60m, 50m);
        var list = (await CreateListAsync(owner, ListInput("Custo pag " + Suffix(), "Channel", "ReferenceCost", channel: "Online", marginPct: 40m))).GetProperty("id").GetGuid();

        // A2: a prévia é paginada (até 500 por página) e a confirmação aceita até 500 linhas.
        var one = await owner.GetFromJsonAsync<JsonElement>($"{Lists}/{list}/cost-preview?page=1&pageSize=1");
        (one.GetProperty("rows").GetArrayLength(), one.GetProperty("pageSize").GetInt32()).Should().Be((1, 1));
        one.GetProperty("total").GetInt32().Should().BeGreaterThanOrEqualTo(2);
        (await owner.GetFromJsonAsync<JsonElement>($"{Lists}/{list}/cost-preview?pageSize=5000")).GetProperty("pageSize").GetInt32().Should().Be(500);
        var version = one.GetProperty("version").GetInt64();
        var tooMany = Enumerable.Range(0, 501).Select(_ => new { productId = Guid.NewGuid(), expectedPrice = 1m }).ToArray();
        (await owner.PostAsJsonAsync($"{Lists}/{list}/cost-apply", new { version, lines = tooMany })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // M4: a versão que a prévia mostrou; mudou (aqui, a exceção gravada à mão), 409 e nada gravado.
        var lineP1 = new[] { new { productId = p1, expectedPrice = 200m } };
        Code(await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{list}/cost-apply", new { version = version + 5, lines = lineP1 }), HttpStatusCode.Conflict)).Should().Be("price_list_changed");
        (await owner.PutAsJsonAsync($"{Lists}/{list}/items/{p2}", new { price = 77m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        Code(await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{list}/cost-apply", new { version, lines = lineP1 }), HttpStatusCode.Conflict)).Should().Be("price_list_changed");
        (await ItemsCountAsync(list)).Should().Be(1, "só a exceção");

        // A exceção não é sobrescrita: na prévia fica sem preço novo e a geração (nem pelo serviço) não a muda.
        var preview = await owner.GetFromJsonAsync<JsonElement>($"{Lists}/{list}/cost-preview");
        var exceptionRow = preview.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("productId").GetGuid() == p2);
        (exceptionRow.GetProperty("isException").GetBoolean(), exceptionRow.GetProperty("newPrice").ValueKind).Should().Be((true, JsonValueKind.Null));
        (await JsonAsync(await owner.PostAsJsonAsync($"{Lists}/{list}/cost-apply", new { version = preview.GetProperty("version").GetInt64(), lines = lineP1 })))
            .GetProperty("changed").GetInt32().Should().Be(1);
        await using (var scope = await ScopeAsync())
        {
            var applied = await scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.PriceService>()
                .ApplyManyAsync(new Dictionary<Guid, decimal> { [p2] = 999m }, list, onlyIfChanged: false, asException: false);
            applied.Value.Should().BeEmpty();
        }

        var kept = await ItemOfAsync(owner, list, p2);
        (kept.GetProperty("price").GetDecimal(), kept.GetProperty("isException").GetBoolean()).Should().Be((77m, true));
        (await ItemOfAsync(owner, list, p1)).GetProperty("price").GetDecimal().Should().Be(200m);
    }

    [Fact]
    public async Task Promocao_respeita_o_aplicativo_e_nunca_encarece()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var (product, _) = await ProductAsync(owner, 100m);
        var app = Guid.NewGuid();

        // M1: promoção de um aplicativo (gravada direto: o cadastro pede um aplicativo conectado) só vale para ele.
        await WithDbAsync(async db =>
        {
            var promo = new BemAqui.Catalog.Domain.PriceList
            {
                Name = "Promo app " + Suffix(), Kind = BemAqui.Catalog.Domain.PriceListKind.Promotion, Channel = BemAqui.Catalog.Domain.PriceChannel.ConnectedApp, AppId = app,
                ValidFrom = Today, ValidTo = Today, CreatedAt = DateTimeOffset.UtcNow,
            };
            db.PriceLists.Add(promo);
            db.PriceListItems.Add(new BemAqui.Catalog.Domain.PriceListItem { PriceListId = promo.Id, ProductId = product, Price = 70m, UpdatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        var forApp = (await ResolveAsync(product, new PriceContext(SalesChannel.ConnectedApp, AppId: app)))[product];
        (forApp.Price, forApp.Origin).Should().Be((70m, PriceOrigin.Promotion));
        var otherApp = (await ResolveAsync(product, new PriceContext(SalesChannel.ConnectedApp, AppId: Guid.NewGuid())))[product];
        (otherApp.Price, otherApp.Origin).Should().Be((100m, PriceOrigin.Default));

        // M2: promoção mais cara que o preço de sem ela não vence.
        var promo = (await CreateListAsync(owner, ListInput("Promo cara " + Suffix(), "Promotion", channel: null, allChannels: true, validFrom: Today, validTo: Today))).GetProperty("id").GetGuid();
        (await owner.PutAsJsonAsync($"{Lists}/{promo}/items/{product}", new { price = 120m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var direct = (await ResolveAsync(product, new PriceContext(SalesChannel.DirectSale)))[product];
        (direct.Price, direct.Origin).Should().Be((100m, PriceOrigin.Default));
    }

    [Fact]
    public async Task Margem_so_com_precificacao_e_clientes_da_tabela_so_com_terceiros()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var cost = (await CreateListAsync(owner, ListInput("Custo margem " + Suffix(), "Channel", "ReferenceCost", channel: "Online", marginPct: 40m))).GetProperty("id").GetGuid();
        var customerList = (await CreateListAsync(owner, ListInput("Cliente terc " + Suffix(), "Customer", channel: null))).GetProperty("id").GetGuid();
        var customer = await PartyAsync(owner);

        // M3: sem pricing.view, a margem vem nula na lista e no detalhe.
        var pricer = await ActorAsync("catalog.view,catalog.edit_price");
        NoMargin(await pricer.GetFromJsonAsync<JsonElement>($"{Lists}/{cost}")).Should().BeTrue();
        (await pricer.GetFromJsonAsync<JsonElement>(Lists)).EnumerateArray().Should().OnlyContain(l => NoMargin(l));
        (await owner.GetFromJsonAsync<JsonElement>($"{Lists}/{cost}")).GetProperty("marginPct").GetDecimal().Should().Be(40m);

        // B2: clientes da tabela (lista, busca e vínculo) exigem também parties.view.
        (await pricer.GetAsync($"{Lists}/{customerList}/customers")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await pricer.GetAsync($"{Lists}/customer-options?q=Cliente")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await pricer.PostAsJsonAsync($"{Lists}/{customerList}/customers", new { partyId = customer, replace = false })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var full = await ActorAsync("catalog.view,catalog.edit_price,parties.view");
        (await JsonAsync(await full.PostAsJsonAsync($"{Lists}/{customerList}/customers", new { partyId = customer, replace = false }))).GetArrayLength().Should().Be(1);
        (await full.GetAsync($"{Lists}/{customerList}/customers")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await full.GetAsync($"{Lists}/customer-options?q=Cliente")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Reativar_derivada_exige_base_ativa_e_reprecifica_e_o_caixa_cai_na_balcao()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        var (product, _) = await ProductAsync(owner, 100m);
        var baseList = (await CreateListAsync(owner, ListInput("Delivery base " + Suffix(), "Channel", channel: "Delivery"))).GetProperty("id").GetGuid();
        (await owner.PutAsJsonAsync($"{Lists}/{baseList}/items/{product}", new { price = 50m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var derived = (await CreateListAsync(owner, ListInput("Derivada reat " + Suffix(), "Customer", "BaseList", channel: null, baseListId: baseList, adjustPct: 10m)))
            .GetProperty("id").GetGuid();
        (await owner.PutAsJsonAsync($"{Lists}/{baseList}/items/{product}", new { price = 60m })).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Desativar sobe a versão e avisa o caixa (PriceListRepriced).
        var active = await VersionAsync(derived);
        await JsonAsync(await owner.PostAsync($"{Lists}/{derived}/inactivate", null));
        (await VersionAsync(derived)).Should().Be(active + 1);
        (await OutboxAsync(nameof(PriceListRepriced), derived)).Should().ContainSingle(e => e.GetProperty("Version").GetInt64() == active + 1);

        // M5: com a base inativa, a derivada não volta (422).
        await JsonAsync(await owner.PostAsync($"{Lists}/{baseList}/inactivate", null));
        (await owner.PostAsync($"{Lists}/{derived}/reactivate", null)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        await JsonAsync(await owner.PostAsync($"{Lists}/{baseList}/reactivate", null));

        // A base mudou com a derivada inativa: reativar reprecifica (versão, histórico 66 → 88 e evento).
        (await owner.PutAsJsonAsync($"{Lists}/{baseList}/items/{product}", new { price = 80m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var before = await VersionAsync(derived);
        await JsonAsync(await owner.PostAsync($"{Lists}/{derived}/reactivate", null));
        (await VersionAsync(derived)).Should().Be(before + 1);
        (await OutboxAsync(nameof(PriceListRepriced), derived)).Should().Contain(e => e.GetProperty("Version").GetInt64() == before + 1);
        (await WithDbAsync(db => db.PriceChanges.Where(c => c.PriceListId == derived && c.ProductId == product).OrderByDescending(c => c.ListVersion)
            .Select(c => new { c.PreviousPrice, c.NewPrice }).FirstAsync())).Should().BeEquivalentTo(new { PreviousPrice = (decimal?)66m, NewPrice = 88m });

        // M6: a tabela da loja fora da vigência ou inativa desce com o preço da "Balcão" (com o id e a versão dela).
        var future = (await CreateListAsync(owner, ListInput("Online futura " + Suffix(), "Channel", channel: "Online", validFrom: Today.AddDays(1)))).GetProperty("id").GetGuid();
        (await owner.PutAsJsonAsync($"{Lists}/{future}/items/{product}", new { price = 77m })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await using (var scope = await ScopeAsync())
        {
            var feed = scope.ServiceProvider.GetRequiredService<IPosCatalogFeed>();
            (await feed.FindAsync([product], [future])).Single().Prices.Should().ContainSingle().Which.Should().Be(new PosFeedPrice(future, 100m, await VersionAsync(future)));
            (await feed.FindAsync([product], [baseList])).Single().Prices.Single().Price.Should().Be(80m, "a tabela ativa e vigente vale");
        }

        await JsonAsync(await owner.PostAsync($"{Lists}/{baseList}/inactivate", null), HttpStatusCode.Conflict);
        await JsonAsync(await owner.PostAsync($"{Lists}/{derived}/inactivate", null));
        await JsonAsync(await owner.PostAsync($"{Lists}/{baseList}/inactivate", null));
        await using (var scope = await ScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<IPosCatalogFeed>().FindAsync([product], [baseList])).Single().Prices.Single().Price.Should().Be(100m, "inativa: a Balcão");
        }
    }
}
