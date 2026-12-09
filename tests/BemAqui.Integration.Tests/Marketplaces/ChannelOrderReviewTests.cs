using BemAqui.BuildingBlocks.Privacy;
using BemAqui.SharedKernel;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00j1, correções da revisão de segurança (integração com o conector de teste e respostas montadas): comprador provisório inativo ou "sem-id" (A1),
/// recusa de validação do Vendas como estado final, adoção do pedido de venda órfão (M1), cancelado no canal depois de importado (M2), religar a chave (M3),
/// tetos e total zero (M4), cupom e espelho mínimo do recusado (M5), varredura periódica (M6) e dado pessoal do comprador (M7).
/// </summary>
public class ChannelOrderReviewTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Key(string seller, string id) => ChannelOrderHarness.Channel + ":" + seller + ":" + id;

    private async Task<(Guid Account, string Seller, OrderScript Script, string Listing, Guid Product)> LinkedAsync(decimal stock = 10m, int unitsPerSale = 1)
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, stock);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product, unitsPerSale);
        return (account, seller, script, listing, product);
    }

    private async Task AfterBackoffAsync(Guid account)
    {
        _h.Clock.Advance(TimeSpan.FromHours(2));
        await _h.RunAsync(A, account);
    }

    // ---- A1: comprador provisório inativo (e o "sem-id") não trava o pedido: nasce outro provisório.

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Comprador_provisorio_inativo_nao_trava_o_pedido_e_nasce_outro(bool withBuyerId)
    {
        var (account, seller, script, listing, _) = await LinkedAsync();
        var buyer = withBuyerId ? new ChannelBuyerData("BX" + ChannelOrderHarness.Number(), "APELIDO") : new ChannelBuyerData(null, "APELIDO");
        var first = ChannelOrderHarness.Number();
        script.Orders[first] = _h.Order(first, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: buyer);
        await _h.FetchAsync(A, account, first);
        var firstOrder = (await _h.SalesOrderAsync(A, Key(seller, first)))!;
        var oldParty = firstOrder.CustomerId;

        await _h.WithDbAsync(A, async db =>
        {
            var party = await db.Parties.IgnoreQueryFilters().SingleAsync(p => p.Id == oldParty);
            party.IsActive = false;
            return await db.SaveChangesAsync();
        });

        var second = ChannelOrderHarness.Number();
        script.Orders[second] = _h.Order(second, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: buyer);
        await _h.FetchAsync(A, account, second);

        (await _h.MirrorAsync(A, account, second))!.ImportState.Should().Be(ChannelOrderImportState.Imported, "o cadastro inativo não bloqueia o pedido do canal");
        var secondOrder = (await _h.SalesOrderAsync(A, Key(seller, second)))!;
        secondOrder.CustomerId.Should().NotBe(oldParty);
        var parties = await _h.WithDbAsync(A, db => db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == oldParty || p.Id == secondOrder.CustomerId).ToListAsync());
        var old = parties.Single(p => p.Id == oldParty);
        var fresh = parties.Single(p => p.Id == secondOrder.CustomerId);
        (old.IsActive, old.OriginChannel, old.OriginExternalId).Should().Be((false, (string?)null, (string?)null), "o antigo fica como está e solta o vínculo");
        (fresh.IsActive, fresh.OriginChannel, fresh.OriginExternalId).Should()
            .Be((true, ChannelOrderHarness.Channel, withBuyerId ? buyer.ExternalId : ChannelOrderImporter.MissingBuyerId));
    }

    // ---- A1 e M4: recusa de validação do Vendas é estado final, com o motivo e o alerta; "Tentar de novo" reabre depois de resolver.

    [Fact]
    public async Task Recusa_de_validacao_do_Vendas_e_estado_final_com_motivo_e_alerta()
    {
        var (account, seller, script, listing, product) = await LinkedAsync();
        await _h.WithDbAsync(A, async db =>
        {
            (await db.Products.SingleAsync(p => p.Id == product)).IsActive = false;
            return await db.SaveChangesAsync();
        });
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.MirrorOnly);
        mirror.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.SalesRejected && p.ResolvedAt == null && p.Detail!.Contains("inativo"));
        (await _h.RequestsAsync(A, account)).Single(r => r.Kind == OrderSyncKinds.Fetch && r.Key == id).Status.Should()
            .Be(SyncRequestStatus.Done, "validação não muda com nova tentativa");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().SingleAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderRejected && e.Reference == id)))
            .Severity.Should().Be(HealthSeverity.Critical);
        (await _h.SalesOrderAsync(A, Key(seller, id))).Should().BeNull();

        await _h.WithDbAsync(A, async db =>
        {
            (await db.Products.SingleAsync(p => p.Id == product)).IsActive = true;
            return await db.SaveChangesAsync();
        });
        var (_, owner) = await _h.OwnerAsync(A);
        await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/retry", null));
        await _h.RunAsync(A, account);
        (await _h.MirrorAsync(A, account, id))!.ImportState.Should().Be(ChannelOrderImportState.Imported);
    }

    // ---- M1: a falha entre o pedido de venda e o espelho importado; a releitura (cancelado) adota o pedido de venda e abre a pendência.

    [Fact]
    public async Task Pedido_de_venda_orfao_e_adotado_pela_chave_e_o_cancelamento_abre_a_pendencia()
    {
        var (account, seller, script, listing, _) = await LinkedAsync();
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 100m)], ChannelOrderStatus.PendingPayment);

        _h.Checkpoint.Failures[ChannelOrderImportSteps.Finish] = 1;
        try
        {
            await _h.FetchAsync(A, account, id);
        }
        finally
        {
            _h.Checkpoint.Failures.Clear();
        }

        var orphan = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        (await _h.MirrorAsync(A, account, id))!.SalesOrderId.Should().BeNull("a falha veio depois do pedido de venda e antes do espelho importado");

        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 100m)], ChannelOrderStatus.Cancelled, orderedAt: script.Orders[id].OrderedAt);
        await AfterBackoffAsync(account);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        (mirror.ImportState, mirror.SalesOrderId).Should().Be((ChannelOrderImportState.Imported, (Guid?)orphan.Id), "o pedido de venda que já existia é adotado");
        mirror.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.CancelledInChannel && p.ResolvedAt == null);
        (await _h.WithDbAsync(A, db => db.SalesOrders.CountAsync(o => o.ExternalId == orphan.ExternalId))).Should().Be(1);
    }

    // ---- M2: aberto (não pago) cancelado no canal depois de importado: pendência e alerta, sem cancelar sozinho (a reserva segue até a pessoa cancelar).

    [Fact]
    public async Task Importado_aberto_cancelado_no_canal_abre_pendencia_e_alerta_sem_cancelar_sozinho()
    {
        var (account, seller, script, listing, product) = await LinkedAsync();
        var item = await _h.WithDbAsync(A, db => db.Products.Where(p => p.Id == product).Select(p => p.ItemId).SingleAsync());
        var location = (await _h.ReadyAsync(A)).Location;
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 3m, 100m)], ChannelOrderStatus.PendingPayment);
        await _h.FetchAsync(A, account, id);
        var reserved = await _h.ReservedAsync(A, item, location);

        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 3m, 100m)], ChannelOrderStatus.Cancelled, orderedAt: script.Orders[id].OrderedAt);
        await _h.FetchAsync(A, account, id);
        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        mirror.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.CancelledInChannel && p.ResolvedAt == null && p.Detail!.Contains("liberar a reserva"));
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().CountAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderCancelledInChannel && e.Reference == id)))
            .Should().Be(1);
        (await _h.SalesOrderAsync(A, Key(seller, id)))!.Status.Should().Be(SalesOrderStatus.Open, "efeito de estoque exige confirmação: o sistema não cancela sozinho");
        (await _h.ReservedAsync(A, item, location)).Should().Be(reserved);

        var (_, owner) = await _h.OwnerAsync(A);
        var list = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders?accountId={account}"));
        var row = list.GetProperty("items").EnumerateArray().Single(o => o.GetProperty("externalId").GetString() == id);
        row.GetProperty("pendingKinds").EnumerateArray().Select(k => k.GetString()).Should().Contain(ChannelOrderPendingKinds.CancelledInChannel);
    }

    // ---- M3: religar a chave não esconde os pedidos que já estavam no espelho.

    [Fact]
    public async Task Religar_a_chave_nao_esconde_os_pedidos_do_primeiro_periodo()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);
        await _h.FetchAsync(A, account, id);
        (await _h.MirrorAsync(A, account, id))!.ImportState.Should().Be(ChannelOrderImportState.MirrorOnly, "sem vínculo");

        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            row.SetImportOrders(false, Guid.NewGuid(), _h.Clock.GetUtcNow()).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            _h.Clock.Advance(TimeSpan.FromHours(1));
            row.SetImportOrders(true, Guid.NewGuid(), _h.Clock.GetUtcNow()).IsSuccess.Should().BeTrue();
            return await db.SaveChangesAsync();
        });
        await _h.LinkAsync(A, account, listing, product);
        script.Orders[id] = script.Orders[id] with { ShipmentStatus = "ready" };
        await _h.FetchAsync(A, account, id);

        (await _h.MirrorAsync(A, account, id))!.ImportState.Should().Be(ChannelOrderImportState.Imported, "o espelho que já existia não volta para Anterior à importação");
    }

    // ---- M4: tetos alinhados ao Vendas; total zero e frete acima do teto ficam no espelho mínimo; quantidade resolvida acima do teto é recusa final do Vendas.

    [Fact]
    public async Task Tetos_alinhados_ao_Vendas_e_total_zero_ficam_no_espelho_com_o_motivo()
    {
        var (account, seller, script, listing, _) = await LinkedAsync(stock: 0m, unitsPerSale: 10);
        var zero = ChannelOrderHarness.Number();
        script.Orders[zero] = _h.Order(zero, seller, [ChannelOrderHarness.Line(listing, 1m, 0m)]);
        var freight = ChannelOrderHarness.Number();
        script.Orders[freight] = _h.Order(freight, seller, [ChannelOrderHarness.Line(listing, 1m, 10m)], shipping: 10_000_000m);
        var huge = ChannelOrderHarness.Number();
        script.Orders[huge] = _h.Order(huge, seller, [ChannelOrderHarness.Line(listing, 100_000m, 1m)]);
        foreach (var id in new[] { zero, freight, huge })
        {
            await _h.FetchAsync(A, account, id);
        }

        foreach (var id in new[] { zero, freight })
        {
            var mirror = (await _h.MirrorAsync(A, account, id))!;
            (mirror.ImportState, mirror.Lines.Count).Should().Be((ChannelOrderImportState.MirrorOnly, 0), id);
            mirror.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.InputRejected, id);
        }

        (await _h.MirrorAsync(A, account, zero))!.Pendings.Single().Detail.Should().Contain("total zero");
        var big = (await _h.MirrorAsync(A, account, huge))!;
        big.ImportState.Should().Be(ChannelOrderImportState.MirrorOnly, "100.000 × 10 passa do teto de quantidade do Vendas");
        big.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.SalesRejected);
        (await _h.RequestsAsync(A, account)).Where(r => r.Kind == OrderSyncKinds.Fetch).Should().OnlyContain(r => r.Status == SyncRequestStatus.Done);
    }

    // ---- M5: o cupom do canal vira desconto do pedido.

    [Fact]
    public async Task Cupom_do_canal_vira_desconto_do_pedido_de_venda()
    {
        var (account, seller, script, listing, _) = await LinkedAsync();
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 100m)], shipping: 15m) with { Total = 185m };

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        (mirror.ImportState, mirror.OrderDiscount).Should().Be((ChannelOrderImportState.Imported, 30m));
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        order.Total.Should().Be(185m, "itens 200 + frete 15 − cupom 30");
    }

    // ---- M6: varredura periódica por tenant, só nas contas com a chave ligada.

    [Fact]
    public async Task Varredura_periodica_enfileira_so_nas_contas_com_a_chave_ligada()
    {
        var (on, _, _) = await _h.AccountAsync(A);
        var (off, _, _) = await _h.AccountAsync(A, importOrders: false);

        await ActivatorUtilities.CreateInstance<OrdersSweepJob>(_h.Factory.Services).ExecuteAsync(A.Id, new OrdersSweepArgs(), CancellationToken.None);

        (await _h.RequestsAsync(A, on)).Should().Contain(r => r.Kind == OrderSyncKinds.Sweep && r.Status == SyncRequestStatus.Pending);
        (await _h.RequestsAsync(A, off)).Should().NotContain(r => r.Kind == OrderSyncKinds.Sweep);
    }

    // ---- M7: sem id do comprador, nenhum apelido é gravado; a anonimização apaga o id e o apelido do comprador.

    [Fact]
    public async Task Sem_id_do_comprador_nao_grava_apelido_e_a_anonimizacao_apaga_id_e_apelido()
    {
        var (account, seller, script, listing, _) = await LinkedAsync();
        var anonymous = ChannelOrderHarness.Number();
        script.Orders[anonymous] = _h.Order(anonymous, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: new ChannelBuyerData(null, "APELIDOSEMID"));
        var known = ChannelOrderHarness.Number();
        var buyerId = "BK" + ChannelOrderHarness.Number();
        script.Orders[known] = _h.Order(known, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: new ChannelBuyerData(buyerId, "APELIDOCOM"));
        await _h.FetchAsync(A, account, anonymous);
        await _h.FetchAsync(A, account, known);

        var noId = (await _h.MirrorAsync(A, account, anonymous))!;
        (noId.BuyerExternalId, noId.BuyerNickname).Should().Be(((string?)null, (string?)null));
        var withId = (await _h.MirrorAsync(A, account, known))!;
        var partyId = withId.BuyerPartyId!.Value;

        await using (var scope = await _h.ScopeAsync(A))
        {
            var provider = scope.ServiceProvider.GetServices<IPersonalDataProvider>().OfType<MarketplacesPersonalDataProvider>().Single();
            var subject = new PersonalDataSubject(PersonalDataSubjectKind.Party, partyId, "Comprador", [], PartyId: partyId);
            await provider.AnonymizeAsync(new PersonalDataAnonymizationContext(
                subject, "LGPD-MKT", DateOnly.FromDateTime(DateTime.UtcNow), PersonalDataRetention.Defaults, new Dictionary<string, DateOnly>()));

            var missing = (await _h.MirrorAsync(A, account, anonymous))!.BuyerPartyId!.Value;
            var noIdSubject = new PersonalDataSubject(PersonalDataSubjectKind.Party, missing, "Sem id", [], PartyId: missing);
            (await provider.ExportAsync(new PersonalDataExportContext(noIdSubject, "LGPD-MKT2", new HashSet<string>()))).Should()
                .BeNull("o comprador \"sem-id\" é um cadastro só para todos os pedidos sem id; eles não são de uma pessoa");
        }

        var anonymized = (await _h.MirrorAsync(A, account, known))!;
        anonymized.BuyerExternalId.Should().BeNull();
        anonymized.BuyerNickname.Should().NotBe("APELIDOCOM");
        anonymized.BuyerAnonymizedAt.Should().NotBeNull();
    }
}
