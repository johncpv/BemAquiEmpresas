using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Finance.Contracts;
using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// MKT-00i1, integração (<c>ExternallyPaidOrderTests</c> do plano): o pedido pago fora pelo contrato neutro <see cref="IExternallyPaidOrders"/>, com um chamador de
/// teste (o módulo de canais ainda não chama): pago e não pago, <c>MarkPaidAsync</c> idempotente, preço praticado, abaixo do mínimo, falta de saldo como resultado,
/// reentrega, duas contas e dois canais, chave longa, nenhum título, ações recusadas, entradas malformadas, IDOR e um segundo chamador com outra fonte.
/// </summary>
public sealed partial class SalesOrderTests
{
    private const string TestSource = "canal-teste";

    private static string Key(Guid account, string id, string source = TestSource) => source + ":" + account.ToString("N")[..8] + ":" + id;

    private static ExternallyPaidOrderImport External(Setup s, Guid account, string id, IReadOnlyList<ExternallyPaidOrderLine> lines, bool paid = true, string source = TestSource,
        decimal orderDiscount = 0m, SaleChannel channel = SaleChannel.Marketplace) =>
        new(SalesOrderOrigin.Marketplace, Key(account, id, source), source, account, id, channel, s.Customer, s.Location, lines, orderDiscount, paid,
            paid ? null : DateTimeOffset.UtcNow.AddHours(4), "Integração " + source + " (conta loja-a)");

    private async Task<Result<ExternallyPaidOrderImported>> ImportExternalAsync(ExternallyPaidOrderImport input)
    {
        await using var scope = await fixture.ScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>().ImportAsync(input);
    }

    private async Task<Result<ExternallyPaidOrderImported>> MarkPaidExternalAsync(string key)
    {
        await using var scope = await fixture.ScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>().MarkPaidAsync(SalesOrderOrigin.Marketplace, key, "Integração canal-teste (conta loja-a)");
    }

    [Fact]
    public async Task Pedido_pago_fora_nasce_pago_com_o_preco_praticado_vira_venda_sem_titulo_e_le_so_a_observacao()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 10, price: 100m);
        var account = Guid.NewGuid();
        var before = await fixture.QueryAsync(db => db.Receivables.AsNoTracking().CountAsync());

        // CA 5, 7 e 9: pago lá, nasce Paid (sem Draft nem AwaitingPayment), com o preço praticado (95,90) e a tabela (100) ao lado.
        var imported = await ImportExternalAsync(External(s, account, "1001", [new ExternallyPaidOrderLine(product, 2m, 95.90m, 1.80m)], orderDiscount: 10m));
        imported.IsSuccess.Should().BeTrue(imported.Error?.Message);
        imported.Value.Outcome.Should().Be(ExternallyPaidOrderOutcome.Imported);
        imported.Value.Status.Should().Be(SalesOrderStatus.Paid);
        imported.Value.Number.Should().MatchRegex(@"^PV-\d{4}-\d{4}$");
        var orderId = imported.Value.OrderId!.Value;
        var order = await OrderAsync(orderId);
        (order.Origin, order.SourceAppId, order.ExternalId, order.ExternalSource, order.ExternalAccountRef, order.ExternalNumber)
            .Should().Be((SalesOrderOrigin.Marketplace, (Guid?)null, Key(account, "1001"), TestSource, (Guid?)account, "1001"));
        (order.SaleChannel, order.PaidExternally, order.BelowMinimumExternal, order.ReceivableId).Should().Be((SaleChannel.Marketplace, true, false, (Guid?)null));
        order.Total.Should().Be(SaleRules.Money(2m * 95.90m - 1.80m - 10m));
        var line = await fixture.QueryAsync(db => db.SalesOrderLines.AsNoTracking().SingleAsync(l => l.OrderId == orderId));
        (line.UnitPrice, line.ListPrice).Should().Be((95.90m, (decimal?)100m));

        var transitions = await fixture.QueryAsync(db => db.SalesOrderTransitions.AsNoTracking().Where(t => t.OrderId == orderId).OrderBy(t => t.At).ToListAsync());
        transitions.Select(t => t.ToStatus).Should().NotContain([SalesOrderStatus.Draft, SalesOrderStatus.AwaitingPayment]);
        transitions.Select(t => t.Action).Should().Equal("import", "pay");
        transitions.Should().OnlyContain(t => t.ActorId == null && t.ActorLabel == "Integração " + TestSource + " (conta loja-a)");

        // CA 9 e A-9: a venda no canal informado, pela data da venda, com um pagamento capturado na forma "Pago fora".
        var sale = await fixture.QueryAsync(db => db.Sales.AsNoTracking().SingleAsync(x => x.Id == order.SaleId));
        (sale.Channel, sale.Total, sale.Status).Should().Be((SaleChannel.Marketplace, order.Total, SaleStatus.Completed));
        sale.BusinessDate.Should().Be(BemAqui.BuildingBlocks.Time.BusinessTime.Today(TimeProvider.System));
        var payment = await fixture.QueryAsync(db => db.SalePayments.AsNoTracking().SingleAsync(p => p.SaleId == sale.Id));
        var method = await fixture.QueryAsync(db => db.PaymentMethods.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.Id == payment.PaymentMethodId));
        (method.Type, method.Name, method.SeedKey).Should().Be((PaymentMethodType.PaidExternally, "Pago fora", "pago-fora"));

        // CA 3: a forma de sistema fica fora do caixa, do "Registrar pagamento" e da tela de formas.
        (await Ok(await s.Owner.GetAsync(Orders + "/payment-options"))).EnumerateArray().Select(o => o.GetProperty("type").GetString()).Should().NotContain("PaidExternally");
        await using (var scope = await fixture.ScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<IPaymentMethods>().ActiveAsync(DateOnly.FromDateTime(DateTime.UtcNow))).Should().NotContain(m => m.Type == PaymentMethodType.PaidExternally);
        }

        (await s.Owner.GetAsync("/api/v1/finance/payment-methods/" + method.Id)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // CA 9 e 17: nenhum título (nem SalesOrder, nem recebível de venda), a reserva consumida pela baixa da venda.
        await DrainAsync();
        (await fixture.QueryAsync(db => db.Receivables.AsNoTracking().CountAsync())).Should().Be(before, "pago fora não gera título nem recebível de venda");
        (await OnHandAsync(item, s.Location)).Should().Be(8m);
        (await ReservedAsync(item, s.Location)).Should().Be(0m);

        // CA 17: os eventos do pedido saem sem a chave externa e sem a conta de fora.
        var names = new[] { typeof(OrderCreated), typeof(OrderConfirmed), typeof(OrderPaid) }.Select(IntegrationEventRegistry.NameOf).ToList();
        var payloads = (await fixture.QueryAsync(db => db.OutboxMessages.AsNoTracking().Where(m => names.Contains(m.Type)).Select(m => m.Payload).ToListAsync()))
            .Where(p => p.Contains(orderId.ToString(), StringComparison.Ordinal)).ToList();
        payloads.Should().HaveCount(3);
        payloads.Should().OnlyContain(p => !p.Contains(Key(account, "1001"), StringComparison.Ordinal) && !p.Contains(account.ToString(), StringComparison.Ordinal));

        // CA 10: cobrar, registrar pagamento e editar linhas respondem 409 external_order_readonly.
        var detail = await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}"));
        detail.GetProperty("external").GetProperty("source").GetString().Should().Be(TestSource);
        detail.GetProperty("external").GetProperty("paid").GetBoolean().Should().BeTrue();
        detail.GetProperty("lines")[0].GetProperty("listPrice").GetDecimal().Should().Be(100m);
        detail.GetProperty("nextStep").GetString().Should().Be("Pick");
        var charge = await s.Owner.SendAsync(Post($"{Orders}/{orderId}/charge", new { dueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)), sendEmail = false, version = Version(detail) }));
        (await Ok(charge, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(SalesOrderService.ExternalReadonlyCode);
        var pay = await s.Owner.SendAsync(Post($"{Orders}/{orderId}/payments", new { paymentMethodId = s.Cash, version = Version(detail) }));
        var refused = await Ok(pay, HttpStatusCode.Conflict);
        refused.GetProperty("code").GetString().Should().Be(SalesOrderService.ExternalReadonlyCode);
        refused.GetProperty("detail").GetString().Should().Be("Este pedido foi pago fora do sistema e não pode ser alterado aqui.");
        var edit = await s.Owner.PutAsJsonAsync($"{Orders}/{orderId}", new
        {
            customerId = s.Customer, lines = new[] { new { productId = product, quantity = 3m, discount = 0m } }, orderDiscount = 10m, stockLocationId = s.Location, note = (string?)null,
            version = Version(detail),
        });
        (await Ok(edit, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(SalesOrderService.ExternalReadonlyCode);
    }

    [Fact]
    public async Task Pedido_nao_pago_nasce_aberto_e_vira_venda_uma_vez_so_mesmo_em_paralelo()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 5);
        var account = Guid.NewGuid();

        // CA 6: não pago nasce Open com a reserva até o prazo informado; o próximo passo é aguardar o pagamento lá (nada de cobrança do ERP).
        var open = await ImportExternalAsync(External(s, account, "2001", [new ExternallyPaidOrderLine(product, 2m, 80m)], paid: false));
        open.Value.Status.Should().Be(SalesOrderStatus.Open);
        open.Value.SaleId.Should().BeNull();
        (await ReservedAsync(item, s.Location)).Should().Be(2m);
        var detail = await Ok(await s.Owner.GetAsync($"{Orders}/{open.Value.OrderId}"));
        detail.GetProperty("nextStep").GetString().Should().Be("AwaitPayment");

        // CA 10: no aberto, a observação continua editável; o cliente não.
        var note = await s.Owner.PutAsJsonAsync($"{Orders}/{open.Value.OrderId}", new
        {
            customerId = s.Customer, lines = new[] { new { productId = product, quantity = 2m, discount = 0m } }, orderDiscount = 0m, stockLocationId = s.Location, note = "Embalar para presente",
            version = Version(detail),
        });
        detail = await Ok(note);
        detail.GetProperty("note").GetString().Should().Be("Embalar para presente");
        var other = await BemAqui.Integration.Tests.Finance.BillingSlipFixture.CustomerAsync(s.Owner);
        var customer = await s.Owner.PutAsJsonAsync($"{Orders}/{open.Value.OrderId}", new
        {
            customerId = other, lines = new[] { new { productId = product, quantity = 2m, discount = 0m } }, orderDiscount = 0m, stockLocationId = s.Location, note = (string?)null,
            version = Version(detail),
        });
        (await Ok(customer, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(SalesOrderService.ExternalReadonlyCode);

        // CA 6: MarkPaidAsync duas vezes ao mesmo tempo: uma venda só.
        var key = Key(account, "2001");
        var results = await Task.WhenAll(MarkPaidExternalAsync(key), MarkPaidExternalAsync(key));
        results.Should().OnlyContain(r => r.IsSuccess && r.Value.Status == SalesOrderStatus.Paid);
        results.Select(r => r.Value.SaleId).Distinct().Should().ContainSingle();
        results.Count(r => r.Value.Replayed).Should().Be(1);
        (await fixture.QueryAsync(db => db.Sales.AsNoTracking().CountAsync(x => x.SourceId == open.Value.OrderId))).Should().Be(1);
        (await MarkPaidExternalAsync(key)).Value.Replayed.Should().BeTrue();
        (await MarkPaidExternalAsync(Key(account, "nao-existe"))).Error!.Type.Should().Be(ErrorType.NotFound);
        await DrainAsync();
        (await OnHandAsync(item, s.Location)).Should().Be(3m);
    }

    [Fact]
    public async Task Reentrega_devolve_o_existente_com_a_divergencia_e_dois_envios_ao_mesmo_tempo_gravam_um()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 20);
        var account = Guid.NewGuid();
        var input = External(s, account, "3001", [new ExternallyPaidOrderLine(product, 1m, 99m)]);

        // CA 12: dois envios ao mesmo tempo gravam um só; a reentrega devolve o existente com Replayed.
        var both = await Task.WhenAll(ImportExternalAsync(input), ImportExternalAsync(input));
        both.Should().OnlyContain(r => r.IsSuccess);
        both.Select(r => r.Value.OrderId).Distinct().Should().ContainSingle();
        both.Count(r => r.Value.Replayed).Should().Be(1);
        var again = await ImportExternalAsync(input);
        (again.Value.Replayed, again.Value.Diverged).Should().Be((true, false));

        // CA 14: com outros valores, o pedido não é editado; a resposta traz a marca de divergência.
        var changed = await ImportExternalAsync(input with { Lines = [new ExternallyPaidOrderLine(product, 3m, 50m)] });
        (changed.Value.Replayed, changed.Value.Diverged, changed.Value.OrderId).Should().Be((true, true, both[0].Value.OrderId));
        (await fixture.QueryAsync(db => db.SalesOrderLines.AsNoTracking().SingleAsync(l => l.OrderId == both[0].Value.OrderId))).Quantity.Should().Be(1m);
        (await fixture.QueryAsync(db => db.Sales.AsNoTracking().CountAsync(x => x.SourceId == both[0].Value.OrderId))).Should().Be(1);

        // CA 13: o mesmo id em duas contas do mesmo canal e em dois canais são pedidos diferentes; a chave passa de 80, recusa (sem cortar).
        var otherAccount = await ImportExternalAsync(External(s, Guid.NewGuid(), "3001", [new ExternallyPaidOrderLine(product, 1m, 99m)]));
        var otherChannel = await ImportExternalAsync(External(s, account, "3001", [new ExternallyPaidOrderLine(product, 1m, 99m)], source: "outro-canal"));
        new[] { both[0].Value.OrderId, otherAccount.Value.OrderId, otherChannel.Value.OrderId }.Distinct().Should().HaveCount(3);
        var longKey = await ImportExternalAsync(input with { ExternalKey = new string('k', 81) });
        longKey.Error!.Type.Should().Be(ErrorType.Validation);
        longKey.Error.Fields!.Should().ContainKey("externalKey");
    }

    [Fact]
    public async Task Falta_de_saldo_volta_como_resultado_sem_gravar_e_entradas_malformadas_sao_recusadas()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 1);
        var account = Guid.NewGuid();
        var count = await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().CountAsync());

        // CA 11: falta de saldo volta como resultado (StockShortage), sem pedido e sem exceção.
        var shortage = await ImportExternalAsync(External(s, account, "4001", [new ExternallyPaidOrderLine(product, 3m, 10m)]));
        shortage.IsSuccess.Should().BeTrue();
        shortage.Value.Outcome.Should().Be(ExternallyPaidOrderOutcome.StockShortage);
        shortage.Value.OrderId.Should().BeNull();
        shortage.Value.Shortages.Should().ContainSingle(x => x.ItemId == item && x.Available == 1m);
        (await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().CountAsync())).Should().Be(count);
        (await ReservedAsync(item, s.Location)).Should().Be(0m);

        // CA 16: entradas de fora são validadas como não confiáveis; nada é gravado.
        var bad = new[]
        {
            External(s, account, "4002", [new ExternallyPaidOrderLine(product, 0m, 10m)]),
            External(s, account, "4003", [new ExternallyPaidOrderLine(product, 1m, -1m)]),
            External(s, account, "4004", [new ExternallyPaidOrderLine(product, 1m, 10.555m)]),
            External(s, account, "4005", [new ExternallyPaidOrderLine(product, 1_000_000m, 10m)]),
            External(s, account, "4006", Enumerable.Range(0, 201).Select(_ => new ExternallyPaidOrderLine(product, 1m, 1m)).ToList()),
            External(s, account, "4007", [new ExternallyPaidOrderLine(Guid.NewGuid(), 1m, 10m)]),
            External(s, account, "4008", [new ExternallyPaidOrderLine(product, 1m, 10m)]) with { CustomerId = Guid.NewGuid() },
            External(s, account, "4009", [new ExternallyPaidOrderLine(product, 1m, 10m)]) with { StockLocationId = Guid.NewGuid() },
            External(s, account, "4010", [new ExternallyPaidOrderLine(product, 1m, 10m)]) with { Origin = SalesOrderOrigin.Backoffice },
            External(s, account, "4011", [new ExternallyPaidOrderLine(product, 1m, 10m)]) with { SaleChannel = SaleChannel.Pos },
            External(s, account, "4012", [new ExternallyPaidOrderLine(product, 1m, 10m)], paid: false) with { HoldUntil = null },
        };
        foreach (var input in bad)
        {
            (await ImportExternalAsync(input)).Error!.Type.Should().Be(ErrorType.Validation, input.ExternalKey);
        }

        (await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().CountAsync())).Should().Be(count);

        // CA 16: texto de fora sem HTML e no tamanho da coluna.
        var html = await ImportExternalAsync(External(s, account, "4013", [new ExternallyPaidOrderLine(product, 1m, 10m)]) with
        {
            ExternalNumber = "<b>4013</b>" + new string('9', 60), Note = "<script>x</script>Entregar rápido",
        });
        var saved = await OrderAsync(html.Value.OrderId!.Value);
        saved.ExternalNumber.Should().NotContain("<").And.HaveLength(40);
        saved.Note.Should().Be("x Entregar rápido");
    }

    [Fact]
    public async Task Abaixo_do_minimo_so_marca_e_um_segundo_chamador_usa_o_mesmo_contrato_com_outra_fonte()
    {
        var s = await SetupAsync();
        await fixture.QueryAsync(async db =>
        {
            await db.PricingCategoryRules.IgnoreQueryFilters().ExecuteDeleteAsync();
            return await db.PricingPolicies.ExecuteDeleteAsync();
        });
        await Ok(await s.Owner.PutAsJsonAsync("/api/v1/pricing/policy", new
        {
            costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 0m, commissionPct = 0m, expensesPct = 0m, rounding = "Cent", minMarginPct = 20m,
            costAlertPct = 5m, version = (uint?)null,
        }));
        try
        {
            var product = await MerchandiseAsync(s.Location);

            // CA 8 (D-08): o praticado (30) abaixo do mínimo (40 ÷ 0,8 = 50) é gravado com a marca; nada de aprovação (PRC-04) nem bloqueio.
            var below = await ImportExternalAsync(External(s, Guid.NewGuid(), "5001", [new ExternallyPaidOrderLine(product, 1m, 30m)]));
            below.Value.Status.Should().Be(SalesOrderStatus.Paid);
            var order = await OrderAsync(below.Value.OrderId!.Value);
            (order.BelowMinimumExternal, order.BelowMinimum, order.PriceFloorRequestedBy, order.PriceFloorApprovedBy).Should().Be((true, false, (Guid?)null, (Guid?)null));
            (await fixture.QueryAsync(db => db.SalesOrderLines.AsNoTracking().SingleAsync(l => l.OrderId == order.Id))).MinimumPrice.Should().Be(50m);

            // CA 4: um segundo chamador de teste, com outra fonte, usa o mesmo contrato sem mudança no Vendas.
            var storefront = await ImportExternalAsync(External(s, Guid.NewGuid(), "5002", [new ExternallyPaidOrderLine(product, 1m, 60m)], source: "storefront-test",
                channel: SaleChannel.Online));
            var other = await OrderAsync(storefront.Value.OrderId!.Value);
            (other.ExternalSource, other.SaleChannel, other.BelowMinimumExternal).Should().Be(("storefront-test", (SaleChannel?)SaleChannel.Online, false));

            // CA 18: a lista traz as fontes (o filtro "Canal") e filtra por fonte; CA 15: conta de fora desconhecida devolve vazio.
            var list = await Ok(await s.Owner.GetAsync(Orders + "?source=storefront-test"));
            list.GetProperty("externalSources").EnumerateArray().Select(x => x.GetString()).Should().Contain([TestSource, "storefront-test"]);
            list.GetProperty("items").EnumerateArray().Should().OnlyContain(i => i.GetProperty("externalSource").GetString() == "storefront-test");
            (await Ok(await s.Owner.GetAsync(Orders + "?account=" + Guid.NewGuid()))).GetProperty("items").GetArrayLength().Should().Be(0);
            (await s.Owner.GetAsync($"{Orders}/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            await fixture.QueryAsync(async db =>
            {
                await db.PricingCategoryRules.IgnoreQueryFilters().ExecuteDeleteAsync();
                return await db.PricingPolicies.ExecuteDeleteAsync();
            });
        }
    }

    /// <summary>Mercadoria com preço 100 na tabela padrão e 10 unidades a custo 40 (o mínimo da política vale para ela).</summary>
    private async Task<Guid> MerchandiseAsync(Guid location)
    {
        await using var scope = await fixture.ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
        var item = new Item { Type = ItemType.Merchandise, Code = "EXT-" + Guid.NewGuid().ToString("N")[..10], Name = "Peça EXT " + Guid.NewGuid().ToString("N")[..4], UnitId = unit, Ncm = "84313110", CreatedAt = DateTimeOffset.UtcNow };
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
}
