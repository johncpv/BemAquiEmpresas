using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Fiscal.Application.Invoices;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// VND-02b-2, integração: o rascunho da nota nasce do pedido pago (CA 1), a emissão só com o pedido separado (M2) e a nota igual à venda (M1), a nota
/// informada por fora fatura o pedido (CA 17) sem entrar na receita por nota (CA 7 e 8), o faturado não cancela (CA 13), a nota cancelada devolve o pedido a
/// separado e a entrega invertida não fatura (CA 6 e 10, A4), os alertas (CA 11 e 14), o "Enviar sem nota" endurecido (CA 18 a 20), o relatório não fiscal e
/// o filtro por origem na lista do Fiscal (CA 25).
/// </summary>
public sealed partial class SalesOrderTests
{
    private const string Invoices = "/api/v1/fiscal/outgoing-invoices";

    private static string AccessKey() => string.Concat(Enumerable.Range(0, 44).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private const string TestCnpj = "11222333000181";

    /// <summary>M2: o CNPJ da empresa (do catálogo); sem ele, o tenant de teste ganha um válido.</summary>
    private async Task<string> CnpjAsync()
    {
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Tenants.Where(t => t.Id == fixture.TenantA.Id && (t.Document == null || t.Document == ""))
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.Document, TestCnpj));
        }

        fixture.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        await using var tenantScope = await fixture.ScopeAsync();
        var document = (await tenantScope.ServiceProvider.GetRequiredService<BemAqui.Identity.Contracts.ICompanyFiscalProfile>().GetFiscalProfileAsync()).Document;
        return new string((document ?? TestCnpj).Where(char.IsAsciiLetterOrDigit).ToArray());
    }

    /// <summary>Chave de acesso válida (M2): UF, AAMM da data, CNPJ, modelo 55, série, número, emissão, código e o dígito verificador.</summary>
    private static string ValidKey(string cnpj, int series, long number, DateOnly issuedOn, string model = "55")
    {
        var body = "35" + issuedOn.ToString("yyMM", System.Globalization.CultureInfo.InvariantCulture) + cnpj + model + series.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)
            + number.ToString("D9", System.Globalization.CultureInfo.InvariantCulture) + "1" + Random.Shared.Next(10_000_000, 99_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return body + SaleInvoiceRules.CheckDigit(body).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static DateOnly Today3 => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));

    /// <summary>Corpo da "Nota informada por fora" com a chave que confere com a série, o número e a data.</summary>
    private async Task<(object Body, string Key, long Number)> OutsideBodyAsync(long? number = null)
    {
        var n = number ?? Random.Shared.NextInt64(1, 999_999_999);
        var key = ValidKey(await CnpjAsync(), 1, n, Today3);
        return (new { series = 1, number = n, accessKey = key, issuedOn = Today3 }, key, n);
    }

    private Task<OutgoingInvoice?> SaleInvoiceAsync(Guid orderId) =>
        fixture.QueryAsync(db => db.OutgoingInvoices.AsNoTracking().Where(i => i.SalesOrderId == orderId).OrderByDescending(i => i.CreatedAt).FirstOrDefaultAsync());

    /// <summary>"Nota informada por fora" (CA 17) do pedido separado e o consumidor do Sales (o pedido vira faturado).</summary>
    private async Task<JsonElement> InvoicedOutsideAsync(Setup s, Guid orderId, object? body = null)
    {
        var registered = await s.Owner.PostAsJsonAsync($"{Invoices}/sales-orders/{orderId}/outside", body ?? (await OutsideBodyAsync()).Body);
        var invoice = await Ok(registered, HttpStatusCode.Created);
        await DrainAsync();
        return invoice;
    }

    [Fact]
    public async Task Pedido_pago_ganha_rascunho_e_a_nota_por_fora_fatura_sem_receita_por_nota()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 5, price: 80m);
        var paid = await PaidAsync(s, product, 2);

        // CA 1: o rascunho nasce da venda (nunca emitido), com os itens e o total da venda; o pedido mostra a nota.
        var draft = await SaleInvoiceAsync(Id(paid));
        draft.Should().NotBeNull("o OrderPaid com o Fiscal liberado cria o rascunho");
        draft!.Status.Should().Be(OutgoingInvoiceStatus.Draft);
        draft.SaleId.Should().Be(paid.GetProperty("saleId").GetGuid());
        draft.SalesOrderNumber.Should().Be(paid.GetProperty("number").GetString());
        draft.SaleAttempt.Should().Be(1);
        var items = await fixture.QueryAsync(db => db.OutgoingInvoiceItems.AsNoTracking().Where(i => i.InvoiceId == draft.Id).ToListAsync());
        items.Should().ContainSingle().Which.Quantity.Should().Be(2m);
        items[0].SaleLineId.Should().NotBeNull();

        // M2 (CA 3): pedido pago, ainda não separado, não emite.
        var detailInvoice = await Ok(await s.Owner.GetAsync($"{Invoices}/{draft.Id}"));
        var early = await s.Owner.PostAsJsonAsync($"{Invoices}/{draft.Id}/issue", new { version = detailInvoice.GetProperty("version").GetUInt32() });
        (await Ok(early, HttpStatusCode.Conflict)).GetProperty("detail").GetString().Should().Be("Separe o pedido antes de emitir a nota.");

        // M1 (CA 5): preço diferente do da venda é 422, apontando a linha.
        var item = detailInvoice.GetProperty("items")[0];
        var changed = await s.Owner.PutAsJsonAsync($"{Invoices}/{draft.Id}", new
        {
            items = new[]
            {
                new
                {
                    id = item.GetProperty("id").GetGuid(), quantity = 2m, unitPrice = 79m, discount = 0m, description = item.GetProperty("description").GetString(),
                    additionalInfo = (string?)null, ipiRate = (decimal?)null, taxRuleId = (Guid?)null,
                },
            },
            freight = 0m, otherExpenses = 0m, additionalInformation = (string?)null, sendToCustomer = false, emailCc = (string?)null,
            version = detailInvoice.GetProperty("version").GetUInt32(),
        });
        (await Ok(changed, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Contain("linha 1 da venda");

        // CA 17: separado, a nota informada por fora (chave com 44 dígitos) fatura o pedido; o rascunho sai do caminho.
        var picked = await PickAsync(s.Owner, await Ok(await s.Owner.GetAsync($"{Orders}/{Id(paid)}")));
        picked.GetProperty("invoice").GetProperty("canRegisterOutside").GetBoolean().Should().BeTrue();
        var badKey = await s.Owner.PostAsJsonAsync($"{Invoices}/sales-orders/{Id(paid)}/outside", new { series = 1, number = 10L, accessKey = "123", issuedOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)) });
        (await Ok(badKey, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Be("A chave de acesso tem 44 dígitos.");
        var (body, key, _) = await OutsideBodyAsync();
        var outside = await InvoicedOutsideAsync(s, Id(paid), body);
        outside.GetProperty("issuedOutside").GetBoolean().Should().BeTrue();
        (await fixture.QueryAsync(db => db.OutgoingInvoices.AsNoTracking().SingleAsync(i => i.Id == draft.Id))).DiscardedAt.Should().NotBeNull();
        var invoiced = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(paid)}"));
        invoiced.GetProperty("status").GetString().Should().Be("Invoiced");
        invoiced.GetProperty("nextStep").GetString().Should().Be("Ship");
        invoiced.GetProperty("invoice").GetProperty("accessKey").GetString().Should().Be(key);
        (await fixture.QueryAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains("OrderInvoiced")).Select(m => m.Payload).ToListAsync()))
            .Should().Contain(p => p.Contains(Id(paid).ToString(), StringComparison.Ordinal));

        // CA 7 e 8 (A1): a nota da venda não entra na receita por nota nem no faturamento de projeto.
        await using (var scope = await fixture.ScopeAsync())
        {
            var contract = scope.ServiceProvider.GetRequiredService<IOutgoingInvoices>();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            (await contract.RevenueAsync(today.AddDays(-5), today.AddDays(1), null)).Should().NotContain(r => r.InvoiceId == Id(outside));
            (await contract.ForSalesOrderAsync(Id(paid))).Should().NotBeNull("a nota de produção do pedido sai para a API de integração");
        }

        // P5: a mesma chave em outra venda é 409.
        var other = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        var repeated = await s.Owner.PostAsJsonAsync($"{Invoices}/sales-orders/{Id(other)}/outside", body);
        (await Ok(repeated, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(FiscalErrorCodes.AccessKeyExists);

        // CA 13: faturado não cancela; a nota vem antes.
        var refused = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(invoiced)}/cancel", new { reason = "Cliente desistiu", version = Version(invoiced), refundedOutside = true });
        (await Ok(refused, HttpStatusCode.Conflict)).GetProperty("detail").GetString().Should().StartWith("Cancele a NF-e 1/").And.EndWith(" antes.");

        // CA 25: a lista do Fiscal mostra a origem "Pedido" e filtra por ela.
        var list = await Ok(await s.Owner.GetAsync($"{Invoices}?source=SalesOrder&pageSize=100"));
        list.GetProperty("items").EnumerateArray().Should().Contain(r => r.GetProperty("salesOrderNumber").GetString() == paid.GetProperty("number").GetString());
        var shipments = await Ok(await s.Owner.GetAsync($"{Invoices}?source=Shipment&pageSize=100"));
        shipments.GetProperty("items").EnumerateArray().Should().NotContain(r => r.GetProperty("salesOrderNumber").ValueKind == JsonValueKind.String);
    }

    [Fact]
    public async Task Nota_cancelada_devolve_a_separado_e_entrega_invertida_nao_fatura()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 5);
        var picked = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        var outside = await InvoicedOutsideAsync(s, Id(picked));
        (await OrderAsync(Id(picked))).Status.Should().Be(SalesOrderStatus.Invoiced);
        var saleId = picked.GetProperty("saleId").GetGuid();

        // CA 10: a nota cancelada (a situação atual relida, A4) devolve o pedido a separado.
        await fixture.QueryAsync(db => db.OutgoingInvoices.Where(i => i.Id == Id(outside)).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, OutgoingInvoiceStatus.Cancelled)));
        await using (var scope = await fixture.ScopeAsync())
        {
            var consumers = new SalesOrderInvoiceConsumers(scope.ServiceProvider.GetRequiredService<SalesOrderService>());
            await consumers.HandleAsync(new InvoiceCancelled(Id(outside), InvoiceType.NFe, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 0m, 0m, false, saleId), CancellationToken.None);
        }

        var back = await OrderAsync(Id(picked));
        back.Status.Should().Be(SalesOrderStatus.Picked);
        back.InvoicedAt.Should().BeNull();

        // A4: a autorizada que chega depois da cancelada não fatura de novo (a nota atual está cancelada).
        await using (var scope = await fixture.ScopeAsync())
        {
            var consumers = new SalesOrderInvoiceConsumers(scope.ServiceProvider.GetRequiredService<SalesOrderService>());
            await consumers.HandleAsync(new InvoiceAuthorized(Id(outside), InvoiceType.NFe, null, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 100m, [], 0m, false, saleId),
                CancellationToken.None);
        }

        (await OrderAsync(Id(picked))).Status.Should().Be(SalesOrderStatus.Picked);

        // M4: depois da cancelada, "Nova nota" cria a tentativa seguinte sobre a venda.
        var created = await s.Owner.PostAsJsonAsync($"{Invoices}/sales-orders/{Id(picked)}", new { });
        (await Ok(created, HttpStatusCode.Created)).GetProperty("status").GetString().Should().Be("Draft");
        (await SaleInvoiceAsync(Id(picked)))!.SaleAttempt.Should().BeGreaterThan(1);
        var again = await s.Owner.PostAsJsonAsync($"{Invoices}/sales-orders/{Id(picked)}", new { });
        (await Ok(again, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(FiscalErrorCodes.InvoiceExists);
    }

    [Fact]
    public async Task Alertas_da_nota_depois_do_envio_e_do_pedido_cancelado()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 6);

        // CA 11 (M5): a nota cancelada depois do envio não volta o pedido; avisa quem decide.
        var picked = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        var outside = await InvoicedOutsideAsync(s, Id(picked));
        var invoiced = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(picked)}"));
        await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(picked)}/ship", new { version = Version(invoiced), shippingMethod = "Carrier" }));
        await fixture.QueryAsync(db => db.OutgoingInvoices.Where(i => i.Id == Id(outside)).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, OutgoingInvoiceStatus.Cancelled)));
        await using (var scope = await fixture.ScopeAsync())
        {
            await new SalesOrderInvoiceConsumers(scope.ServiceProvider.GetRequiredService<SalesOrderService>()).HandleAsync(
                new InvoiceCancelled(Id(outside), InvoiceType.NFe, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 0m, 0m, false, picked.GetProperty("saleId").GetGuid()),
                CancellationToken.None);
        }

        (await OrderAsync(Id(picked))).Status.Should().Be(SalesOrderStatus.Shipped);
        var shippedView = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(picked)}"));
        shippedView.GetProperty("invoice").GetProperty("band").GetString().Should().Be("CancelledAfterShipment");
        (await fixture.QueryAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.UserId == s.OwnerId && n.Type == SalesOrderService.InvoiceAlertType
            && n.Title.Contains(picked.GetProperty("number").GetString()!)))).Should().Be(1);

        // CA 14: nota autorizada de pedido cancelado: nada muda no pedido; alerta para quem tem fiscal.approve.
        var paid = await PaidAsync(s, product, 1);
        var cancelled = await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(paid)}/cancel", new { reason = "Cliente desistiu", version = Version(paid), refundedOutside = true }));
        cancelled.GetProperty("status").GetString().Should().Be("Cancelled");
        (await SaleInvoiceAsync(Id(paid)))!.DiscardedAt.Should().NotBeNull("CA 12: o rascunho sai na mesma transação do cancelamento");
        var saleId = paid.GetProperty("saleId").GetGuid();
        var late = await fixture.QueryAsync(async db =>
        {
            var invoice = OutgoingInvoice.RegisteredOutside(saleId, Id(paid), paid.GetProperty("number").GetString()!, s.Customer, 2, 1, 991, AccessKey(),
                DateOnly.FromDateTime(DateTime.UtcNow), 100m, null, DateTimeOffset.UtcNow);
            db.OutgoingInvoices.Add(invoice);
            await db.SaveChangesAsync();
            return invoice.Id;
        });
        await using (var scope = await fixture.ScopeAsync())
        {
            await new SalesOrderInvoiceConsumers(scope.ServiceProvider.GetRequiredService<SalesOrderService>()).HandleAsync(
                new InvoiceAuthorized(late, InvoiceType.NFe, null, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 100m, [], 0m, false, saleId), CancellationToken.None);
        }

        (await OrderAsync(Id(paid))).Status.Should().Be(SalesOrderStatus.Cancelled);
        (await fixture.QueryAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.UserId == s.OwnerId && n.Title == $"Nota autorizada de pedido cancelado: {paid.GetProperty("number").GetString()}")))
            .Should().Be(1);
    }

    [Fact]
    public async Task Enviar_sem_nota_endurecido()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 8);

        // CA 19: sem sales.approve, 403; sem motivo, 422; com os dois, envia, descarta o rascunho e entra no relatório não fiscal.
        var picked = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        var (_, seller) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit");
        var forbidden = await seller.PostAsJsonAsync($"{Orders}/{Id(picked)}/ship", new { version = Version(picked), shippingMethod = "Carrier", withoutInvoiceReason = "Sem nota" });
        (await Ok(forbidden, HttpStatusCode.Forbidden)).GetProperty("code").GetString().Should().Be("forbidden");
        var noReason = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(picked)}/ship", new { version = Version(picked), shippingMethod = "Carrier" });
        (await Ok(noReason, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Contain("motivo");
        var shipped = await Ok(await s.Owner.PostAsJsonAsync($"{Orders}/{Id(picked)}/ship",
            new { version = Version(picked), shippingMethod = "Carrier", withoutInvoiceReason = "Cliente sem inscrição" }));
        shipped.GetProperty("status").GetString().Should().Be("Shipped");
        (await SaleInvoiceAsync(Id(picked)))!.DiscardedAt.Should().NotBeNull("o rascunho é descartado na mesma transação");
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));
        var report = await Ok(await s.Owner.GetAsync($"/api/v1/sales/reports/non-fiscal?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}"));
        report.GetProperty("count").GetInt32().Should().BeGreaterThan(0);

        // CA 20: com nota que não seja rascunho, recusa.
        var withInvoice = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        var draft = (await SaleInvoiceAsync(Id(withInvoice)))!;
        await fixture.QueryAsync(db => db.OutgoingInvoices.Where(i => i.Id == draft.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, OutgoingInvoiceStatus.Rejected)));
        var blocked = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(withInvoice)}/ship", new { version = Version(withInvoice), shippingMethod = "Carrier", withoutInvoiceReason = "Sem nota" });
        (await Ok(blocked, HttpStatusCode.Conflict)).GetProperty("detail").GetString().Should().Be("Há uma nota deste pedido: cancele ou conclua a nota antes.");

        // CA 21: com o parâmetro desligado, o separado só avança pela nota.
        await SetShipWithoutInvoiceAsync(s, false);
        try
        {
            var off = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
            off.GetProperty("invoice").GetProperty("canShipWithoutInvoice").GetBoolean().Should().BeFalse();
            var refused = await s.Owner.PostAsJsonAsync($"{Orders}/{Id(off)}/deliver", new { version = Version(off), atCounter = true, withoutInvoiceReason = "Sem nota" });
            (await Ok(refused, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(SalesOrderService.WithoutInvoiceCode);
        }
        finally
        {
            await SetShipWithoutInvoiceAsync(s, true);
        }
    }

    [Fact]
    public async Task Pedido_de_canal_nao_envia_sem_nota()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 3);
        var channel = new SalesOrderActor(SalesOrderOrigin.Marketplace, s.OwnerId, Guid.NewGuid(), "Canal de teste");
        Guid orderId;
        await using (var scope = await fixture.ScopeAsync())
        {
            var service = scope.ServiceProvider.GetRequiredService<SalesOrderService>();
            var created = await service.CreateAsync(new SalesOrderInput(s.Customer, [new SalesOrderLineInput(product, 1)], StockLocationId: s.Location, ExternalId: "CNL-" + Guid.NewGuid().ToString("N")[..8]), channel);
            var confirmed = await service.ConfirmAsync(created.Value.Id, new SalesOrderConfirmInput(created.Value.Version), channel);
            confirmed.IsSuccess.Should().BeTrue(confirmed.Error?.Message);
            orderId = confirmed.Value.Id;
            await Ok(await s.Owner.SendAsync(Post($"{Orders}/{orderId}/payments", new { paymentMethodId = s.Cash, version = confirmed.Value.Version })));
        }

        await DrainAsync();
        var picked = await PickAsync(s.Owner, await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}")));
        var refused = await s.Owner.PostAsJsonAsync($"{Orders}/{orderId}/ship", new { version = Version(picked), shippingMethod = "Carrier", withoutInvoiceReason = "Sem nota" });
        (await Ok(refused, HttpStatusCode.Conflict)).GetProperty("detail").GetString().Should().Be("Pedido de canal não envia sem nota.");
        (await OrderAsync(orderId)).Status.Should().Be(SalesOrderStatus.Picked);
    }

    /// <summary>
    /// Correções da revisão (A2 e M1): a venda da variação da grade (com produto pai) ganha o rascunho com a linha dela, sem herdar o IPI de outra nota com o mesmo
    /// NCM, a conferência fecha com a venda e o pedido chega a faturado.
    /// </summary>
    [Fact]
    public async Task Pedido_com_variacao_da_grade_ganha_a_nota_sem_ipi_herdado_e_fatura()
    {
        var s = await SetupAsync();
        await fixture.QueryAsync(async db =>
        {
            // M1: uma nota antiga com o mesmo NCM e IPI de 5% não pode dar a alíquota ao rascunho da venda.
            var old = OutgoingInvoice.Create(10m, DateTimeOffset.UtcNow);
            db.OutgoingInvoices.Add(old);
            db.OutgoingInvoiceItems.Add(new OutgoingInvoiceItem { InvoiceId = old.Id, Sequence = 1, Code = "X", Description = "Antiga", Unit = "UN", Ncm = "84313110", IpiRate = 5m, QuoteItemKind = "Product" });
            return await db.SaveChangesAsync();
        });
        var (parent, _) = await ProductAsync(s.Location, 0);
        var (variant, item) = await ProductAsync(s.Location, 3, price: 50m, variantOf: parent);
        var paid = await PaidAsync(s, variant, 2);

        var draft = await SaleInvoiceAsync(Id(paid));
        draft.Should().NotBeNull("A2: a variação da grade vai para a NF-e");
        var items = await fixture.QueryAsync(db => db.OutgoingInvoiceItems.AsNoTracking().Where(i => i.InvoiceId == draft!.Id).ToListAsync());
        items.Should().ContainSingle().Which.ItemId.Should().Be(item);
        items[0].IpiRate.Should().BeNull("M1: o IPI vem da regra fiscal do item, não de outra nota");

        await PickAsync(s.Owner, await Ok(await s.Owner.GetAsync($"{Orders}/{Id(paid)}")));
        var check = await Ok(await s.Owner.GetAsync($"{Invoices}/{draft!.Id}/issue-check"));
        check.GetProperty("preconditions").EnumerateArray().Single(p => p.GetProperty("key").GetString() == "sale").GetProperty("ok").GetBoolean()
            .Should().BeTrue("a nota tem a linha da variação, igual à venda");
        await InvoicedOutsideAsync(s, Id(paid));
        (await OrderAsync(Id(paid))).Status.Should().Be(SalesOrderStatus.Invoiced);
    }

    /// <summary>
    /// M2: a chave da nota informada por fora é conferida por inteiro (dígito, modelo, CNPJ da empresa, série, número e mês); só quem tem
    /// <c>fiscal.approve</c> registra, e cada registro avisa os Proprietários.
    /// </summary>
    [Fact]
    public async Task Nota_por_fora_confere_a_chave_exige_aprovar_e_avisa_os_proprietarios()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 4);
        var picked = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        var url = $"{Invoices}/sales-orders/{Id(picked)}/outside";
        var cnpj = await CnpjAsync();
        async Task<string?> RefusedAsync(object body) => (await Ok(await s.Owner.PostAsJsonAsync(url, body), HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString();

        var good = ValidKey(cnpj, 1, 4321, Today3);
        var badDigit = good[..43] + ((good[43] - '0' + 1) % 10).ToString(System.Globalization.CultureInfo.InvariantCulture);
        (await RefusedAsync(new { series = 1, number = 4321L, accessKey = badDigit, issuedOn = Today3 })).Should().Contain("dígito verificador");
        (await RefusedAsync(new { series = 1, number = 4321L, accessKey = ValidKey("99888777000166", 1, 4321, Today3), issuedOn = Today3 })).Should().Contain("outro emitente");
        (await RefusedAsync(new { series = 1, number = 4321L, accessKey = ValidKey(cnpj, 1, 4321, Today3, model: "65"), issuedOn = Today3 })).Should().Contain("modelo 55");
        (await RefusedAsync(new { series = 1, number = 4322L, accessKey = good, issuedOn = Today3 })).Should().Be("O número informado não é o da chave de acesso.");
        (await RefusedAsync(new { series = 2, number = 4321L, accessKey = good, issuedOn = Today3 })).Should().Be("A série informada não é a da chave de acesso.");
        (await RefusedAsync(new { series = 1, number = 4321L, accessKey = good, issuedOn = Today3.AddMonths(-2) })).Should().Be("O mês da data da nota não é o da chave de acesso.");

        var (_, issuer) = await fixture.ActorAsync(owner: false, "sales.view", "fiscal.view", "fiscal.create", "fiscal.edit");
        (await issuer.PostAsJsonAsync(url, new { series = 1, number = 4321L, accessKey = good, issuedOn = Today3 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await InvoicedOutsideAsync(s, Id(picked), new { series = 1, number = 4321L, accessKey = good, issuedOn = Today3 });
        (await OrderAsync(Id(picked))).Status.Should().Be(SalesOrderStatus.Invoiced);
        (await fixture.QueryAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.UserId == s.OwnerId && n.Type == OutgoingInvoiceService.OutsideRegisteredType
            && n.Title.Contains(picked.GetProperty("number").GetString()!)))).Should().Be(1);
    }

    /// <summary>
    /// M3: a nota informada por fora não é cancelada nem corrigida pelo Emissor (409); "Desfazer registro" (com motivo, <c>fiscal.approve</c>) cancela sem SEFAZ,
    /// devolve o pedido a separado e avisa os Proprietários.
    /// </summary>
    [Fact]
    public async Task Nota_por_fora_errada_tem_o_registro_desfeito_e_o_pedido_volta_a_separado()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 4);
        var picked = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        var registered = await InvoicedOutsideAsync(s, Id(picked));
        var outside = await Ok(await s.Owner.GetAsync($"{Invoices}/{Id(registered)}"));
        var version = outside.GetProperty("version").GetUInt32();
        outside.GetProperty("actions").GetProperty("canUndoOutside").GetBoolean().Should().BeTrue();
        outside.GetProperty("cancellation").GetProperty("canCorrect").GetBoolean().Should().BeFalse();

        var correction = await s.Owner.PostAsJsonAsync($"{Invoices}/{Id(outside)}/corrections", new { text = "Correção do endereço de entrega do cliente", notifyCustomer = false, version });
        (await Ok(correction, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(FiscalErrorCodes.IssuedOutsideEvent);
        var request = await s.Owner.PostAsJsonAsync($"{Invoices}/{Id(outside)}/cancellation-requests", new { reason = "Cliente desistiu da compra toda" });
        (await Ok(request, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(FiscalErrorCodes.IssuedOutsideEvent);

        var (_, editor) = await fixture.ActorAsync(owner: false, "sales.view", "fiscal.view", "fiscal.create", "fiscal.edit");
        (await editor.PostAsJsonAsync($"{Invoices}/{Id(outside)}/undo-outside", new { reason = "Número digitado errado na nota", version })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var shortReason = await s.Owner.PostAsJsonAsync($"{Invoices}/{Id(outside)}/undo-outside", new { reason = "Errado", version });
        shortReason.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var undone = await Ok(await s.Owner.PostAsJsonAsync($"{Invoices}/{Id(outside)}/undo-outside", new { reason = "Número digitado errado na nota", version }));
        undone.GetProperty("status").GetString().Should().Be("Cancelled");
        await DrainAsync();

        var back = await OrderAsync(Id(picked));
        back.Status.Should().Be(SalesOrderStatus.Picked);
        back.InvoicedAt.Should().BeNull();
        (await fixture.QueryAsync(db => db.Notifications.AsNoTracking().CountAsync(n => n.UserId == s.OwnerId && n.Type == OutgoingInvoiceService.OutsideUndoneType))).Should().BeGreaterThan(0);
        var again = await s.Owner.PostAsJsonAsync($"{Invoices}/{Id(outside)}/undo-outside", new { reason = "Número digitado errado na nota", version = undone.GetProperty("version").GetUInt32() });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Ok(await s.Owner.GetAsync($"{Orders}/{Id(picked)}"))).GetProperty("invoice").GetProperty("canRegisterOutside").GetBoolean().Should().BeTrue("o pedido volta a aceitar a nota");
    }

    /// <summary>M4 e M5: a nota de homologação não fatura (faixa "Nota de teste"); sem <c>fiscal.view</c>, a aba Nota mostra só o id e a situação.</summary>
    [Fact]
    public async Task Nota_de_homologacao_nao_fatura_e_dados_da_nota_so_com_fiscal_view()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 4);
        var picked = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        var saleId = picked.GetProperty("saleId").GetGuid();
        var draft = (await SaleInvoiceAsync(Id(picked)))!;
        var test = await fixture.QueryAsync(async db =>
        {
            await db.OutgoingInvoices.Where(i => i.Id == draft.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.DiscardedAt, DateTimeOffset.UtcNow));
            var invoice = OutgoingInvoice.RegisteredOutside(saleId, Id(picked), picked.GetProperty("number").GetString()!, s.Customer, 5, 1, 5555, AccessKey(),
                DateOnly.FromDateTime(DateTime.UtcNow), 100m, null, DateTimeOffset.UtcNow);
            db.OutgoingInvoices.Add(invoice);
            db.Entry(invoice).Property(i => i.Environment).CurrentValue = FiscalEnvironment.Homologation;
            await db.SaveChangesAsync();
            return invoice.Id;
        });
        await using (var scope = await fixture.ScopeAsync())
        {
            await new SalesOrderInvoiceConsumers(scope.ServiceProvider.GetRequiredService<SalesOrderService>()).HandleAsync(
                new InvoiceAuthorized(test, InvoiceType.NFe, null, null, null, DateOnly.FromDateTime(DateTime.UtcNow), 100m, [], 0m, false, saleId), CancellationToken.None);
        }

        (await OrderAsync(Id(picked))).Status.Should().Be(SalesOrderStatus.Picked, "M4: nota de homologação não fatura o pedido real");
        var owner = await Ok(await s.Owner.GetAsync($"{Orders}/{Id(picked)}"));
        owner.GetProperty("invoice").GetProperty("band").GetString().Should().Be("TestInvoice");
        owner.GetProperty("invoice").GetProperty("number").GetInt64().Should().Be(5555);

        var (_, seller) = await fixture.ActorAsync(owner: false, "sales.view", "sales.create", "sales.edit");
        var hidden = (await Ok(await seller.GetAsync($"{Orders}/{Id(picked)}"))).GetProperty("invoice");
        hidden.GetProperty("invoiceId").GetGuid().Should().Be(test);
        hidden.GetProperty("status").GetString().Should().Be("Authorized");
        foreach (var field in new[] { "number", "series", "accessKey", "label", "issuedOn", "totalAmount" })
        {
            hidden.GetProperty(field).ValueKind.Should().Be(JsonValueKind.Null, $"M5: {field} só com fiscal.view");
        }
    }

    /// <summary>B4: o romaneio de separação também sai do pedido faturado.</summary>
    [Fact]
    public async Task Lista_de_separacao_do_pedido_faturado()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 2);
        var picked = await PickAsync(s.Owner, await PaidAsync(s, product, 1));
        await InvoicedOutsideAsync(s, Id(picked));
        (await s.Owner.GetAsync($"{Orders}/{Id(picked)}/picking-list.pdf")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task SetShipWithoutInvoiceAsync(Setup s, bool on)
    {
        var current = await Ok(await s.Owner.GetAsync(Orders + "/parameters"));
        var saved = await s.Owner.PutAsJsonAsync(Orders + "/parameters", new
        {
            discountLimitPct = 10m, appDiscountLimitPct = 0m, holdHours = 48, appHoldHours = 2, chargeDays = 1, appChargeDays = 3, appMaxLineQty = 50m, appMaxOrderQty = 200m,
            appUnpaidAlertCount = 10, bankSlipPaymentMethodId = current.GetProperty("bankSlipPaymentMethodId").GetGuid(), shipWithoutInvoice = on,
        });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }
}
