using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Finance;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// PRC-04 no pedido de venda (Testcontainers): sem política nada muda (regressão); com margem mínima, a linha grava o mínimo, confirmar abaixo dele
/// exige <c>sales.approve</c> de quem não pediu o preço, "Pedir aprovação" e "Aprovar preço", editar apaga a aprovação e o aplicativo nunca confirma.
/// Custo médio 40 (entrada de estoque) e margem mínima 20% sem despesas: mínimo 50; preço 100.
/// </summary>
public sealed class PriceFloorSalesOrderTests(BillingSlipFixture fixture) : IClassFixture<BillingSlipFixture>
{
    private const string Orders = "/api/v1/sales/orders";

    private sealed record Setup(HttpClient Owner, Guid OwnerId, Guid Customer, Guid Location);

    private Setup? _setup;

    private async Task<Setup> SetupAsync()
    {
        if (_setup is not null)
        {
            return _setup;
        }

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>()
                .ApplyProfileAsync(fixture.TenantA.Id, BusinessProfileCatalog.Retail, null, null)).IsSuccess.Should().BeTrue();
        }

        fixture.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        var (ownerId, owner) = await fixture.ActorAsync(owner: true);
        var party = await Ok(await owner.PostAsJsonAsync("/api/v1/parties", new
        {
            kind = "PJ", document = (string?)null, legalName = "Cliente PRC-04 " + Guid.NewGuid().ToString("N")[..6], roles = new[] { "Customer" },
        }), HttpStatusCode.Created);
        var location = await fixture.QueryAsync(async db =>
        {
            var l = new Location { Code = "PF-" + Guid.NewGuid().ToString("N")[..10], Name = "Loja PRC-04", CreatedAt = DateTimeOffset.UtcNow };
            db.Locations.Add(l);
            await db.SaveChangesAsync();
            return l.Id;
        });
        // Limite de desconto alto: o teste isola o mínimo do limite de desconto (VND-02a CA 7), que continua valendo à parte.
        await Ok(await owner.PutAsJsonAsync(Orders + "/parameters", new
        {
            discountLimitPct = 100m, appDiscountLimitPct = 100m, holdHours = 48, appHoldHours = 2, chargeDays = 1, appChargeDays = 3, appMaxLineQty = 50m, appMaxOrderQty = 200m,
            appUnpaidAlertCount = 10, bankSlipPaymentMethodId = (Guid?)null,
        }));
        _setup = new Setup(owner, ownerId, party.GetProperty("id").GetGuid(), location);
        return _setup;
    }

    private Task<int> ResetPolicyAsync() => fixture.QueryAsync(async db =>
    {
        await db.PricingCategoryRules.IgnoreQueryFilters().ExecuteDeleteAsync();
        return await db.PricingPolicies.ExecuteDeleteAsync();
    });

    private static async Task PolicyAsync(HttpClient owner) => await Ok(await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
    {
        costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 0m, commissionPct = 0m, expensesPct = 0m, rounding = "Cent", minMarginPct = 20m,
        costAlertPct = 5m, version = (uint?)null,
    }));

    /// <summary>Produto com preço 100 na tabela padrão e 10 unidades a custo 40 no local.</summary>
    private async Task<Guid> ProductAsync(Guid location)
    {
        await using var scope = await fixture.ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
        var item = new Item { Type = ItemType.Merchandise, Code = "PF-" + Guid.NewGuid().ToString("N")[..10], Name = "Peça PF " + Guid.NewGuid().ToString("N")[..4], UnitId = unit, Ncm = "84313110", CreatedAt = DateTimeOffset.UtcNow };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        var defaults = scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.CatalogDefaults>();
        var product = new BemAqui.Catalog.Domain.Product { ItemId = item.Id, CategoryId = (await defaults.GeneralCategoryAsync()).Id, SaleName = item.Name, CreatedAt = DateTimeOffset.UtcNow };
        db.Products.Add(product);
        db.PriceListItems.Add(new BemAqui.Catalog.Domain.PriceListItem { PriceListId = (await defaults.DefaultPriceListAsync()).Id, ProductId = product.Id, Price = 100m, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
            .PostAsync(new StockPosting(StockMovementType.Receipt, item.Id, location, null, 10m, 40m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
        await transaction.CommitAsync();
        return product.Id;
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private static uint Version(JsonElement order) => order.GetProperty("version").GetUInt32();

    private static Guid Id(JsonElement order) => order.GetProperty("id").GetGuid();

    private static async Task<JsonElement> DraftAsync(HttpClient client, Setup s, Guid product, decimal discount) =>
        await Ok(await client.SendAsync(Post(Orders, new { customerId = s.Customer, stockLocationId = s.Location, lines = new[] { new { productId = product, quantity = 1m, discount } } })),
            HttpStatusCode.Created);

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, JsonElement order) =>
        client.PostAsJsonAsync($"{Orders}/{Id(order)}/confirm", new { version = Version(order), acceptNewPrices = false });

    private static string? Code(JsonElement problem) => problem.GetProperty("code").GetString();

    [Fact]
    public async Task Regressao_sem_politica_o_pedido_confirma_como_antes()
    {
        var s = await SetupAsync();
        await ResetPolicyAsync();
        var product = await ProductAsync(s.Location);
        var (_, seller) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit");

        var order = await DraftAsync(seller, s, product, discount: 90m);
        var line = order.GetProperty("lines")[0];
        line.GetProperty("minimumPrice").ValueKind.Should().Be(JsonValueKind.Null);
        line.GetProperty("belowMinimum").GetBoolean().Should().BeFalse();
        order.GetProperty("priceFloor").ValueKind.Should().Be(JsonValueKind.Null);
        order.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).Should().NotContain("BelowMinimum");
        (await Ok(await ConfirmAsync(seller, order))).GetProperty("status").GetString().Should().Be("Open");
    }

    [Fact]
    public async Task Abaixo_do_minimo_pede_aprovacao_de_outra_pessoa_e_a_edicao_apaga()
    {
        var s = await SetupAsync();
        await ResetPolicyAsync();
        await PolicyAsync(s.Owner);
        try
        {
            var product = await ProductAsync(s.Location);
            var (_, seller) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit");
            var (_, approverA) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit", "sales.approve");
            var (_, approverB) = await fixture.ActorAsync(owner: false, "sales.view", "sales.approve");

            // CA 2 e 4: o mínimo (40 ÷ 0,8 = 50) gravado na linha; 100 − 60 = 40 está abaixo.
            var order = await DraftAsync(seller, s, product, discount: 60m);
            var line = order.GetProperty("lines")[0];
            line.GetProperty("minimumPrice").ValueKind.Should().Be(JsonValueKind.Null, "revisão M2: o vendedor não vê o valor");
            line.GetProperty("belowMinimum").GetBoolean().Should().BeTrue();
            (await Ok(await s.Owner.GetAsync($"{Orders}/{Id(order)}"))).GetProperty("lines")[0].GetProperty("minimumPrice").GetDecimal().Should().Be(50m);
            order.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).Should().Contain("BelowMinimum");
            order.GetProperty("priceFloor").GetProperty("requestedByYou").GetBoolean().Should().BeTrue("o vendedor gravou o preço abaixo do mínimo (CA 8)");

            // CA 6: sem sales.approve, 403.
            Code(await Ok(await ConfirmAsync(seller, order), HttpStatusCode.Forbidden)).Should().Be(SalesOrderService.PriceFloorApprovalCode);

            // CA 7: pedir aprovação grava quem e quando (e avisa quem aprova); o vendedor segue editando.
            order = await Ok(await seller.PostAsJsonAsync($"{Orders}/{Id(order)}/price-floor/request", new { version = Version(order) }));
            order.GetProperty("priceFloor").GetProperty("requestedAt").ValueKind.Should().Be(JsonValueKind.String);
            (await fixture.QueryAsync(db => db.Notifications.CountAsync(n => n.Type == SalesOrderService.PriceFloorNotificationType && n.Link == SalesOrderService.Link(Id(order))))).Should().BeGreaterThan(0);

            // CA 8: quem editou o preço (approverA) vira quem pediu e não aprova; approverB aprova.
            order = await Ok(await approverA.PutAsJsonAsync($"{Orders}/{Id(order)}", new
            {
                customerId = s.Customer, lines = new[] { new { productId = product, quantity = 1m, discount = 55m } }, orderDiscount = 0m, stockLocationId = s.Location, note = (string?)null,
                version = Version(order),
            }));
            Code(await Ok(await approverA.PostAsJsonAsync($"{Orders}/{Id(order)}/price-floor/approve", new { version = Version(order) }), HttpStatusCode.Forbidden))
                .Should().Be(SalesOrderService.PriceFloorSegregationCode);
            Code(await Ok(await ConfirmAsync(approverA, order), HttpStatusCode.Forbidden)).Should().Be(SalesOrderService.PriceFloorSegregationCode);
            order = await Ok(await approverB.PostAsJsonAsync($"{Orders}/{Id(order)}/price-floor/approve", new { version = Version(order) }));
            order.GetProperty("priceFloor").GetProperty("approvedBy").ValueKind.Should().Be(JsonValueKind.String);
            order.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).Should().NotContain("BelowMinimum");

            // CA 9: editar depois da aprovação apaga; aprovado de novo, o vendedor confirma sozinho.
            order = await Ok(await seller.PutAsJsonAsync($"{Orders}/{Id(order)}", new
            {
                customerId = s.Customer, lines = new[] { new { productId = product, quantity = 1m, discount = 58m } }, orderDiscount = 0m, stockLocationId = s.Location, note = (string?)null,
                version = Version(order),
            }));
            order.GetProperty("priceFloor").GetProperty("approvedBy").ValueKind.Should().Be(JsonValueKind.Null);
            order = await Ok(await approverB.PostAsJsonAsync($"{Orders}/{Id(order)}/price-floor/approve", new { version = Version(order) }));
            var confirmed = await Ok(await ConfirmAsync(seller, order));
            confirmed.GetProperty("status").GetString().Should().Be("Open");
            confirmed.GetProperty("timeline").EnumerateArray().Select(t => t.GetProperty("action").GetString()).Should().Contain("price_floor_approve");
            (await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().Where(o => o.Id == Id(order)).Select(o => o.PriceFloorApprovedBy).SingleAsync())).Should().NotBeNull();
        }
        finally
        {
            await ResetPolicyAsync();
        }
    }

    [Fact]
    public async Task Aplicativo_nunca_confirma_abaixo_do_minimo()
    {
        var s = await SetupAsync();
        await ResetPolicyAsync();
        await PolicyAsync(s.Owner);
        try
        {
            var product = await ProductAsync(s.Location);
            var app = new SalesOrderActor(SalesOrderOrigin.Conecta, s.OwnerId, Guid.NewGuid(), "Conecta");
            await using var scope = await fixture.ScopeAsync();
            var service = scope.ServiceProvider.GetRequiredService<SalesOrderService>();
            var created = await service.CreateAsync(new SalesOrderInput(s.Customer, [new SalesOrderLineInput(product, 1m, 70m)], StockLocationId: s.Location), app);
            created.IsSuccess.Should().BeTrue();
            created.Value.Problems.Should().Contain(SalesOrderProblem.BelowMinimum);
            created.Value.PriceFloor!.RequestedByYou.Should().BeFalse();

            var confirm = await service.ConfirmAsync(created.Value.Id, new SalesOrderConfirmInput(created.Value.Version), app);
            confirm.Error!.Code.Should().Be(SalesOrderService.PriceFloorApprovalCode);
            var approve = await service.ApprovePriceFloorAsync(created.Value.Id, new SalesOrderVersionInput(created.Value.Version), app);
            approve.Error!.Code.Should().Be(SalesOrderService.PriceFloorApprovalCode);
        }
        finally
        {
            await ResetPolicyAsync();
        }
    }

    private static async Task<JsonElement> EditAsync(HttpClient client, Setup s, JsonElement order, Guid product, decimal discount, string? note = null, decimal quantity = 1m) =>
        await Ok(await client.PutAsJsonAsync($"{Orders}/{Id(order)}", new
        {
            customerId = s.Customer, lines = new[] { new { productId = product, quantity, discount } }, orderDiscount = 0m, stockLocationId = s.Location, note,
            version = Version(order),
        }));

    [Fact]
    public async Task Revisao_A1_B2_M1_M2_envolvidos_nao_aprovam_nota_nao_apaga_e_preco_novo_pede_de_novo()
    {
        var s = await SetupAsync();
        await ResetPolicyAsync();
        await PolicyAsync(s.Owner);
        try
        {
            var product = await ProductAsync(s.Location);
            var (sellerId, seller) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit");
            var (_, approverA) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit", "sales.approve");
            var (_, approverB) = await fixture.ActorAsync(owner: false, "sales.view", "sales.approve");

            // M2: sem pricing.view nem sales.view_cost, só o booleano; o Proprietário vê o valor.
            var order = await DraftAsync(seller, s, product, discount: 60m);
            order.GetProperty("lines")[0].GetProperty("minimumPrice").ValueKind.Should().Be(JsonValueKind.Null);
            order.GetProperty("lines")[0].GetProperty("belowMinimum").GetBoolean().Should().BeTrue();
            (await Ok(await s.Owner.GetAsync($"{Orders}/{Id(order)}"))).GetProperty("lines")[0].GetProperty("minimumPrice").GetDecimal().Should().Be(50m);

            // A1: approverA grava outro preço abaixo e pede a aprovação: o pedinte continua o vendedor, e approverA também não aprova.
            order = await EditAsync(approverA, s, order, product, 55m);
            order = await Ok(await approverA.PostAsJsonAsync($"{Orders}/{Id(order)}/price-floor/request", new { version = Version(order) }));
            order.GetProperty("priceFloor").GetProperty("requestedByYou").GetBoolean().Should().BeTrue("approverA gravou e pediu: está entre os envolvidos");
            (await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().Where(o => o.Id == Id(order)).Select(o => o.PriceFloorRequestedBy).SingleAsync())).Should().Be(sellerId);
            Code(await Ok(await approverA.PostAsJsonAsync($"{Orders}/{Id(order)}/price-floor/approve", new { version = Version(order) }), HttpStatusCode.Forbidden))
                .Should().Be(SalesOrderService.PriceFloorSegregationCode);
            order = await Ok(await approverB.PostAsJsonAsync($"{Orders}/{Id(order)}/price-floor/approve", new { version = Version(order) }));

            // B2: mudar só a observação não apaga a aprovação.
            order = await EditAsync(seller, s, order, product, 55m, note: "Entregar à tarde");
            order.GetProperty("priceFloor").GetProperty("approvedBy").ValueKind.Should().Be(JsonValueKind.String);
            order.GetProperty("timeline").EnumerateArray().Select(t => t.GetProperty("action").GetString()).Should().Contain(SalesOrderService.PriceFloorBelowAction);

            // M1: o preço da tabela caiu depois da aprovação: confirmar com o preço novo pede a aprovação de novo.
            await fixture.QueryAsync(db => db.PriceListItems.Where(p => p.ProductId == product).ExecuteUpdateAsync(p => p.SetProperty(x => x.Price, 90m)));
            Code(await Ok(await seller.PostAsJsonAsync($"{Orders}/{Id(order)}/confirm", new { version = Version(order), acceptNewPrices = true }), HttpStatusCode.Forbidden))
                .Should().Be(SalesOrderService.PriceFloorApprovalCode);
        }
        finally
        {
            await ResetPolicyAsync();
        }
    }

    [Fact]
    public async Task Revisao_B4_aviso_da_aprovacao_so_sai_com_o_pedido_gravado()
    {
        var s = await SetupAsync();
        await ResetPolicyAsync();
        await PolicyAsync(s.Owner);
        try
        {
            var product = await ProductAsync(s.Location);
            var (sellerId, seller) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit");
            var (_, approver) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit", "sales.approve");

            // 11 unidades (há 10): a confirmação aprova o preço mas falha na reserva; nada é gravado e o vendedor não recebe "aprovado".
            var order = await Ok(await seller.SendAsync(Post(Orders, new { customerId = s.Customer, stockLocationId = s.Location, lines = new[] { new { productId = product, quantity = 11m, discount = 600m } } })),
                HttpStatusCode.Created);
            (await ConfirmAsync(approver, order)).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await fixture.QueryAsync(db => db.Notifications.CountAsync(n => n.UserId == sellerId && n.Type == SalesOrderService.PriceFloorNotificationType))).Should().Be(0);
            (await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().Where(o => o.Id == Id(order)).Select(o => o.PriceFloorApprovedBy).SingleAsync())).Should().BeNull();
        }
        finally
        {
            await ResetPolicyAsync();
        }
    }

    [Fact]
    public async Task Revisao_M5_baixar_a_margem_minima_avisa_o_Proprietario_e_fica_no_historico()
    {
        var s = await SetupAsync();
        await ResetPolicyAsync();
        await PolicyAsync(s.Owner);
        try
        {
            var policyId = await fixture.QueryAsync(db => db.PricingPolicies.AsNoTracking().Select(p => p.Id).SingleAsync());
            await Ok(await s.Owner.PutAsJsonAsync("/api/v1/pricing/policy", new
            {
                costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 0m, commissionPct = 0m, expensesPct = 0m, rounding = "Cent", minMarginPct = 10m,
                costAlertPct = 5m, version = (uint?)null,
            }));
            var notice = await fixture.QueryAsync(db => db.Notifications.AsNoTracking()
                .Where(n => n.UserId == s.OwnerId && n.Type == BemAqui.Pricing.Application.MinimumReductionAlerts.NotificationType).OrderByDescending(n => n.CreatedAt).FirstAsync());
            notice.Title.Should().Contain("20%").And.Contain("10%");
            (await fixture.QueryAsync(db => db.AuditEntries.CountAsync(a => a.EntityId == policyId.ToString() && a.Action == BemAqui.Pricing.Application.MinimumReductionAlerts.AuditAction)))
                .Should().Be(1);
        }
        finally
        {
            await ResetPolicyAsync();
        }
    }

    [Fact]
    public void Revisao_regras_puras_envolvidos_oraculo_do_aplicativo_e_reducao()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var t0 = DateTimeOffset.UtcNow;
        // A1: só conta quem gravou ou pediu depois da última aprovação, mais o pedinte.
        SalesOrderService.Involved([
            (SalesOrderService.PriceFloorBelowAction, a, t0), (SalesOrderService.PriceFloorApproveAction, c, t0.AddMinutes(1)),
            (SalesOrderService.PriceFloorBelowAction, b, t0.AddMinutes(2)), (SalesOrderService.PriceFloorRequestAction, b, t0.AddMinutes(3)), ("edit", c, t0.AddMinutes(4)),
        ], requestedBy: null).Should().BeEquivalentTo([b]);
        SalesOrderService.Involved([(SalesOrderService.PriceFloorBelowAction, a, t0)], requestedBy: c).Should().BeEquivalentTo([a, c]);

        // M6: com o desconto acima do limite do aplicativo, a API não conta que também passou do mínimo.
        SalesOrderService.AppSeesPriceFloor([SalesOrderProblem.BelowMinimum]).Should().BeTrue();
        SalesOrderService.AppSeesPriceFloor([SalesOrderProblem.BelowMinimum, SalesOrderProblem.DiscountNeedsApproval]).Should().BeFalse();

        // M5: tirar o mínimo também é redução; subir não é.
        BemAqui.Pricing.Application.MinimumReductionAlerts.IsReduction(20m, 10m).Should().BeTrue();
        BemAqui.Pricing.Application.MinimumReductionAlerts.IsReduction(20m, null).Should().BeTrue();
        BemAqui.Pricing.Application.MinimumReductionAlerts.IsReduction(10m, 20m).Should().BeFalse();
        BemAqui.Pricing.Application.MinimumReductionAlerts.IsReduction(null, 5m).Should().BeFalse();
    }
}
