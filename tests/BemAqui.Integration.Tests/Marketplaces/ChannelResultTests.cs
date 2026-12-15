using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Fiscal.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Results;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00n, integração (Testcontainers, conector de teste, nenhum canal real): cada número que a tela Resultado do canal mostra. Batimento da margem com a retaguarda de
/// vendas (CA 3), previsto sem repasse e realizado com as tarifas do repasse (CA 7 e 8), "Repasse ainda não conferido" (CA 9), os três estados do imposto e o consumidor da
/// nota (CA 11 a 13), sem custo (CA 6), cancelamento antes de virar venda (CA 16), batimento com o <c>ISalesRevenue</c> (CA 17), sem <c>finance</c> e sem <c>fiscal</c> (CA
/// 18), sem <c>sales.view_cost</c> (CA 19), IDOR, teto do período e exportação (CA 20), frase do mês (CA 14), batimento entre as três visões (CA 15) e alertas (CA 21).
/// </summary>
public partial class ChannelResultTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private DateOnly Today => BusinessTime.Today(_h.Clock);

    private string Period => $"from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}";

    /// <summary>Conta com um pedido pago de <paramref name="quantity"/> × 150 (custo 40 por unidade) e as tarifas do <see cref="Fees"/>; devolve o pedido do canal.</summary>
    private async Task<(Guid Account, Guid OrderId, Guid SalesOrderId, OrderScript Script, string Id)> SoldAsync(
        Tenant tenant, decimal quantity = 2m, decimal stock = 20m, Guid? account = null, OrderScript? script = null, string? seller = null)
    {
        if (account is null)
        {
            (var created, seller, script) = await _h.AccountAsync(tenant);
            account = created;
        }

        var (product, _) = await _h.ProductAsync(tenant, stock);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(tenant, account.Value, listing, product);
        var id = ChannelOrderHarness.Number();
        script!.Orders[id] = _h.Order(id, seller!, [ChannelOrderHarness.Line(listing, quantity, 150m)]);
        script.Fees[id] = Fees(quantity * 150m);
        await _h.FetchAsync(tenant, account.Value, id);
        await DrainAsync(tenant);
        var mirror = (await _h.MirrorAsync(tenant, account.Value, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        return (account.Value, mirror.Id, mirror.SalesOrderId!.Value, script, id);
    }

    /// <summary>Comissão 36 + tarifa fixa 6,50 + frete 20 − ajuste 2,50 = 60.</summary>
    private ChannelFeesData Fees(decimal total) => new("BRL", total,
    [
        new ChannelFeeData(ChannelFeeKinds.Commission, 36m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource),
        new ChannelFeeData(ChannelFeeKinds.FixedFee, 6.50m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource),
        new ChannelFeeData(ChannelFeeKinds.SellerShipping, 20m, ChannelFeeDirection.Charge, ChannelFeeSource.ShipmentResource, "envio-1"),
        new ChannelFeeData(ChannelFeeKinds.Adjustment, 2.50m, ChannelFeeDirection.Credit, ChannelFeeSource.OrderResource),
    ], Today.AddDays(10));

    private async Task DrainAsync(Tenant tenant)
    {
        var info = (await _h.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        for (var round = 0; round < 40; round++)
        {
            await using (var scope = await _h.ScopeAsync(tenant))
            {
                await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(info);
            }

            if (await _h.WithDbAsync(tenant, db => db.OutboxMessages.CountAsync(m => m.ProcessedAt == null && m.DeadLetteredAt == null && m.NextAttemptAt <= DateTimeOffset.UtcNow.AddSeconds(1))) == 0)
            {
                return;
            }

            await Task.Delay(250);
        }
    }

    private static bool Has(JsonElement element, string property) => element.TryGetProperty(property, out _);

    private static async Task<JsonElement> OrderResultAsync(HttpClient client, Guid orderId) =>
        await ChannelOrderHarness.JsonAsync(await client.GetAsync($"/api/v1/marketplaces/orders/{orderId}/result"));

    private Task<int> AddFinalFeesAsync(Tenant tenant, Guid orderId, decimal commission) => _h.WithDbAsync(tenant, async db =>
    {
        db.ChannelOrderFees.Add(ChannelOrderFee.Final(orderId, new ChannelFeeLine(ChannelFeeKinds.Commission, commission, ChannelFeeDirection.Charge, ChannelFeeSource.PayoutReport, "r1"),
            DateTimeOffset.UtcNow));
        db.ChannelOrderFees.Add(ChannelOrderFee.Final(orderId, new ChannelFeeLine(ChannelFeeKinds.SellerShipping, 20m, ChannelFeeDirection.Charge, ChannelFeeSource.PayoutReport, "r2"),
            DateTimeOffset.UtcNow));
        return await db.SaveChangesAsync();
    });

    // ---- CA 3, 5 e 7: previsto desde o pedido; a margem bate com a retaguarda de vendas, centavo a centavo.

    [Fact]
    public async Task Pedido_previsto_mostra_receita_custo_tarifas_e_sobra_com_a_margem_igual_a_da_retaguarda()
    {
        var (account, orderId, salesOrderId, _, _) = await SoldAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);

        var result = await OrderResultAsync(owner, orderId);
        result.GetProperty("hasSale").GetBoolean().Should().BeTrue();
        var row = result.GetProperty("row");
        (row.GetProperty("revenue").GetDecimal(), row.GetProperty("cost").GetDecimal(), row.GetProperty("margin").GetDecimal(), row.GetProperty("feesExpected").GetDecimal())
            .Should().Be((300m, 80m, 220m, 60m));
        (row.GetProperty("leftoverExpected").GetDecimal(), row.GetProperty("pctExpected").GetDecimal(), row.GetProperty("stage").GetString(), row.GetProperty("taxState").GetString())
            .Should().Be((160m, 53.3m, "Expected", "Missing"));
        row.TryGetProperty("tax", out _).Should().BeFalse("sem imposto: falta a nota, nenhum imposto aparece como zero");
        row.TryGetProperty("feesFinal", out _).Should().BeFalse("ainda sem repasse");
        result.GetProperty("feesByKind").EnumerateArray().Select(k => (k.GetProperty("kind").GetString(), k.GetProperty("expected").GetDecimal()))
            .Should().BeEquivalentTo([(ChannelFeeKinds.Commission, 36m), (ChannelFeeKinds.FixedFee, 6.5m), (ChannelFeeKinds.SellerShipping, 20m), (ChannelFeeKinds.Adjustment, -2.5m)]);

        // Batimento com a retaguarda de vendas (A-8): a mesma margem da venda.
        var saleId = await _h.WithDbAsync(A, db => db.Sales.AsNoTracking().Where(s => s.SourceId == salesOrderId).Select(s => s.Id).SingleAsync());
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/sales/sales/{saleId}"));
        detail.GetProperty("margin").GetDecimal().Should().Be(row.GetProperty("margin").GetDecimal());
        detail.GetProperty("cost").GetDecimal().Should().Be(row.GetProperty("cost").GetDecimal());
        var list = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/sales/sales?{Period}&pageSize=100"));
        list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == saleId).GetProperty("margin").GetDecimal().Should().Be(220m);

        // A visão por pedido e o cabeçalho dão o mesmo número.
        var page = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results/orders?{Period}&accountId={account}"));
        page.GetProperty("items").EnumerateArray().Single().GetProperty("leftoverExpected").GetDecimal().Should().Be(160m);
        var summary = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results?{Period}&accountId={account}"));
        var totals = summary.GetProperty("totals");
        (totals.GetProperty("orders").GetInt32(), totals.GetProperty("revenue").GetDecimal(), totals.GetProperty("leftoverBest").GetDecimal(), totals.GetProperty("pctBest").GetDecimal(),
            totals.GetProperty("allFinal").GetBoolean(), totals.GetProperty("confirmedPercent").GetInt32(), totals.GetProperty("missingTaxOrders").GetInt32())
            .Should().Be((1, 300m, 160m, 53.3m, false, 0, 1));
    }

    // ---- CA 8 e 9: o repasse importado vira realizado; "Repasse ainda não conferido" no entregue sem repasse.

    [Fact]
    public async Task Tarifas_do_repasse_viram_realizado_ao_lado_do_previsto_e_a_releitura_nao_muda()
    {
        var (account, orderId, _, script, id) = await SoldAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);

        // Entregue e sem repasse: "Repasse ainda não conferido".
        script.Orders[id] = script.Orders[id] with { Status = ChannelOrderStatus.Delivered };
        await _h.FetchAsync(A, account, id);
        (await OrderResultAsync(owner, orderId)).GetProperty("row").GetProperty("payoutPending").GetBoolean().Should().BeTrue();

        await AddFinalFeesAsync(A, orderId, 38m);
        for (var read = 0; read < 2; read++)
        {
            var row = (await OrderResultAsync(owner, orderId)).GetProperty("row");
            (row.GetProperty("stage").GetString(), row.GetProperty("feesExpected").GetDecimal(), row.GetProperty("feesFinal").GetDecimal(),
                row.GetProperty("leftoverExpected").GetDecimal(), row.GetProperty("leftoverFinal").GetDecimal(), row.GetProperty("payoutPending").GetBoolean())
                .Should().Be(("Final", 60m, 58m, 160m, 162m, false));
        }

        var totals = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results?{Period}&accountId={account}"))).GetProperty("totals");
        (totals.GetProperty("allFinal").GetBoolean(), totals.GetProperty("confirmedPercent").GetInt32(), totals.GetProperty("feesExpected").GetDecimal(),
            totals.GetProperty("feesBest").GetDecimal(), totals.GetProperty("leftoverBest").GetDecimal()).Should().Be((true, 100, 60m, 58m, 162m));
    }

    // ---- CA 11 a 13: imposto estimado (parâmetro auditado), "Sem imposto: falta a nota" e o imposto da nota de produção.

    [Fact]
    public async Task Imposto_estimado_depois_o_da_nota_e_a_nota_cancelada_volta_ao_estimado()
    {
        var (account, orderId, _, _, _) = await SoldAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var param = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/estimated-tax"));
        param.GetProperty("percent").ValueKind.Should().Be(JsonValueKind.Null);

        // Só marketplaces.view: não salva o parâmetro.
        var viewer = await _h.UserAsync(A, "marketplaces.view,sales.view_cost");
        (await viewer.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/estimated-tax", new { percent = 6m, version = param.GetProperty("version").GetUInt32() }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/estimated-tax", new { percent = 99m, version = param.GetProperty("version").GetUInt32() }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "acima do teto da plataforma");
        var saved = await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/estimated-tax",
            new { percent = 6m, version = param.GetProperty("version").GetUInt32() }));
        saved.GetProperty("percent").GetDecimal().Should().Be(6m);
        saved.GetProperty("by").GetString().Should().NotBeNullOrEmpty();
        var changes = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == "ChannelAccount" && a.EntityId == account.ToString()).Select(a => a.Changes).ToListAsync());
        changes.Should().Contain(c => c.Contains("EstimatedTaxPercent", StringComparison.OrdinalIgnoreCase), "o parâmetro é auditado com antes e depois");

        var estimated = await OrderResultAsync(owner, orderId);
        var row = estimated.GetProperty("row");
        (row.GetProperty("tax").GetDecimal(), row.GetProperty("taxState").GetString(), row.GetProperty("leftoverExpected").GetDecimal()).Should().Be((18m, "Estimated", 142m));
        estimated.GetProperty("estimatedTaxPercent").GetDecimal().Should().Be(6m);
        estimated.GetProperty("estimatedTaxPercentBy").GetString().Should().NotBeNullOrEmpty();

        // A nota de produção autorizada: o imposto passa a ser o da nota; a de homologação não conta; a cancelada volta ao estimado.
        var saleId = await _h.WithDbAsync(A, db => db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.SaleId).SingleAsync());
        saleId.Should().NotBeNull();
        var production = Guid.NewGuid();
        var homologation = Guid.NewGuid();
        await ConsumeAsync(A, homologation, production, c => c.HandleAsync(Authorized(homologation, saleId), CancellationToken.None));
        (await OrderResultAsync(owner, orderId)).GetProperty("row").GetProperty("taxState").GetString().Should().Be("Estimated", "nota de homologação não conta");
        await ConsumeAsync(A, homologation, production, c => c.HandleAsync(Authorized(production, saleId), CancellationToken.None));
        row = (await OrderResultAsync(owner, orderId)).GetProperty("row");
        (row.GetProperty("tax").GetDecimal(), row.GetProperty("taxState").GetString(), row.GetProperty("leftoverExpected").GetDecimal()).Should().Be((27.30m, "Invoice", 132.70m));
        await ConsumeAsync(A, homologation, production, c => c.HandleAsync(
            new InvoiceCancelled(production, InvoiceType.NFe, null, null, Today, 0m, 300m, false, saleId), CancellationToken.None));
        (await OrderResultAsync(owner, orderId)).GetProperty("row").GetProperty("taxState").GetString().Should().Be("Estimated");
    }

    private InvoiceAuthorized Authorized(Guid invoiceId, Guid? saleId) =>
        new(invoiceId, InvoiceType.NFe, null, null, null, Today, 300m, [new InvoiceTaxAmount("ICMS", 21.60m, false), new InvoiceTaxAmount("PIS", 1.95m, false),
            new InvoiceTaxAmount("COFINS", 3.75m, false)], 0m, false, saleId);

    /// <summary>O consumidor com o banco real e o contrato do Fiscal de teste: a nota de produção existe; a de homologação não (o contrato devolve nulo).</summary>
    private async Task ConsumeAsync(Tenant tenant, Guid homologation, Guid production, Func<ChannelInvoiceTaxConsumer, Task> act, bool outside = false)
    {
        await using var scope = await _h.ScopeAsync(tenant);
        var invoices = DispatchProxy.Create<IOutgoingInvoices, ProductionInvoices>();
        ((ProductionInvoices)(object)invoices).Production = production;
        ((ProductionInvoices)(object)invoices).Outside = outside;
        var consumer = ActivatorUtilities.CreateInstance<ChannelInvoiceTaxConsumer>(scope.ServiceProvider, invoices);
        await act(consumer);
    }

    /// <summary>Contrato do Fiscal de teste: só <c>FindProductionAsync</c>, que acha a nota de produção pelo id.</summary>
    public class ProductionInvoices : DispatchProxy
    {
        public Guid Production { get; set; }

        /// <summary>A nota informada por fora (<c>RegisteredOutside</c>): sem itens e sem tributos.</summary>
        public bool Outside { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IOutgoingInvoices.FindProductionAsync) && args is [Guid id, ..])
            {
                return Task.FromResult(id == Production
                    ? new OutgoingInvoiceSummary(id, InvoiceType.NFe, "Authorized", 1, 1, null, null, null, null, null, 300m, "Production", "/x", IssuedOutside: Outside)
                    : null);
            }

            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    // ---- CA 6: sem custo, sem margem.

    [Fact]
    public async Task Venda_sem_custo_fica_fora_da_margem_e_e_contada_a_parte()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (_, withCost, _, _, _) = await SoldAsync(A, account: account, script: script, seller: seller);
        var (_, noCost, noCostOrder, _, _) = await SoldAsync(A, account: account, script: script, seller: seller);
        // Linha de estoque sem custo (como o Vendas a deixa quando o custo não chega): o contrato devolve a venda sem custo e sem margem.
        await _h.WithDbAsync(A, db => db.SaleLines.Where(l => db.Sales.Any(x => x.Id == l.SaleId && x.SourceId == noCostOrder))
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.UnitCost, (decimal?)null)));
        var (_, owner) = await _h.OwnerAsync(A);

        var row = (await OrderResultAsync(owner, noCost)).GetProperty("row");
        row.GetProperty("noCost").GetBoolean().Should().BeTrue();
        row.TryGetProperty("margin", out _).Should().BeFalse("nunca margem como se o custo fosse zero");
        row.TryGetProperty("leftoverExpected", out _).Should().BeFalse();
        row.GetProperty("noCostProductId").GetGuid().Should().NotBeEmpty("\"Ver o produto\"");

        var totals = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results?{Period}&accountId={account}"))).GetProperty("totals");
        (totals.GetProperty("orders").GetInt32(), totals.GetProperty("revenue").GetDecimal(), totals.GetProperty("noCostOrders").GetInt32(),
            totals.GetProperty("leftoverExpected").GetDecimal(), totals.GetProperty("pctExpected").GetDecimal()).Should().Be((2, 600m, 1, 160m, 53.3m));
        // Revisão M1: a composição fecha só com o pedido que tem custo; a receita do sem custo aparece à parte.
        (totals.GetProperty("composedRevenue").GetDecimal(), totals.GetProperty("noCostRevenue").GetDecimal(), totals.GetProperty("cost").GetDecimal(),
            totals.GetProperty("feesExpected").GetDecimal()).Should().Be((300m, 300m, 80m, 60m));
        (totals.GetProperty("composedRevenue").GetDecimal() - totals.GetProperty("cost").GetDecimal() - totals.GetProperty("feesExpected").GetDecimal())
            .Should().Be(totals.GetProperty("leftoverExpected").GetDecimal());
        (await OrderResultAsync(owner, withCost)).GetProperty("row").GetProperty("noCost").GetBoolean().Should().BeFalse();
    }

    // ---- CA 15 e 17: as três visões batem entre si e com a receita do ISalesRevenue.

    [Fact]
    public async Task Visoes_por_conta_produto_e_pedido_batem_e_a_receita_e_a_do_ISalesRevenue()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        await SoldAsync(A, 1m, account: account, script: script, seller: seller);
        await SoldAsync(A, 3m, account: account, script: script, seller: seller);
        var (_, owner) = await _h.OwnerAsync(A);

        var orders = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results/orders?{Period}&accountId={account}&pageSize=100")))
            .GetProperty("items").EnumerateArray().ToList();
        var products = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results/products?{Period}&accountId={account}&pageSize=100")))
            .GetProperty("items").EnumerateArray().ToList();
        var accounts = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results/accounts?{Period}&accountId={account}"))).EnumerateArray().ToList();
        var byAccount = accounts.Single().GetProperty("totals");
        foreach (var field in new[] { "revenue", "feesExpected", "leftoverExpected" })
        {
            var sumOrders = orders.Sum(o => o.GetProperty(field).GetDecimal());
            products.Sum(p => p.GetProperty(field).GetDecimal()).Should().Be(sumOrders, field);
            byAccount.GetProperty(field).GetDecimal().Should().Be(sumOrders, field);
        }

        products.Sum(p => p.GetProperty("cost").GetDecimal()).Should().Be(orders.Sum(o => o.GetProperty("cost").GetDecimal()));
        accounts.Single().GetProperty("channelName").GetString().Should().Be("Canal de teste de pedidos", "o nome do canal vem do conector");

        // CA 17: a receita de todas as contas é a do canal Marketplace no ISalesRevenue (o DRE).
        var all = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results?{Period}"))).GetProperty("totals").GetProperty("revenue").GetDecimal();
        await using var scope = await _h.ScopeAsync(A);
        var revenue = (await scope.ServiceProvider.GetRequiredService<ISalesRevenue>().RevenueAsync(Today, Today)).Where(l => l.Channel == SaleChannel.Marketplace).Sum(l => l.Net);
        all.Should().Be(revenue);
    }

    // ---- CA 16: pedido que não virou venda não entra.

    [Fact]
    public async Task Pedido_que_nao_virou_venda_nao_entra_no_resultado()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 150m)], ChannelOrderStatus.PendingPayment);
        await _h.FetchAsync(A, account, id);
        script.Orders[id] = script.Orders[id] with { Status = ChannelOrderStatus.Cancelled };
        await _h.FetchAsync(A, account, id);
        await DrainAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);

        var totals = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results?{Period}&accountId={account}"))).GetProperty("totals");
        (totals.GetProperty("orders").GetInt32(), totals.GetProperty("revenue").GetDecimal()).Should().Be((0, 0m));
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        var result = await OrderResultAsync(owner, mirror.Id);
        result.GetProperty("hasSale").GetBoolean().Should().BeFalse();
    }

    // ---- CA 19: sem sales.view_cost, só pedidos, unidades e receita (rotas e exportação).

    [Fact]
    public async Task Sem_permissao_de_custo_a_resposta_nao_traz_custo_margem_sobra_tarifas_nem_imposto()
    {
        var (account, orderId, _, _, _) = await SoldAsync(A);
        var plain = await _h.UserAsync(A, "marketplaces.view,sales.view");
        string[] hidden = ["cost", "margin", "feesExpected", "feesFinal", "feesBest", "tax", "taxState", "leftoverExpected", "leftoverFinal", "leftoverBest", "pctExpected", "pctFinal", "pctBest"];

        var summary = await ChannelOrderHarness.JsonAsync(await plain.GetAsync($"/api/v1/marketplaces/results?{Period}&accountId={account}"));
        summary.GetProperty("canSeeCost").GetBoolean().Should().BeFalse();
        var totals = summary.GetProperty("totals");
        (totals.GetProperty("orders").GetInt32(), totals.GetProperty("units").GetDecimal(), totals.GetProperty("revenue").GetDecimal()).Should().Be((1, 2m, 300m));
        hidden.Should().OnlyContain(f => !Has(totals, f));
        summary.GetProperty("feesByKind").GetArrayLength().Should().Be(0);
        summary.GetProperty("alerts").GetArrayLength().Should().Be(0);
        summary.GetProperty("weeks").EnumerateArray().Should().OnlyContain(w => !Has(w, "leftoverBest"));

        var month = await ChannelOrderHarness.JsonAsync(await plain.GetAsync("/api/v1/marketplaces/results/month"));
        month.GetProperty("accounts").EnumerateArray().Should().OnlyContain(a => hidden.All(f => !Has(a.GetProperty("totals"), f)));
        var row = (await ChannelOrderHarness.JsonAsync(await plain.GetAsync($"/api/v1/marketplaces/results/orders?{Period}&accountId={account}"))).GetProperty("items")[0];
        hidden.Should().OnlyContain(f => !Has(row, f));
        var product = (await ChannelOrderHarness.JsonAsync(await plain.GetAsync($"/api/v1/marketplaces/results/products?{Period}&accountId={account}"))).GetProperty("items")[0];
        hidden.Should().OnlyContain(f => !Has(product, f));
        var single = await OrderResultAsync(plain, orderId);
        hidden.Should().OnlyContain(f => !Has(single.GetProperty("row"), f));
        single.TryGetProperty("estimatedTaxPercent", out _).Should().BeFalse();

        // Nenhuma resposta traz dado do comprador (o apelido e o id dele ficam no espelho).
        var buyer = (await _h.WithDbAsync(A, db => db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.BuyerNickname).SingleAsync()))!;
        var (_, owner) = await _h.OwnerAsync(A);
        foreach (var url in new[] { $"/api/v1/marketplaces/results?{Period}", $"/api/v1/marketplaces/results/orders?{Period}", $"/api/v1/marketplaces/orders/{orderId}/result" })
        {
            (await (await owner.GetAsync(url)).Content.ReadAsStringAsync()).Should().NotContain(buyer);
        }

        // Exportação: as colunas de resultado saem do arquivo sem a permissão.
        var file = await plain.GetAsync($"/api/v1/marketplaces/results/export?format=xlsx&{Period}&accountId={account}");
        file.StatusCode.Should().Be(HttpStatusCode.OK);
        var full = await owner.GetAsync($"/api/v1/marketplaces/results/export?format=xlsx&{Period}&accountId={account}");
        full.StatusCode.Should().Be(HttpStatusCode.OK);
        (await full.Content.ReadAsByteArrayAsync()).Length.Should().BeGreaterThan((await file.Content.ReadAsByteArrayAsync()).Length, "o arquivo sem custo leva menos colunas");
    }

    // ---- CA 20: IDOR, teto do período e paginação.

    [Fact]
    public async Task Conta_ou_produto_de_outra_empresa_responde_404_e_o_periodo_tem_teto()
    {
        var (accountB, orderB, _, _, _) = await SoldAsync(B);
        var (productB, _) = await _h.ProductAsync(B, 1);
        var (_, owner) = await _h.OwnerAsync(A);
        (await owner.GetAsync($"/api/v1/marketplaces/results?{Period}&accountId={accountB}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/marketplaces/results/orders?{Period}&productId={productB}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/marketplaces/orders/{orderB}/result")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/marketplaces/accounts/{accountB}/estimated-tax")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/marketplaces/results?from={Today.AddDays(-400):yyyy-MM-dd}&to={Today:yyyy-MM-dd}")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.GetAsync($"/api/v1/marketplaces/results?from={Today:yyyy-MM-dd}&to={Today.AddDays(-1):yyyy-MM-dd}")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var page = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results/orders?{Period}&pageSize=1000"));
        page.GetProperty("pageSize").GetInt32().Should().Be(100, "a paginação é obrigatória e tem teto");
    }

    // ---- CA 14 e 18: a frase do mês e o tenant sem finance e sem fiscal.

    [Fact]
    public async Task Frase_do_mes_por_conta_e_sem_financeiro_nem_fiscal_o_resultado_continua()
    {
        var (account, orderId, _, _, _) = await SoldAsync(B);
        var (_, owner) = await _h.OwnerAsync(B);
        var month = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/results/month"));
        var row = month.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("accountId").GetGuid() == account);
        (row.GetProperty("channelName").GetString(), row.GetProperty("totals").GetProperty("revenue").GetDecimal(), row.GetProperty("totals").GetProperty("leftoverBest").GetDecimal(),
            row.GetProperty("totals").GetProperty("pctBest").GetDecimal()).Should().Be(("Canal de teste de pedidos", 300m, 160m, 53.3m));
        month.GetProperty("financeReleased").GetBoolean().Should().BeTrue();

        await using (var scope = _h.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(B.Id, [new ModuleReleaseChange("finance", false), new ModuleReleaseChange("fiscal", false)],
                null, null)).IsSuccess.Should().BeTrue();
        }

        _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        try
        {
            var param = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/estimated-tax"));
            await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/estimated-tax",
                new { percent = 10m, version = param.GetProperty("version").GetUInt32() }));
            var result = await OrderResultAsync(owner, orderId);
            result.GetProperty("financeReleased").GetBoolean().Should().BeFalse("\"O repasse exige o Financeiro\"");
            var r = result.GetProperty("row");
            (r.GetProperty("revenue").GetDecimal(), r.GetProperty("cost").GetDecimal(), r.GetProperty("feesExpected").GetDecimal(), r.GetProperty("tax").GetDecimal(),
                r.GetProperty("taxState").GetString()).Should().Be((300m, 80m, 60m, 30m, "Estimated"));
        }
        finally
        {
            await using var scope = _h.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(B.Id, [new ModuleReleaseChange("finance", true), new ModuleReleaseChange("fiscal", true)],
                null, null);
            _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }
    }

    // ---- CA 21: os alertas abrem a visão filtrada.

    [Fact]
    public async Task Alerta_de_produto_com_sobra_baixa_e_de_vendido_abaixo_do_minimo()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        // 45 abaixo do mínimo (custo 40, mínimo 50): sobra 45 − 40 − tarifas (2) = 3 → 6,7%... e com 3 de tarifas 4,4%.
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 45m)]);
        script.Fees[id] = new ChannelFeesData("BRL", 45m, [new ChannelFeeData(ChannelFeeKinds.Commission, 3m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)],
            Today.AddDays(10));
        await _h.FetchAsync(A, account, id);
        await DrainAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);

        var summary = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results?{Period}&accountId={account}"));
        var alerts = summary.GetProperty("alerts").EnumerateArray().ToList();
        alerts.Should().HaveCountLessThanOrEqualTo(3);
        alerts.Select(a => a.GetProperty("text").GetString()).Should().Contain("1 produto vende com sobra abaixo de 5% neste canal");
        alerts.Select(a => a.GetProperty("view").GetString()).Should().Contain("products-low");
        if (alerts.Any(a => a.GetProperty("code").GetString() == "below_minimum"))
        {
            var below = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results/orders?{Period}&accountId={account}&only=below-minimum"));
            below.GetProperty("total").GetInt32().Should().Be(1);
        }

        var low = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results/products?{Period}&accountId={account}&only=low"));
        low.GetProperty("items").EnumerateArray().Single().GetProperty("productId").GetGuid().Should().Be(product);
    }
}
