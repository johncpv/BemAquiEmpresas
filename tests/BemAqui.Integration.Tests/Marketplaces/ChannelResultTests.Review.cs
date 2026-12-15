using System.Net;
using System.Net.Http.Json;
using BemAqui.Host.Persistence;
using BemAqui.Fiscal.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00n, correções da revisão de segurança: A1 (nota informada por fora não zera o imposto), A2 (falta de item sem entrada fica "Sem custo"), M1 e M2.</summary>
public partial class ChannelResultTests
{
    [Fact]
    public async Task Nota_informada_por_fora_sem_tributos_nao_zera_o_imposto()
    {
        var (account, orderId, _, _, _) = await SoldAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var param = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/estimated-tax"));
        (await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/estimated-tax", new { percent = 6m, version = param.GetProperty("version").GetUInt32() }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var saleId = await _h.WithDbAsync(A, db => db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.SaleId).SingleAsync());

        // RegisteredOutside: a nota existe em produção, autorizada, mas sem itens e sem tributos no evento.
        var outside = Guid.NewGuid();
        await ConsumeAsync(A, Guid.NewGuid(), outside, c => c.HandleAsync(
            new InvoiceAuthorized(outside, InvoiceType.NFe, null, null, null, Today, 300m, [], 0m, false, saleId), CancellationToken.None), outside: true);
        var row = (await OrderResultAsync(owner, orderId)).GetProperty("row");
        (row.GetProperty("tax").GetDecimal(), row.GetProperty("taxState").GetString()).Should().Be((18m, "Estimated"), "a nota sem tributo não vira imposto zero");
        (await _h.WithDbAsync(A, db => db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.TaxAmount).SingleAsync())).Should().BeNull();
    }

    [Fact]
    public async Task Venda_de_item_sem_entrada_fica_sem_custo_ate_a_divergencia_ser_aplicada()
    {
        var (_, orderId, salesOrderId, _, _) = await SoldAsync(A, stock: 0m);
        var (location, _, owner) = await _h.ReadyAsync(A);
        var (sale, item) = await _h.WithDbAsync(A, async db =>
        {
            var id = await db.Sales.AsNoTracking().Where(s => s.SourceId == salesOrderId).Select(s => s.Id).SingleAsync();
            return (id, (await db.SaleLines.AsNoTracking().Where(l => l.SaleId == id).Select(l => l.ItemId).SingleAsync())!.Value);
        });

        // A2: o item não tem nenhuma entrada; a baixa com falta não toma custo zero.
        (await _h.WithDbAsync(A, db => db.SaleLines.AsNoTracking().Where(l => l.SaleId == sale).Select(l => l.UnitCost).SingleAsync())).Should().BeNull();
        var row = (await OrderResultAsync(owner, orderId)).GetProperty("row");
        (row.GetProperty("noCost").GetBoolean(), Has(row, "margin")).Should().Be((true, false));
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/sales/sales/{sale}"));
        detail.GetProperty("noCost").GetBoolean().Should().BeTrue("a retaguarda de vendas mostra \"Sem custo\", nunca margem de 100%");
        (detail.TryGetProperty("margin", out var margin) && margin.ValueKind != System.Text.Json.JsonValueKind.Null).Should().BeFalse();

        // Chegou a entrada (custo 40) e a divergência foi aplicada: o custo real entra na venda e no resultado.
        await using (var scope = await _h.ScopeAsync(A))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
                .PostAsync(new StockPosting(StockMovementType.Receipt, item, location, null, 5m, 40m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
            await transaction.CommitAsync();
        }

        var apply = new HttpRequestMessage(HttpMethod.Post, "/api/v1/inventory/shortfalls/apply") { Content = JsonContent.Create(new { itemId = item, locationId = location }) };
        apply.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var applied = await owner.SendAsync(apply);
        applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        await DrainAsync(A);
        row = (await OrderResultAsync(owner, orderId)).GetProperty("row");
        (row.GetProperty("noCost").GetBoolean(), row.GetProperty("cost").GetDecimal(), row.GetProperty("margin").GetDecimal()).Should().Be((false, 80m, 220m));
    }

    [Fact]
    public async Task Tarifa_nao_buscada_nao_vale_zero_e_fica_fora_da_sobra()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        await SoldAsync(A, account: account, script: script, seller: seller);
        var (_, toConfirm, _, _, _) = await SoldAsync(A, account: account, script: script, seller: seller);
        await _h.WithDbAsync(A, db => db.ChannelOrderFees.Where(f => f.ChannelOrderId == toConfirm).ExecuteDeleteAsync());
        var (_, owner) = await _h.OwnerAsync(A);

        // M2: sem tarifa, a sobra é nula e a linha diz "Tarifas a confirmar".
        var row = (await OrderResultAsync(owner, toConfirm)).GetProperty("row");
        (row.GetProperty("feesToConfirm").GetBoolean(), Has(row, "leftoverExpected"), Has(row, "feesExpected")).Should().Be((true, false, false));

        var totals = (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/results?{Period}&accountId={account}"))).GetProperty("totals");
        (totals.GetProperty("revenue").GetDecimal(), totals.GetProperty("composedRevenue").GetDecimal(), totals.GetProperty("feesToConfirmOrders").GetInt32(),
            totals.GetProperty("feesToConfirmRevenue").GetDecimal(), totals.GetProperty("leftoverExpected").GetDecimal()).Should().Be((600m, 300m, 1, 300m, 160m));
        var month = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/results/month"));
        month.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("accountId").GetGuid() == account).GetProperty("totals").GetProperty("feesToConfirmOrders")
            .GetInt32().Should().Be(1);
    }
}
