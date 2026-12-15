using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Pricing;

/// <summary>
/// PRC-01: Precificação no tenant A, que nasce só com o perfil <c>factory</c> (como a Konebras). Cada teste começa sem política (a política é uma por
/// tenant e a classe divide o banco), então a ordem não importa.
/// </summary>
public class PricingTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "a.localhost";
    private const string Policy = "/api/v1/pricing/policy";
    private const string Rules = "/api/v1/pricing/category-rules";
    private const string Parameters = "/api/v1/commercial/parameters";

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<T> WithDbAsync<T>(Func<TenantDbContext, IServiceProvider, Task<T>> action)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>(), scope.ServiceProvider);
    }

    /// <summary>Sem política e sem exceção, com o modo e o % antigos em markup 30%.</summary>
    private Task<int> ResetAsync() => WithDbAsync(async (db, _) =>
    {
        await db.PricingCategoryRules.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.PricingPolicies.ExecuteDeleteAsync();
        await db.TenantSettings.Where(s => s.Key == TenantParametersService.PricingKey).ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "markup"));
        return 0;
    });

    private async Task<HttpClient> OwnerAsync()
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "prc" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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

    private static object PolicyBody(string mode = "Margin", decimal? pct = 40m, decimal tax = 6m, decimal commission = 3m, decimal expenses = 1m, decimal? minMargin = 15m,
        uint? version = null, string rounding = "Cent") =>
        new { costBasis = "AverageCost", mode, defaultPct = pct, taxPct = tax, commissionPct = commission, expensesPct = expenses, rounding, minMarginPct = minMargin, costAlertPct = 5m, version };

    private static async Task<JsonElement> PricingModuleAsync(HttpClient client)
    {
        var me = await JsonAsync(await client.GetAsync("/api/v1/me/permissions"));
        return me.GetProperty("modules").EnumerateArray().Single(m => m.GetProperty("code").GetString() == "pricing");
    }

    private static async Task<JsonElement> QuoteAsync(HttpClient owner)
    {
        var party = await owner.PostAsJsonAsync("/api/v1/parties", new { kind = "PJ", document = (string?)null, legalName = "Cliente PRC " + Guid.NewGuid().ToString("N")[..6], roles = new[] { "Customer" } });
        party.StatusCode.Should().Be(HttpStatusCode.Created, await party.Content.ReadAsStringAsync());
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/quotes")
        {
            Content = JsonContent.Create(new { partyId = (await JsonAsync(party)).GetProperty("id").GetGuid(), contactId = (Guid?)null, siteAddressId = (Guid?)null }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await owner.SendAsync(request);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return await JsonAsync(created);
    }

    private static async Task<JsonElement> ConfigureAsync(HttpClient owner, object? body = null)
    {
        var saved = await owner.PutAsJsonAsync(Policy, body ?? PolicyBody());
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        return await JsonAsync(saved);
    }

    private static string? Field(JsonElement problem) => problem.TryGetProperty("errors", out var errors) ? errors.EnumerateObject().First().Name : null;

    [Fact]
    public async Task Regressao_fabrica_sem_politica_nada_aparece_nada_e_gravado_e_o_orcamento_e_o_de_antes()
    {
        await ResetAsync();
        var owner = await OwnerAsync();
        (await owner.PutAsJsonAsync(Parameters, new { defaultPct = 30m, validityDays = 15 })).StatusCode.Should().Be(HttpStatusCode.OK);

        var module = await PricingModuleAsync(owner);
        module.GetProperty("released").GetBoolean().Should().BeTrue("a Precificação está em todos os perfis, a Fábrica inclusive");
        module.GetProperty("setupPending").GetBoolean().Should().BeTrue("sem política, fica fora do menu");
        module.GetProperty("hidden").GetBoolean().Should().BeFalse();

        var policy = await JsonAsync(await owner.GetAsync(Policy));
        policy.GetProperty("configured").GetBoolean().Should().BeFalse();
        policy.GetProperty("mode").GetString().Should().Be("Markup", "o ponto de partida é o modo de antes");
        policy.GetProperty("defaultPct").GetDecimal().Should().Be(30m);
        policy.GetProperty("example").GetProperty("suggestedPrice").GetDecimal().Should().Be(130m, "markup 30% sem despesas = o preço de hoje");
        (await owner.GetAsync(Rules)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await WithDbAsync((db, _) => db.PricingPolicies.CountAsync())).Should().Be(0, "ler não configura");

        var parameters = await JsonAsync(await owner.GetAsync(Parameters));
        parameters.GetProperty("pricingManaged").GetBoolean().Should().BeFalse();
        parameters.GetProperty("defaultPct").GetDecimal().Should().Be(30m);
        (await QuoteAsync(owner)).GetProperty("pricingMode").GetString().Should().Be("Markup");
    }

    [Fact]
    public async Task Configurar_grava_audita_sai_do_aguardando_e_vira_a_fonte_do_modo_e_do_percentual()
    {
        await ResetAsync();
        var owner = await OwnerAsync();
        (await owner.PutAsJsonAsync(Parameters, new { defaultPct = 30m, validityDays = 15 })).StatusCode.Should().Be(HttpStatusCode.OK);

        var refused = await owner.PutAsJsonAsync(Policy, PolicyBody(pct: 60m, tax: 30m, commission: 10m));
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var problem = await JsonAsync(refused);
        Field(problem).Should().Be("defaultPct");
        problem.GetProperty("detail").GetString().Should().Be("Não existe preço com essa soma de percentuais.");

        var saved = await ConfigureAsync(owner);
        saved.GetProperty("firstConfiguration").GetBoolean().Should().BeTrue();
        var policy = saved.GetProperty("policy");
        policy.GetProperty("configured").GetBoolean().Should().BeTrue();
        // 100 ÷ (1 − (10% + 40%)) = 200,00; contribuição (200 − 100 − 20) ÷ 200 = 40%; mínimo 100 ÷ (1 − 25%) = 133,33.
        policy.GetProperty("example").GetProperty("suggestedPrice").GetDecimal().Should().Be(200m);
        policy.GetProperty("example").GetProperty("contributionMarginPct").GetDecimal().Should().Be(40m);
        policy.GetProperty("example").GetProperty("minimumPrice").GetDecimal().Should().Be(133.33m);
        var version = policy.GetProperty("version").GetUInt32();

        (await PricingModuleAsync(owner)).GetProperty("setupPending").GetBoolean().Should().BeFalse();
        (await WithDbAsync((db, _) => db.AuditEntries.CountAsync(a => a.Entity == "PricingPolicy"))).Should().BeGreaterThan(0);

        var parameters = await JsonAsync(await owner.GetAsync(Parameters));
        parameters.GetProperty("pricingManaged").GetBoolean().Should().BeTrue();
        parameters.GetProperty("pricingMode").GetString().Should().Be("Margin");
        parameters.GetProperty("defaultPct").GetDecimal().Should().Be(40m);
        (await QuoteAsync(owner)).GetProperty("pricingMode").GetString().Should().Be("Margin", "com a política, o modo sai dela");

        (await owner.PutAsJsonAsync(Parameters, new { defaultPct = 99m, validityDays = 15 })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(await owner.GetAsync(Parameters))).GetProperty("defaultPct").GetDecimal().Should().Be(40m, "o % de Parâmetros não grava mais");
        (await WithDbAsync((db, _) => db.CommercialParameters.Where(p => p.Key == "pricing.default_pct").Select(p => p.Value).SingleAsync())).Should().Be(30m, "o valor antigo fica guardado");

        (await ConfigureAsync(owner, PolicyBody(pct: 35m, version: version))).GetProperty("firstConfiguration").GetBoolean().Should().BeFalse();
        (await owner.PutAsJsonAsync(Policy, PolicyBody(pct: 30m, version: version))).StatusCode.Should().Be(HttpStatusCode.Conflict, "a versão lida ficou velha");
    }

    [Fact]
    public async Task Excecao_por_categoria_herda_da_politica_valida_o_efetivo_e_confere_a_categoria_no_estoque()
    {
        await ResetAsync();
        var owner = await OwnerAsync();
        var category = await WithDbAsync(async (db, _) =>
        {
            var created = new BemAqui.Inventory.Domain.ItemCategory { Name = "Motores PRC " + Guid.NewGuid().ToString("N")[..5], CreatedAt = DateTimeOffset.UtcNow };
            db.ItemCategories.Add(created);
            await db.SaveChangesAsync();
            return created.Id;
        });

        var early = await owner.PutAsJsonAsync($"{Rules}/{category}", new { pct = 50m });
        early.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(early)).GetProperty("code").GetString().Should().Be("pricing_not_configured");

        await ConfigureAsync(owner);
        var saved = await owner.PutAsJsonAsync($"{Rules}/{category}", new { pct = 50m, taxPct = (decimal?)null });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var rule = await JsonAsync(saved);
        rule.GetProperty("effective").GetProperty("pct").GetDecimal().Should().Be(50m);
        rule.GetProperty("effective").GetProperty("taxPct").GetDecimal().Should().Be(6m, "vazio herda da política");

        var foreign = await owner.PutAsJsonAsync($"{Rules}/{Guid.NewGuid()}", new { pct = 50m });
        foreign.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Field(await JsonAsync(foreign)).Should().Be("categoryId");

        var noPrice = await owner.PutAsJsonAsync($"{Rules}/{category}", new { pct = 95m, version = rule.GetProperty("version").GetUInt32() });
        noPrice.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Field(await JsonAsync(noPrice)).Should().Be("pct");

        (await owner.DeleteAsync($"{Rules}/{category}")).IsSuccessStatusCode.Should().BeTrue();
        (await JsonAsync(await owner.GetAsync(Rules))).EnumerateArray().Any(r => r.GetProperty("categoryId").GetGuid() == category).Should().BeFalse();
        (await WithDbAsync((db, _) => db.PricingCategoryRules.IgnoreQueryFilters().CountAsync(r => r.CategoryId == category && r.IsDeleted))).Should().Be(1, "remover é exclusão lógica");
        (await owner.DeleteAsync($"{Rules}/{category}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Primeira_configuracao_copia_a_margem_do_Catalogo_por_nome_e_depois_a_margem_do_Catalogo_fica_so_leitura()
    {
        await ResetAsync();
        var owner = await OwnerAsync();
        var suffix = Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        var (stock, catalogCategory) = await WithDbAsync(async (db, _) =>
        {
            var inventory = new BemAqui.Inventory.Domain.ItemCategory { Name = "Acessórios " + suffix, CreatedAt = DateTimeOffset.UtcNow };
            db.ItemCategories.Add(inventory);
            var matched = new BemAqui.Catalog.Domain.ProductCategory { Name = " acessorios " + suffix.ToLowerInvariant() + " ", DefaultMarginPercent = 30m, CreatedAt = DateTimeOffset.UtcNow };
            db.ProductCategories.Add(matched);
            db.ProductCategories.Add(new BemAqui.Catalog.Domain.ProductCategory { Name = "Sem par " + suffix, DefaultMarkupPercent = 50m, CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return (inventory.Id, matched.Id);
        });

        var saved = await ConfigureAsync(owner, PolicyBody(mode: "Markup", pct: 60m, minMargin: null));
        saved.GetProperty("copiedRules").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        saved.GetProperty("unmatchedCatalogCategories").EnumerateArray().Select(n => n.GetString()).Should().Contain("Sem par " + suffix);

        var rule = (await JsonAsync(await owner.GetAsync(Rules))).EnumerateArray().Single(r => r.GetProperty("categoryId").GetGuid() == stock);
        rule.GetProperty("copiedFromCatalog").GetBoolean().Should().BeTrue();
        rule.GetProperty("pct").GetDecimal().Should().Be(PriceFormation.MarkupFromMargin(30m)!.Value, "margem de 30% vira o markup equivalente no modo da política");

        var refused = await WithDbAsync(async (_, sp) =>
        {
            var service = sp.GetRequiredService<BemAqui.Catalog.Application.CategoryService>();
            return await service.UpdateAsync(catalogCategory, new BemAqui.Catalog.Application.ProductCategoryInput("Acessórios " + suffix, null, 0, 35m, null));
        });
        refused.IsFailure.Should().BeTrue();
        refused.Error!.Message.Should().Be(BemAqui.Catalog.Application.CategoryService.MarginMovedMessage);
    }
}
