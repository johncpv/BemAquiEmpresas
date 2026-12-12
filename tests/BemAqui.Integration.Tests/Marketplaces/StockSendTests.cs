using System.Net;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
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
/// Envio do estoque publicado por evento e conferência (MKT-00g2 CA 1 a 14, 18 e 20), com o conector falso: o aviso vira um pedido por vínculo, dez avisos viram uma
/// chamada com o valor absoluto do momento, o mesmo alvo não reenvia, falha passageira tenta de novo e esgotada vira "Erro" com "Reenviar estoque", recusa do canal
/// não se repete, a conferência pede os pedidos antes, corrige a divergência e descarta a quantidade fora da forma, e a conta de volta confere tudo antes do evento.
/// </summary>
public class StockSendTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly StockSendHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    [Fact]
    public async Task Aviso_envia_o_valor_absoluto_uma_vez_e_o_mesmo_alvo_nao_reenvia()
    {
        var (account, script) = await _h.AccountAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10m);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, 10m);
        await _h.IndexAsync(A, account);

        await using (var scope = await _h.ScopeAsync(A))
        {
            var interest = scope.ServiceProvider.GetServices<IStockAvailabilityInterest>().OfType<MarketplacesStockInterest>().Single();
            (await interest.WantsAsync([item, Guid.NewGuid()])).Should().Equal(new[] { item }, "só o item de um vínculo com a chave ligada interessa");
        }

        await _h.ReserveAsync(A, item, 3m);
        await _h.MovedAsync(A, item);
        await _h.MovedAsync(A, item);
        (await _h.RequestsAsync(A, account)).Count(r => r.Kind == StockSyncKinds.Publish && r.Status == SyncRequestStatus.Pending).Should().Be(1, "os avisos do mesmo vínculo se juntam");

        await _h.RunAsync(A, account);
        script.Writes.Should().Equal(new[] { (external, 7) }, "uma chamada, com o valor absoluto do momento");
        var state = (await _h.StateAsync(A, link))!;
        (state.StockStatus, state.StockPublished, state.StockTarget).Should().Be((PublishedStockStatus.InSync, (decimal?)7m, (decimal?)7m));
        var sent = (await _h.LogsAsync(A, account)).Should().ContainSingle().Subject;
        (sent.Outcome, sent.Cause, sent.FromQuantity, sent.ToQuantity).Should().Be((StockSendOutcomes.Sent, StockCauses.Event, (decimal?)10m, (decimal?)7m));
        sent.LatencyMs.Should().NotBeNull("o tempo do movimento à chamada é medido");

        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        script.SetCalls.Should().Be(1, "o mesmo alvo não chama o canal de novo");
    }

    [Fact]
    public async Task Chave_desligada_nao_tem_interesse_nem_envio()
    {
        var (account, script) = await _h.AccountAsync(A, publish: false);
        var (product, item) = await _h.ProductAsync(A, 10m);
        await _h.LinkAsync(A, account, script, product, 4m);
        await _h.IndexAsync(A, account);

        await using (var scope = await _h.ScopeAsync(A))
        {
            (await scope.ServiceProvider.GetServices<IStockAvailabilityInterest>().OfType<MarketplacesStockInterest>().Single().WantsAsync([item])).Should().BeEmpty();
        }

        await _h.MovedAsync(A, item);
        (await _h.RequestsAsync(A, account)).Should().NotContain(r => r.Kind.StartsWith("stock."));
        script.SetCalls.Should().Be(0);
    }

    [Fact]
    public async Task Falha_passageira_tenta_de_novo_esgotada_vira_erro_e_reenviar_publica()
    {
        var (account, script) = await _h.AccountAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10m);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, 10m);
        await _h.IndexAsync(A, account);

        // Uma falha passageira e depois o canal responde: a fila tenta de novo, com espera.
        var failures = 1;
        script.SetFail = _ => Interlocked.Decrement(ref failures) >= 0 ? ConnectorError.Transient() : null;
        await _h.ReserveAsync(A, item, 2m);
        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        (script.SetCalls, script.Writes.Count).Should().Be((1, 0));
        _h.Clock.Advance(TimeSpan.FromMinutes(16));
        await _h.RunAsync(A, account);
        script.Writes.Should().Equal(new[] { (external, 8) });

        // O canal não responde mais: esgotadas as tentativas, "Erro" com o motivo curto.
        script.SetFail = _ => ConnectorError.Transient();
        await _h.ReserveAsync(A, item, 1m);
        await _h.MovedAsync(A, item);
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(16));
        }

        var failed = (await _h.StateAsync(A, link))!;
        (failed.StockStatus, failed.StockPublished).Should().Be((PublishedStockStatus.Failed, (decimal?)8m));
        failed.StockMessage.Should().NotBeNullOrEmpty();
        (await _h.LogsAsync(A, account)).Should().Contain(l => l.Outcome == StockSendOutcomes.Failed);

        // "Reenviar estoque" (marketplaces.edit): volta para a fila e publica o valor do momento.
        script.SetFail = null;
        var editor = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        await JsonAsync(await editor.PostAsync($"/api/v1/marketplaces/accounts/{account}/links/{link}/resend-stock", null), HttpStatusCode.Accepted);
        (await _h.StateAsync(A, link))!.StockStatus.Should().Be(PublishedStockStatus.Pending);
        await _h.RunAsync(A, account);
        script.Writes.Last().Should().Be((external, 7));
        (await _h.StateAsync(A, link))!.StockStatus.Should().Be(PublishedStockStatus.InSync);
    }

    [Fact]
    public async Task Recusa_do_canal_fica_com_motivo_seguro_e_nao_se_repete()
    {
        var (account, script) = await _h.AccountAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10m);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, 10m);
        await _h.IndexAsync(A, account);
        script.SetFail = _ => ConnectorError.Rejected("listing_paused", "<b>pausado</b>");

        await _h.ReserveAsync(A, item, 1m);
        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        var rejected = (await _h.StateAsync(A, link))!;
        rejected.StockStatus.Should().Be(PublishedStockStatus.RejectedByChannel);
        rejected.StockMessage.Should().NotBeNullOrEmpty().And.NotContain("<", "o texto do canal nunca vai cru para a tela");

        await _h.ReserveAsync(A, item, 1m);
        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        script.SetCalls.Should().Be(1, "o anúncio não mudou: a recusa não se repete");

        script.SetFail = null;
        var owner = await _h.OwnerAsync(A);
        await JsonAsync(await owner.PostAsync($"/api/v1/marketplaces/accounts/{account}/links/{link}/resend-stock", null), HttpStatusCode.Accepted);
        await _h.RunAsync(A, account);
        script.Writes.Should().Equal(new[] { (external, 8) });
    }

    [Fact]
    public async Task Conferencia_pede_os_pedidos_antes_corrige_a_divergencia_e_descarta_quantidade_fora_da_forma()
    {
        var (account, script) = await _h.AccountAsync(A);
        var (product, _) = await _h.ProductAsync(A, 10m);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, 10m);
        var (_, odd, oddExternal) = await _h.LinkAsync(A, account, script, product, 10m);

        // Primeira conferência: o canal já mostra o alvo; nada é gravado, só "Em dia".
        await _h.SweepAsync(A, account);
        script.SetCalls.Should().Be(0);
        (await _h.StateAsync(A, link))!.StockStatus.Should().Be(PublishedStockStatus.InSync);

        // Alguém mexeu no canal (6) e o outro anúncio responde uma quantidade fracionária.
        script.Quantities[external] = 6m;
        script.Quantities[oddExternal] = 2.5m;
        script.Calls.Clear();
        _h.Clock.Advance(TimeSpan.FromMinutes(15));
        await _h.SweepAsync(A, account);

        var calls = script.Calls.ToList();
        calls.IndexOf("orders").Should().BeGreaterThanOrEqualTo(0);
        calls.IndexOf("orders").Should().BeLessThan(calls.IndexOf("read:" + external), "os pedidos vêm antes do estoque");
        calls.IndexOf("read:" + external).Should().BeLessThan(calls.IndexOf("set:" + external));
        script.Writes.Should().Equal(new[] { (external, 10) }, "a quantidade fora da forma não é corrigida nesta rodada");

        var fixedState = (await _h.StateAsync(A, link))!;
        (fixedState.StockFixedFrom, fixedState.StockFixedTo, fixedState.StockStatus).Should().Be(((decimal?)6m, (decimal?)10m, PublishedStockStatus.InSync));
        (await _h.LogsAsync(A, account)).Should().ContainSingle(l => l.Outcome == StockSendOutcomes.Fixed && l.LinkId == link);
        var health = await _h.HealthAsync(A, account);
        health.Should().Contain(h => h.Kind == HealthKinds.StockDivergenceFixed && h.ResolvedAt == null);
        health.Should().Contain(h => h.Kind == HealthKinds.StockUnreadable && h.Reference == odd.ToString("N") && h.ResolvedAt == null);
        (await _h.WithDbAsync(A, db => db.SyncCursors.AsNoTracking().AnyAsync(c => c.AccountId == account && c.Kind == StockSyncKinds.SweepCursor && c.Cursor == null)))
            .Should().BeTrue("a fase da conferência volta ao começo");
    }

    [Fact]
    public async Task Importacao_de_pedidos_em_falta_segura_a_alta_e_deixa_a_queda_sair()
    {
        var (account, script) = await _h.AccountAsync(A);
        var (product, item) = await _h.ProductAsync(A, 20m);
        var (_, up, upExternal) = await _h.LinkAsync(A, account, script, product, 15m);
        var (_, _, downExternal) = await _h.LinkAsync(A, account, script, product, 30m);
        await _h.IndexAsync(A, account);
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<IChannelHealth>().RecordAsync(account, HealthKinds.OrderImportFailed, "o1", HealthSeverity.Warning, "Pedido não importado.");
        }

        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        script.Writes.Should().Equal(new[] { (downExternal, 20) }, "baixar é seguro; subir espera os pedidos");
        var waiting = (await _h.StateAsync(A, up))!;
        (waiting.StockStatus, waiting.StockMessage).Should().Be((PublishedStockStatus.Pending, StockSendSupport.WaitingOrders));

        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<IChannelHealth>().ResolveAsync(account, HealthKinds.OrderImportFailed, "o1");
        }

        // Revisão M3: a espera não se reenfileira a cada minuto; quem retoma é o pedido importado (ou a próxima conferência).
        (await _h.RequestsAsync(A, account)).Should().NotContain(r => r.Kind == StockSyncKinds.Publish && r.Status == SyncRequestStatus.Pending);
        _h.Clock.Advance(TimeSpan.FromMinutes(2));
        await _h.RunAsync(A, account);
        script.Writes.Should().NotContain((upExternal, 20), "nada retoma sozinho sem pedido importado nem conferência");
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<StockOrdersImportedConsumer>(scope.ServiceProvider)
                .HandleAsync(new BemAqui.Marketplaces.Contracts.ChannelOrderImported(Guid.NewGuid(), account, StockSendHarness.Channel, null, []), CancellationToken.None);
        }

        await _h.RunAsync(A, account);
        script.Writes.Should().Contain((upExternal, 20));
    }

    [Fact]
    public async Task Conta_de_volta_confere_tudo_antes_do_envio_por_evento()
    {
        var (account, script) = await _h.AccountAsync(A);
        var (product, item) = await _h.ProductAsync(A, 10m);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, 10m);
        await _h.SignalAsync(A, account, StockCauses.Sweep, fullSweep: true);

        await _h.ReserveAsync(A, item, 2m);
        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        script.SetCalls.Should().Be(0, "a conferência completa vem antes do evento");
        (await _h.WithDbAsync(A, db => db.SyncCursors.AsNoTracking().AnyAsync(c => c.AccountId == account && c.Kind == StockSyncKinds.GateCursor))).Should().BeTrue();

        // A conferência espera a importação dos pedidos terminar (passos de 20 s); o envio sai assim que ela compara.
        for (var step = 0; step < 3 && script.Writes.IsEmpty; step++)
        {
            _h.Clock.Advance(TimeSpan.FromSeconds(30));
            await _h.RunAsync(A, account);
        }

        script.Writes.Should().Equal(new[] { (external, 8) });
        (await _h.StateAsync(A, link))!.StockStatus.Should().Be(PublishedStockStatus.InSync);
        (await _h.WithDbAsync(A, db => db.SyncCursors.AsNoTracking().AnyAsync(c => c.AccountId == account && c.Kind == StockSyncKinds.GateCursor))).Should().BeFalse();
    }
}
