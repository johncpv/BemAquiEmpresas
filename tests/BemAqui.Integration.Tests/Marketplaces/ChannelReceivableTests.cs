using System.Net;
using System.Net.Http.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00l, integração (Testcontainers, conector de teste e respostas montadas, nenhum canal real): as tarifas do pedido e o título contra o canal. O título nasce
/// pelo líquido, contra o terceiro do canal, com o vencimento na data do repasse; a reconsulta regrava as esperadas e grava o valor (nunca soma); com baixa, nada
/// muda e a diferença vira pendência; o cancelamento cancela sem baixa; o Financeiro não edita o valor nem o vencimento; "Onde lançar cada tarifa" com as duas
/// permissões e a conta conferida na fonte; o IDOR e o módulo <c>finance</c> desligado.
/// </summary>
public class ChannelReceivableTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Key(string seller, string id) => ChannelOrderHarness.Channel + ":" + seller + ":" + id;

    /// <summary>Pedido pago de 2 × 150 (bruto 300), vinculado e com estoque.</summary>
    private async Task<(Guid Account, string Seller, OrderScript Script, string Id)> PaidOrderAsync(Tenant tenant, ChannelOrderStatus status = ChannelOrderStatus.Paid)
    {
        var (account, seller, script) = await _h.AccountAsync(tenant);
        var (product, _) = await _h.ProductAsync(tenant, 20);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(tenant, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 150m)], status);
        return (account, seller, script, id);
    }

    private DateOnly Today => BusinessTime.Today(_h.Clock);

    /// <summary>Comissão 36 + tarifa fixa 6,50 + frete 20 − ajuste 2,50 = 60.</summary>
    private ChannelFeesData Fees(decimal total = 300m, decimal commission = 36m, int payoutInDays = 10) => new("BRL", total,
    [
        new ChannelFeeData(ChannelFeeKinds.Commission, commission, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource),
        new ChannelFeeData(ChannelFeeKinds.FixedFee, 6.50m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource),
        new ChannelFeeData(ChannelFeeKinds.SellerShipping, 20m, ChannelFeeDirection.Charge, ChannelFeeSource.ShipmentResource, "envio-1"),
        new ChannelFeeData(ChannelFeeKinds.Adjustment, 2.50m, ChannelFeeDirection.Credit, ChannelFeeSource.OrderResource),
    ], Today.AddDays(payoutInDays));

    private Task<List<ChannelOrderFee>> FeesAsync(Tenant tenant, Guid orderId) =>
        _h.WithDbAsync(tenant, db => db.ChannelOrderFees.AsNoTracking().Where(f => f.ChannelOrderId == orderId).OrderBy(f => f.Kind).ToListAsync());

    private Task<BemAqui.Finance.Domain.Receivable?> ReceivableAsync(Tenant tenant, Guid salesOrderId) => _h.WithDbAsync(tenant, db => db.Receivables.AsNoTracking()
        .SingleOrDefaultAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder && r.OriginId == salesOrderId));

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

    // ---- CA 3, 8, 9 e 14: tarifas gravadas, título pelo líquido contra o terceiro do canal, vencimento no repasse e nenhum recebível de venda em dobro.

    [Fact]
    public async Task Pedido_pago_vira_titulo_contra_o_canal_pelo_liquido_com_vencimento_no_repasse()
    {
        var (account, seller, script, id) = await PaidOrderAsync(A);
        script.Fees[id] = Fees();

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        (mirror.FeesState, mirror.FeesExpected, mirror.GrossExpected, mirror.ExpectedPayoutDate, mirror.PayoutDateToConfirm)
            .Should().Be((ChannelOrderFeesState.Informed, (decimal?)60m, (decimal?)300m, (DateOnly?)Today.AddDays(10), false));
        var fees = await FeesAsync(A, mirror.Id);
        fees.Should().HaveCount(4).And.OnlyContain(f => f.Stage == ChannelFeeStage.Expected);
        fees.Single(f => f.Kind == ChannelFeeKinds.Adjustment).Direction.Should().Be(ChannelFeeDirection.Credit);

        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        var receivable = (await ReceivableAsync(A, order.Id))!;
        (receivable.GrossAmount, receivable.ExpectedFee, receivable.NetAmount, receivable.Amount).Should().Be(((decimal?)300m, (decimal?)60m, (decimal?)240m, 240m));
        (receivable.DueDate, receivable.SettlementDate, receivable.Status, receivable.SaleChannel)
            .Should().Be((Today.AddDays(10), (DateOnly?)Today.AddDays(10), ReceivableStatus.Open, "Marketplace"));
        mirror.ReceivableId.Should().Be(receivable.Id);

        // O terceiro do canal (PJ, sem dado pessoal), criado uma vez por canal.
        var party = await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().SingleAsync(p => p.Id == receivable.PartyId));
        (party.Kind, party.OriginChannel, party.OriginExternalId, party.LegalName)
            .Should().Be((PartyKind.PJ, ChannelOrderHarness.Channel, ChannelBuyerLabels.ChannelPartyKey, "Canal de teste de pedidos"));
        party.Id.Should().NotBe(order.CustomerId, "o comprador provisório é o cliente do pedido; o título é contra o canal");

        // CA 14: a venda paga no canal não gera o recebível de venda (nem o de cartão) — só o título contra o canal.
        await DrainAsync(A);
        (await _h.WithDbAsync(A, db => db.Receivables.CountAsync(r => (r.OriginId == order.Id || r.OriginId == mirror.SaleId) && r.Origin != DocumentOrigin.MarketplaceOrder)))
            .Should().Be(0);

        // Auditoria ligada no título.
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == receivable.Id.ToString()))).Should().BeGreaterThan(0);

        // A tela do pedido: tarifas, previsto e o título (Proprietário tem finance.view).
        var (_, owner) = await _h.OwnerAsync(A);
        var view = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/fees"));
        (view.GetProperty("feesState").GetString(), view.GetProperty("stage").GetString(), view.GetProperty("total").GetDecimal(), view.GetProperty("net").GetDecimal())
            .Should().Be(("Informed", "Expected", 60m, 240m));
        view.GetProperty("canSeeReceivable").GetBoolean().Should().BeTrue();
        view.GetProperty("receivable").GetProperty("number").GetString().Should().Be(receivable.Number);
    }

    // ---- CA 4 e 11: a reconsulta regrava as esperadas e grava o valor (nunca soma); a final do repasse fica intocada.

    [Fact]
    public async Task Reconsulta_regrava_as_esperadas_grava_o_valor_e_nao_toca_a_final()
    {
        var (account, seller, script, id) = await PaidOrderAsync(A);
        script.Fees[id] = Fees();
        await _h.FetchAsync(A, account, id);
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        var final = await _h.WithDbAsync(A, async db =>
        {
            var fee = ChannelOrderFee.Final(mirror.Id, new ChannelFeeLine(ChannelFeeKinds.Commission, 40m, ChannelFeeDirection.Charge, ChannelFeeSource.PayoutReport, "repasse-1"), DateTimeOffset.UtcNow);
            db.ChannelOrderFees.Add(fee);
            await db.SaveChangesAsync();
            return fee.Id;
        });

        // Mesmo valor: nada muda (mesmo título, mesma auditoria).
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        var first = (await ReceivableAsync(A, order.Id))!;
        var audits = await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == first.Id.ToString()));
        await _h.EnqueueAsync(A, account, OrderSyncKinds.Fees, id);
        await _h.RunAsync(A, account);
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == first.Id.ToString()))).Should().Be(audits);

        // Comissão nova (45): a esperada é regravada e o título passa a valer o novo líquido, sem somar.
        script.Fees[id] = Fees(commission: 45m) with { Fees = [new ChannelFeeData(ChannelFeeKinds.Commission, 45m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)] };
        await _h.EnqueueAsync(A, account, OrderSyncKinds.Fees, id);
        await _h.RunAsync(A, account);

        var fees = await FeesAsync(A, mirror.Id);
        fees.Where(f => f.Stage == ChannelFeeStage.Expected).Select(f => (f.Kind, f.Amount)).Should().Equal((ChannelFeeKinds.Commission, 45m));
        fees.Single(f => f.Stage == ChannelFeeStage.Final).Should().BeEquivalentTo(new { Id = final, Amount = 40m, ExternalRef = "repasse-1" }, "a final só muda pelo repasse");
        var receivable = (await ReceivableAsync(A, order.Id))!;
        (receivable.Id, receivable.ExpectedFee, receivable.NetAmount, receivable.Amount).Should().Be((first.Id, (decimal?)45m, (decimal?)255m, 255m));
        (await _h.WithDbAsync(A, db => db.Receivables.CountAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder && r.OriginId == order.Id))).Should().Be(1);
    }

    // ---- CA 11: duas gravações ao mesmo tempo deixam um título.

    [Fact]
    public async Task Duas_gravacoes_ao_mesmo_tempo_deixam_um_titulo()
    {
        await _h.ReadyAsync(A);
        var salesOrderId = Guid.CreateVersion7();
        Guid party;
        await using (var scope = await _h.ScopeAsync(A))
        {
            party = (await scope.ServiceProvider.GetRequiredService<IChannelBuyers>().EnsureChannelAsync(ChannelOrderHarness.Channel, "Canal de teste de pedidos")).Value;
        }

        var post = new ChannelReceivablePost(salesOrderId, party, "Pedido do canal paralelo", 300m, 60m, Today, Today.AddDays(5), null);
        async Task<ChannelReceivableWrite> PostAsync(ChannelReceivablePost value)
        {
            await using var scope = await _h.ScopeAsync(A);
            var result = await scope.ServiceProvider.GetRequiredService<IChannelReceivables>().PostAsync(value);
            result.IsSuccess.Should().BeTrue(result.Error?.Message);
            return result.Value;
        }

        var writes = await Task.WhenAll(PostAsync(post), PostAsync(post), PostAsync(post));
        writes.Select(w => w.ReceivableId).Distinct().Should().ContainSingle();
        writes.Count(w => w.Outcome == ChannelReceivableOutcome.Created).Should().Be(1);
        (await PostAsync(post with { ExpectedFee = 75m })).Should().BeEquivalentTo(new { Outcome = ChannelReceivableOutcome.Updated, Net = 225m });
        var receivable = await _h.WithDbAsync(A, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder && r.OriginId == salesOrderId));
        receivable.Amount.Should().Be(225m, "grava o valor, não soma");

        // Valores fora do esperado: recusa sem gravar.
        await using (var scope = await _h.ScopeAsync(A))
        {
            var receivables = scope.ServiceProvider.GetRequiredService<IChannelReceivables>();
            (await receivables.PostAsync(post with { ExpectedFee = 300m })).Error!.Type.Should().Be(ErrorType.Validation);
            (await receivables.PostAsync(post with { ExpectedFee = -1m })).Error!.Type.Should().Be(ErrorType.Validation);
            (await receivables.PostAsync(post with { Gross = 10.001m })).Error!.Type.Should().Be(ErrorType.Validation);
        }
    }

    // ---- CA 5: tipo desconhecido vira "Outras tarifas" e avisa na Saúde.

    [Fact]
    public async Task Tipo_desconhecido_vira_outras_tarifas_e_avisa_na_saude()
    {
        var (account, _, script, id) = await PaidOrderAsync(A);
        script.Fees[id] = new ChannelFeesData("BRL", 300m,
            [new ChannelFeeData(ChannelFeeKinds.Commission, 30m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource),
             new ChannelFeeData("taxa_nova_do_canal", 4m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)], Today.AddDays(3));

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        (mirror.FeesState, mirror.FeesExpected).Should().Be((ChannelOrderFeesState.Informed, (decimal?)34m));
        (await FeesAsync(A, mirror.Id)).Should().ContainSingle(f => f.Kind == ChannelFeeKinds.Other && f.Amount == 4m && f.ExternalRef == "tipo-taxa_nova_do_canal");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AnyAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderFeesUnknownKind && e.Reference == id))).Should().BeTrue();
    }

    // ---- CA 6: canal sem as tarifas: "Tarifas a confirmar", tarifa zero; a varredura tenta de novo e regrava.

    [Fact]
    public async Task Sem_tarifas_o_titulo_nasce_com_tarifa_zero_e_a_varredura_regrava()
    {
        var (account, seller, script, id) = await PaidOrderAsync(A);
        script.FeesFail = _ => ConnectorError.Transient();

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        (mirror.FeesState, mirror.PayoutDateToConfirm).Should().Be((ChannelOrderFeesState.ToConfirm, true));
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        var receivable = (await ReceivableAsync(A, order.Id))!;
        (receivable.ExpectedFee, receivable.Amount, receivable.DueDate).Should().Be(((decimal?)0m, 300m, receivable.IssueDate), "sem as tarifas, tarifa zero e o repasse na data do pagamento");

        // A varredura pede as tarifas de novo; agora o canal responde.
        script.FeesFail = null;
        script.Fees[id] = Fees();
        _h.Clock.Advance(TimeSpan.FromMinutes(30));
        await using (var scope = await _h.ScopeAsync(A))
        {
            var job = ActivatorUtilities.CreateInstance<OrdersSweepJob>(scope.ServiceProvider);
            await job.ExecuteAsync(A.Id, new OrdersSweepArgs(), CancellationToken.None);
        }

        (await _h.RequestsAsync(A, account)).Should().Contain(r => r.Kind == OrderSyncKinds.Fees && r.Key == id);
        await _h.RunAsync(A, account);
        (await _h.MirrorAsync(A, account, id))!.FeesState.Should().Be(ChannelOrderFeesState.Informed);
        (await ReceivableAsync(A, order.Id))!.Amount.Should().Be(240m);
    }

    // ---- CA 7: valores recusados (moeda, total diferente, tarifa acima do bruto): "Tarifas a confirmar", Saúde, bruto do pedido de venda.

    [Theory]
    [InlineData("moeda")]
    [InlineData("total")]
    [InlineData("acima")]
    public async Task Valores_recusados_ficam_a_confirmar_e_avisam_na_saude(string kind)
    {
        var (account, seller, script, id) = await PaidOrderAsync(A);
        script.Fees[id] = kind switch
        {
            "moeda" => Fees() with { Currency = "USD" },
            "total" => Fees(total: 299m),
            _ => Fees(commission: 300m),
        };

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        (mirror.FeesState, mirror.GrossExpected).Should().Be((ChannelOrderFeesState.ToConfirm, (decimal?)300m), "o bruto vem do pedido de venda");
        (await FeesAsync(A, mirror.Id)).Should().BeEmpty("nada é gravado pela metade");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AnyAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderFeesRejected && e.Reference == id))).Should().BeTrue();
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        (await ReceivableAsync(A, order.Id))!.Amount.Should().Be(300m);
    }

    // ---- CA 10: aguardando pagamento guarda as tarifas e não gera título; pago, gera.

    [Fact]
    public async Task Aguardando_pagamento_nao_gera_titulo_e_o_pagamento_gera()
    {
        var (account, seller, script, id) = await PaidOrderAsync(A, ChannelOrderStatus.PendingPayment);
        script.Fees[id] = Fees();

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.FeesState.Should().Be(ChannelOrderFeesState.Informed);
        mirror.ReceivableId.Should().BeNull();
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        (await ReceivableAsync(A, order.Id)).Should().BeNull();

        script.Orders[id] = script.Orders[id] with { Status = ChannelOrderStatus.Paid, PaidAt = _h.Clock.GetUtcNow().AddMinutes(-1) };
        await _h.FetchAsync(A, account, id);
        (await ReceivableAsync(A, order.Id))!.Amount.Should().Be(240m);
    }

    // ---- CA 12, 13 e 18: o Financeiro baixa, mas não muda valor, vencimento nem cancela; com baixa, a tarifa nova vira pendência; o cancelamento sem baixa cancela.

    [Fact]
    public async Task Com_baixa_o_titulo_nao_muda_e_a_diferenca_vira_pendencia()
    {
        var (account, seller, script, id) = await PaidOrderAsync(A);
        script.Fees[id] = Fees();
        await _h.FetchAsync(A, account, id);
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        var receivable = (await ReceivableAsync(A, order.Id))!;
        var (_, owner) = await _h.OwnerAsync(A);

        // CA 18: cancelar, mudar o valor e o vencimento pelo Financeiro: 409 receivable_from_channel.
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/finance/receivables/{receivable.Id}"));
        var version = detail.GetProperty("version").GetUInt32();
        await RefusedAsync(await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/cancel", new { reason = "Teste", version }));
        await RefusedAsync(await owner.PutAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}", new
        {
            description = receivable.Description, accountId = receivable.AccountId, costCenterId = receivable.CostCenterId, projectId = (Guid?)null, amount = 100m, version,
        }));
        await RefusedAsync(await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/due-date", new { dueDate = Today.AddDays(30), reason = "Teste", version }));

        // Revisão B1: conta, centro de custo e projeto também só pelo pedido.
        await RefusedAsync(await owner.PutAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}", new
        {
            description = receivable.Description, accountId = Guid.NewGuid(), costCenterId = receivable.CostCenterId, projectId = (Guid?)null, amount = receivable.Amount, version,
        }));

        // Revisão M3: até a MKT-00m2, só o principal: desconto, juros ou multa e "Quitar o saldo com desconto" respondem 409.
        var bank = await _h.WithDbAsync(A, db => db.BankAccounts.Where(b => b.Name.StartsWith("Caixa canais")).Select(b => b.Id).FirstAsync());
        await RefusedAsync(await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements", new
        {
            bankAccountId = bank, date = Today, principal = 100m, interest = 0m, fine = 0m, discount = 5m, backdateReason = (string?)null, version,
        }));
        await RefusedAsync(await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements", new
        {
            bankAccountId = bank, date = Today, principal = 100m, interest = 1m, fine = 0m, discount = 0m, backdateReason = (string?)null, version,
        }));
        await RefusedAsync(await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/write-off", new { date = Today, backdateReason = (string?)null, version }));

        // A baixa manual do principal continua (parcial, 100).
        var settle = await owner.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/settlements", new
        {
            bankAccountId = bank, date = Today, principal = 100m, interest = 0m, fine = 0m, discount = 0m, backdateReason = (string?)null, version,
        });
        settle.StatusCode.Should().Be(HttpStatusCode.OK, await settle.Content.ReadAsStringAsync());

        // CA 12: tarifa nova depois da baixa: o título fica; o pedido ganha a pendência com a diferença.
        script.Fees[id] = Fees(commission: 46m);
        await _h.EnqueueAsync(A, account, OrderSyncKinds.Fees, id);
        await _h.RunAsync(A, account);
        var after = (await ReceivableAsync(A, order.Id))!;
        (after.ExpectedFee, after.Amount).Should().Be(((decimal?)60m, 240m));
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.FeesChangedAfterSettlement && p.ResolvedAt == null && p.Amount == 10m);

        // CA 13 (com baixa): cancelado no canal, o título fica e o pedido ganha a pendência do estorno.
        script.Orders[id] = script.Orders[id] with { Status = ChannelOrderStatus.Cancelled };
        await _h.FetchAsync(A, account, id);
        (await ReceivableAsync(A, order.Id))!.Status.Should().NotBe(ReceivableStatus.Cancelled);
        (await _h.MirrorAsync(A, account, id))!.Pendings.Should().Contain(p => p.Kind == ChannelOrderPendingKinds.CancelledAfterSettlement && p.ResolvedAt == null);
        // MKT-00k1 CA 6: o pedido é cancelado; a baixa não é estornada e o acerto fica para o repasse ("Repasse a acertar").
        (await _h.SalesOrderAsync(A, Key(seller, id)))!.Status.Should().Be(BemAqui.Sales.Contracts.SalesOrderStatus.Cancelled);
        ChannelOrderPendingService.Title(ChannelOrderPendingKinds.CancelledAfterSettlement).Should().Be("Repasse a acertar");
    }

    [Fact]
    public async Task Cancelado_no_canal_sem_baixa_cancela_o_titulo()
    {
        var (account, seller, script, id) = await PaidOrderAsync(A);
        script.Fees[id] = Fees();
        await _h.FetchAsync(A, account, id);
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Open);

        script.Orders[id] = script.Orders[id] with { Status = ChannelOrderStatus.Cancelled };
        await _h.FetchAsync(A, account, id);

        var receivable = (await ReceivableAsync(A, order.Id))!;
        receivable.Status.Should().Be(ReceivableStatus.Cancelled, "documento com movimento não se apaga: cancela");
        (await _h.WithDbAsync(A, db => db.Receivables.CountAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder && r.OriginId == order.Id))).Should().Be(1);
    }

    // ---- Revisão M1: o título gravado com a marca do espelho perdida (falha de versão depois do PostAsync) é cancelado mesmo assim e o espelho ganha o id.

    [Fact]
    public async Task Cancelado_no_canal_cancela_o_titulo_mesmo_sem_a_marca_no_espelho()
    {
        var (account, seller, script, id) = await PaidOrderAsync(A);
        script.Fees[id] = Fees();
        await _h.FetchAsync(A, account, id);
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        var title = (await ReceivableAsync(A, order.Id))!;
        await _h.WithDbAsync(A, db => db.ChannelOrders.Where(o => o.AccountId == account && o.ExternalId == id)
            .ExecuteUpdateAsync(u => u.SetProperty(o => o.ReceivableId, (Guid?)null)));

        script.Orders[id] = script.Orders[id] with { Status = ChannelOrderStatus.Cancelled };
        await _h.FetchAsync(A, account, id);

        (await ReceivableAsync(A, order.Id))!.Status.Should().Be(ReceivableStatus.Cancelled, "nenhum título fica órfão");
        (await _h.MirrorAsync(A, account, id))!.ReceivableId.Should().Be(title.Id, "o id devolvido pelo Financeiro volta para o espelho");
    }

    // ---- CA 17 e revisão M2: título do canal com o repasse vencido não entra na Agenda, no "maior vencido" nem na inadimplência do terceiro.

    [Fact]
    public async Task Repasse_vencido_nao_entra_na_agenda_no_maior_vencido_nem_na_inadimplencia()
    {
        var (_, owner) = await _h.OwnerAsync(A);
        const string Agenda = "/api/v1/me/agenda?categories=finance.receivables_overdue";
        static int OverdueCount(System.Text.Json.JsonElement view) => view.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("category").GetString() == "finance.receivables_overdue").Select(i => i.GetProperty("count").GetInt32()).FirstOrDefault();
        var before = OverdueCount(await ChannelOrderHarness.JsonAsync(await owner.GetAsync(Agenda)));

        Guid party;
        ChannelReceivableWrite write;
        await using (var scope = await _h.ScopeAsync(A))
        {
            party = (await scope.ServiceProvider.GetRequiredService<IChannelBuyers>().EnsureChannelAsync(ChannelOrderHarness.Channel, "Canal de teste de pedidos")).Value;
            var result = await scope.ServiceProvider.GetRequiredService<IChannelReceivables>()
                .PostAsync(new ChannelReceivablePost(Guid.CreateVersion7(), party, "Pedido do canal vencido", 5_000m, 500m, Today.AddDays(-60), Today.AddDays(-60), null));
            result.IsSuccess.Should().BeTrue(result.Error?.Message);
            write = result.Value;
        }

        OverdueCount(await ChannelOrderHarness.JsonAsync(await owner.GetAsync(Agenda))).Should().Be(before, "o canal não é cliente inadimplente");
        await using (var scope = await _h.ScopeAsync(A))
        {
            var summary = await scope.ServiceProvider.GetRequiredService<IReceivablesAging>().SummaryAsync();
            (summary.Largest?.ReceivableId).Should().NotBe(write.ReceivableId);
            var stats = await scope.ServiceProvider.GetRequiredService<BemAqui.Finance.Application.PaymentStatsService>().ForPartiesAsync([party]);
            stats[party].Overdue30Amount.Should().Be(0m);
        }
    }

    private static async Task RefusedAsync(HttpResponseMessage response)
    {
        var body = await ChannelOrderHarness.JsonAsync(response, HttpStatusCode.Conflict);
        body.GetProperty("code").GetString().Should().Be("receivable_from_channel");
    }

    // ---- CA 19 e 20: "Onde lançar cada tarifa" com marketplaces.edit e finance.edit; a conta conferida na fonte; confirmação com quem e quando; auditoria.

    [Fact]
    public async Task Onde_lancar_cada_tarifa_exige_as_duas_permissoes_e_confere_a_conta()
    {
        var (account, _, _) = await _h.AccountAsync(A);
        var (_, owner) = await _h.OwnerAsync(A);
        var url = $"/api/v1/marketplaces/accounts/{account}/fee-accounts";
        var view = await ChannelOrderHarness.JsonAsync(await owner.GetAsync(url));
        view.GetProperty("rows").GetArrayLength().Should().Be(ChannelFeeKinds.All.Count);
        view.GetProperty("allConfirmed").GetBoolean().Should().BeFalse("nasce com o selo \"A confirmar com a contadora\"");
        view.GetProperty("canEdit").GetBoolean().Should().BeTrue();
        var expense = view.GetProperty("options").EnumerateArray().First().GetProperty("id").GetGuid();

        var (revenue, synthetic) = await _h.WithDbAsync(A, async db => (
            await db.Accounts.Where(a => a.AcceptsEntries && a.IsActive && a.DreGroup == DreGroup.GrossRevenue).Select(a => a.Id).FirstAsync(),
            await db.Accounts.Where(a => !a.AcceptsEntries).Select(a => a.Id).FirstAsync()));
        object Body(Guid? ledger, int? days = null) => new { rows = new[] { new { kind = ChannelFeeKinds.Commission, ledgerAccountId = ledger } }, payoutDaysAfterDelivery = days, costCenterId = (Guid?)null };

        (await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync(url, Body(revenue)), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString()
            .Should().Be("fee_account_not_allowed");
        (await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync(url, Body(synthetic)), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString()
            .Should().Be("fee_account_not_postable");
        (await owner.PutAsJsonAsync(url, Body(Guid.NewGuid()))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PutAsJsonAsync(url, Body(expense, days: 121))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Só marketplaces.edit (sem finance.edit): vê, mas não grava nem confirma.
        var channelOnly = await _h.UserAsync(A, "marketplaces.view,marketplaces.edit");
        (await ChannelOrderHarness.JsonAsync(await channelOnly.GetAsync(url))).GetProperty("canEdit").GetBoolean().Should().BeFalse();
        (await channelOnly.PutAsJsonAsync(url, Body(expense))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await channelOnly.PostAsync(url + "/confirm", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Incompleto não confirma; com todas, confirma e o selo some.
        (await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync(url, Body(expense, days: 7)))).GetProperty("payoutDaysAfterDelivery").GetInt32().Should().Be(7);
        (await ChannelOrderHarness.JsonAsync(await owner.PostAsync(url + "/confirm", null), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString()
            .Should().Be("fee_accounts_incomplete");
        var all = new { rows = ChannelFeeKinds.All.Select(k => new { kind = k, ledgerAccountId = (Guid?)expense }).ToArray(), payoutDaysAfterDelivery = (int?)7, costCenterId = (Guid?)null };
        (await owner.PutAsJsonAsync(url, all)).StatusCode.Should().Be(HttpStatusCode.OK);
        var confirmed = await ChannelOrderHarness.JsonAsync(await owner.PostAsync(url + "/confirm", null));
        confirmed.GetProperty("allConfirmed").GetBoolean().Should().BeTrue();
        confirmed.GetProperty("rows").EnumerateArray().Should().OnlyContain(r => r.GetProperty("confirmedAt").ValueKind != System.Text.Json.JsonValueKind.Null);

        var ids = await _h.WithDbAsync(A, db => db.ChannelFeeAccounts.Where(r => r.AccountId == account).Select(r => r.Id.ToString()).ToListAsync());
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => ids.Contains(a.EntityId)))).Should().BeGreaterThanOrEqualTo(ChannelFeeKinds.All.Count, "quem confirmou fica no Histórico");
    }

    // ---- CA 21: IDOR, finance.view e o módulo finance desligado.

    [Fact]
    public async Task Outra_empresa_responde_404_e_sem_finance_view_o_titulo_nao_aparece()
    {
        var (account, _, script, id) = await PaidOrderAsync(A);
        script.Fees[id] = Fees();
        await _h.FetchAsync(A, account, id);
        var mirror = (await _h.MirrorAsync(A, account, id))!;

        var (_, ownerB) = await _h.OwnerAsync(B);
        (await ownerB.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/fees")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/fees/refresh", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.GetAsync($"/api/v1/marketplaces/accounts/{account}/fee-accounts")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var viewer = await _h.UserAsync(A, "marketplaces.view");
        var view = await ChannelOrderHarness.JsonAsync(await viewer.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}/fees"));
        view.GetProperty("canSeeReceivable").GetBoolean().Should().BeFalse();
        view.GetProperty("receivable").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        view.GetProperty("net").GetDecimal().Should().Be(240m, "as tarifas e o líquido aparecem; o título, não");
        view.GetProperty("canRefresh").GetBoolean().Should().BeFalse("sem marketplaces.edit");
    }

    [Fact]
    public async Task Sem_o_modulo_finance_nenhum_titulo_nasce_e_as_tarifas_ficam_guardadas()
    {
        var (account, _, script, id) = await PaidOrderAsync(B);
        script.Fees[id] = Fees();
        await using (var scope = _h.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(B.Id, [new ModuleReleaseChange("finance", false)], null, null)).IsSuccess.Should().BeTrue();
        }

        _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        try
        {
            await _h.FetchAsync(B, account, id);
            var mirror = (await _h.MirrorAsync(B, account, id))!;
            mirror.ReceivableId.Should().BeNull();
            (await _h.WithDbAsync(B, db => db.Receivables.CountAsync(r => r.Origin == DocumentOrigin.MarketplaceOrder))).Should().Be(0);
            if (mirror.ImportState == ChannelOrderImportState.Imported)
            {
                (await FeesAsync(B, mirror.Id)).Should().HaveCount(4, "as tarifas ficam no pedido do canal");
            }

        }
        finally
        {
            await using var scope = _h.Factory.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(B.Id, [new ModuleReleaseChange("finance", true)], null, null);
            _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }
    }
}
