using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Infrastructure.PartnerApps;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Identity;

/// <summary>
/// INT-06a-2 (revisão de segurança): a foto dos aplicativos parceiros em memória, sem banco. A última foto boa vale por um tempo quando o catálogo falha,
/// o alerta nunca derruba a foto nem o serviço de recarga, as recargas se agrupam e a recarga periódica também limpa o cache do tenant.
/// </summary>
public class PartnerAppCatalogTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static PartnerAppRecord Record(string clientId, string[]? scopes = null) =>
        new(clientId, "Parceiro " + clientId, AppStatus.Homologated, ["https://" + clientId + ".test/cb"], "https://" + clientId + ".test/iniciar", string.Empty, [],
            scopes ?? ["parties.view"], [], false, []);

    private sealed class FakeStore
    {
        private int _calls;

        public volatile bool Down;

        public TaskCompletionSource? Gate { get; set; }

        public IReadOnlyList<PartnerAppRecord> Records { get; set; } = [Record("parceiro-um")];

        public int Calls => Volatile.Read(ref _calls);

        public async Task<IReadOnlyList<PartnerAppRecord>> LoadAsync()
        {
            Interlocked.Increment(ref _calls);
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return Down ? throw new InvalidOperationException("catálogo fora do ar") : Records;
        }
    }

    private sealed class Store(FakeStore fake) : IPartnerAppStore
    {
        public Task<IReadOnlyList<PartnerAppRecord>> LoadAsync(DateTimeOffset now, CancellationToken cancellationToken = default) => fake.LoadAsync();
    }

    private sealed class FakeAlerts(Func<Exception?> failure) : IAlertSink
    {
        public List<Alert> Raised { get; } = [];

        public Task RaiseAsync(Alert alert, CancellationToken cancellationToken = default)
        {
            if (failure() is { } ex)
            {
                return Task.FromException(ex);
            }

            Raised.Add(alert);
            return Task.CompletedTask;
        }
    }

    private sealed class CountingResolver : ITenantResolver
    {
        private int _invalidations;

        public int Invalidations => Volatile.Read(ref _invalidations);

        public Task<ResolvedTenant?> ResolveByHostAsync(string host, CancellationToken cancellationToken = default) => Task.FromResult<ResolvedTenant?>(null);

        public Task<ResolvedTenant?> FindByIdAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.FromResult<ResolvedTenant?>(null);

        public void Invalidate() => Interlocked.Increment(ref _invalidations);
    }

    private static CatalogPartnerAppCatalog Catalog(FakeStore store, IAlertSink alerts, TimeProvider clock, TimeSpan? grace = null)
    {
        var services = new ServiceCollection();
        services.AddScoped<IPartnerAppStore>(_ => new Store(store));
        var provider = services.BuildServiceProvider();
        return new CatalogPartnerAppCatalog(provider.GetRequiredService<IServiceScopeFactory>(), alerts, clock,
            Options.Create(new PartnerAppCatalogOptions { StaleGrace = grace ?? TimeSpan.FromMinutes(2) }), NullLogger<CatalogPartnerAppCatalog>.Instance);
    }

    [Fact]
    public async Task Falha_de_leitura_mantem_a_ultima_foto_boa_pela_tolerancia_e_depois_esvazia()
    {
        var store = new FakeStore();
        var clock = new ManualClock();
        using var catalog = Catalog(store, new FakeAlerts(() => null), clock);
        await catalog.RefreshAsync();
        catalog.Current.Select(a => a.ClientId).Should().Equal(["parceiro-um"]);

        // Catálogo fora do ar: a foto boa segue (inclusive a situação e os escopos), dentro dos 2 min desde a última carga boa.
        store.Down = true;
        clock.Now = Start.AddSeconds(30);
        await catalog.RefreshAsync();
        catalog.Current.Select(a => a.ClientId).Should().Equal(["parceiro-um"]);
        clock.Now = Start.AddSeconds(119);
        await catalog.RefreshAsync();
        catalog.Current.Should().ContainSingle();

        // Passou a tolerância sem carga boa: falha fechada.
        clock.Now = Start.AddMinutes(2);
        await catalog.RefreshAsync();
        catalog.Current.Should().BeEmpty();

        // A carga boa seguinte publica de novo; a tolerância conta dela.
        store.Down = false;
        store.Records = [Record("parceiro-um"), Record("parceiro-dois")];
        clock.Now = Start.AddMinutes(3);
        await catalog.RefreshAsync();
        catalog.Current.Should().HaveCount(2);
        store.Down = true;
        clock.Now = Start.AddMinutes(4);
        await catalog.RefreshAsync();
        catalog.Current.Should().HaveCount(2);
    }

    [Fact]
    public async Task Sem_carga_boa_anterior_a_falha_deixa_a_foto_vazia()
    {
        var store = new FakeStore { Down = true };
        using var catalog = Catalog(store, new FakeAlerts(() => null), new ManualClock());
        await catalog.RefreshAsync();
        catalog.Current.Should().BeEmpty();
    }

    [Fact]
    public async Task Descarte_duplo_do_conteiner_nao_lanca_e_recarga_depois_dele_nao_lanca()
    {
        var catalog = Catalog(new FakeStore(), new FakeAlerts(() => null), new ManualClock());
        catalog.Dispose();
        catalog.Invoking(c => c.Dispose()).Should().NotThrow("o contêiner descarta pelo registro concreto e pela interface");
        await catalog.Invoking(c => c.RefreshAsync()).Should().NotThrowAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Alerta_que_falha_nao_esvazia_a_foto_nem_lanca_e_sai_na_proxima_carga(bool cancelled)
    {
        var store = new FakeStore { Records = [Record("parceiro-um", ["parties.view", "settings.edit"])] };
        var failing = true;
        var alerts = new FakeAlerts(() => failing ? cancelled ? new TaskCanceledException("alerta cancelado") : new InvalidOperationException("alerta fora do ar") : null);
        using var catalog = Catalog(store, alerts, new ManualClock());

        await catalog.Invoking(c => c.RefreshAsync()).Should().NotThrowAsync();
        catalog.Current.Select(a => a.ClientId).Should().Equal(["parceiro-um"], "a foto publicada não depende do alerta");
        alerts.Raised.Should().BeEmpty();

        failing = false;
        await catalog.RefreshAsync();
        alerts.Raised.Should().ContainSingle("o alerta que falhou sai na carga seguinte").Which.Kind.Should().Be(AlertKinds.PartnerAppDefinition);
        await catalog.RefreshAsync();
        alerts.Raised.Should().ContainSingle("uma vez por mudança");
    }

    [Fact]
    public async Task So_o_cancelamento_do_proprio_chamador_sobe()
    {
        var store = new FakeStore { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var catalog = Catalog(store, new FakeAlerts(() => null), new ManualClock());
        using var cts = new CancellationTokenSource();
        var waiting = catalog.RefreshAsync(cts.Token);
        await cts.CancelAsync();
        await waiting.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();

        // A carga em si não foi cancelada: termina e publica para os outros.
        var other = catalog.RefreshAsync();
        store.Gate.SetResult();
        await other;
        catalog.Current.Should().ContainSingle();
    }

    [Fact]
    public async Task Recargas_simultaneas_se_agrupam_em_no_maximo_uma_pendente()
    {
        var store = new FakeStore { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var catalog = Catalog(store, new FakeAlerts(() => null), new ManualClock());
        var first = catalog.RefreshAsync();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (store.Calls == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        store.Calls.Should().Be(1, "a primeira começou e está lendo o catálogo");
        var queued = Enumerable.Range(0, 20).Select(_ => catalog.RefreshAsync()).ToList();
        store.Gate.SetResult();
        await first;
        await Task.WhenAll(queued);
        store.Calls.Should().Be(2, "a que estava rodando e uma só pendente para as 20 que chegaram durante ela");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recarga_periodica_sobrevive_ao_alerta_que_falha_e_limpa_o_cache_do_tenant(bool cancelled)
    {
        var store = new FakeStore { Records = [Record("parceiro-um", ["parties.view", "settings.edit"])] };
        var alerts = new FakeAlerts(() => cancelled ? new TaskCanceledException("alerta cancelado") : new InvalidOperationException("alerta fora do ar"));
        using var catalog = Catalog(store, alerts, new ManualClock());
        var resolver = new CountingResolver();
        using var refresher = new PartnerAppRefresher(catalog, resolver, TimeProvider.System, NullLogger<PartnerAppRefresher>.Instance);
        await refresher.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (resolver.Invalidations == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            resolver.Invalidations.Should().BeGreaterThan(0, "a liberação por empresa vale em até 30 s mesmo sem o NOTIFY");
            catalog.Current.Should().ContainSingle();
            refresher.ExecuteTask!.IsCompleted.Should().BeFalse("o alerta que falha não derruba o serviço (nem o host)");
        }
        finally
        {
            await refresher.StopAsync(CancellationToken.None);
        }
    }
}
