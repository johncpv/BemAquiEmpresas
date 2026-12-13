using System.Net;
using System.Net.Http.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Notices;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00j1, integração (Testcontainers, conector de teste e respostas montadas): o pedido relido no canal vira espelho e, quando dá, pedido de venda pelo
/// contrato neutro do Vendas, com a reserva, o comprador provisório sem dado pessoal, as pendências e o evento; a chave "Importar pedidos", a varredura, a
/// junção dos avisos, o recurso negado, duas contas e dois canais, a retomada depois de falha em cada passo, o IDOR e o canário de dado pessoal.
/// </summary>
public class ChannelOrderImportTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Key(string channel, string seller, string id) => channel + ":" + seller + ":" + id;

    // ---- CA 10, 11 e 15: pago e vinculado vira pedido de venda pago, com a reserva, o comprador provisório e o evento; reimportar não faz nada (CA 7).

    [Fact]
    public async Task Pedido_pago_e_vinculado_vira_pedido_de_venda_pago_com_caixa_de_6_comprador_provisorio_e_evento()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 50);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product, unitsPerSale: 6);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 599.99m)], shipping: 25m);

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        mirror.Lines.Single().UnitsPerSale.Should().Be(6, "a cópia da quantidade por unidade do momento fica no espelho");
        var order = (await _h.SalesOrderAsync(A, Key(ChannelOrderHarness.Channel, seller, id)))!;
        order.Status.Should().Be(SalesOrderStatus.Paid);
        (order.Origin, order.ExternalSource, order.ExternalAccountRef, order.ExternalNumber, order.SaleChannel)
            .Should().Be((SalesOrderOrigin.Marketplace, ChannelOrderHarness.Channel, (Guid?)account, id, (SaleChannel?)SaleChannel.Marketplace));
        (mirror.SalesOrderId, mirror.SaleId).Should().Be((order.Id, order.SaleId));
        var line = await _h.WithDbAsync(A, db => db.SalesOrderLines.AsNoTracking().SingleAsync(l => l.OrderId == order.Id));
        line.Quantity.Should().Be(12m, "2 caixas de 6");
        (line.Quantity * line.UnitPrice - line.Discount).Should().Be(1199.98m, "a linha fecha com o total do canal: a sobra do centavo vai ao desconto");
        order.Total.Should().Be(1199.98m + 25m);

        // CA 18: o comprador provisório não tem dado pessoal.
        var buyer = await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().Include(p => p.Roles).SingleAsync(p => p.Id == order.CustomerId));
        (buyer.LegalName, buyer.Origin, buyer.OriginChannel, buyer.OriginExternalId).Should().Be((ChannelBuyerLabels.LegalName, "marketplace", ChannelOrderHarness.Channel, "B" + id));
        (buyer.Document, buyer.Email, buyer.Phone, buyer.Notes).Should().Be(((string?)null, (string?)null, (string?)null, (string?)null));
        buyer.Roles.Select(r => r.Role).Should().Equal(PartyRoleKind.Customer);

        // CA 15: um evento só com ids e códigos.
        var events = await OutboxAsync(nameof(ChannelOrderImported));
        events.Should().ContainSingle(p => p.Contains(mirror.Id.ToString()));
        events.Single(p => p.Contains(mirror.Id.ToString())).Should().NotContain("COMPRADOR");

        // CA 7: reimportar com o mesmo hash não cria linha, evento nem pedido.
        var audits = await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == mirror.Id.ToString()));
        await _h.FetchAsync(A, account, id);
        (await OutboxAsync(nameof(ChannelOrderImported))).Count(p => p.Contains(mirror.Id.ToString())).Should().Be(1);
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.EntityId == mirror.Id.ToString()))).Should().Be(audits);
        (await _h.WithDbAsync(A, db => db.SalesOrders.CountAsync(o => o.ExternalId == order.ExternalId))).Should().Be(1);
    }

    // ---- CA 12: não pago nasce aberto com a reserva; a reconsulta que o vê pago só aplica a transição.

    [Fact]
    public async Task Pedido_nao_pago_nasce_aberto_com_reserva_e_a_reconsulta_que_o_ve_pago_marca_pago()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (location, _, _) = await _h.ReadyAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 3m, 120m)], ChannelOrderStatus.PendingPayment);

        await _h.FetchAsync(A, account, id);
        var key = Key(ChannelOrderHarness.Channel, seller, id);
        var open = (await _h.SalesOrderAsync(A, key))!;
        open.Status.Should().Be(SalesOrderStatus.Open);
        (await _h.ReservedAsync(A, item, location)).Should().Be(3m, "a reserva vai na mesma transação do pedido");

        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 3m, 120m)], ChannelOrderStatus.Paid, orderedAt: script.Orders[id].OrderedAt);
        await _h.FetchAsync(A, account, id);
        var paid = (await _h.SalesOrderAsync(A, key))!;
        (paid.Id, paid.Status).Should().Be((open.Id, SalesOrderStatus.Paid));
        (await _h.MirrorAsync(A, account, id))!.SalesOrderPaid.Should().BeTrue();
        (await _h.WithDbAsync(A, db => db.SalesOrderLines.CountAsync(l => l.OrderId == open.Id))).Should().Be(1, "o pedido de venda nunca é editado");
    }

    // ---- CA 13: sem saldo e abaixo do mínimo entram mesmo assim, com as pendências.

    [Fact]
    public async Task Sem_saldo_e_abaixo_do_minimo_o_pedido_entra_com_as_pendencias()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 1);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 3m, 45m)]);

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported, "D-07 e D-08: entra mesmo assim");
        // O comprador sem documento do roteiro abre "Comprador sem documento" (MKT-00j2), fora do que este teste olha.
        var open = mirror.Pendings.Where(p => p.ResolvedAt == null && p.Kind != ChannelOrderPendingKinds.BuyerDataMissing).ToList();
        open.Select(p => p.Kind).Should().BeEquivalentTo([ChannelOrderPendingKinds.SoldWithoutStock, ChannelOrderPendingKinds.SoldBelowMinimum]);
        open.Single(p => p.Kind == ChannelOrderPendingKinds.SoldWithoutStock).Detail.Should().Contain("faltam 2");
        open.Single(p => p.Kind == ChannelOrderPendingKinds.SoldBelowMinimum).Amount.Should().Be(15m, "3 × (50 − 45)");
        (await _h.SalesOrderAsync(A, Key(ChannelOrderHarness.Channel, seller, id))).Should().NotBeNull();
    }

    // ---- CA 14 e A-6: o que não vai ao Vendas fica no espelho, com o motivo, e aparece na lista.

    [Fact]
    public async Task Sem_vinculo_carrinho_centro_do_canal_e_cancelado_ficam_so_no_espelho_e_aparecem_na_lista()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var linked = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, linked, product);
        var cases = new Dictionary<string, (ChannelOrderData Data, string Kind)>();
        void Add(string kind, Func<string, ChannelOrderData> build)
        {
            var id = ChannelOrderHarness.Number();
            cases[id] = (build(id), kind);
            script.Orders[id] = cases[id].Data;
        }

        Add(ChannelOrderPendingKinds.AwaitingLink, id => _h.Order(id, seller, [ChannelOrderHarness.Line("L" + ChannelOrderHarness.Number(), 1m, 100m)]));
        // MKT-00k1 CA 2: o cancelado antes da importação fica "Cancelado" (só no espelho, sem pendência).
        var cancelled = ChannelOrderHarness.Number();
        script.Orders[cancelled] = _h.Order(cancelled, seller, [ChannelOrderHarness.Line(linked, 1m, 100m)], ChannelOrderStatus.Cancelled);
        await _h.FetchAsync(A, account, cancelled);
        foreach (var id in cases.Keys)
        {
            await _h.FetchAsync(A, account, id);
        }

        var (_, owner) = await _h.OwnerAsync(A);
        var list = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders?accountId={account}&pageSize=50"));
        var items = list.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("externalId").GetString()!);
        foreach (var (id, (_, kind)) in cases)
        {
            items.Should().ContainKey(id, "nenhum pedido relido fica sem linha visível");
            items[id].GetProperty("importState").GetString().Should().Be("MirrorOnly");
            items[id].GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).Should().Contain(ChannelOrderPendingKinds.Describe(kind));
            items[id].GetProperty("salesOrderId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        }

        items[cancelled].GetProperty("importState").GetString().Should().Be("Cancelled");
        items[cancelled].GetProperty("salesOrderId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        (await _h.WithDbAsync(A, db => db.SalesOrders.CountAsync(o => o.ExternalAccountRef == account))).Should().Be(0);
    }

    // ---- CA 2 e 3: a chave nasce desligada; desligada não relê; ligada, só o pedido criado depois vira venda.

    [Fact]
    public async Task Chave_desligada_nao_rele_e_ao_ligar_so_o_pedido_criado_depois_vira_pedido_de_venda()
    {
        var (account, seller, script) = await _h.AccountAsync(A, importOrders: false);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var before = ChannelOrderHarness.Number();
        script.Orders[before] = _h.Order(before, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], orderedAt: _h.Clock.GetUtcNow().AddDays(-2));

        await _h.FetchAsync(A, account, before);
        script.GetCalls.Should().Be(0, "com a chave desligada nada é relido");
        (await _h.MirrorAsync(A, account, before)).Should().BeNull();

        var (_, owner) = await _h.OwnerAsync(A);
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}"));
        detail.GetProperty("importOrdersEnabled").GetBoolean().Should().BeFalse("nasce desligada");
        var on = await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/import-orders",
            new { enabled = true, version = detail.GetProperty("version").GetUInt32() }));
        on.GetProperty("importOrdersEnabled").GetBoolean().Should().BeTrue();
        var audits = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == nameof(ChannelAccount) && a.EntityId == account.ToString())
            .Select(a => a.Changes).ToListAsync());
        audits.Should().Contain(c => c.Contains("ImportOrders", StringComparison.OrdinalIgnoreCase) || c.Contains("import_orders", StringComparison.OrdinalIgnoreCase),
            "ligar é auditado");

        var after = ChannelOrderHarness.Number();
        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        script.Orders[after] = _h.Order(after, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], orderedAt: _h.Clock.GetUtcNow());
        script.ListIds.AddRange([before, after]);
        (await _h.RequestsAsync(A, account)).Should().Contain(r => r.Kind == OrderSyncKinds.Sweep, "ligar pede a varredura de pedidos");
        await _h.RunAsync(A, account);

        (await _h.MirrorAsync(A, account, before))!.ImportState.Should().Be(ChannelOrderImportState.BeforeImport, "o anterior fica só no espelho");
        (await _h.SalesOrderAsync(A, Key(ChannelOrderHarness.Channel, seller, before))).Should().BeNull("o estoque não é baixado duas vezes");
        (await _h.MirrorAsync(A, account, after))!.ImportState.Should().Be(ChannelOrderImportState.Imported);
        (await _h.WithDbAsync(A, db => db.SyncCursors.AnyAsync(c => c.AccountId == account && c.Kind == OrderSyncKinds.CursorMark))).Should().BeTrue("o cursor fica fora da conta");
    }

    // ---- CA 4: conta pausada não relê; ao voltar a "Conectada", a varredura recupera o intervalo.

    [Fact]
    public async Task Conta_pausada_nao_rele_e_ao_retomar_a_varredura_recupera_o_pedido()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        await _h.WithDbAsync(A, async db =>
        {
            (await db.ChannelAccounts.SingleAsync(a => a.Id == account)).Pause(Guid.NewGuid(), _h.Clock.GetUtcNow());
            return await db.SaveChangesAsync();
        });
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);
        script.ListIds.Add(id);
        await _h.FetchAsync(A, account, id);
        script.GetCalls.Should().Be(0, "conta pausada não chama o canal");

        await _h.WithDbAsync(A, async db =>
        {
            (await db.ChannelAccounts.SingleAsync(a => a.Id == account)).Resume();
            return await db.SaveChangesAsync();
        });
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<OrdersSweepOnStatusConsumer>(scope.ServiceProvider)
                .HandleAsync(new ChannelAccountStatusChanged(account, ChannelOrderHarness.Channel, nameof(ChannelAccountStatus.Connected)), CancellationToken.None);
        }

        await _h.RunAsync(A, account);
        (await _h.MirrorAsync(A, account, id))!.ImportState.Should().Be(ChannelOrderImportState.Imported);
    }

    // ---- CA 5 e 16 (S-2): dez avisos do mesmo pedido viram uma reconsulta; o teto vira a varredura de pedidos, nunca descarte.

    [Fact]
    public async Task Dez_avisos_do_mesmo_pedido_viram_uma_reconsulta()
    {
        var (account, _, _) = await _h.AccountAsync(A);
        var id = ChannelOrderHarness.Number();
        await using (var scope = await _h.ScopeAsync(A))
        {
            var sink = scope.ServiceProvider.GetRequiredService<IChannelNoticeSink>();
            for (var i = 0; i < 10; i++)
            {
                (await sink.DeliverAsync(new ChannelNoticeDelivery(account, ChannelOrderHarness.Channel, ChannelNoticeTopics.Order, id), CancellationToken.None))
                    .Should().Be(BemAqui.BuildingBlocks.Webhooks.WebhookHandling.Processed());
            }
        }

        (await _h.RequestsAsync(A, account)).Where(r => r.Kind == OrderSyncKinds.Fetch).Should().ContainSingle()
            .Which.Should().Match<SyncRequest>(r => r.Key == id && r.Status == SyncRequestStatus.Pending && r.Origin == SyncRequestOrigin.Webhook);
    }

    // ---- CA 6 e 17: recurso negado e pedido de outro vendedor não gravam nada e não tentam de novo.

    [Fact]
    public async Task Pedido_negado_ou_de_outro_vendedor_nao_grava_nada_e_termina_sem_nova_tentativa()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var missing = ChannelOrderHarness.Number();
        await _h.FetchAsync(A, account, missing, SyncRequestOrigin.Webhook);

        var foreign = ChannelOrderHarness.Number();
        script.Orders[foreign] = _h.Order(foreign, ChannelOrderHarness.Seller(), [ChannelOrderHarness.Line("L1", 1m, 100m)]);
        await _h.FetchAsync(A, account, foreign, SyncRequestOrigin.Webhook);

        foreach (var id in new[] { missing, foreign })
        {
            (await _h.MirrorAsync(A, account, id)).Should().BeNull();
            (await _h.RequestsAsync(A, account)).Single(r => r.Key == id).Status.Should().Be(SyncRequestStatus.Done, "concluído sem nova tentativa (lembrado como negado)");
        }

        (await _h.WithDbAsync(A, db => db.Parties.CountAsync(p => p.OriginExternalId == "B" + foreign))).Should().Be(0);
        _ = seller;
    }

    // ---- CA 8: a chave externa leva o canal e a conta; chave longa é erro do conector, nunca cortada.

    [Fact]
    public async Task Mesmo_id_em_duas_contas_e_dois_canais_gera_dois_pedidos_e_chave_longa_fica_no_espelho_com_alerta()
    {
        var id = ChannelOrderHarness.Number();
        var (product, _) = await _h.ProductAsync(A, 10);
        var keys = new List<string>();
        foreach (var channel in new[] { ChannelOrderHarness.Channel, ChannelOrderHarness.Channel, ChannelOrderHarness.OtherChannel })
        {
            var (account, seller, script) = await _h.AccountAsync(A, channel);
            var listing = "L" + ChannelOrderHarness.Number();
            await _h.LinkAsync(A, account, listing, product);
            script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);
            await _h.FetchAsync(A, account, id);
            (await _h.MirrorAsync(A, account, id))!.ImportState.Should().Be(ChannelOrderImportState.Imported);
            keys.Add(Key(channel, seller, id));
        }

        (await _h.WithDbAsync(A, db => db.SalesOrders.CountAsync(o => keys.Contains(o.ExternalId!)))).Should().Be(3);

        var longSeller = "S" + new string('9', 39);
        var (longAccount, _, longScript) = await _h.AccountAsync(A, seller: longSeller);
        var longId = new string('7', 40);
        var longListing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, longAccount, longListing, product);
        longScript.Orders[longId] = _h.Order(longId, longSeller, [ChannelOrderHarness.Line(longListing, 1m, 100m)]);
        await _h.FetchAsync(A, longAccount, longId);
        var mirror = (await _h.MirrorAsync(A, longAccount, longId))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.MirrorOnly);
        mirror.Pendings.Select(p => p.Kind).Should().Contain(ChannelOrderPendingKinds.ExternalKeyTooLong);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AnyAsync(e => e.AccountId == longAccount && e.Kind == HealthKinds.OrderRejected && e.Severity == HealthSeverity.Critical)))
            .Should().BeTrue();
        (await _h.WithDbAsync(A, db => db.SalesOrders.CountAsync(o => o.ExternalAccountRef == longAccount))).Should().Be(0, "a chave nunca é cortada");
    }

    // ---- CA 7: duas execuções ao mesmo tempo deixam um espelho e um pedido de venda.

    [Fact]
    public async Task Duas_importacoes_ao_mesmo_tempo_deixam_um_espelho_e_um_pedido_de_venda()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);
        var (snapshot, _) = ChannelOrderInput.Sanitize(new ChannelOrderRaw(id, ChannelOrderStatus.Paid, ChannelOrderFulfillment.Seller, "BRL", "B" + id, null,
            [new ChannelOrderRawLine(listing, null, "Mesa", 1m, 100m, 100m)], 0m, 100m, _h.Clock.GetUtcNow(), _h.Clock.GetUtcNow(), null, null, null, null, null), id);
        var accountRef = await _h.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().Where(a => a.Id == account)
            .Select(a => new ChannelOrderAccount(a.Id, a.Channel, a.SellerId, a.ImportOrdersEnabled, a.ImportOrdersEnabledAt, a.StoreId, a.StockLocationId)).SingleAsync());

        async Task RunOnceAsync()
        {
            await using var scope = await _h.ScopeAsync(A);
            try
            {
                await scope.ServiceProvider.GetRequiredService<ChannelOrderImporter>().ImportAsync(accountRef, snapshot!, CancellationToken.None);
            }
            catch (DbUpdateException)
            {
                // A outra execução venceu o único (conta, id): esta desfaz o passo, e a fila tentaria de novo.
            }
        }

        await Task.WhenAll(RunOnceAsync(), RunOnceAsync());
        await RunOnceAsync();

        (await _h.WithDbAsync(A, db => db.ChannelOrders.CountAsync(o => o.AccountId == account && o.ExternalId == id))).Should().Be(1);
        (await _h.WithDbAsync(A, db => db.SalesOrders.CountAsync(o => o.ExternalId == Key(ChannelOrderHarness.Channel, seller, id)))).Should().Be(1);
        (await _h.MirrorAsync(A, account, id))!.ImportState.Should().Be(ChannelOrderImportState.Imported);
    }

    // ---- CA 16: falha em cada passo desfaz o passo e a execução seguinte retoma; esgotadas as tentativas, alerta crítico e "Tentar de novo".

    [Theory]
    [InlineData(ChannelOrderImportSteps.Mirror)]
    [InlineData(ChannelOrderImportSteps.Buyer)]
    [InlineData(ChannelOrderImportSteps.SalesOrder)]
    [InlineData(ChannelOrderImportSteps.Finish)]
    public async Task Falha_em_um_passo_volta_a_fila_e_a_execucao_seguinte_retoma_do_ponto_certo(string step)
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);

        _h.Checkpoint.Failures[step] = 1;
        try
        {
            await _h.FetchAsync(A, account, id);
            var request = (await _h.RequestsAsync(A, account)).Single(r => r.Kind == OrderSyncKinds.Fetch && r.Key == id);
            (request.Status, request.Attempts).Should().Be((SyncRequestStatus.Pending, 1), "volta à fila com espera crescente");
            (await _h.MirrorAsync(A, account, id))?.ImportState.Should().NotBe(ChannelOrderImportState.Imported);

            _h.Clock.Advance(TimeSpan.FromHours(2));
            await _h.RunAsync(A, account);
        }
        finally
        {
            _h.Checkpoint.Failures.Clear();
        }

        (await _h.MirrorAsync(A, account, id))!.ImportState.Should().Be(ChannelOrderImportState.Imported);
        (await _h.WithDbAsync(A, db => db.SalesOrders.CountAsync(o => o.ExternalId == Key(ChannelOrderHarness.Channel, seller, id)))).Should().Be(1);
        (await _h.WithDbAsync(A, db => db.Parties.CountAsync(p => p.OriginChannel == ChannelOrderHarness.Channel && p.OriginExternalId == "B" + id))).Should().Be(1);
    }

    [Fact]
    public async Task Esgotadas_as_tentativas_o_pedido_fica_com_alerta_critico_e_tentar_de_novo_importa()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);

        _h.Checkpoint.Failures[ChannelOrderImportSteps.SalesOrder] = -1;
        try
        {
            await _h.FetchAsync(A, account, id);
            for (var i = 0; i < 3; i++)
            {
                _h.Clock.Advance(TimeSpan.FromHours(2));
                await _h.RunAsync(A, account);
            }
        }
        finally
        {
            _h.Checkpoint.Failures.Clear();
        }

        (await _h.RequestsAsync(A, account)).Single(r => r.Kind == OrderSyncKinds.Fetch && r.Key == id).Status.Should().Be(SyncRequestStatus.DeadLettered);
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Failed);
        var alert = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().SingleAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderImportFailed));
        (alert.Severity, alert.Message).Should().Be((HealthSeverity.Critical, "Não foi possível importar o pedido " + id));

        var (_, owner) = await _h.OwnerAsync(A);
        var retried = await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/retry", null));
        retried.GetProperty("importState").GetString().Should().Be("Pending");
        await _h.RunAsync(A, account);
        (await _h.MirrorAsync(A, account, id))!.ImportState.Should().Be(ChannelOrderImportState.Imported);
    }

    // ---- CA 17: id de outra empresa ou de outra conta responde 404 igual ao inexistente.

    [Fact]
    public async Task Rotas_com_id_de_outra_empresa_respondem_404_igual_ao_inexistente()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line("L" + ChannelOrderHarness.Number(), 1m, 100m)]);
        await _h.FetchAsync(A, account, id);
        var mirror = (await _h.MirrorAsync(A, account, id))!;

        await _h.ReadyAsync(tenancy.TenantB);
        var (_, other) = await _h.OwnerAsync(tenancy.TenantB);
        var responses = new[]
        {
            await other.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}"),
            await other.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/retry", null),
            await other.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/orders/fetch", new { number = id }),
            await other.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/import-orders", new { enabled = false, version = 0u }),
            await other.GetAsync($"/api/v1/marketplaces/orders/{Guid.NewGuid()}"),
        };
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.NotFound);
        var list = await ChannelOrderHarness.JsonAsync(await other.GetAsync($"/api/v1/marketplaces/orders?accountId={account}"));
        list.GetProperty("total").GetInt32().Should().Be(0, "a outra empresa não vê o pedido");
    }

    // ---- CA 18: o dado pessoal do comprador não vai a payload, saúde, evento nem cadastro; a API devolve o apelido mascarado.

    [Fact]
    public async Task Dado_pessoal_do_comprador_nao_aparece_em_fila_saude_evento_nem_cadastro()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        const string Name = "Canario Nome Completo";
        const string Document = "52998224725";
        const string Address = "Rua do Canario 123";
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], buyer: new ChannelBuyerData("B" + id, "CANARIOAPELIDO", Name, Document,
            new ChannelBuyerAddressData("01001000", Address, "123", null, "Centro", "São Paulo", "SP", "3550308"), "11977776666", "canario@exemplo.invalid"));

        await _h.FetchAsync(A, account, id);

        var texts = new List<string>();
        texts.AddRange(await _h.WithDbAsync(A, db => db.SyncRequests.AsNoTracking().Where(r => r.AccountId == account).Select(r => r.Payload + " " + r.LastError).ToListAsync()));
        texts.AddRange(await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Where(e => e.AccountId == account).Select(e => e.Message).ToListAsync()));
        texts.AddRange(await OutboxAsync(string.Empty));
        texts.AddRange(await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == nameof(ChannelOrder)).Select(a => a.Changes).ToListAsync()));
        texts.AddRange(await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == "Party" || a.Entity == "PartyAddress").Select(a => a.Changes).ToListAsync()));
        texts.Should().NotContain(t => t != null && (t.Contains(Name) || t.Contains(Document) || t.Contains(Address) || t.Contains("CANARIOAPELIDO") || t.Contains("11977776666")));

        // MKT-00j2 (S-8): o cadastro do comprador recebe nome, documento e endereço de cobrança; telefone e e-mail do canal nunca.
        var party = await _h.WithDbAsync(A, db => db.Parties.AsNoTracking().SingleAsync(p => p.OriginExternalId == "B" + id));
        party.LegalName.Should().Be(Name);
        party.Document.Should().Be(Document);
        (party.Email + party.Phone + party.Notes).Should().BeEmpty();

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.BuyerNickname.Should().Be("CANARIOAPELIDO", "o apelido é o único dado do comprador guardado, só no espelho");
        var (_, owner) = await _h.OwnerAsync(A);
        var detail = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}"));
        detail.GetProperty("buyer").GetString().Should().Be("CA***");
        detail.ToString().Should().NotContain("CANARIOAPELIDO");
    }

    // ---- CA 19: o que o canal devolve é não confiável; nada é gravado pela metade e nada além do pedido e da reserva acontece.

    [Fact]
    public async Task Resposta_malformada_fica_no_espelho_minimo_recusada_e_a_importacao_nao_cria_titulo()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var bad = new Dictionary<string, ChannelOrderData>();
        string Next() => ChannelOrderHarness.Number();
        var usd = Next();
        bad[usd] = _h.Order(usd, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], currency: "USD");
        var negative = Next();
        bad[negative] = _h.Order(negative, seller, [ChannelOrderHarness.Line(listing, -1m, 100m)]);
        var many = Next();
        bad[many] = _h.Order(many, seller, [.. Enumerable.Range(0, 201).Select(_ => ChannelOrderHarness.Line(listing, 1m, 1m))]);
        var mismatch = Next();
        bad[mismatch] = _h.Order(mismatch, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]) with { Total = 150m };
        foreach (var (id, data) in bad)
        {
            script.Orders[id] = data;
            await _h.FetchAsync(A, account, id);
            // Revisão M5: nenhum pedido some; fica o espelho mínimo (sem linhas e sem comprador) com "Recusado: {motivo}", sem pedido de venda.
            var rejected = (await _h.MirrorAsync(A, account, id))!;
            (rejected.ImportState, rejected.Lines.Count, rejected.BuyerNickname, rejected.BuyerExternalId, rejected.SalesOrderId).Should()
                .Be((ChannelOrderImportState.MirrorOnly, 0, (string?)null, (string?)null, (Guid?)null), id);
            rejected.Pendings.Should().ContainSingle(p => p.Kind == ChannelOrderPendingKinds.InputRejected && p.ResolvedAt == null && p.Detail!.Length > 0, id);
            (await _h.WithDbAsync(A, db => db.HealthEvents.AnyAsync(e => e.AccountId == account && e.Kind == HealthKinds.OrderRejected && e.Reference == id))).Should().BeTrue(id);
        }

        var receivables = await _h.WithDbAsync(A, db => db.Receivables.CountAsync(r => r.Origin != BemAqui.SharedKernel.DocumentOrigin.MarketplaceOrder));
        var html = Next();
        script.Orders[html] = _h.Order(html, seller, [ChannelOrderHarness.Line(listing, 1m, 100m, "<b>Mesa</b><script>x</script>")]);
        await _h.FetchAsync(A, account, html);
        var mirror = (await _h.MirrorAsync(A, account, html))!;
        mirror.Lines.Single().Title.Should().NotContain("<");
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported);
        (await _h.WithDbAsync(A, db => db.Receivables.CountAsync(r => r.Origin != BemAqui.SharedKernel.DocumentOrigin.MarketplaceOrder))).Should().Be(receivables, "a importação não cria título de venda (o título contra o canal é da MKT-00l)");
    }

    private Task<List<string>> OutboxAsync(string type) =>
        _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains(type)).Select(m => m.Payload).ToListAsync());
}
