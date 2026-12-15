using System.Net;
using System.Net.Http.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.StockSendHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Revisão de segurança da MKT-00g2: a prévia aprova só o que mudou (A1), a queda por evento nunca é retida (A2), a aprovação vale até o alvo aprovado e espera os
/// pedidos (M1), o retido que caiu abaixo do publicado sai (M2), a decisão sem chamada não gasta o orçamento (M3), a conferência acima do lote retém as quedas
/// grandes (M4) e o "Aprovar todos" tem corte (B6). Conector falso, nenhum dado de lojista real.
/// </summary>
public class StockSendReviewTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly StockSendHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Account(Guid id) => $"/api/v1/marketplaces/accounts/{id}";

    // ---- A1: "Aplicar e reenviar" de uma reserva não aprova os 300 retidos da conta
    [Fact]
    public async Task Mudar_a_reserva_de_um_produto_com_approve_nao_aprova_os_retidos_da_conta()
    {
        var (account, script) = await _h.AccountAsync(A);
        var (changed, _) = await _h.ProductAsync(A, 10m);
        var (other, _) = await _h.ProductAsync(A, 10m);
        var (_, changedLink, _) = await _h.LinkAsync(A, account, script, changed, 10m);
        var held = await _h.WithDbAsync(A, async db =>
        {
            var now = _h.Clock.GetUtcNow();
            var ids = new List<Guid>();
            for (var i = 0; i < 300; i++)
            {
                var external = "HLD" + Guid.NewGuid().ToString("N")[..10];
                script.Quantities[external] = 5m;
                var listing = Listing.Create(account, new ListingSnapshot(external, "Retido " + i, null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 100m,
                    5m, null, null, []), "h" + external, false, now);
                db.Listings.Add(listing);
                var link = ListingLink.Confirm(account, listing.Id, null, other, 1, ListingLinkSource.Manual, Guid.NewGuid(), now);
                db.ListingLinks.Add(link);
                var state = PublishedState.For(link.Id);
                state.SetStock(10m, PublishedStockStatus.Pending, null, now);
                state.Hold(StockCauses.Event, now);
                db.PublishedStates.Add(state);
                ids.Add(link.Id);
            }

            await db.SaveChangesAsync();
            return ids;
        });

        var owner = await _h.OwnerAsync(A);
        var previewId = (await JsonAsync(await owner.GetAsync($"{Account(account)}/stock-preview?productId={changed}&productUnits=2"))).GetProperty("previewId").GetString();
        await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/safety-stock-overrides/{changed}", new { units = 2m, previewId }));

        var states = await _h.WithDbAsync(A, db => db.PublishedStates.AsNoTracking().Where(s => held.Contains(s.LinkId)).ToListAsync());
        states.Should().HaveCount(300).And.OnlyContain(s => s.StockStatus == PublishedStockStatus.Held && s.StockApprovedAt == null, "a prévia só aprova o que ela mudou");
        var approved = (await _h.LogsAsync(A, account)).Where(l => l.Outcome == StockSendOutcomes.Approved).ToList();
        approved.Should().ContainSingle().Which.LinkId.Should().Be(changedLink, "só o vínculo do produto que mudou, com a linha no histórico");
        var mine = (await _h.StateAsync(A, changedLink))!;
        (mine.IsApproved, mine.StockApprovedTarget).Should().Be((true, (decimal?)8m), "aprovado até o alvo da prévia");
    }

    // ---- A2: sessenta vendas em dez minutos; o produto esgota e o zero sai na hora
    [Fact]
    public async Task Sessenta_vendas_em_dez_minutos_levam_o_zero_ao_canal_na_hora()
    {
        var (account, script) = await _h.AccountAsync(A, batchLimit: 50);
        var (product, item) = await _h.ProductAsync(A, 60m);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, 60m);
        await _h.IndexAsync(A, account);

        for (var sale = 0; sale < 60; sale++)
        {
            await _h.ReserveAsync(A, item, 1m);
            await _h.MovedAsync(A, item);
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromSeconds(10));
        }

        script.Writes.Last().Should().Be((external, 0), "a venda que esgota vai ao canal sem esperar aprovação");
        var state = (await _h.StateAsync(A, link))!;
        (state.StockStatus, state.StockPublished).Should().Be((PublishedStockStatus.InSync, (decimal?)0m));
        (await _h.LogsAsync(A, account)).Should().NotContain(l => l.Outcome == StockSendOutcomes.Held, "queda por evento nunca é retida, nem em rajada");
    }

    // ---- M1: a aprovação vale até o alvo aprovado e continua esperando os pedidos
    [Fact]
    public async Task Aprovado_espera_os_pedidos_e_sai_ate_o_alvo_aprovado()
    {
        var (account, script) = await _h.AccountAsync(A, riseUnits: 5);
        var (product, item) = await _h.ProductAsync(A, 20m);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, 10m);
        await _h.IndexAsync(A, account);
        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        (await _h.StateAsync(A, link))!.StockStatus.Should().Be(PublishedStockStatus.Held);

        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<IChannelHealth>().RecordAsync(account, HealthKinds.OrderImportFailed, "o1", HealthSeverity.Warning, "Pedido não importado.");
        }

        var owner = await _h.OwnerAsync(A);
        await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/stock-held/approve", await _h.StockHeldAsync(A, link)));
        await _h.RunAsync(A, account);
        script.SetCalls.Should().Be(0, "aprovar não dispensa a espera pelos pedidos");
        var waiting = (await _h.StateAsync(A, link))!;
        (waiting.StockStatus, waiting.StockMessage, waiting.StockApprovedTarget).Should().Be((PublishedStockStatus.Pending, StockSendSupport.WaitingOrders, (decimal?)20m));

        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<IChannelHealth>().ResolveAsync(account, HealthKinds.OrderImportFailed, "o1");
            await ActivatorUtilities.CreateInstance<StockOrdersImportedConsumer>(scope.ServiceProvider)
                .HandleAsync(new BemAqui.Marketplaces.Contracts.ChannelOrderImported(Guid.NewGuid(), account, Channel, null, []), CancellationToken.None);
        }

        // Uma queda depois da aprovação é coberta (abaixo do aprovado): sai.
        await _h.ReserveAsync(A, item, 2m);
        await _h.RunAsync(A, account);
        script.Writes.Should().Equal(new[] { (external, 18) });
        (await _h.StateAsync(A, link))!.IsApproved.Should().BeFalse("enviado, a aprovação se consome");
    }

    // ---- M2: retido com alvo abaixo do publicado solta e envia a queda, no executor e na conferência
    [Fact]
    public async Task Retido_que_caiu_abaixo_do_publicado_sai_pelo_evento_e_pela_conferencia()
    {
        var (account, script) = await _h.AccountAsync(A, riseUnits: 5);
        var (byEvent, eventItem) = await _h.ProductAsync(A, 20m);
        var (bySweep, sweepItem) = await _h.ProductAsync(A, 20m);
        var (_, eventLink, eventExternal) = await _h.LinkAsync(A, account, script, byEvent, 5m);
        var (_, sweepLink, sweepExternal) = await _h.LinkAsync(A, account, script, bySweep, 5m);
        await _h.IndexAsync(A, account);
        await _h.MovedAsync(A, eventItem);
        await _h.MovedAsync(A, sweepItem);
        await _h.RunAsync(A, account);
        (await _h.StateAsync(A, eventLink))!.StockStatus.Should().Be(PublishedStockStatus.Held);
        (await _h.StateAsync(A, sweepLink))!.StockStatus.Should().Be(PublishedStockStatus.Held);

        await _h.ReserveAsync(A, eventItem, 18m);
        await _h.MovedAsync(A, eventItem);
        await _h.RunAsync(A, account);
        script.Writes.Should().Contain((eventExternal, 2), "a queda solta a retenção");
        (await _h.StateAsync(A, eventLink))!.StockStatus.Should().Be(PublishedStockStatus.InSync);

        // Pela conferência: a reserva sobe na conta (sem aviso de estoque) e o alvo cai para 1, abaixo do 5 publicado no canal.
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            row.SetStockParameters(row.StockLocationId, 19m).IsSuccess.Should().BeTrue();
            await db.SyncRequests.Where(r => r.AccountId == account && r.Kind == StockSyncKinds.Publish && r.Status == SyncRequestStatus.Pending).ExecuteDeleteAsync();
            return await db.SaveChangesAsync();
        });
        await _h.SweepAsync(A, account);
        script.Writes.Should().Contain((sweepExternal, 1));
        (await _h.StateAsync(A, sweepLink))!.StockStatus.Should().Be(PublishedStockStatus.InSync);
    }

    // ---- M3: decidir "sem chamada" não gasta o orçamento da conta
    [Fact]
    public async Task Envio_em_dia_nao_gasta_o_orcamento_da_conta()
    {
        var (account, script) = await _h.AccountAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10m);
        await _h.LinkAsync(A, account, script, product, 10m);
        await _h.IndexAsync(A, account);

        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        script.SetCalls.Should().Be(0);
        (await _h.RequestsAsync(A, account)).Should().Contain(r => r.Kind == StockSyncKinds.Publish && r.Status == SyncRequestStatus.Done);
        var used = await _h.WithDbAsync(A, db => db.ChannelThrottles.AsNoTracking().Where(t => t.AccountId == account).Select(t => t.CallsUsed).SingleOrDefaultAsync());
        used.Should().Be(0, "a execução sem chamada devolve o custo ao orçamento");
    }

    // ---- M4: a conferência acima do lote retém as quedas grandes; as pequenas seguem
    [Fact]
    public async Task Conferencia_acima_do_lote_retem_a_queda_grande_e_deixa_a_pequena()
    {
        var (account, script) = await _h.AccountAsync(A, batchLimit: 2);
        var (big, _) = await _h.ProductAsync(A, 4m);
        var (small1, _) = await _h.ProductAsync(A, 8m);
        var (small2, _) = await _h.ProductAsync(A, 9m);
        var (_, bigLink, _) = await _h.LinkAsync(A, account, script, big, 10m);
        var (_, _, small1External) = await _h.LinkAsync(A, account, script, small1, 10m);
        var (_, _, small2External) = await _h.LinkAsync(A, account, script, small2, 10m);
        await _h.WithDbAsync(A, db => db.SyncRequests.Where(r => r.AccountId == account && r.Kind == StockSyncKinds.Publish).ExecuteDeleteAsync());

        await _h.SweepAsync(A, account);
        script.Writes.Should().BeEquivalentTo(new[] { (small1External, 8), (small2External, 9) }, "as quedas pequenas seguem");
        var held = (await _h.StateAsync(A, bigLink))!;
        (held.StockStatus, held.StockHeldCause).Should().Be((PublishedStockStatus.Held, StockCauses.Sweep), "de 10 para 4 cai mais da metade");
    }

    // ---- B6: "Aprovar todos" com corte
    [Fact]
    public async Task Aprovar_todos_com_retencao_nova_depois_da_lista_responde_409()
    {
        var (account, script) = await _h.AccountAsync(A, riseUnits: 5);
        var (first, firstItem) = await _h.ProductAsync(A, 20m);
        var (second, secondItem) = await _h.ProductAsync(A, 20m);
        await _h.LinkAsync(A, account, script, first, 1m);
        await _h.IndexAsync(A, account);
        await _h.MovedAsync(A, firstItem);
        await _h.RunAsync(A, account);

        var owner = await _h.OwnerAsync(A);
        var seen = (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/stock-held?accountId={account}"))).GetProperty("latestHeldAt").GetDateTimeOffset();
        // Depois da lista aberta, outro anúncio é retido.
        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        await _h.LinkAsync(A, account, script, second, 1m);
        await _h.IndexAsync(A, account);
        await _h.MovedAsync(A, secondItem);
        await _h.RunAsync(A, account);

        (await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/stock-held/approve", new { all = true, heldUntil = seen }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(StockSendService.HeldChangedCode);
        (await owner.PostAsJsonAsync($"{Account(account)}/stock-held/approve", new { all = true })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "sem corte, nada");

        var again = (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/stock-held?accountId={account}"))).GetProperty("latestHeldAt").GetDateTimeOffset();
        (await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/stock-held/approve", new { all = true, heldUntil = again }))).GetProperty("count").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Estoque_por_origem_compara_com_a_quantidade_da_origem_escolhida_e_sem_ela_trata_como_alta()
    {
        // MKT-01d, revisão M1. O anúncio mostra 30 (a soma das origens); a comparação usa a origem escolhida.
        const string byOrigin = "{\"stock_by_origin\":true}";

        // A = 0 (escolhida), B = 30. Alvo 20 é alta de 0 para 20, acima do limite de 10: retido (pela soma, iria como queda de 30 para 20).
        var (held, heldScript) = await _h.AccountAsync(A, riseUnits: 10);
        var (heldProduct, heldItem) = await _h.ProductAsync(A, 20m);
        var (_, heldLink, heldExternal) = await _h.LinkAsync(A, held, heldScript, heldProduct, 30m, byOrigin);
        heldScript.OriginQuantities[heldExternal] = 0m;

        // A = 25 (escolhida), B = 5. Alvo 30: pela soma estaria "Em dia"; pela origem, sobe 5 e grava.
        var (sent, sentScript) = await _h.AccountAsync(A);
        var (sentProduct, sentItem) = await _h.ProductAsync(A, 30m);
        var (_, sentLink, sentExternal) = await _h.LinkAsync(A, sent, sentScript, sentProduct, 30m, byOrigin);
        sentScript.OriginQuantities[sentExternal] = 25m;

        // O canal não informou a quantidade da origem: nada de "Em dia" pela soma; tratado como alta (de zero), retido.
        var (unknown, unknownScript) = await _h.AccountAsync(A);
        var (unknownProduct, unknownItem) = await _h.ProductAsync(A, 30m);
        var (_, unknownLink, unknownExternal) = await _h.LinkAsync(A, unknown, unknownScript, unknownProduct, 30m, byOrigin);
        unknownScript.OriginQuantities[unknownExternal] = null;

        foreach (var (account, item) in new[] { (held, heldItem), (sent, sentItem), (unknown, unknownItem) })
        {
            await _h.IndexAsync(A, account);
            await _h.MovedAsync(A, item);
            await _h.RunAsync(A, account);
        }

        (await _h.StateAsync(A, heldLink))!.StockStatus.Should().Be(PublishedStockStatus.Held);
        heldScript.Calls.Should().Contain("origin:" + heldExternal);
        heldScript.Writes.Should().BeEmpty();

        sentScript.Writes.Should().Equal(new[] { (sentExternal, 30) });
        (await _h.StateAsync(A, sentLink))!.StockStatus.Should().Be(PublishedStockStatus.InSync);

        (await _h.StateAsync(A, unknownLink))!.StockStatus.Should().Be(PublishedStockStatus.Held);
        unknownScript.Writes.Should().BeEmpty();
    }
}
