using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Host;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Inventory;

/// <summary>
/// MKT-00f, regras sem banco: junção por posição (CA 4), disponível de antes e de depois (CA 5), filtro por item (CA 7), limite por local (CA 9),
/// validade e invalidação do cache por empresa (CA 8 e 12) e o contrato dos avisos só com ids (CA 11).
/// </summary>
public class StockAvailabilityRulesTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid L1 = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid L2 = Guid.Parse("00000000-0000-0000-0000-000000000002");

    private static readonly IReadOnlySet<Guid> Both = new HashSet<Guid> { A, B };

    [Fact]
    public void Um_aviso_por_item_e_local_mesmo_com_varios_toques()
    {
        var events = StockAvailabilityPlanner.Plan([new(A, L1, 0m, 5m), new(A, L1, 0m, 5m), new(A, L2, 3m, 1m)], Both, 200);
        events.Should().Equal(new StockAvailabilityChanged(A, L1), new StockAvailabilityChanged(A, L2));
    }

    [Fact]
    public void Disponivel_igual_antes_e_depois_nao_avisa()
    {
        // A venda que consome a própria reserva: físico e reservado descem juntos.
        StockAvailabilityPlanner.Plan([new(A, L1, 4m, 4m)], Both, 200).Should().BeEmpty();
        StockAvailabilityPlanner.ChangedItems([new(A, L1, 4m, 4m), new(B, L1, 1m, 2m)]).Should().Equal(B);
    }

    [Fact]
    public void So_o_item_com_interessado_avisa()
    {
        var events = StockAvailabilityPlanner.Plan([new(A, L1, 0m, 5m), new(B, L1, 0m, 5m)], new HashSet<Guid> { A }, 200);
        events.Should().Equal(new StockAvailabilityChanged(A, L1));
        StockAvailabilityPlanner.Plan([new(A, L1, 0m, 5m)], new HashSet<Guid>(), 200).Should().BeEmpty("sem interessado, nada");
    }

    [Fact]
    public void Acima_do_limite_no_local_sai_um_aviso_do_local_e_os_outros_locais_seguem_por_posicao()
    {
        var items = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        var touches = items.Select(i => new AvailabilityTouch(i, L1, 0m, 1m)).Append(new AvailabilityTouch(items[0], L2, 0m, 1m)).ToList();
        var events = StockAvailabilityPlanner.Plan(touches, items.ToHashSet(), bulkThreshold: 3);
        events.Should().BeEquivalentTo(new object[] { new StockAvailabilityBulkChanged(L1), new StockAvailabilityChanged(items[0], L2) });
        StockAvailabilityPlanner.Plan(touches, items.ToHashSet(), bulkThreshold: 4).OfType<StockAvailabilityChanged>().Should().HaveCount(5, "no limite, ainda por posição");
    }

    [Fact]
    public void Cache_por_empresa_vale_ate_a_validade_e_a_invalidacao_troca_a_entrada()
    {
        using var store = new StockAvailabilityInterestStore();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var validity = TimeSpan.FromSeconds(60);
        var entry = store.For(tenantA, now, validity);
        entry.Items[A] = true;

        store.For(tenantA, now.AddSeconds(30), validity).Should().BeSameAs(entry, "dentro da validade");
        store.For(tenantB, now.AddSeconds(30), validity).Items.Should().BeEmpty("nunca a resposta de outra empresa");
        store.For(tenantA, now.AddSeconds(60), validity).Items.Should().BeEmpty("vencida, recomeça");

        var fresh = store.For(tenantA, now.AddSeconds(61), validity);
        fresh.Items[A] = true;
        store.Invalidate(tenantA);
        store.For(tenantA, now.AddSeconds(62), validity).Should().NotBeSameAs(fresh, "invalidada por quem implementa o interesse");
    }

    [Fact]
    public void Avisos_levam_so_ids_e_nao_tem_consumidor_nem_aviso_externo()
    {
        typeof(StockAvailabilityChanged).GetProperties().Select(p => (p.Name, p.PropertyType)).Should().BeEquivalentTo(new[] { ("ItemId", typeof(Guid)), ("LocationId", typeof(Guid)) });
        typeof(StockAvailabilityBulkChanged).GetProperties().Select(p => (p.Name, p.PropertyType)).Should().BeEquivalentTo(new[] { ("LocationId", typeof(Guid)) });

        var registry = new IntegrationEventRegistry();
        HostEvents.Register(registry);
        foreach (var type in new[] { typeof(StockAvailabilityChanged), typeof(StockAvailabilityBulkChanged) })
        {
            registry.TryGet(IntegrationEventRegistry.NameOf(type), out var registered).Should().BeTrue();
            registered!.Handlers.Select(h => h.HandlerType).Should().Contain(typeof(BemAqui.Marketplaces.Application.Stock.StockAvailabilityConsumer))
                .And.BeSubsetOf(new[] { typeof(BemAqui.Marketplaces.Application.Stock.StockAvailabilityConsumer), typeof(BemAqui.Marketplaces.Application.Orders.ChannelOrderStockConsumer) },
                "a publicação no canal (MKT-00g2) e o fechamento do \"Vendido sem saldo\" (MKT-00j2)");
            registry.IsDeliveryMeasured(IntegrationEventRegistry.NameOf(type)).Should().BeTrue("CA 10: tempo do movimento à entrega medido");
        }

        BemAqui.BuildingBlocks.Webhooks.OutboundWebhookCatalog.All.Select(t => t.Type)
            .Should().NotContain(t => t.StartsWith("stock", StringComparison.Ordinal) || t.Contains("availab", StringComparison.Ordinal), "o aviso de disponível não sai por webhook (INT-02)");
    }
}
