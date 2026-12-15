using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Text.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Inventory;

/// <summary>
/// MKT-00f: o aviso "disponível mudou" com PostgreSQL real e um interessado de teste (<see cref="TestInterest"/>), que quer os itens da lista
/// <see cref="Wanted"/> só na empresa A. Banco desta classe; cada teste cria os próprios itens e locais e filtra os avisos pelo local que criou.
/// </summary>
public class StockAvailabilityEventTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string SalesOrder = "SalesOrder";

    /// <summary>Itens que o interessado de teste quer (na empresa A).</summary>
    private static readonly ConcurrentDictionary<Guid, byte> Wanted = new();

    /// <summary>Itens que fazem o interessado de teste falhar (depois de um erro de banco dentro da transação).</summary>
    private static readonly ConcurrentDictionary<Guid, byte> Failing = new();

    /// <summary>Cada consulta ao interessado: a empresa e o lote de itens.</summary>
    private static readonly ConcurrentQueue<(Guid Tenant, Guid[] Items)> Calls = new();

    private static Guid _interestedTenant;

    private WebApplicationFactory<Program>? _factory;

    // Validade do cache longa no teste: a contagem de consultas (CA 8) não depende do relógio.
    private WebApplicationFactory<Program> Factory => _factory ??= tenancy.Derive(b => b.UseSetting("Inventory:AvailabilityInterestCacheSeconds", "3600")
        .ConfigureTestServices(s => s.TryAddEnumerable(ServiceDescriptor.Scoped<IStockAvailabilityInterest, TestInterest>())));

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private async Task<AsyncServiceScope> ScopeAsync(Tenant tenant)
    {
        _interestedTenant = A.Id;
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> WithDbAsync<T>(Tenant tenant, Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync(tenant);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private Task<Guid> ItemAsync(Tenant tenant, bool wanted = true, ItemType type = ItemType.RawMaterial, bool kit = false) =>
        ItemsAsync(tenant, 1, wanted, type, kit).ContinueWith(t => t.Result[0], TaskScheduler.Default);

    private async Task<IReadOnlyList<Guid>> ItemsAsync(Tenant tenant, int count, bool wanted = true, ItemType type = ItemType.RawMaterial, bool kit = false)
    {
        var ids = await WithDbAsync(tenant, async db =>
        {
            var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
            var items = Enumerable.Range(0, count).Select(_ => new Item
            {
                Type = type, IsKit = kit, Code = "DSP-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), Name = "Peça " + Guid.NewGuid().ToString("N")[..4],
                UnitId = unit, Ncm = "84313110", CreatedAt = DateTimeOffset.UtcNow,
            }).ToList();
            db.Items.AddRange(items);
            await db.SaveChangesAsync();
            return items.Select(i => i.Id).ToList();
        });
        if (wanted)
        {
            foreach (var id in ids)
            {
                Wanted[id] = 0;
            }
        }

        return ids;
    }

    private Task<Guid> LocationAsync(Tenant tenant, string prefix = "D") => WithDbAsync(tenant, async db =>
    {
        var location = new Location { Code = prefix + "-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), Name = "Local " + Guid.NewGuid().ToString("N")[..4], CreatedAt = DateTimeOffset.UtcNow };
        db.Locations.Add(location);
        await db.SaveChangesAsync();
        return location.Id;
    });

    /// <summary>Uma transação do chamador (como o documento de outro módulo): commit no fim, rollback se a ação lançar.</summary>
    private async Task InTransactionAsync(Tenant tenant, Func<IServiceProvider, Task> action)
    {
        await using var scope = await ScopeAsync(tenant);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await action(scope.ServiceProvider);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static async Task PostAsync(IServiceProvider sp, params StockPosting[] postings)
    {
        var result = await sp.GetRequiredService<IStockMovements>().PostManyAsync(postings);
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
    }

    private static StockPosting Receipt(Guid item, Guid location, decimal quantity) =>
        new(StockMovementType.Receipt, item, location, null, quantity, 10m, StockSources.GoodsReceipt, Guid.NewGuid());

    private Task ReceiveAsync(Tenant tenant, Guid item, Guid location, decimal quantity) => InTransactionAsync(tenant, sp => PostAsync(sp, Receipt(item, location, quantity)));

    private static Task<SourceReservationOutcome> ReserveAsync(IServiceProvider sp, Guid source, Guid location, Guid item, decimal quantity) =>
        sp.GetRequiredService<ISalesReservations>().ReserveAsync(new SourceReservationRequest(SalesOrder, source, location, [new SourceReservationLine(item, quantity)], null, "Pedido de teste"));

    /// <summary>Os avisos de disponível do outbox que citam o local (os locais são criados por teste).</summary>
    private async Task<List<object>> EventsAsync(Tenant tenant, Guid location)
    {
        var changed = IntegrationEventRegistry.NameOf(typeof(StockAvailabilityChanged));
        var bulk = IntegrationEventRegistry.NameOf(typeof(StockAvailabilityBulkChanged));
        var rows = await WithDbAsync(tenant, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type == changed || m.Type == bulk)
            .OrderBy(m => m.OccurredAt).ThenBy(m => m.Id).Select(m => new { m.Type, m.Payload }).ToListAsync());
        return rows.Where(r => r.Payload.Contains(location.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Type == changed ? (object)JsonSerializer.Deserialize<StockAvailabilityChanged>(r.Payload)! : JsonSerializer.Deserialize<StockAvailabilityBulkChanged>(r.Payload)!)
            .ToList();
    }

    private Task<int> MovementsAsync(Tenant tenant, Guid location) =>
        WithDbAsync(tenant, db => db.StockMovements.AsNoTracking().CountAsync(m => m.LocationId == location));

    [Fact]
    public async Task CA2_movimento_publica_na_mesma_transacao_e_transacao_desfeita_nao_deixa_evento()
    {
        var item = await ItemAsync(A);
        var location = await LocationAsync(A);
        await ReceiveAsync(A, item, location, 5m);
        (await EventsAsync(A, location)).Should().Equal(new StockAvailabilityChanged(item, location));

        // Falha forçada depois do movimento, antes do commit: nem movimento, nem aviso.
        var act = () => InTransactionAsync(A, async sp =>
        {
            await PostAsync(sp, Receipt(item, location, 2m));
            throw new InvalidOperationException("falha forçada");
        });
        await act.Should().ThrowAsync<InvalidOperationException>();

        // Falha dentro do próprio commit, depois de o aviso entrar na fila do outbox: a transação inteira cai junto.
        var inCommit = () => InTransactionAsync(A, async sp =>
        {
            await PostAsync(sp, Receipt(item, location, 3m));
            sp.GetRequiredService<IBeforeCommit>().Register(new object(), _ => throw new InvalidOperationException("falha no commit"));
        });
        await inCommit.Should().ThrowAsync<InvalidOperationException>();

        (await MovementsAsync(A, location)).Should().Be(1);
        (await EventsAsync(A, location)).Should().HaveCount(1, "transação desfeita não deixa evento");
    }

    [Fact]
    public async Task CA3_cada_mudanca_do_reservado_publica_para_a_posicao_afetada()
    {
        var item = await ItemAsync(A);
        // Códigos em ordem: a reserva de OS prefere o primeiro local pelo código (sem posição no padrão).
        var l1 = await LocationAsync(A, "DA");
        var l2 = await LocationAsync(A, "DB");
        await ReceiveAsync(A, item, l1, 10m);
        await ReceiveAsync(A, item, l2, 10m);
        var source = Guid.NewGuid();
        var expected1 = new StockAvailabilityChanged(item, l1);
        var expected2 = new StockAvailabilityChanged(item, l2);
        var before1 = (await EventsAsync(A, l1)).Count;

        async Task StepAsync(Func<IServiceProvider, Task> step, int newAtL1, int newAtL2, string because)
        {
            var at1 = (await EventsAsync(A, l1)).Count;
            var at2 = (await EventsAsync(A, l2)).Count;
            await InTransactionAsync(A, step);
            (await EventsAsync(A, l1)).Count.Should().Be(at1 + newAtL1, because);
            (await EventsAsync(A, l2)).Count.Should().Be(at2 + newAtL2, because);
        }

        await StepAsync(async sp => (await ReserveAsync(sp, source, l1, item, 3m)).Reserved.Should().BeTrue(), 1, 0, "reserva criada");
        await StepAsync(async sp => (await ReserveAsync(sp, source, l1, item, 5m)).Reserved.Should().BeTrue(), 1, 0, "reserva aumentada");
        await StepAsync(async sp => (await ReserveAsync(sp, source, l1, item, 2m)).Reserved.Should().BeTrue(), 1, 0, "reserva reduzida");
        await StepAsync(async sp => (await ReserveAsync(sp, source, l2, item, 2m)).Reserved.Should().BeTrue(), 1, 1, "reserva trocada de local: os dois locais");
        await StepAsync(sp => sp.GetRequiredService<ISalesReservations>().ReleaseAsync(SalesOrder, source, "Liberado"), 0, 1, "reserva liberada");

        // Reserva de OS (reconciliação) e a baixa da requisição que a consome (o disponível não muda: nenhum aviso).
        var order = new ReservationOrder(Guid.NewGuid(), Guid.NewGuid());
        await StepAsync(async sp =>
        {
            var allocator = sp.GetRequiredService<ReservationAllocator>();
            await allocator.LockItemAsync(item);
            await allocator.ReconcileAsync(order, item, 4m, null, new ReservationContext("OS de teste"));
        }, 1, 0, "reserva de OS");
        await StepAsync(async sp =>
        {
            var allocator = sp.GetRequiredService<ReservationAllocator>();
            await allocator.LockItemAsync(item);
            await allocator.IssueAsync(order, item, [new ReservationIssue(l1, 4m, 4m)], "Requisição de teste");
            await PostAsync(sp, new StockPosting(StockMovementType.Issue, item, l1, null, -4m, null, StockSources.Requisition, Guid.NewGuid(), ProductionOrderId: order.ProductionOrderId));
        }, 0, 0, "a requisição consome a reserva da OS: o disponível fica igual");

        (await EventsAsync(A, l1)).Skip(before1).Should().AllBeEquivalentTo(expected1);
        (await EventsAsync(A, l2)).Should().OnlyContain(e => e.Equals(expected2));
    }

    [Fact]
    public async Task CA4_varias_linhas_do_mesmo_item_um_aviso_e_transferencia_um_por_local()
    {
        var item = await ItemAsync(A);
        var l1 = await LocationAsync(A);
        var l2 = await LocationAsync(A);
        await InTransactionAsync(A, sp => PostAsync(sp, Receipt(item, l1, 1m), Receipt(item, l1, 2m), Receipt(item, l1, 3m)));
        (await EventsAsync(A, l1)).Should().Equal(new StockAvailabilityChanged(item, l1));

        var transfer = Guid.NewGuid();
        await InTransactionAsync(A, sp => PostAsync(sp,
            new StockPosting(StockMovementType.Transfer, item, l1, null, -2m, null, StockSources.ManualPosting, transfer, Leg: 1),
            new StockPosting(StockMovementType.Transfer, item, l2, null, 2m, null, StockSources.ManualPosting, transfer, Leg: 2)));
        (await EventsAsync(A, l1)).Should().HaveCount(2);
        (await EventsAsync(A, l2)).Should().Equal(new StockAvailabilityChanged(item, l2));
    }

    [Fact]
    public async Task CA5_venda_que_consome_a_propria_reserva_e_troca_de_validade_nao_avisam()
    {
        var item = await ItemAsync(A);
        var location = await LocationAsync(A);
        await ReceiveAsync(A, item, location, 10m);
        var source = Guid.NewGuid();
        await InTransactionAsync(A, async sp => (await ReserveAsync(sp, source, location, item, 4m)).Reserved.Should().BeTrue());
        (await EventsAsync(A, location)).Should().HaveCount(2);

        await InTransactionAsync(A, sp => sp.GetRequiredService<ISalesReservations>().SetExpiryAsync(SalesOrder, source, DateTimeOffset.UtcNow.AddDays(3)));
        await InTransactionAsync(A, sp => PostAsync(sp, new StockPosting(StockMovementType.Issue, item, location, null, -4m, null, StockSources.Sale, source,
            ReservationSourceType: SalesOrder, ReservationSourceId: source)));

        (await EventsAsync(A, location)).Should().HaveCount(2, "o disponível não mudou");
        (await MovementsAsync(A, location)).Should().Be(2, "a venda foi gravada");
    }

    [Fact]
    public async Task CA6_kit_e_servico_nao_avisam_e_o_componente_avisa()
    {
        var kit = await ItemAsync(A, type: ItemType.Finished, kit: true);
        var service = await ItemAsync(A, type: ItemType.Service);
        var component = await ItemAsync(A);
        var location = await LocationAsync(A);
        await ReceiveAsync(A, component, location, 5m);
        var sale = Guid.NewGuid();

        foreach (var notStocked in new[] { kit, service })
        {
            await using var scope = await ScopeAsync(A);
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var refused = await scope.ServiceProvider.GetRequiredService<IStockMovements>().PostAsync(
                new StockPosting(StockMovementType.Issue, notStocked, location, null, -1m, null, StockSources.Sale, sale));
            refused.IsFailure.Should().BeTrue("kit e serviço não têm posição");
        }

        // A venda do kit baixa os componentes (SaleStockConsumer): o componente avisa.
        await InTransactionAsync(A, sp => PostAsync(sp, new StockPosting(StockMovementType.Issue, component, location, null, -2m, null, StockSources.Sale, sale)));
        (await EventsAsync(A, location)).Should().Equal(new StockAvailabilityChanged(component, location), new StockAvailabilityChanged(component, location));
        (await EventsAsync(A, location)).Should().NotContain(e => e.Equals(new StockAvailabilityChanged(kit, location)) || e.Equals(new StockAvailabilityChanged(service, location)));
    }

    [Fact]
    public async Task CA7_e_CA8_so_o_item_com_interessado_e_uma_consulta_por_transacao_em_cache_ate_a_invalidacao()
    {
        var wanted = await ItemAsync(A);
        var other = await ItemAsync(A, wanted: false);
        var location = await LocationAsync(A);

        for (var i = 0; i < 3; i++)
        {
            await InTransactionAsync(A, sp => PostAsync(sp, Receipt(wanted, location, 1m), Receipt(other, location, 1m)));
        }

        (await EventsAsync(A, location)).Should().Equal(Enumerable.Repeat<object>(new StockAvailabilityChanged(wanted, location), 3), "o interesse é por item");
        var calls = Calls.Where(c => c.Items.Contains(other)).ToList();
        calls.Should().ContainSingle("uma consulta na primeira transação; as duas seguintes vêm do cache");
        calls[0].Items.Should().BeEquivalentTo([wanted, other], "todos os itens tocados num lote só");

        // O interessado passa a querer o outro item: dentro da validade, o cache ainda diz "não"; a invalidação pedida por ele faz o item passar a publicar.
        Wanted[other] = 0;
        await InTransactionAsync(A, sp => PostAsync(sp, Receipt(other, location, 1m)));
        (await EventsAsync(A, location)).Should().NotContain(new StockAvailabilityChanged(other, location));
        await using (var scope = await ScopeAsync(A))
        {
            scope.ServiceProvider.GetRequiredService<IStockAvailabilityInterestCache>().Invalidate();
        }

        await InTransactionAsync(A, sp => PostAsync(sp, Receipt(other, location, 1m)));
        (await EventsAsync(A, location)).Should().Contain(new StockAvailabilityChanged(other, location));
        Calls.Count(c => c.Items.Contains(other)).Should().Be(2);
    }

    [Fact]
    public async Task CA9_acima_do_limite_sai_um_aviso_do_local_e_os_outros_locais_seguem_por_posicao()
    {
        var items = await ItemsAsync(A, 300);
        var count = await LocationAsync(A);
        var other = await LocationAsync(A);
        var inventory = Guid.NewGuid();
        await InTransactionAsync(A, sp => PostAsync(sp, items.Select((item, i) =>
                new StockPosting(StockMovementType.Adjustment, item, count, null, 1m, null, StockSources.InventoryCount, inventory, Leg: i + 1))
            .Append(new StockPosting(StockMovementType.Adjustment, items[0], other, null, 1m, null, StockSources.InventoryCount, inventory, Leg: 301)).ToArray()));

        (await EventsAsync(A, count)).Should().Equal(new StockAvailabilityBulkChanged(count));
        (await EventsAsync(A, other)).Should().Equal(new StockAvailabilityChanged(items[0], other));
    }

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task CA9_carga_inventario_de_1000_itens_gera_uma_mensagem()
    {
        var items = await ItemsAsync(A, 1000);
        var location = await LocationAsync(A);
        var inventory = Guid.NewGuid();
        await InTransactionAsync(A, sp => PostAsync(sp, items.Select((item, i) =>
            new StockPosting(StockMovementType.Adjustment, item, location, null, 1m, null, StockSources.InventoryCount, inventory, Leg: i + 1)).ToArray()));
        (await EventsAsync(A, location)).Should().Equal(new StockAvailabilityBulkChanged(location));
    }

    [Fact]
    public async Task CA10_o_tempo_do_movimento_a_entrega_fica_medido_dentro_do_alvo()
    {
        var target = Factory.Services.GetRequiredService<IOptions<StockAvailabilityOptions>>().Value.AvailabilityDispatchTargetSeconds;
        var measured = new ConcurrentBag<double>();
        var tagKeys = new ConcurrentBag<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == OutboxDeliveryMetrics.MeterName && instrument.Name == OutboxDeliveryMetrics.InstrumentName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            var tagList = tags.ToArray();
            if (tagList.Any(t => t.Key == "type" && Equals(t.Value, nameof(StockAvailabilityChanged))) && tagList.Any(t => t.Key == "tenant" && Equals(t.Value, A.Key)))
            {
                foreach (var tag in tagList)
                {
                    tagKeys.Add(tag.Key);
                }

                measured.Add(value);
            }
        });
        listener.Start();

        var item = await ItemAsync(A);
        var location = await LocationAsync(A);
        await ReceiveAsync(A, item, location, 1m);
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(A.Id))!;
        for (var round = 0; round < 50 && measured.IsEmpty; round++)
        {
            await using (var scope = await ScopeAsync(A))
            {
                await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(info);
            }

            if (measured.IsEmpty)
            {
                await Task.Delay(100);
            }
        }

        measured.Should().NotBeEmpty("o despacho mede o intervalo");
        measured.Max().Should().BeLessThan(target, "alvo do movimento à entrega");
        tagKeys.Distinct().Should().BeEquivalentTo(["type", "tenant"], "sem dado de negócio na métrica");
    }

    [Fact]
    public async Task CA12_interessado_com_falha_nao_derruba_o_movimento_e_cada_empresa_tem_a_sua_resposta()
    {
        var failing = await ItemAsync(A);
        Failing[failing] = 0;
        var location = await LocationAsync(A);
        await ReceiveAsync(A, failing, location, 2m);
        (await MovementsAsync(A, location)).Should().Be(1, "a falha (com erro de banco) do interessado não derruba o movimento");
        (await EventsAsync(A, location)).Should().BeEmpty("falha conta como nenhum item");

        // Empresa B, sem interesse, na mesma bateria: a consulta roda no escopo dela e devolve vazio.
        var itemB = await ItemAsync(B);
        var locationB = await LocationAsync(B);
        await ReceiveAsync(B, itemB, locationB, 2m);
        (await EventsAsync(B, locationB)).Should().BeEmpty();
        Calls.Should().Contain(c => c.Tenant == B.Id && c.Items.Contains(itemB));

        // O mesmo item na empresa A (outro banco, outro id) segue publicando: o cache da B não vale para a A.
        var itemA = await ItemAsync(A);
        await ReceiveAsync(A, itemA, location, 1m);
        (await EventsAsync(A, location)).Should().Equal(new StockAvailabilityChanged(itemA, location));
    }

    [Fact]
    public async Task CA13_consumidor_que_rele_o_disponivel_chega_ao_mesmo_resultado_com_entrega_dupla_e_invertida()
    {
        var item = await ItemAsync(A);
        var l1 = await LocationAsync(A);
        var l2 = await LocationAsync(A);
        await ReceiveAsync(A, item, l1, 7m);
        await ReceiveAsync(A, item, l2, 3m);
        var events = (await EventsAsync(A, l1)).Concat(await EventsAsync(A, l2)).Cast<StockAvailabilityChanged>().ToList();

        async Task<Dictionary<(Guid, Guid), decimal>> ConsumeAsync(IEnumerable<StockAvailabilityChanged> delivered)
        {
            await using var scope = await ScopeAsync(A);
            var consumer = new TestConsumer(scope.ServiceProvider.GetRequiredService<IStockBalances>());
            foreach (var e in delivered)
            {
                await consumer.HandleAsync(e);
            }

            return consumer.Published;
        }

        var once = await ConsumeAsync(events);
        var twiceReversed = await ConsumeAsync(events.Concat(events).Reverse());
        twiceReversed.Should().BeEquivalentTo(once);
        once[(item, l1)].Should().Be(7m);
        once[(item, l2)].Should().Be(3m);
    }

    /// <summary>Interessado de teste: quer os itens de <see cref="Wanted"/> só na empresa A; com item de <see cref="Failing"/>, dá erro de banco e lança.</summary>
    private sealed class TestInterest(ITenantContext tenant, TenantDbContext db) : IStockAvailabilityInterest
    {
        public async Task<IReadOnlyCollection<Guid>> WantsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
        {
            var tenantId = tenant.Tenant!.Id;
            Calls.Enqueue((tenantId, itemIds.ToArray()));
            if (itemIds.Any(Failing.ContainsKey))
            {
                await db.Database.ExecuteSqlRawAsync("SELECT 1 / 0", cancellationToken);
            }

            return tenantId == _interestedTenant ? itemIds.Where(Wanted.ContainsKey).ToList() : [];
        }
    }

    /// <summary>Consumidor de teste (CA 13): relê o disponível na fonte; guarda o último valor por posição.</summary>
    private sealed class TestConsumer(IStockBalances balances)
    {
        public Dictionary<(Guid, Guid), decimal> Published { get; } = [];

        public async Task HandleAsync(StockAvailabilityChanged integrationEvent)
        {
            var current = await balances.GetAsync([integrationEvent.ItemId], integrationEvent.LocationId);
            Published[(integrationEvent.ItemId, integrationEvent.LocationId)] = current.SingleOrDefault()?.Available ?? 0m;
        }
    }
}
