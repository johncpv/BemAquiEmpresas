using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.Sales.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00j2 CA 7 a 18, integração (Testcontainers, conector de teste e respostas montadas; nenhum canal real): "Aguardando vínculo" com reserva em nome do espelho,
/// "Vincular agora" com a troca da reserva, o produto genérico ligado e desligado, o prazo, "Vendido sem saldo" com a entrada de saldo e o "Já fiz", "Vendido
/// abaixo do mínimo" e "Marcar como visto", o carrinho, os membros que mudam, o centro do canal sem baixa, os avisos agrupados e o IDOR.
/// </summary>
public class ChannelOrderPendingTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ChannelOrderHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Key(string seller, string id) => ChannelOrderHarness.Channel + ":" + seller + ":" + id;

    /// <summary>Anúncio importado sem vínculo (a linha do pedido fica "Aguardando vínculo").</summary>
    private Task<int> UnlinkedListingAsync(Guid account, string listing) => _h.WithDbAsync(A, async db =>
    {
        db.Listings.Add(Listing.Create(account, new ListingSnapshot(listing, "Cadeira sem vínculo", null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 50m, 5m, null,
            null, []), "h", false, _h.Clock.GetUtcNow()));
        await db.SaveChangesAsync();
        return 0;
    });

    private static async Task<JsonElement> PendingAsync(HttpClient client, Guid orderId, string kind)
    {
        var page = await ChannelOrderHarness.JsonAsync(await client.GetAsync($"/api/v1/marketplaces/pendings?channelOrderId={orderId}"));
        return page.GetProperty("items").EnumerateArray().Single(p => p.GetProperty("kind").GetString() == kind);
    }

    private async Task<ChannelOrderFollowUp> FollowUpAsync(Func<ChannelOrderFollowUp, Task> action)
    {
        await using var scope = await _h.ScopeAsync(A);
        var followUp = scope.ServiceProvider.GetRequiredService<ChannelOrderFollowUp>();
        await action(followUp);
        return followUp;
    }

    // ---- CA 7 e 8: aguardando vínculo reserva em nome do espelho, aparece na lista com prazo, e "Vincular agora" troca a reserva na mesma transação.

    [Fact]
    public async Task Aguardando_vinculo_reserva_em_nome_do_espelho_e_vincular_agora_passa_a_reserva_ao_pedido_de_venda()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (location, _, _) = await _h.ReadyAsync(A);
        var (product, item) = await _h.ProductAsync(A, 2);
        var (other, _) = await _h.ProductAsync(A, 10);
        var linked = "L" + ChannelOrderHarness.Number();
        var unlinked = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, linked, product);
        await UnlinkedListingAsync(account, unlinked);
        var id = ChannelOrderHarness.Number();
        var shipBy = _h.Clock.GetUtcNow().AddDays(3);
        // Pedido ainda não pago: o pedido de venda fica aberto e a reserva passada a ele continua ativa (o pago vira venda e consome a reserva).
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(linked, 2m, 100m), ChannelOrderHarness.Line(unlinked, 1m, 50m)], ChannelOrderStatus.PendingPayment) with { ShipBy = shipBy };

        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        (mirror.ImportState, mirror.SalesOrderId).Should().Be((ChannelOrderImportState.MirrorOnly, (Guid?)null), "o pedido de venda não nasce ainda");
        mirror.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.AwaitingLink);
        (await _h.MirrorReservedAsync(A, mirror.Id, item)).Should().Be(2m, "as linhas vinculadas reservam em nome do espelho (A-6)");

        var (_, owner) = await _h.OwnerAsync(A);
        var list = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders?accountId={account}&pendingKind=AwaitingLink"));
        var row = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == mirror.Id);
        row.GetProperty("shipBy").GetDateTimeOffset().Should().BeCloseTo(shipBy, TimeSpan.FromSeconds(1));
        var pending = await PendingAsync(owner, mirror.Id, ChannelOrderPendingKinds.AwaitingLink);
        pending.GetProperty("actions").EnumerateArray().Select(a => a.GetString()).Should().Equal("link");

        // Concorrência: outro pedido pago na última unidade não leva o que o espelho segura.
        var rival = ChannelOrderHarness.Number();
        script.Orders[rival] = _h.Order(rival, seller, [ChannelOrderHarness.Line(linked, 1m, 100m)]);
        await _h.FetchAsync(A, account, rival);
        (await _h.MirrorAsync(A, account, rival))!.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.SoldWithoutStock);

        var linkedNow = await ChannelOrderHarness.JsonAsync(await owner.PostAsJsonAsync($"/api/v1/marketplaces/orders/{mirror.Id}/link",
            new { listingExternalId = unlinked, productId = other, unitsPerSale = "1" }));
        linkedNow.GetProperty("queued").GetBoolean().Should().BeTrue();
        await _h.RunAsync(A, account);

        var imported = (await _h.MirrorAsync(A, account, id))!;
        imported.ImportState.Should().Be(ChannelOrderImportState.Imported);
        (await _h.MirrorReservedAsync(A, mirror.Id, item)).Should().Be(0m, "a reserva do espelho saiu");
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        var reservedBySale = await _h.WithDbAsync(A, db => db.Reservations.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.SourceType == "SalesOrder" && r.SourceId == order.Id && r.ItemId == item && r.Status == BemAqui.Inventory.Contracts.ReservationState.Active).SumAsync(r => r.Quantity));
        reservedBySale.Should().Be(2m, "o pedido de venda entrou com a reserva das duas unidades");
        (await _h.ReservedAsync(A, item, location)).Should().Be(2m);
        imported.Pendings.Single(p => p.Kind == ChannelOrderPendingKinds.AwaitingLink).ResolvedAt.Should().NotBeNull();
    }

    // ---- CA 9: produto genérico desligado recusa; ligado, o pedido entra com a linha no produto genérico, sem reserva, e a ação fica com quem e quando.

    [Fact]
    public async Task Produto_generico_so_com_o_parametro_ligado_e_o_pedido_entra_com_a_linha_marcada_sem_reserva()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var unlinked = "L" + ChannelOrderHarness.Number();
        await UnlinkedListingAsync(account, unlinked);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(unlinked, 1m, 80m, "Título do anúncio")]);
        await _h.FetchAsync(A, account, id);
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        var (ownerId, owner) = await _h.OwnerAsync(A);

        var settings = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/order-settings"));
        var version = settings.GetProperty("version").GetUInt32();
        if (settings.GetProperty("genericProductEnabled").GetBoolean())
        {
            settings = await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync("/api/v1/marketplaces/order-settings",
                new { genericProductEnabled = false, genericProductId = (Guid?)null, deadlineWarningHours = 24, version }));
            version = settings.GetProperty("version").GetUInt32();
        }

        var off = await owner.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/use-generic", null);
        off.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(ChannelOrderPendingService.GenericOffCode);

        var (merchandise, _) = await _h.ProductAsync(A, 0);
        (await owner.PutAsJsonAsync("/api/v1/marketplaces/order-settings", new { genericProductEnabled = true, genericProductId = merchandise, deadlineWarningHours = 24, version }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "produto com estoque não serve de genérico");
        var generic = await _h.ServiceProductAsync(A);
        settings = await ChannelOrderHarness.JsonAsync(await owner.PutAsJsonAsync("/api/v1/marketplaces/order-settings",
            new { genericProductEnabled = true, genericProductId = generic, deadlineWarningHours = 24, version }));
        settings.GetProperty("genericProductEnabled").GetBoolean().Should().BeTrue();
        (await PendingAsync(owner, mirror.Id, ChannelOrderPendingKinds.AwaitingLink)).GetProperty("actions").EnumerateArray().Select(a => a.GetString())
            .Should().Equal("link", "use_generic");

        try
        {
            (await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/use-generic", null))).GetProperty("queued").GetBoolean().Should().BeTrue();
            await _h.RunAsync(A, account);

            var imported = (await _h.MirrorAsync(A, account, id))!;
            imported.ImportState.Should().Be(ChannelOrderImportState.Imported);
            var line = imported.Lines.Single();
            (line.IsGeneric, line.ProductId, line.Title).Should().Be((true, (Guid?)generic, "Título do anúncio"));
            imported.GenericProductBy.Should().Be(ownerId);
            // Revisão M5: a linha genérica fica visível ("Linha com produto genérico") com "Ajustar estoque"; a nota com ela fica bloqueada até a troca (MKT-00p).
            imported.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.GenericLine);
            var genericLine = await PendingAsync(owner, mirror.Id, ChannelOrderPendingKinds.GenericLine);
            genericLine.GetProperty("actions").EnumerateArray().Select(a => a.GetString()).Should().Equal("adjust_stock", "view_order");
            genericLine.GetProperty("detail").GetString().Should().Contain("Título do anúncio");
            var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
            (await _h.WithDbAsync(A, db => db.SalesOrderLines.AsNoTracking().Where(l => l.OrderId == order.Id).Select(l => l.ProductId).SingleAsync())).Should().Be(generic);
            (await _h.WithDbAsync(A, db => db.Reservations.IgnoreQueryFilters().AsNoTracking().CountAsync(r => r.SourceId == order.Id && r.Status == BemAqui.Inventory.Contracts.ReservationState.Active)))
                .Should().Be(0, "o produto genérico é serviço: sem reserva");
            (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == mirror.Id.ToString()).Select(a => a.Changes).ToListAsync()))
                .Should().Contain(c => c.Contains("GenericProductBy", StringComparison.OrdinalIgnoreCase), "a ação é auditada");
        }
        finally
        {
            var current = await ChannelOrderHarness.JsonAsync(await owner.GetAsync("/api/v1/marketplaces/order-settings"));
            await owner.PutAsJsonAsync("/api/v1/marketplaces/order-settings",
                new { genericProductEnabled = false, genericProductId = (Guid?)null, deadlineWarningHours = 24, version = current.GetProperty("version").GetUInt32() });
        }
    }

    // ---- CA 10: perto do prazo de despacho, o "Aguardando vínculo" vira alerta crítico (urgente).

    [Fact]
    public async Task Aguardando_vinculo_perto_do_prazo_vira_alerta_critico_urgente()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var unlinked = "L" + ChannelOrderHarness.Number();
        await UnlinkedListingAsync(account, unlinked);
        var near = ChannelOrderHarness.Number();
        var far = ChannelOrderHarness.Number();
        script.Orders[near] = _h.Order(near, seller, [ChannelOrderHarness.Line(unlinked, 1m, 50m)]) with { ShipBy = _h.Clock.GetUtcNow().AddHours(3) };
        script.Orders[far] = _h.Order(far, seller, [ChannelOrderHarness.Line(unlinked, 1m, 50m)]) with { ShipBy = _h.Clock.GetUtcNow().AddDays(10) };
        await _h.FetchAsync(A, account, near);
        await _h.FetchAsync(A, account, far);
        await FollowUpAsync(f => f.DeadlinesAsync());

        // Aviso padrão de 24 horas: o que vence em 3 horas vira crítico; o de 10 dias, não.
        var alerts = await DeadlineAlertsAsync(account);
        alerts.Should().ContainSingle().Which.Should().Be((near, HealthSeverity.Critical));
        HealthKinds.IsUrgent(HealthKinds.ShippingDeadline).Should().BeTrue("entra no aviso fora do sistema (MKT-00d2)");
        var (_, owner) = await _h.OwnerAsync(A);
        var nearMirror = (await _h.MirrorAsync(A, account, near))!;
        var farMirror = (await _h.MirrorAsync(A, account, far))!;
        (await PendingAsync(owner, nearMirror.Id, ChannelOrderPendingKinds.AwaitingLink)).GetProperty("critical").GetBoolean().Should().BeTrue();
        (await PendingAsync(owner, farMirror.Id, ChannelOrderPendingKinds.AwaitingLink)).GetProperty("critical").GetBoolean().Should().BeFalse();
    }

    private Task<List<(string Reference, HealthSeverity Severity)>> DeadlineAlertsAsync(Guid account) => _h.WithDbAsync(A, async db =>
        (await db.HealthEvents.AsNoTracking().Where(e => e.AccountId == account && e.Kind == HealthKinds.ShippingDeadline && e.ResolvedAt == null)
            .Select(e => new { e.Reference, e.Severity }).ToListAsync()).Select(e => (e.Reference, e.Severity)).ToList());

    // ---- CA 11 e 13: "Vendido sem saldo" com faltas e o link do canal; entrando saldo, a reserva se completa e a pendência fecha; "Já fiz" nos dois desfechos.

    [Fact]
    public async Task Vendido_sem_saldo_fecha_sozinho_quando_entra_saldo()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (location, _, _) = await _h.ReadyAsync(A);
        var (product, item) = await _h.ProductAsync(A, 1);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 3m, 100m)], ChannelOrderStatus.PendingPayment);
        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.SoldWithoutStock);
        var (_, owner) = await _h.OwnerAsync(A);
        var pending = await PendingAsync(owner, mirror.Id, ChannelOrderPendingKinds.SoldWithoutStock);
        var shortage = pending.GetProperty("shortages").EnumerateArray().Single();
        (shortage.GetProperty("itemId").GetGuid(), shortage.GetProperty("missing").GetDecimal()).Should().Be((item, 2m));
        pending.GetProperty("panelUrl").GetString().Should().Be("https://vendas.canal-teste.invalid/pedidos/" + id);
        pending.GetProperty("stockLocationId").GetGuid().Should().Be(location);
        pending.GetProperty("critical").GetBoolean().Should().BeTrue();
        pending.GetProperty("actions").EnumerateArray().Select(a => a.GetString()).Should().Contain(["adjust_stock", "cancel_in_channel", "done"]);

        await _h.ReceiveAsync(A, item, 5);
        await FollowUpAsync(f => f.RecheckStockAsync(item, location));

        var after = (await _h.MirrorAsync(A, account, id))!;
        after.Pendings.Single(p => p.Kind == ChannelOrderPendingKinds.SoldWithoutStock).ResolvedAt.Should().NotBeNull("a reserva foi completada sozinha");
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        (await _h.WithDbAsync(A, db => db.Reservations.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.SourceType == "SalesOrder" && r.SourceId == order.Id && r.Status == BemAqui.Inventory.Contracts.ReservationState.Active).SumAsync(r => r.Quantity))).Should().Be(3m);
        (await _h.WithDbAsync(A, db => db.ChannelOrderShortages.AsNoTracking().CountAsync(s => s.ChannelOrderId == mirror.Id))).Should().Be(0);
    }

    [Fact]
    public async Task Ja_fiz_fica_aguardando_o_canal_e_a_reconsulta_reabre_ou_fecha_conforme_o_canal()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 0);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);
        await _h.FetchAsync(A, account, id);
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        var (ownerId, owner) = await _h.OwnerAsync(A);
        var pendingId = (await PendingAsync(owner, mirror.Id, ChannelOrderPendingKinds.SoldWithoutStock)).GetProperty("id").GetGuid();

        // O canal não mostrou o pedido cancelado: a pendência reabre.
        var done = await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/pendings/{pendingId}/done", null));
        done.GetProperty("awaitingChannel").GetBoolean().Should().BeTrue();
        (await _h.WithDbAsync(A, db => db.ChannelOrderPendings.AsNoTracking().SingleAsync(p => p.Id == pendingId))).DoneBy.Should().Be(ownerId);
        await _h.RunAsync(A, account);
        var reopened = await _h.WithDbAsync(A, db => db.ChannelOrderPendings.AsNoTracking().SingleAsync(p => p.Id == pendingId));
        // Revisão M3: volta a pedir ação, e quem fez e quando ficam guardados (a reabertura é anotada e auditada).
        (reopened.ResolvedAt, reopened.AwaitingChannel, reopened.DoneBy, reopened.DoneAt is not null, reopened.ReopenedAt is not null)
            .Should().Be((null, false, (Guid?)ownerId, true, true), "o canal não confirmou: volta a pedir ação");
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().AnyAsync(e => e.EntityId == pendingId.ToString()))).Should().BeTrue("a pendência é auditada");

        // Cancelado no canal: a reconsulta fecha.
        await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/pendings/{pendingId}/done", null));
        script.Orders[id] = script.Orders[id] with { Status = ChannelOrderStatus.Cancelled };
        await _h.RunAsync(A, account);
        (await _h.WithDbAsync(A, db => db.ChannelOrderPendings.AsNoTracking().SingleAsync(p => p.Id == pendingId))).ResolvedAt.Should().NotBeNull();
    }

    // ---- CA 12: "Vendido abaixo do mínimo" com "Marcar como visto"; nada é bloqueado.

    [Fact]
    public async Task Vendido_abaixo_do_minimo_entra_e_marcar_como_visto_tira_da_fila_com_quem_e_quando()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 30m)]);
        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported, "nada é bloqueado (D-08)");
        var (ownerId, owner) = await _h.OwnerAsync(A);
        var pending = await PendingAsync(owner, mirror.Id, ChannelOrderPendingKinds.SoldBelowMinimum);
        pending.GetProperty("amount").GetDecimal().Should().Be(40m, "mínimo 50, vendido a 30, duas unidades");
        var seen = await ChannelOrderHarness.JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/pendings/{pending.GetProperty("id").GetGuid()}/seen", null));
        seen.GetProperty("id").GetGuid().Should().Be(pending.GetProperty("id").GetGuid());
        var row = await _h.WithDbAsync(A, db => db.ChannelOrderPendings.AsNoTracking().SingleAsync(p => p.Id == pending.GetProperty("id").GetGuid()));
        (row.SeenBy, row.ResolvedBy, row.ResolvedAt is not null).Should().Be(((Guid?)ownerId, (Guid?)ownerId, true));
        var list = await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/pendings?channelOrderId={mirror.Id}"));
        list.GetProperty("items").EnumerateArray().Should().NotContain(p => p.GetProperty("kind").GetString() == ChannelOrderPendingKinds.SoldBelowMinimum);
    }

    // ---- CA 14 e 15: o carrinho vira um espelho e um pedido de venda; os membros que mudam depois abrem "Carrinho mudou" sem editar o pedido.

    [Fact]
    public async Task Carrinho_com_tres_membros_vira_um_espelho_e_um_pedido_e_a_mudanca_depois_so_avisa()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 30);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var cart = "C" + ChannelOrderHarness.Number();
        var ids = Enumerable.Range(0, 3).Select(_ => ChannelOrderHarness.Number()).ToList();
        foreach (var id in ids)
        {
            script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)], shipping: 15m, cartId: cart) with { CartMembers = ids };
        }

        // Avisos fora de ordem e juntos: o segundo e o terceiro entram na fila antes de rodar.
        await _h.EnqueueAsync(A, account, OrderSyncKinds.Fetch, ids[2]);
        await _h.EnqueueAsync(A, account, OrderSyncKinds.Fetch, ids[0]);
        await _h.RunAsync(A, account);
        await _h.FetchAsync(A, account, ids[1]);

        var mirrors = await _h.WithDbAsync(A, db => db.ChannelOrders.AsNoTracking().Include(o => o.Members).Where(o => o.AccountId == account).ToListAsync());
        var mirror = mirrors.Should().ContainSingle("um espelho só para o carrinho").Subject;
        mirror.ExternalId.Should().Be(cart);
        mirror.Members.Select(m => m.ExternalId).Should().BeEquivalentTo(ids);
        var order = (await _h.SalesOrderAsync(A, Key(seller, cart)))!;
        (await _h.WithDbAsync(A, db => db.SalesOrderLines.AsNoTracking().CountAsync(l => l.OrderId == order.Id))).Should().Be(3);
        order.ShippingAmount.Should().Be(15m, "o frete uma vez");

        // O terceiro pedido sai do carrinho no canal: o pedido de venda não é editado; abre "Carrinho mudou".
        var remaining = ids.Take(2).ToList();
        foreach (var id in remaining)
        {
            script.Orders[id] = script.Orders[id] with { CartMembers = remaining };
        }

        script.Orders[ids[2]] = script.Orders[ids[2]] with { CartId = null, CartMembers = null };
        await _h.FetchAsync(A, account, ids[0]);
        var changed = (await _h.WithDbAsync(A, db => db.ChannelOrders.AsNoTracking().Include(o => o.Members).Include(o => o.Pendings).SingleAsync(o => o.Id == mirror.Id)));
        changed.OpenPendingKinds().Should().Contain(ChannelOrderPendingKinds.CartChanged);
        changed.Members.Select(m => m.ExternalId).Should().BeEquivalentTo(remaining);
        (await _h.WithDbAsync(A, db => db.SalesOrderLines.AsNoTracking().CountAsync(l => l.OrderId == order.Id))).Should().Be(3, "o pedido de venda não é editado");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(e => e.AccountId == account && e.Kind == HealthKinds.CartChanged))).Should().BeTrue();
    }

    // ---- CA 16: despachado pelo centro do canal vira venda sem reservar nem baixar o estoque do local da conta.

    [Fact]
    public async Task Pedido_do_centro_do_canal_vira_venda_sem_reserva_nem_baixa()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (location, _, _) = await _h.ReadyAsync(A);
        var (product, item) = await _h.ProductAsync(A, 5);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var movementsBefore = await _h.WithDbAsync(A, db => db.StockMovements.AsNoTracking().CountAsync(m => m.ItemId == item));
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 2m, 100m)], fulfillment: ChannelOrderFulfillment.Channel);
        await _h.FetchAsync(A, account, id);

        var mirror = (await _h.MirrorAsync(A, account, id))!;
        mirror.ImportState.Should().Be(ChannelOrderImportState.Imported, "vira venda (D-15)");
        var order = (await _h.SalesOrderAsync(A, Key(seller, id)))!;
        order.WithoutStockMovement.Should().BeTrue();
        (await _h.ReservedAsync(A, item, location)).Should().Be(0m);
        (await _h.WithDbAsync(A, db => db.StockMovements.AsNoTracking().CountAsync(m => m.ItemId == item))).Should().Be(movementsBefore, "não baixa o estoque");
        var (_, owner) = await _h.OwnerAsync(A);
        (await ChannelOrderHarness.JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/orders/{mirror.Id}"))).GetProperty("fulfillment").GetString().Should().Be("Channel");
    }

    // ---- CA 17: a pendência nova sai como evento só com ids e código, e o aviso é agrupado para quem tem a permissão da ação.

    [Fact]
    public async Task Pendencia_nova_publica_o_evento_so_com_ids_e_o_aviso_sai_agrupado()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var unlinked = "L" + ChannelOrderHarness.Number();
        await UnlinkedListingAsync(account, unlinked);
        var mirrors = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            var id = ChannelOrderHarness.Number();
            script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(unlinked, 1m, 50m)], buyer: new ChannelBuyerData("B" + id, "CANARIOEVENTO"));
            await _h.FetchAsync(A, account, id);
            mirrors.Add((await _h.MirrorAsync(A, account, id))!.Id);
        }

        var events = await _h.WithDbAsync(A, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains(nameof(ChannelOrderNeedsAction))).Select(m => m.Payload).ToListAsync());
        foreach (var mirror in mirrors)
        {
            events.Should().ContainSingle(p => p.Contains(mirror.ToString()) && p.Contains(ChannelOrderPendingKinds.AwaitingLink));
        }

        events.Should().NotContain(p => p.Contains("CANARIOEVENTO"));
        var (ownerId, _) = await _h.OwnerAsync(A);
        await using (var scope = await _h.ScopeAsync(A))
        {
            var consumer = ActivatorUtilities.CreateInstance<ChannelOrderNeedsActionConsumer>(scope.ServiceProvider);
            await consumer.HandleAsync(new ChannelOrderNeedsAction(mirrors[0], null, ChannelOrderPendingKinds.AwaitingLink), CancellationToken.None);
            await consumer.HandleAsync(new ChannelOrderNeedsAction(mirrors[1], null, ChannelOrderPendingKinds.AwaitingLink), CancellationToken.None);
        }

        var notes = await _h.WithDbAsync(A, db => db.Notifications.AsNoTracking().Where(n => n.UserId == ownerId && n.Type == ChannelOrderNeedsActionConsumer.NotificationType).ToListAsync());
        var note = notes.Should().ContainSingle("o aviso é agrupado").Subject;
        note.Title.Should().MatchRegex(@"^\d+ pedidos aguardando vínculo$");
        note.Link.Should().Be("/app/canais/pendencias");
    }

    // ---- CA 18: rotas das pendências e das saídas com id de outra empresa respondem 404 igual ao inexistente.

    [Fact]
    public async Task Rotas_das_pendencias_e_saidas_com_id_de_outra_empresa_respondem_404()
    {
        var (account, seller, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 0);
        var listing = "L" + ChannelOrderHarness.Number();
        await _h.LinkAsync(A, account, listing, product);
        var id = ChannelOrderHarness.Number();
        script.Orders[id] = _h.Order(id, seller, [ChannelOrderHarness.Line(listing, 1m, 100m)]);
        await _h.FetchAsync(A, account, id);
        var mirror = (await _h.MirrorAsync(A, account, id))!;
        var pendingId = mirror.Pendings.First(p => p.ResolvedAt is null).Id;

        await _h.ReadyAsync(tenancy.TenantB);
        var (_, other) = await _h.OwnerAsync(tenancy.TenantB);
        var responses = new[]
        {
            await other.PostAsync($"/api/v1/marketplaces/pendings/{pendingId}/seen", null),
            await other.PostAsync($"/api/v1/marketplaces/pendings/{pendingId}/done", null),
            await other.PostAsync($"/api/v1/marketplaces/pendings/{Guid.NewGuid()}/done", null),
            await other.PostAsJsonAsync($"/api/v1/marketplaces/orders/{mirror.Id}/link", new { listingExternalId = listing, productId = product }),
            await other.PostAsync($"/api/v1/marketplaces/orders/{mirror.Id}/use-generic", null),
            await other.PostAsync($"/api/v1/marketplaces/orders/{Guid.NewGuid()}/use-generic", null),
        };
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.NotFound);
        var list = await ChannelOrderHarness.JsonAsync(await other.GetAsync($"/api/v1/marketplaces/pendings?channelOrderId={mirror.Id}"));
        list.GetProperty("total").GetInt32().Should().Be(0);

        // Anúncio que não é linha do pedido: 404 também na mesma empresa.
        var (_, owner) = await _h.OwnerAsync(A);
        (await owner.PostAsJsonAsync($"/api/v1/marketplaces/orders/{mirror.Id}/link", new { listingExternalId = "L-outro", productId = product }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
