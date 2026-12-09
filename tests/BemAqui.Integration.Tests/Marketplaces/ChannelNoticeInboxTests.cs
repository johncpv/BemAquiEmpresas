using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Notices;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Chaves do host da classe: a empresa cujo banco "está fora" na entrega (CA 13).</summary>
public sealed class NoticeFaults
{
    private int _routeScopes;

    public Guid? FailingTenant { get; set; }

    /// <summary>Escopos de empresa abertos durante uma requisição ao host de integrações (CA 4: tem que ser zero).</summary>
    public int RouteScopes => Volatile.Read(ref _routeScopes);

    public void RouteScope() => Interlocked.Increment(ref _routeScopes);
}

/// <summary>Reconsulta de teste: o tópico <c>order</c> pede reconsulta do tipo <c>order</c> (CA 16); a entrega só conta.</summary>
public sealed class CountingNoticeSink : IChannelNoticeSink
{
    private int _delivered;

    public int Delivered => Volatile.Read(ref _delivered);

    public string? ReconsultKind(string channel, string topic) => topic == ChannelNoticeTopics.Order ? "order" : null;

    public Task<WebhookHandling> DeliverAsync(ChannelNoticeDelivery notice, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _delivered);
        return Task.FromResult(WebhookHandling.Processed());
    }
}

/// <summary>
/// MKT-00c2: a rota anônima de avisos no host de integrações, a caixa de entrada do catálogo, a entrega ao banco da empresa dona e a leitura própria do módulo.
/// Recusas por forma (405, 415, 413, 404, 429), a mesma resposta e o mesmo tempo para todo aviso, só os quatro campos guardados, o log sem dado do aviso,
/// a repetição, o roteamento só pelo índice, o banco fora (tenta de novo), a empresa suspensa, as situações da conta, o recurso negado, o IDOR e o expurgo.
/// </summary>
public class ChannelNoticeInboxTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string IntegrationsHost = "integracoes.bemaquiapp.com.br";
    private const int MinimumMs = 150;

    private readonly MarketplacesHarness _h = new(tenancy, nameof(ChannelNoticeInboxTests), releaseModules: true, b => Notices(b, tenancy, perSource: 10_000, perSeller: 10_000));

    /// <summary>Limites baixos (CA 9): 4 avisos por origem e 1 por vendedor por minuto.</summary>
    private readonly MarketplacesHarness _limited = new(tenancy, nameof(ChannelNoticeInboxTests) + "-limite", releaseModules: true, b => Notices(b, tenancy, perSource: 4, perSeller: 1));

    /// <summary>Teto global baixo da caixa de entrada (M2b): 2 linhas pendentes.</summary>
    private readonly MarketplacesHarness _capped = new(tenancy, nameof(ChannelNoticeInboxTests) + "-teto", releaseModules: true, b =>
    {
        Notices(b, tenancy, perSource: 10_000, perSeller: 10_000);
        b.UseSetting("Marketplaces:Notices:MaxPendingInbox", "2");
    });

    /// <summary>Recepção desligada (padrão): a rota não existe em host nenhum.</summary>
    private readonly MarketplacesHarness _off = new(tenancy, nameof(ChannelNoticeInboxTests) + "-desligada", releaseModules: true);

    private static void Notices(IWebHostBuilder builder, TenancyFixture tenancy, int perSource, int perSeller)
    {
        builder.UseSetting("Marketplaces:Notices:Enabled", "true");
        builder.UseSetting("Marketplaces:Notices:MinResponseMilliseconds", MinimumMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Marketplaces:Notices:PerSourcePerMinute", perSource.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("Marketplaces:Notices:PerSellerPerMinute", perSeller.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureTestServices(s =>
        {
            var faults = tenancy.State<NoticeFaults>();
            s.AddSingleton<ITenantScopeFactory>(sp => new FailingScopes(ActivatorUtilities.CreateInstance<TenantScopeFactory>(sp), sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>(), faults));
            s.RemoveAll<IChannelNoticeSink>();
            s.AddSingleton<IChannelNoticeSink>(tenancy.State<CountingNoticeSink>());
            s.RemoveAll<Hangfire.IBackgroundJobClient>();
            s.AddSingleton<Hangfire.IBackgroundJobClient>(tenancy.State<BemAqui.Integration.Tests.Messaging.CapturingJobClient>());
        });
    }

    private sealed class FailingScopes(ITenantScopeFactory inner, Microsoft.AspNetCore.Http.IHttpContextAccessor http, NoticeFaults faults) : ITenantScopeFactory
    {
        public Task<AsyncServiceScope> CreateScopeAsync(TenantInfo tenant, CancellationToken cancellationToken = default)
        {
            if (string.Equals(http.HttpContext?.Request.Host.Host, IntegrationsHost, StringComparison.OrdinalIgnoreCase))
            {
                faults.RouteScope();
            }

            return faults.FailingTenant == tenant.Id
                ? throw new TimeoutException("banco da empresa fora (teste)")
                : inner.CreateScopeAsync(tenant, cancellationToken);
        }
    }

    private static string Seller() => "S" + Guid.NewGuid().ToString("N")[..12];

    private static string Resource() => Random.Shared.NextInt64(1, 999_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Body(string seller, string resource, string topic = "orders", string app = "cliente-test") =>
        JsonSerializer.Serialize(new { user_id = seller, application_id = app, topic, resource = "/" + topic + "/" + resource });

    private static HttpClient ClientFor(WebApplicationFactory<Program> factory, string host = IntegrationsHost)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        client.DefaultRequestHeaders.Host = host;
        return client;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string body, string channel = MarketplacesHarness.TestChannel, string contentType = "application/json") =>
        client.PostAsync("/webhooks/" + channel, new StringContent(body, Encoding.UTF8, contentType));

    private async Task ReadyAsync(MarketplacesHarness? harness = null)
    {
        harness ??= _h;
        await harness.ReadyAsync();
        await harness.AppAsync(MarketplacesHarness.TestChannel, MarketplaceAppStatus.Active);

        // O canal sem PKCE só aceita aviso de uma faixa de documentação (origens confiáveis no catálogo, MKT-00c3): o servidor de teste não tem endereço de
        // origem, então todo aviso dele é descartado.
        await harness.WithCatalogAsync(async db =>
        {
            if (!await db.MarketplaceNoticeSources.AnyAsync(s => s.Channel == MarketplacesHarness.NoPkceChannel))
            {
                db.MarketplaceNoticeSources.Add(new MarketplaceNoticeSourceList
                {
                    Channel = MarketplacesHarness.NoPkceChannel, Entries = ["198.51.100.0/24"], CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
                });
                await db.SaveChangesAsync();
            }

            return 0;
        });
        harness.Factory.Services.GetRequiredService<MarketplaceNoticeSourceCache>().Invalidate();
    }

    /// <summary>Conta do canal de teste na empresa, com a linha do índice do catálogo (como a conexão grava).</summary>
    private async Task<Guid> AccountAsync(Tenant tenant, string seller, Action<ChannelAccount>? change = null, MarketplacesHarness? harness = null)
    {
        harness ??= _h;
        var id = await harness.WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(MarketplacesHarness.TestChannel, seller, "Loja Teste", null, DateTimeOffset.UtcNow).Value;
            // MKT-00j1: o aviso de pedido só segue para a reconsulta com "Importar pedidos" ligada (desligada, fica "Importação desligada").
            account.SetImportOrders(true, Guid.NewGuid(), DateTimeOffset.UtcNow);
            change?.Invoke(account);
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        await harness.WithCatalogAsync(async db =>
        {
            db.MarketplaceSellerIndex.Add(new MarketplaceSellerIndexEntry
            {
                Channel = MarketplacesHarness.TestChannel, SellerId = seller, TenantId = tenant.Id, AccountId = id,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        return id;
    }

    private Task<List<MarketplaceNoticeInboxEntry>> InboxAsync(string seller, MarketplacesHarness? harness = null) =>
        (harness ?? _h).WithCatalogAsync(db => db.MarketplaceNoticeInbox.AsNoTracking().Where(e => e.SellerId == seller).OrderBy(e => e.ReceivedAt).ToListAsync());

    private async Task<NoticeDeliveryRun> DeliverAsync()
    {
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MarketplaceNoticeDelivery>().RunAsync();
    }

    private Task<WebhookEvent?> EventAsync(Tenant tenant, Guid inboxId) =>
        _h.WithDbAsync(tenant, db => db.WebhookEvents.AsNoTracking().FirstOrDefaultAsync(e => e.ExternalId == MarketplaceNoticeDelivery.ExternalIdPrefix + inboxId.ToString("N")));

    private async Task<WebhookEvent> ProcessAsync(Tenant tenant, Guid eventId)
    {
        var job = ActivatorUtilities.CreateInstance<ProcessWebhookEventJob>(_h.Factory.Services);
        await job.ExecuteAsync(tenant.Id, new WebhookEventJobArgs(eventId), CancellationToken.None);
        return (await _h.WithDbAsync(tenant, db => db.WebhookEvents.AsNoTracking().SingleAsync(e => e.Id == eventId)))!;
    }

    /// <summary>Recebe, entrega e processa um aviso de pedido; devolve o evento final na empresa.</summary>
    private async Task<WebhookEvent> RoundTripAsync(Tenant tenant, string seller, string resource)
    {
        (await PostAsync(ClientFor(_h.Factory), Body(seller, resource))).StatusCode.Should().Be(HttpStatusCode.OK);
        var entry = (await InboxAsync(seller)).Single(e => e.ResourceId == resource);
        await DeliverAsync();
        var evt = await EventAsync(tenant, entry.Id);
        evt.Should().NotBeNull("o aviso do vendedor ativo é entregue à empresa dona");
        return await ProcessAsync(tenant, evt!.Id);
    }

    // ---- CA 5: recusas por forma, sem tocar no catálogo.

    [Fact]
    public async Task Recusas_por_forma_405_415_413_e_404_fora_do_host_ou_do_caminho()
    {
        await ReadyAsync();
        var client = ClientFor(_h.Factory);

        var get = await client.GetAsync("/webhooks/" + MarketplacesHarness.TestChannel);
        get.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        get.Content.Headers.Allow.Should().Contain("POST");

        (await PostAsync(client, "{}", contentType: "text/plain")).StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        (await PostAsync(client, "{\"x\":\"" + new string('a', WebhookOptions.MaxBodyBytes + 10) + "\"}")).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        (await client.PostAsync("/webhooks/test/abc", new StringContent("{}", Encoding.UTF8, "application/json"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync("/health/live")).StatusCode.Should().Be(HttpStatusCode.NotFound, "no host de integrações só existem as rotas dele");

        // A rota de avisos não existe no host da empresa nem no da plataforma.
        await _h.EnsurePlatformHostAsync(tenancy.TenantA);
        (await PostAsync(ClientFor(_h.Factory, MarketplacesHarness.PlatformHostOf(tenancy.TenantA)), Body(Seller(), Resource()))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PostAsync(ClientFor(_h.Factory, "plataforma.bemaquiapp.com.br"), Body(Seller(), Resource()))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Recepcao_desligada_a_rota_nao_existe()
    {
        await _off.ReadyAsync();
        var seller = Seller();
        (await PostAsync(ClientFor(_off.Factory), Body(seller, Resource()))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await InboxAsync(seller, _off)).Should().BeEmpty();
    }

    // ---- CA 6 e 7: a mesma resposta e o mesmo tempo para todo aviso; só os quatro campos guardados; log sem dado do aviso.

    [Fact]
    public async Task Todo_aviso_tem_a_mesma_resposta_e_o_mesmo_tempo_minimo()
    {
        await ReadyAsync();
        var client = ClientFor(_h.Factory);
        var seller = Seller();
        await AccountAsync(tenancy.TenantA, seller);
        var resource = Resource();

        var cases = new (string Name, string Channel, string Body)[]
        {
            ("aceito", MarketplacesHarness.TestChannel, Body(seller, resource)),
            ("repetido", MarketplacesHarness.TestChannel, Body(seller, resource)),
            ("canal desconhecido", "naoexiste", Body(seller, Resource())),
            ("ilegível", MarketplacesHarness.TestChannel, "{\"topic\":\"orders\"}"),
            ("recurso malicioso", MarketplacesHarness.TestChannel, Body(seller, "../../admin")),
            ("outro aplicativo", MarketplacesHarness.TestChannel, Body(seller, Resource(), app: "cliente-de-outro")),
            ("vendedor desconhecido", MarketplacesHarness.TestChannel, Body(Seller(), Resource())),
            ("origem fora da lista", MarketplacesHarness.NoPkceChannel, Body(seller, Resource())),
        };

        foreach (var (name, channel, body) in cases)
        {
            var watch = Stopwatch.StartNew();
            var response = await PostAsync(client, body, channel);
            watch.Stop();
            response.StatusCode.Should().Be(HttpStatusCode.OK, name);
            (await response.Content.ReadAsByteArrayAsync()).Should().BeEmpty(name);
            response.Headers.Contains("Set-Cookie").Should().BeFalse(name);
            watch.ElapsedMilliseconds.Should().BeGreaterThanOrEqualTo(MinimumMs - 20, name + ": a resposta só sai depois do tempo mínimo");
        }

        tenancy.State<NoticeFaults>().RouteScopes.Should().Be(0, "a rota não abre banco de empresa (S-3)");
        var rows = await InboxAsync(seller);
        rows.Should().ContainSingle("o repetido antes da entrega vira a mesma linha; os descartados não gravam nada");
        rows[0].Should().BeEquivalentTo(new { Channel = MarketplacesHarness.TestChannel, SellerId = seller, Topic = ChannelNoticeTopics.Order, ResourceId = resource, Status = MarketplaceNoticeStatus.Pending },
            o => o.ExcludingMissingMembers());
    }

    [Fact]
    public async Task Log_da_recepcao_e_da_entrega_nao_tem_vendedor_recurso_nem_corpo()
    {
        await ReadyAsync();
        var seller = "SCANARIO" + Guid.NewGuid().ToString("N")[..10];
        var resource = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await AccountAsync(tenancy.TenantA, seller);
        var evt = await RoundTripAsync(tenancy.TenantA, seller, resource);
        evt.Status.Should().Be(WebhookEventStatus.Processed);

        // Descartado também não deixa rastro do corpo.
        await PostAsync(ClientFor(_h.Factory), "{\"user_id\":\"" + seller + "\",\"topic\":\"orders\",\"resource\":\"/orders/x" + resource + "\"}");

        var logs = _h.RenderedLogs();
        logs.Should().NotContain(seller).And.NotContain(resource);
    }

    // ---- CA 14: entrega só pelo índice, ao banco da empresa dona; dois tenants isolados; o handler confere a conta.

    [Fact]
    public async Task Aviso_vai_so_para_a_empresa_dona_do_vendedor_e_o_conteudo_e_so_os_quatro_campos()
    {
        await ReadyAsync();
        var sellerA = Seller();
        var sellerB = Seller();
        var accountA = await AccountAsync(tenancy.TenantA, sellerA);
        var accountB = await AccountAsync(tenancy.TenantB, sellerB);
        var resource = Resource();

        var evtB = await RoundTripAsync(tenancy.TenantB, sellerB, resource);
        evtB.ScopeId.Should().Be(accountB);
        evtB.Provider.Should().Be(MarketplacesHarness.TestChannel);
        evtB.EventType.Should().Be(ChannelNoticeTopics.Order);
        evtB.Status.Should().Be(WebhookEventStatus.Processed);
        var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(evtB.Payload!)!;
        fields.Keys.Should().BeEquivalentTo("noticeId", "channel", "sellerId", "topic", "resourceId");
        fields["sellerId"].Should().Be(sellerB);

        (await _h.WithDbAsync(tenancy.TenantA, db => db.WebhookEvents.AnyAsync(e => e.ScopeId == accountB))).Should().BeFalse("a outra empresa não recebe nada");
        (await InboxAsync(sellerB)).Single().Status.Should().Be(MarketplaceNoticeStatus.Delivered);

        var evtA = await RoundTripAsync(tenancy.TenantA, sellerA, resource);
        evtA.ScopeId.Should().Be(accountA, "o mesmo recurso de vendedores diferentes vai a cada dona");
    }

    [Fact]
    public async Task Aviso_repetido_depois_da_entrega_vira_outro_evento_e_a_entrega_nao_duplica()
    {
        await ReadyAsync();
        var seller = Seller();
        var account = await AccountAsync(tenancy.TenantA, seller);
        var resource = Resource();
        await RoundTripAsync(tenancy.TenantA, seller, resource);

        (await DeliverAsync()).Delivered.Should().Be(0, "nada pendente: a segunda rodada não entrega de novo");
        (await _h.WithDbAsync(tenancy.TenantA, db => db.WebhookEvents.CountAsync(e => e.ScopeId == account))).Should().Be(1);
    }

    [Fact]
    public async Task Vendedor_desconhecido_ou_inativo_e_descartado_sem_abrir_banco_de_empresa()
    {
        await ReadyAsync();
        var unknown = Seller();
        var inactive = Seller();
        await AccountAsync(tenancy.TenantA, inactive);
        await _h.WithCatalogAsync(async db =>
        {
            var row = await db.MarketplaceSellerIndex.SingleAsync(s => s.SellerId == inactive);
            row.Status = MarketplaceSellerStatus.Inactive;
            return await db.SaveChangesAsync();
        });

        var client = ClientFor(_h.Factory);
        await PostAsync(client, Body(unknown, Resource()));
        await PostAsync(client, Body(inactive, Resource()));
        await DeliverAsync();

        foreach (var seller in new[] { unknown, inactive })
        {
            var row = (await InboxAsync(seller)).Single();
            row.Status.Should().Be(MarketplaceNoticeStatus.Discarded);
            row.Reason.Should().Be(NoticeDiscardReasons.UnknownSeller);
            row.ProcessedAt.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task Empresa_suspensa_descarta_e_banco_fora_tenta_de_novo_sem_perder()
    {
        await ReadyAsync();
        var suspended = Seller();
        var down = Seller();
        await AccountAsync(tenancy.TenantB, suspended);
        await AccountAsync(tenancy.TenantA, down);
        var client = ClientFor(_h.Factory);

        // Banco da empresa A fora: o aviso fica pendente, com espera crescente.
        tenancy.State<NoticeFaults>().FailingTenant = tenancy.TenantA.Id;
        try
        {
            await PostAsync(client, Body(down, Resource()));
            await DeliverAsync();
        }
        finally
        {
            tenancy.State<NoticeFaults>().FailingTenant = null;
        }

        var pending = (await InboxAsync(down)).Single();
        pending.Status.Should().Be(MarketplaceNoticeStatus.Pending);
        pending.Attempts.Should().Be(1);
        pending.NextAttemptAt.Should().BeAfter(DateTimeOffset.UtcNow.AddSeconds(20));

        await _h.WithCatalogAsync(db => db.MarketplaceNoticeInbox.Where(e => e.Id == pending.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1))));
        await DeliverAsync();
        (await InboxAsync(down)).Single().Status.Should().Be(MarketplaceNoticeStatus.Delivered, "o banco voltou: entregue");
        (await EventAsync(tenancy.TenantA, pending.Id)).Should().NotBeNull();

        // Empresa B suspensa: descartado.
        await SetStatusAsync(tenancy.TenantB, TenantLifecycle.Suspended);
        try
        {
            await PostAsync(client, Body(suspended, Resource()));
            await DeliverAsync();
        }
        finally
        {
            await SetStatusAsync(tenancy.TenantB, TenantLifecycle.Active);
        }

        var discarded = (await InboxAsync(suspended)).Single();
        discarded.Status.Should().Be(MarketplaceNoticeStatus.Discarded);
        discarded.Reason.Should().Be(NoticeDiscardReasons.TenantInactive);
    }

    // ---- Revisão de segurança: B1, M2b e M3a.

    [Fact]
    public async Task Entrega_que_falha_sempre_e_descartada_na_ultima_tentativa_com_o_motivo_max_attempts()
    {
        await ReadyAsync();
        var seller = Seller();
        await AccountAsync(tenancy.TenantA, seller);
        await PostAsync(ClientFor(_h.Factory), Body(seller, Resource()));
        await _h.WithCatalogAsync(db => db.MarketplaceNoticeInbox.Where(e => e.SellerId == seller)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Attempts, 23)));

        tenancy.State<NoticeFaults>().FailingTenant = tenancy.TenantA.Id;
        try
        {
            await DeliverAsync();
        }
        finally
        {
            tenancy.State<NoticeFaults>().FailingTenant = null;
        }

        var row = (await InboxAsync(seller)).Single();
        row.Status.Should().Be(MarketplaceNoticeStatus.Discarded);
        row.Reason.Should().Be(NoticeDiscardReasons.MaxAttempts);
    }

    [Fact]
    public async Task Disjuntor_da_empresa_adia_as_outras_linhas_dela_na_rodada_sem_gastar_tentativa()
    {
        await ReadyAsync();
        var first = Seller();
        var second = Seller();
        await AccountAsync(tenancy.TenantA, first);
        await AccountAsync(tenancy.TenantA, second);
        var client = ClientFor(_h.Factory);
        await PostAsync(client, Body(first, Resource()));
        await Task.Delay(20);
        await PostAsync(client, Body(second, Resource()));
        // A caixa é compartilhada com os outros testes da classe: a rodada precisa começar pelas duas linhas.
        await _h.WithCatalogAsync(db => db.MarketplaceNoticeInbox.Where(e => e.Status == MarketplaceNoticeStatus.Pending && e.SellerId != first && e.SellerId != second)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.NextAttemptAt, DateTimeOffset.UtcNow.AddDays(1))));

        tenancy.State<NoticeFaults>().FailingTenant = tenancy.TenantA.Id;
        try
        {
            await DeliverAsync();
        }
        finally
        {
            tenancy.State<NoticeFaults>().FailingTenant = null;
        }

        var one = (await InboxAsync(first)).Single();
        var two = (await InboxAsync(second)).Single();
        one.Status.Should().Be(MarketplaceNoticeStatus.Pending);
        two.Status.Should().Be(MarketplaceNoticeStatus.Pending);
        one.Attempts.Should().Be(1, "a primeira entrega falhou de verdade");
        two.Attempts.Should().Be(0, "a segunda nem foi tentada: o disjuntor da empresa estava aberto");
        two.NextAttemptAt.Should().BeAfter(DateTimeOffset.UtcNow.AddSeconds(10));
    }

    [Fact]
    public async Task Caixa_de_entrada_cheia_nao_grava_e_a_resposta_e_a_mesma()
    {
        await ReadyAsync(_capped);
        var filler = Seller();
        await _capped.WithCatalogAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.MarketplaceNoticeInbox.AddRange(
                new MarketplaceNoticeInboxEntry { Channel = "test", SellerId = filler, Topic = "order", ResourceId = "1", ReceivedAt = now, NextAttemptAt = now.AddDays(1) },
                new MarketplaceNoticeInboxEntry { Channel = "test", SellerId = filler, Topic = "order", ResourceId = "2", ReceivedAt = now, NextAttemptAt = now.AddDays(1) });
            return await db.SaveChangesAsync();
        });

        var seller = Seller();
        (await PostAsync(ClientFor(_capped.Factory), Body(seller, Resource()))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await InboxAsync(seller, _capped)).Should().BeEmpty("com a caixa no teto, o aviso não é gravado");
    }

    private async Task SetStatusAsync(Tenant tenant, TenantLifecycle status)
    {
        await _h.WithCatalogAsync(db => db.Tenants.Where(t => t.Id == tenant.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.Status, status)));
        _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    // ---- CA 15 e 16: situação da conta e recurso negado há pouco.

    [Fact]
    public async Task Conta_pausada_vencida_ou_desconectada_ignora_com_o_motivo()
    {
        await ReadyAsync();
        var cases = new (Action<ChannelAccount> Change, string Reason)[]
        {
            (a => a.Pause(Guid.CreateVersion7(), DateTimeOffset.UtcNow), ChannelNoticeHandler.AccountPaused),
            (a => a.MarkAccessExpired("teste"), ChannelNoticeHandler.AccountExpired),
            (a => a.Disconnect(Guid.CreateVersion7(), DateTimeOffset.UtcNow), ChannelNoticeHandler.AccountDisconnected),
        };

        foreach (var (change, reason) in cases)
        {
            var seller = Seller();
            await AccountAsync(tenancy.TenantA, seller, change);
            var evt = await RoundTripAsync(tenancy.TenantA, seller, Resource());
            evt.Status.Should().Be(WebhookEventStatus.Ignored, reason);
            evt.LastError.Should().Be(reason);
        }
    }

    [Fact]
    public async Task Recurso_negado_ha_pouco_nao_gera_outra_reconsulta()
    {
        await ReadyAsync();
        var seller = Seller();
        var account = await AccountAsync(tenancy.TenantA, seller);
        var resource = Resource();
        await using (var scope = await _h.ScopeAsync(tenancy.TenantA))
        {
            await scope.ServiceProvider.GetRequiredService<IDeniedResourceMemory>().RememberAsync(account, "order", resource);
        }

        var sink = tenancy.State<CountingNoticeSink>();
        var before = sink.Delivered;
        var evt = await RoundTripAsync(tenancy.TenantA, seller, resource);
        evt.Status.Should().Be(WebhookEventStatus.Ignored);
        evt.LastError.Should().Be(ChannelNoticeHandler.DeniedRecently);
        sink.Delivered.Should().Be(before);

        // Na outra empresa, o mesmo recurso segue normal (a memória é por empresa).
        var otherSeller = Seller();
        await AccountAsync(tenancy.TenantB, otherSeller);
        (await RoundTripAsync(tenancy.TenantB, otherSeller, resource)).Status.Should().Be(WebhookEventStatus.Processed);
        sink.Delivered.Should().Be(before + 1);
    }

    // ---- CA 9: limite por origem (429) e por vendedor (descarte silencioso).

    [Fact]
    public async Task Limite_por_vendedor_descarta_e_limite_por_origem_responde_429()
    {
        await ReadyAsync(_limited);
        var client = ClientFor(_limited.Factory);
        var seller = Seller();

        (await PostAsync(client, Body(seller, Resource()))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PostAsync(client, Body(seller, Resource()))).StatusCode.Should().Be(HttpStatusCode.OK, "acima do limite do vendedor, a resposta é a mesma");
        (await InboxAsync(seller, _limited)).Should().ContainSingle("o segundo aviso do vendedor no minuto é descartado");

        HttpResponseMessage? last = null;
        for (var i = 0; i < 4; i++)
        {
            last = await PostAsync(client, Body(Seller(), Resource()));
        }

        last!.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    // ---- CA 20: leitura própria do módulo, IDOR e "Processar de novo".

    [Fact]
    public async Task Avisos_da_conta_so_da_propria_empresa_sem_corpo()
    {
        await ReadyAsync();
        var seller = Seller();
        var account = await AccountAsync(tenancy.TenantA, seller);
        var resource = Resource();
        await RoundTripAsync(tenancy.TenantA, seller, resource);

        var (_, ownerA) = await _h.OwnerAsync(tenancy.TenantA);
        var response = await ownerA.GetAsync($"/api/v1/marketplaces/accounts/{account}/notices");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var page = JsonDocument.Parse(text).RootElement;
        var item = page.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("subject").GetString().Should().Be(ChannelNoticeTopics.Order);
        item.GetProperty("resourceId").GetString().Should().Be(resource);
        item.GetProperty("status").GetString().Should().Be(nameof(WebhookEventStatus.Processed));
        item.GetProperty("stalled").GetBoolean().Should().BeFalse();
        text.Should().NotContain(seller, "o vendedor não vai à tela");

        var (_, ownerB) = await _h.OwnerAsync(tenancy.TenantB);
        (await ownerB.GetAsync($"/api/v1/marketplaces/accounts/{account}/notices")).StatusCode.Should().Be(HttpStatusCode.NotFound, "conta de outra empresa é 404");
        (await ownerB.PostAsync($"/api/v1/marketplaces/accounts/{account}/notices/{item.GetProperty("id").GetGuid()}/reprocess", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Só o aviso parado pode ser processado de novo.
        (await ownerA.PostAsync($"/api/v1/marketplaces/accounts/{account}/notices/{item.GetProperty("id").GetGuid()}/reprocess", null))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Aviso_parado_e_processado_de_novo_com_auditoria()
    {
        await ReadyAsync();
        var seller = Seller();
        var account = await AccountAsync(tenancy.TenantA, seller);
        var evt = await RoundTripAsync(tenancy.TenantA, seller, Resource());
        await _h.WithDbAsync(tenancy.TenantA, db => db.WebhookEvents.Where(e => e.Id == evt.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, WebhookEventStatus.DeadLettered).SetProperty(e => e.LastError, "Falha (teste)")));

        var (_, owner) = await _h.OwnerAsync(tenancy.TenantA);
        var list = JsonDocument.Parse(await owner.GetStringAsync($"/api/v1/marketplaces/accounts/{account}/notices")).RootElement;
        list.GetProperty("items").EnumerateArray().Single().GetProperty("stalled").GetBoolean().Should().BeTrue();

        var response = await owner.PostAsync($"/api/v1/marketplaces/accounts/{account}/notices/{evt.Id}/reprocess", null);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        (await _h.WithDbAsync(tenancy.TenantA, db => db.WebhookEvents.AsNoTracking().SingleAsync(e => e.Id == evt.Id))).Status.Should().Be(WebhookEventStatus.Received);
    }

    // ---- CA 19: retenção da caixa de entrada.

    [Fact]
    public async Task Expurgo_apaga_so_o_processado_antigo_e_nunca_o_pendente()
    {
        await ReadyAsync();
        var seller = Seller();
        var old = DateTimeOffset.UtcNow.AddDays(-8);
        await _h.WithCatalogAsync(async db =>
        {
            db.MarketplaceNoticeInbox.AddRange(
                new MarketplaceNoticeInboxEntry { Channel = "test", SellerId = seller, Topic = "order", ResourceId = "1", ReceivedAt = old, Status = MarketplaceNoticeStatus.Delivered, ProcessedAt = old, NextAttemptAt = old },
                new MarketplaceNoticeInboxEntry { Channel = "test", SellerId = seller, Topic = "order", ResourceId = "2", ReceivedAt = old, Status = MarketplaceNoticeStatus.Discarded, ProcessedAt = old, NextAttemptAt = old, Reason = NoticeDiscardReasons.UnknownSeller },
                new MarketplaceNoticeInboxEntry { Channel = "test", SellerId = seller, Topic = "order", ResourceId = "3", ReceivedAt = old, Status = MarketplaceNoticeStatus.Delivered, ProcessedAt = DateTimeOffset.UtcNow, NextAttemptAt = old },
                new MarketplaceNoticeInboxEntry { Channel = "test", SellerId = seller, Topic = "order", ResourceId = "4", ReceivedAt = old, Status = MarketplaceNoticeStatus.Pending, NextAttemptAt = DateTimeOffset.UtcNow.AddHours(1) });
            return await db.SaveChangesAsync();
        });

        await using (var scope = _h.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<MarketplaceNoticeDelivery>().PurgeAsync();
        }

        (await InboxAsync(seller)).Select(e => e.ResourceId).Should().BeEquivalentTo("3", "4");
    }

    // ---- CA 17: cada canal é um provedor com validador da caixa de entrada; a rota antiga com tenantKey não aceita aviso de canal.

    [Fact]
    public async Task Canal_e_provedor_de_aviso_e_a_rota_com_tenant_key_recusa()
    {
        await ReadyAsync();
        var registry = _h.Factory.Services.GetRequiredService<WebhookProviderRegistry>();
        registry.TryGet(MarketplacesHarness.TestChannel, out var provider).Should().BeTrue();
        provider!.Validator.Should().BeOfType<ChannelInboxValidator>();
        provider.OwnerModule.Should().Be("partner_apps");

        await _h.EnsurePlatformHostAsync(tenancy.TenantA);
        var platform = ClientFor(_h.Factory, "plataforma.bemaquiapp.com.br");
        var response = await platform.PostAsync("/webhooks/" + MarketplacesHarness.TestChannel + "/qualquer", new StringContent(Body(Seller(), Resource()), Encoding.UTF8, "application/json"));
        response.IsSuccessStatusCode.Should().BeFalse("o aviso de canal só entra pela caixa de entrada");
    }
}
