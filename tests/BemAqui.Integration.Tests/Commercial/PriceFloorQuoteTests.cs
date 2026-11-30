using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Application;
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
/// PRC-04 no orçamento, no tenant A (perfil <c>factory</c>, como a Konebras): sem política nada muda; com margem mínima 20% e custo médio 100 (mínimo
/// 125), o item a 110 fica abaixo, enviar exige <c>quotes.approve</c> de quem não pediu o preço, e "Pedir aprovação"/"Aprovar preço" liberam o vendedor.
/// </summary>
public class PriceFloorQuoteTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "a.localhost";
    private const string Base = "/api/v1/quotes";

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
        return await db.PricingPolicies.ExecuteDeleteAsync();
    });

    /// <summary>Usuário no Proprietário (<paramref name="grants"/> vazio) ou num grupo próprio com as ações pedidas.</summary>
    private async Task<HttpClient> ActorAsync(params string[] grants) => (await ActorWithIdAsync(grants)).Client;

    private async Task<(Guid Id, HttpClient Client)> ActorWithIdAsync(params string[] grants)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "prc04" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            Guid groupId;
            if (grants.Length == 0)
            {
                groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var group = new Group { Name = "PRC-04 " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(group);
                foreach (var module in grants.Select(g => g.Split('.')[0]).Distinct(StringComparer.Ordinal))
                {
                    db.GroupModules.Add(new GroupModule { GroupId = group.Id, ModuleCode = module, Enabled = true });
                }

                db.GroupPermissions.AddRange(grants.Select(g => new GroupGrant { GroupId = group.Id, ModuleCode = g.Split('.')[0], Action = g.Split('.')[1] }));
                groupId = group.Id;
            }

            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, Host, userId: id, stamp: stamp));
        return (id, client);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static uint Version(JsonElement quote) => quote.GetProperty("version").GetUInt32();

    private Task<Guid> ItemAsync(decimal averageCost) => WithDbAsync(async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        var item = new BemAqui.Inventory.Domain.Item
        {
            Type = ItemType.Merchandise, Code = "PRC4-" + Guid.NewGuid().ToString("N")[..10], Name = "Item mínimo " + Guid.NewGuid().ToString("N")[..4], UnitId = unit, Ncm = "84313110",
            IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
        };
        item.ApplyAverageCost(averageCost);
        db.Items.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    });

    private static async Task<Guid> QuoteAsync(HttpClient owner)
    {
        var party = await JsonAsync(await owner.PostAsJsonAsync("/api/v1/parties", new
        {
            kind = "PJ", document = (string?)null, legalName = "Cliente PRC-04 " + Guid.NewGuid().ToString("N")[..6], roles = new[] { "Customer" },
        }), HttpStatusCode.Created);
        var request = new HttpRequestMessage(HttpMethod.Post, Base) { Content = JsonContent.Create(new { partyId = party.GetProperty("id").GetGuid(), contactId = (Guid?)null, siteAddressId = (Guid?)null }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return (await JsonAsync(await owner.SendAsync(request), HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, Guid id) => await JsonAsync(await client.GetAsync($"{Base}/{id}"));

    private static async Task<JsonElement> AddAsync(HttpClient client, Guid quoteId, uint version, Guid itemId, decimal price) =>
        await JsonAsync(await client.PostAsJsonAsync($"{Base}/{quoteId}/items", new { kind = "Product", itemId, description = "Linha PRC-04", quantity = 1m, unitPrice = price, resetPrice = false, version }));

    private static string? Code(JsonElement problem) => problem.GetProperty("code").GetString();

    private static async Task PolicyAsync(HttpClient owner) => await JsonAsync(await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
    {
        costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 0m, commissionPct = 0m, expensesPct = 0m, rounding = "Cent", minMarginPct = 20m,
        costAlertPct = 5m, version = (uint?)null,
    }));

    [Fact]
    public async Task Regressao_fabrica_sem_politica_envia_como_antes()
    {
        await ResetAsync();
        var owner = await ActorAsync();
        var item = await ItemAsync(100m);
        var id = await QuoteAsync(owner);
        var quote = await AddAsync(owner, id, Version(await GetAsync(owner, id)), item, 10m);
        var line = quote.GetProperty("items")[0];
        line.GetProperty("minimumPrice").ValueKind.Should().Be(JsonValueKind.Null);
        line.GetProperty("belowMinimum").GetBoolean().Should().BeFalse();
        quote.GetProperty("priceFloor").ValueKind.Should().Be(JsonValueKind.Null);
        (await JsonAsync(await owner.PostAsJsonAsync($"{Base}/{id}/send", new { version = Version(quote) }))).GetProperty("status").GetString().Should().Be("Sent");
    }

    [Fact]
    public async Task Abaixo_do_minimo_o_envio_pede_aprovacao_de_outra_pessoa()
    {
        await ResetAsync();
        var owner = await ActorAsync();
        await JsonAsync(await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
        {
            costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 0m, commissionPct = 0m, expensesPct = 0m, rounding = "Cent", minMarginPct = 20m,
            costAlertPct = 5m, version = (uint?)null,
        }));
        try
        {
            var seller = await ActorAsync("quotes.view", "quotes.create", "quotes.edit");
            var approverA = await ActorAsync("quotes.view", "quotes.edit", "quotes.approve");
            var approverB = await ActorAsync("quotes.view", "quotes.approve");
            var item = await ItemAsync(100m);
            var id = await QuoteAsync(owner);

            // CA 2 e 4: mínimo 100 ÷ 0,8 = 125 gravado na linha; 110 está abaixo.
            var quote = await AddAsync(seller, id, Version(await GetAsync(seller, id)), item, 110m);
            var line = quote.GetProperty("items")[0];
            line.GetProperty("minimumPrice").ValueKind.Should().Be(JsonValueKind.Null, "revisão M2: o vendedor não vê o valor");
            (await GetAsync(owner, id)).GetProperty("items")[0].GetProperty("minimumPrice").GetDecimal().Should().Be(125m);
            line.GetProperty("belowMinimum").GetBoolean().Should().BeTrue();
            quote.GetProperty("priceFloor").GetProperty("requestedByYou").GetBoolean().Should().BeTrue();

            // CA 5: sem quotes.approve, enviar é 403.
            Code(await JsonAsync(await seller.PostAsJsonAsync($"{Base}/{id}/send", new { version = Version(quote) }), HttpStatusCode.Forbidden))
                .Should().Be(QuoteService.PriceFloorApprovalCode);

            // CA 7: pedir aprovação avisa quem aprova.
            quote = await JsonAsync(await seller.PostAsJsonAsync($"{Base}/{id}/price-floor/request", new { version = Version(quote) }));
            quote.GetProperty("priceFloor").GetProperty("requestedAt").ValueKind.Should().Be(JsonValueKind.String);
            (await WithDbAsync(db => db.Notifications.CountAsync(n => n.Type == QuoteService.PriceFloorNotificationType && n.Link == QuoteService.Link(id)))).Should().BeGreaterThan(0);

            // CA 8: quem mexeu no preço (approverA) não aprova; approverB aprova e o vendedor envia.
            var lineId = quote.GetProperty("items")[0].GetProperty("id").GetGuid();
            quote = await JsonAsync(await approverA.PutAsJsonAsync($"{Base}/{id}/items/{lineId}", new
            {
                kind = "Product", itemId = item, description = "Linha PRC-04", quantity = 1m, unitPrice = 115m, resetPrice = false, version = Version(quote),
            }));
            Code(await JsonAsync(await approverA.PostAsJsonAsync($"{Base}/{id}/price-floor/approve", new { version = Version(quote) }), HttpStatusCode.Forbidden))
                .Should().Be(QuoteService.PriceFloorSegregationCode);
            quote = await JsonAsync(await approverB.PostAsJsonAsync($"{Base}/{id}/price-floor/approve", new { version = Version(quote) }));
            quote.GetProperty("priceFloor").GetProperty("approvedBy").ValueKind.Should().Be(JsonValueKind.String);
            (await JsonAsync(await seller.PostAsJsonAsync($"{Base}/{id}/send", new { version = Version(quote) }))).GetProperty("status").GetString().Should().Be("Sent");
            (await WithDbAsync(db => db.Quotes.AsNoTracking().Where(q => q.Id == id).Select(q => q.PriceFloorApprovedBy).SingleAsync())).Should().NotBeNull();
        }
        finally
        {
            await ResetAsync();
        }
    }

    [Fact]
    public async Task Revisao_A1_M2_B1_quem_gravou_abaixo_nao_aprova_o_pedinte_fica_e_o_minimo_so_para_quem_ve_custo()
    {
        await ResetAsync();
        var owner = await ActorAsync();
        await PolicyAsync(owner);
        try
        {
            var seller = await ActorAsync("quotes.view", "quotes.create", "quotes.edit");
            var approverA = await ActorAsync("quotes.view", "quotes.edit", "quotes.approve");
            var approverB = await ActorAsync("quotes.view", "quotes.approve");
            var item = await ItemAsync(100m);
            var id = await QuoteAsync(owner);
            var quote = await AddAsync(seller, id, Version(await GetAsync(seller, id)), item, 110m);

            // M2: o vendedor (sem pricing.view nem quotes.view_cost) vê só o booleano; o Proprietário vê o valor.
            quote.GetProperty("items")[0].GetProperty("minimumPrice").ValueKind.Should().Be(JsonValueKind.Null);
            quote.GetProperty("items")[0].GetProperty("belowMinimum").GetBoolean().Should().BeTrue();
            (await GetAsync(owner, id)).GetProperty("items")[0].GetProperty("minimumPrice").GetDecimal().Should().Be(125m);
            var updatedAt = await WithDbAsync(db => db.Quotes.AsNoTracking().Where(q => q.Id == id).Select(q => q.UpdatedAt).SingleAsync());
            updatedAt.Should().NotBeNull("B1: mudar as linhas marca o orçamento (a versão sobe)");

            // A1: approverA muda o preço depois do vendedor: o pedinte continua o vendedor, e os dois ficam de fora da aprovação.
            var lineId = quote.GetProperty("items")[0].GetProperty("id").GetGuid();
            quote = await JsonAsync(await approverA.PutAsJsonAsync($"{Base}/{id}/items/{lineId}", new
            {
                kind = "Product", itemId = item, description = "Linha PRC-04", quantity = 1m, unitPrice = 112m, resetPrice = false, version = Version(quote),
            }));
            quote.GetProperty("priceFloor").GetProperty("requestedBy").GetString().Should().NotBeNull();
            var saved = await WithDbAsync(db => db.Quotes.AsNoTracking().Where(q => q.Id == id).Select(q => new { q.PriceFloorRequestedBy, q.PriceFloorInvolved, q.UpdatedAt }).SingleAsync());
            saved.PriceFloorInvolved.Should().HaveCount(2);
            saved.UpdatedAt.Should().BeAfter(updatedAt!.Value);
            Code(await JsonAsync(await approverA.PostAsJsonAsync($"{Base}/{id}/price-floor/approve", new { version = Version(quote) }), HttpStatusCode.Forbidden))
                .Should().Be(QuoteService.PriceFloorSegregationCode);
            quote = await JsonAsync(await approverB.PostAsJsonAsync($"{Base}/{id}/price-floor/approve", new { version = Version(quote) }));
            quote.GetProperty("priceFloor").GetProperty("approvedBy").ValueKind.Should().Be(JsonValueKind.String);

            // B4: o aviso ao pedinte sai depois de gravar a aprovação (um só).
            (await WithDbAsync(db => db.Notifications.CountAsync(n => n.Type == QuoteService.PriceFloorNotificationType && n.UserId == saved.PriceFloorRequestedBy && n.Link == QuoteService.Link(id))))
                .Should().Be(1);
        }
        finally
        {
            await ResetAsync();
        }
    }

    [Fact]
    public async Task Revisao_B6_autoaprovacao_fica_no_historico_do_orcamento()
    {
        await ResetAsync();
        var (ownerId, owner) = await ActorWithIdAsync();
        await PolicyAsync(owner);
        // Sem outro aprovador elegível: os demais usuários ativos ficam inativos durante o teste.
        var others = await WithDbAsync(db => db.Users.Where(u => u.Id != ownerId && u.Status == BemAqui.Identity.Domain.UserStatus.Active).Select(u => u.Id).ToListAsync());
        await WithDbAsync(db => db.Users.Where(u => others.Contains(u.Id)).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, BemAqui.Identity.Domain.UserStatus.Inactive)));
        try
        {
            var item = await ItemAsync(100m);
            var id = await QuoteAsync(owner);
            var quote = await AddAsync(owner, id, Version(await GetAsync(owner, id)), item, 110m);
            (await JsonAsync(await owner.PostAsJsonAsync($"{Base}/{id}/send", new { version = Version(quote) }))).GetProperty("status").GetString().Should().Be("Sent");
            (await WithDbAsync(db => db.Quotes.AsNoTracking().Where(q => q.Id == id).Select(q => q.PriceFloorSelfApproved).SingleAsync())).Should().BeTrue();
            (await WithDbAsync(db => db.AuditEntries.CountAsync(a => a.EntityId == id.ToString() && a.Action == QuoteService.PriceFloorSelfApprovedAudit))).Should().Be(1);
        }
        finally
        {
            await WithDbAsync(db => db.Users.Where(u => others.Contains(u.Id)).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, BemAqui.Identity.Domain.UserStatus.Active)));
            await ResetAsync();
        }
    }
}
