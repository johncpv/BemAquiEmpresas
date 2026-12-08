using System.Net;
using System.Text;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Notices;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Canal falso do Mercado Livre da classe de avisos (um por fixture).</summary>
public sealed class MercadoLivreNoticeHostState
{
    internal FakeMercadoLivre Channel { get; } = new();
}

/// <summary>
/// MKT-01b com o conector real do Mercado Livre: o aviso que chega pela rota vira, na empresa dona, só o pedido de reconsulta do tópico (nada do corpo vira
/// dado); outro aplicativo e vendedor desconhecido são descartados com a mesma resposta; a repetição junta; a empresa sem o canal liberado não pede nada; e a
/// conferência dos avisos perdidos (página por página, com falha no meio) registra cada aviso uma vez só e avisa na saúde quantos recuperou.
/// </summary>
public class MercadoLivreNoticeTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string IntegrationsHost = "integracoes.bemaquiapp.com.br";
    private const string Channel = MercadoLivreConnector.ChannelCode;
    private const string OurApp = "1234567890";

    private readonly MarketplacesHarness _h = new(tenancy, nameof(MercadoLivreNoticeTests), releaseModules: true, b =>
    {
        b.UseSetting("Marketplaces:Notices:Enabled", "true");
        b.UseSetting("Marketplaces:Notices:MinResponseMilliseconds", "0");
        b.UseSetting("Marketplaces:Notices:PerSourcePerMinute", "10000");
        b.UseSetting("Marketplaces:Notices:PerSellerPerMinute", "10000");
        // A conferência dos avisos perdidos é desligada por padrão (revisão de segurança M1): aqui ela é testada ligada.
        b.UseSetting("Marketplaces:Queue:MissedNoticesEnabled", "true");
        b.ConfigureTestServices(s =>
        {
            s.AddHttpClient(ChannelConnectors.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => tenancy.State<MercadoLivreNoticeHostState>().Channel.Handler());
            s.RemoveAll<Hangfire.IBackgroundJobClient>();
            s.AddSingleton<Hangfire.IBackgroundJobClient>(tenancy.State<BemAqui.Integration.Tests.Messaging.CapturingJobClient>());
        });
    });

    private FakeMercadoLivre Fake => tenancy.State<MercadoLivreNoticeHostState>().Channel;

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    /// <summary>Canal liberado só na empresa A; o aplicativo do canal com o nosso id numérico (fictício).</summary>
    private async Task ReadyAsync()
    {
        await _h.ReadyAsync();
        await _h.AppAsync(Channel, MarketplaceAppStatus.Active);
        await _h.WithCatalogAsync(async db =>
        {
            (await db.MarketplaceApps.SingleAsync(a => a.Channel == Channel)).ClientId = OurApp;
            return await db.SaveChangesAsync();
        });
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>()
            .SaveAsync(A.Id, [new ModuleReleaseChange(ModuleCatalog.MercadoLivreCode, true)], null, null)).IsSuccess.Should().BeTrue();
        _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private async Task<Guid> AccountAsync(Tenant tenant, string seller)
    {
        var id = await _h.WithDbAsync(tenant, async db =>
        {
            var account = ChannelAccount.Connect(Channel, seller, "Loja Teste", null, DateTimeOffset.UtcNow).Value;
            db.ChannelAccounts.Add(account);
            await db.SaveChangesAsync();
            return account.Id;
        });
        await _h.WithCatalogAsync(async db =>
        {
            db.MarketplaceSellerIndex.Add(new MarketplaceSellerIndexEntry
            {
                Channel = Channel, SellerId = seller, TenantId = tenant.Id, AccountId = id, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        return id;
    }

    private static string Sent(TimeSpan ago) => (DateTimeOffset.UtcNow - ago).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static string Listing() => "MLB" + Random.Shared.NextInt64(1_000_000, 9_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Number() => Random.Shared.NextInt64(1_000_000, 99_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<HttpStatusCode> PostAsync(string body)
    {
        var client = _h.Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        client.DefaultRequestHeaders.Host = IntegrationsHost;
        return (await client.PostAsync("/webhooks/" + Channel, new StringContent(body, Encoding.UTF8, "application/json"))).StatusCode;
    }

    private Task<List<MarketplaceNoticeInboxEntry>> InboxAsync(string seller) =>
        _h.WithCatalogAsync(db => db.MarketplaceNoticeInbox.AsNoTracking().Where(e => e.Channel == Channel && e.SellerId == seller).ToListAsync());

    private async Task DeliverAsync()
    {
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MarketplaceNoticeDelivery>().RunAsync();
    }

    private async Task<WebhookEvent> ProcessAsync(Tenant tenant, Guid eventId)
    {
        var job = ActivatorUtilities.CreateInstance<ProcessWebhookEventJob>(_h.Factory.Services);
        await job.ExecuteAsync(tenant.Id, new WebhookEventJobArgs(eventId), CancellationToken.None);
        return await _h.WithDbAsync(tenant, db => db.WebhookEvents.AsNoTracking().SingleAsync(e => e.Id == eventId));
    }

    /// <summary>Recebe pela rota, entrega à empresa dona e processa; devolve o evento final.</summary>
    private async Task<WebhookEvent> RoundTripAsync(Tenant tenant, string seller, string topic, string resource, string resourceId)
    {
        (await PostAsync(FakeMercadoLivre.Notice(topic, resource, seller, OurApp, Sent(TimeSpan.FromMinutes(1))))).Should().Be(HttpStatusCode.OK);
        // O mais recente: um aviso repetido do mesmo recurso, já entregue antes, também está na caixa de entrada.
        var entry = (await InboxAsync(seller)).Where(e => e.ResourceId == resourceId).OrderByDescending(e => e.ReceivedAt).ThenByDescending(e => e.Id).First();
        await DeliverAsync();
        var evt = await _h.WithDbAsync(tenant, db => db.WebhookEvents.AsNoTracking()
            .FirstOrDefaultAsync(e => e.ExternalId == MarketplaceNoticeDelivery.ExternalIdPrefix + entry.Id.ToString("N")));
        evt.Should().NotBeNull("o aviso do vendedor conhecido é entregue à empresa dona");
        return await ProcessAsync(tenant, evt!.Id);
    }

    private Task<List<SyncRequest>> RequestsAsync(Tenant tenant, Guid account) =>
        _h.WithDbAsync(tenant, db => db.SyncRequests.AsNoTracking().Where(r => r.AccountId == account).ToListAsync());

    // ---- CA 2, 3 e 6: cada tópico vira só o pedido de reconsulta dele; o corpo não vira dado.

    [Fact]
    public async Task Aviso_de_anuncio_vira_pedido_de_reconsulta_e_os_demais_topicos_sao_registrados_sem_pedido()
    {
        await ReadyAsync();
        var seller = FakeMercadoLivre.NewSeller();
        var account = await AccountAsync(A, seller);

        var listing = Listing();
        var evt = await RoundTripAsync(A, seller, "items", "/items/" + listing, listing);
        evt.Status.Should().Be(WebhookEventStatus.Processed);
        evt.EventType.Should().Be(ChannelNoticeTopics.Listing);

        var order = Number();
        var orderEvt = await RoundTripAsync(A, seller, "orders_v2", "/orders/" + order, order);
        orderEvt.Status.Should().Be(WebhookEventStatus.Ignored);
        orderEvt.LastError.Should().Be(ChannelNoticeHandler.ImportDisabled, "com \"Importar pedidos\" desligada, o aviso de pedido não relê nada (MKT-00j1 CA 3)");

        var question = Number();
        var questionEvt = await RoundTripAsync(A, seller, "questions", "/questions/" + question, question);
        questionEvt.Status.Should().Be(WebhookEventStatus.Ignored);
        questionEvt.LastError.Should().Be(QueueNoticeSink.TopicNotUsed);

        var other = Number();
        var otherEvt = await RoundTripAsync(A, seller, "messages", "/messages/" + other, other);
        otherEvt.Status.Should().Be(WebhookEventStatus.Ignored);
        otherEvt.LastError.Should().Be(QueueNoticeSink.TopicNotUsed, "tópico que o sistema não usa é registrado e não pede nada");

        var requests = await RequestsAsync(A, account);
        var only = requests.Should().ContainSingle("só o aviso de anúncio pede reconsulta").Subject;
        only.Kind.Should().Be(ListingSyncKinds.Fetch);
        only.Key.Should().Be(listing);
        only.Origin.Should().Be(SyncRequestOrigin.Webhook);
        (await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().CountAsync(l => l.AccountId == account))).Should().Be(0, "nada nasce do corpo do aviso");
    }

    // ---- CA 4: outro aplicativo e vendedor desconhecido, descartados com a mesma resposta.

    [Fact]
    public async Task Outro_aplicativo_e_vendedor_desconhecido_sao_descartados_com_200()
    {
        await ReadyAsync();
        var seller = FakeMercadoLivre.NewSeller();
        await AccountAsync(A, seller);

        (await PostAsync(FakeMercadoLivre.Notice("items", "/items/" + Listing(), seller, "9876543210", Sent(TimeSpan.FromMinutes(1))))).Should().Be(HttpStatusCode.OK);
        (await InboxAsync(seller)).Should().BeEmpty("aviso de outro aplicativo não grava nada");

        var before = await _h.WithDbAsync(A, db => db.WebhookEvents.AsNoTracking().CountAsync(e => e.Provider == Channel));
        var stranger = FakeMercadoLivre.NewSeller();
        (await PostAsync(FakeMercadoLivre.Notice("items", "/items/" + Listing(), stranger, OurApp, Sent(TimeSpan.FromMinutes(1))))).Should().Be(HttpStatusCode.OK);
        await DeliverAsync();
        (await _h.WithDbAsync(A, db => db.WebhookEvents.AsNoTracking().CountAsync(e => e.Provider == Channel))).Should().Be(before, "vendedor sem conta não chega a empresa nenhuma");
    }

    // ---- CA 5: o mesmo aviso repetido junta numa linha e num pedido.

    [Fact]
    public async Task Aviso_repetido_junta_numa_linha_e_num_pedido_pendente()
    {
        await ReadyAsync();
        var seller = FakeMercadoLivre.NewSeller();
        var account = await AccountAsync(A, seller);
        var listing = Listing();
        var body = FakeMercadoLivre.Notice("items", "/items/" + listing, seller, OurApp, Sent(TimeSpan.FromMinutes(1)));

        for (var i = 0; i < 3; i++)
        {
            (await PostAsync(body)).Should().Be(HttpStatusCode.OK);
        }

        (await InboxAsync(seller)).Should().ContainSingle();
        await DeliverAsync();
        var evt = await _h.WithDbAsync(A, db => db.WebhookEvents.AsNoTracking().SingleAsync(e => e.ScopeId == account));
        await ProcessAsync(A, evt.Id);

        // Chega de novo depois da entrega: novo aviso, mas o pedido pendente do mesmo anúncio junta.
        await RoundTripAsync(A, seller, "items", "/items/" + listing, listing);
        (await RequestsAsync(A, account)).Should().ContainSingle(r => r.Kind == ListingSyncKinds.Fetch && r.Key == listing);
    }

    // ---- CA 1: empresa sem o canal liberado não pede nada.

    [Fact]
    public async Task Empresa_sem_o_canal_liberado_nao_pede_reconsulta_nem_conferencia()
    {
        await ReadyAsync();
        var seller = FakeMercadoLivre.NewSeller();
        var account = await AccountAsync(B, seller);
        var listing = Listing();

        var evt = await RoundTripAsync(B, seller, "items", "/items/" + listing, listing);
        evt.Status.Should().Be(WebhookEventStatus.Ignored);
        (await RequestsAsync(B, account)).Should().BeEmpty();

        var job = ActivatorUtilities.CreateInstance<MissedNoticesJob>(_h.Factory.Services);
        await job.ExecuteAsync(B.Id, new MissedNoticesArgs(), CancellationToken.None);
        (await RequestsAsync(B, account)).Should().BeEmpty("a conferência só roda para canal liberado");
    }

    // ---- CA 9 e 10: a conferência dos avisos perdidos.

    private async Task<SyncExecution> RunMissedOnceAsync(Guid account, string seller, ConnectorLimits? limits = null)
    {
        await using var scope = await _h.ScopeAsync(A);
        var services = scope.ServiceProvider;
        var executor = services.GetServices<ISyncExecutor>().Single(e => e.Kind == NoticeSyncKinds.Missed);
        var connector = services.GetRequiredService<ConnectorRegistry>().Find(Channel)!;
        var call = new ChannelCall(new ChannelAccountRef(account, seller), new BearerCanary(FakeMercadoLivre.AccessPrefix + seller), limits ?? MercadoLivreLimits.Defaults);
        var context = new SyncContext(Guid.NewGuid(), NoticeSyncKinds.Missed, NoticeSyncKinds.MissedKey, new Dictionary<string, string>(), SyncRequestOrigin.System, call, connector);
        return await executor.ExecuteAsync(context, CancellationToken.None);
    }

    private Task<bool> RunningAsync(Guid account) =>
        _h.WithDbAsync(A, db => db.SyncCursors.AsNoTracking().AnyAsync(c => c.AccountId == account && c.Kind == NoticeCursorKinds.Run));

    /// <summary>Roda a conferência página por página até o fim (ou até a primeira falha), como a fila faria.</summary>
    private async Task<SyncExecution> RunMissedAsync(Guid account, string seller)
    {
        for (var i = 0; i < 20; i++)
        {
            var run = await RunMissedOnceAsync(account, seller);
            if (run.Error is not null || !await RunningAsync(account))
            {
                return run;
            }
        }

        throw new InvalidOperationException("a conferência não terminou");
    }

    private Task<List<WebhookEvent>> RecoveredAsync(Guid account) =>
        _h.WithDbAsync(A, db => db.WebhookEvents.AsNoTracking().Where(e => e.ScopeId == account && EF.Functions.Like(e.ExternalId, NoticeSyncKinds.MissedExternalIdPrefix + "%")).ToListAsync());

    [Fact]
    public async Task Conferencia_recupera_os_avisos_perdidos_uma_vez_so_mesmo_com_falha_no_meio()
    {
        await ReadyAsync();
        Fake.Missed.Clear();
        Fake.MissedFailAt.Clear();
        var seller = FakeMercadoLivre.NewSeller();
        var account = await AccountAsync(A, seller);
        var sent = Sent(TimeSpan.FromMinutes(90));

        var listings = Enumerable.Range(0, 12).Select(_ => Listing()).ToList();
        Fake.Missed["items"] = listings.Select(l => FakeMercadoLivre.Notice("items", "/items/" + l, seller, OurApp, sent)).ToList();
        Fake.Missed["items"].Add(FakeMercadoLivre.Notice("items", "/items/" + Listing(), FakeMercadoLivre.NewSeller(), OurApp, sent)); // outro vendedor
        Fake.Missed["items"].Add(FakeMercadoLivre.Notice("items", "/items/../../admin", seller, OurApp, sent)); // recurso fora do formato
        Fake.Missed["items"].Add(FakeMercadoLivre.Notice("items", "/items/" + Listing(), seller, "9876543210", sent)); // outro aplicativo
        Fake.Missed["items"].Add(FakeMercadoLivre.Notice("items", "/items/" + Listing(), seller, OurApp, Sent(TimeSpan.FromDays(5)))); // fora da janela
        Fake.Missed["orders_v2"] = [FakeMercadoLivre.Notice("orders_v2", "/orders/" + Number(), seller, OurApp, sent)];
        Fake.MissedFailAt["items"] = 10;

        var failed = await RunMissedAsync(account, seller);
        failed.Error.Should().NotBeNull("a segunda página dos anúncios falhou");
        (await RunningAsync(account)).Should().BeTrue("a conferência guarda onde parou");
        (await _h.WithDbAsync(A, db => db.SyncCursors.AsNoTracking().AnyAsync(c => c.AccountId == account && c.Kind == NoticeCursorKinds.Mark)))
            .Should().BeFalse("a marca só anda no fim, com tudo registrado");
        var partial = (await RecoveredAsync(account)).Count;

        Fake.MissedFailAt.Clear();
        (await RunMissedAsync(account, seller)).Error.Should().BeNull();
        (await RunningAsync(account)).Should().BeFalse();
        var recovered = await RecoveredAsync(account);
        recovered.Should().HaveCount(13, "12 anúncios e 1 pedido do vendedor; os outros não passam na conferência");
        partial.Should().BeLessThan(13);
        recovered.Select(e => e.ExternalId).Should().OnlyHaveUniqueItems();
        recovered.Count(e => e.EventType == ChannelNoticeTopics.Listing).Should().Be(12);

        var gap = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().SingleAsync(h => h.AccountId == account && h.Kind == HealthKinds.WebhookGap && h.ResolvedAt == null));
        gap.Message.Should().Be(MissedNoticesExecutor.GapMessage(13));
        gap.Severity.Should().Be(HealthSeverity.Info);

        // O aviso recuperado segue o mesmo caminho do que chegou pela rota: vira o pedido de reconsulta do anúncio.
        var one = recovered.First(e => e.EventType == ChannelNoticeTopics.Listing);
        (await ProcessAsync(A, one.Id)).Status.Should().Be(WebhookEventStatus.Processed);
        (await RequestsAsync(A, account)).Should().Contain(r => r.Kind == ListingSyncKinds.Fetch && r.Origin == SyncRequestOrigin.Webhook && listings.Contains(r.Key));

        // Nova conferência com a mesma lista: nada é registrado de novo e o aviso da saúde se resolve.
        (await RunMissedAsync(account, seller)).Error.Should().BeNull();
        (await RecoveredAsync(account)).Should().HaveCount(13);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(h => h.AccountId == account && h.Kind == HealthKinds.WebhookGap && h.ResolvedAt == null)))
            .Should().BeFalse();
        Fake.Calls.Where(c => c.Uri.AbsolutePath == "/missed_feeds" && c.Uri.Query.Contains("topic=items", StringComparison.Ordinal))
            .Should().OnlyContain(c => c.Uri.Query.Contains("site_id=MLB", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Job_da_conferencia_enfileira_um_pedido_por_conta_e_respeita_o_intervalo()
    {
        await ReadyAsync();
        Fake.Missed.Clear();
        Fake.MissedFailAt.Clear();
        var seller = FakeMercadoLivre.NewSeller();
        var account = await AccountAsync(A, seller);
        var job = ActivatorUtilities.CreateInstance<MissedNoticesJob>(_h.Factory.Services);

        await job.ExecuteAsync(A.Id, new MissedNoticesArgs(), CancellationToken.None);
        await job.ExecuteAsync(A.Id, new MissedNoticesArgs(), CancellationToken.None);
        (await RequestsAsync(A, account)).Should().ContainSingle(r => r.Kind == NoticeSyncKinds.Missed && r.Origin == SyncRequestOrigin.System);

        // Conferência feita agora: o job não pede outra antes do intervalo.
        (await RunMissedAsync(account, seller)).Error.Should().BeNull();
        await _h.WithDbAsync(A, async db =>
        {
            db.SyncRequests.RemoveRange(await db.SyncRequests.Where(r => r.AccountId == account).ToListAsync());
            return await db.SaveChangesAsync();
        });
        await job.ExecuteAsync(A.Id, new MissedNoticesArgs(), CancellationToken.None);
        (await RequestsAsync(A, account)).Should().BeEmpty();
    }

    private Task<SyncCursor?> CursorAsync(Guid account, string kind) =>
        _h.WithDbAsync(A, db => db.SyncCursors.AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == account && c.Kind == kind));

    [Fact]
    public async Task Recusa_permanente_da_lista_conta_como_tentativa_sem_falha_aberta_e_espera_o_intervalo()
    {
        await ReadyAsync();
        Fake.Missed.Clear();
        Fake.MissedFailAt.Clear();
        var seller = FakeMercadoLivre.NewSeller();
        var account = await AccountAsync(A, seller);
        Fake.MissedRefused = true;
        try
        {
            (await RunMissedOnceAsync(account, seller)).Error.Should().BeNull("a recusa conta como tentativa: o pedido conclui sem falha aberta");
        }
        finally
        {
            Fake.MissedRefused = false;
        }

        (await CursorAsync(account, NoticeCursorKinds.Attempt))!.LastRunAt.Should().NotBeNull();
        (await CursorAsync(account, NoticeCursorKinds.Mark)).Should().BeNull("a marca é só da conferência fechada");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().AnyAsync(h => h.AccountId == account && h.ResolvedAt == null))).Should().BeFalse();

        var job = ActivatorUtilities.CreateInstance<MissedNoticesJob>(_h.Factory.Services);
        await job.ExecuteAsync(A.Id, new MissedNoticesArgs(), CancellationToken.None);
        (await RequestsAsync(A, account)).Should().NotContain(r => r.Kind == NoticeSyncKinds.Missed, "a tentativa recusada respeita o intervalo");
    }

    [Fact]
    public async Task No_teto_de_paginas_a_proxima_conferencia_continua_de_onde_parou()
    {
        await ReadyAsync();
        Fake.Missed.Clear();
        Fake.MissedFailAt.Clear();
        var seller = FakeMercadoLivre.NewSeller();
        var account = await AccountAsync(A, seller);
        var sent = Sent(TimeSpan.FromMinutes(30));
        Fake.Missed["orders_v2"] = [FakeMercadoLivre.Notice("orders_v2", "/orders/" + Number(), seller, OurApp, sent)];
        Fake.Missed["items"] = [FakeMercadoLivre.Notice("items", "/items/" + Listing(), seller, OurApp, sent)];
        var onePage = MercadoLivreLimits.Defaults with { MissedNoticeMaxPages = 1 };

        (await RunMissedOnceAsync(account, seller, onePage)).Error.Should().BeNull();
        (await RunningAsync(account)).Should().BeFalse("no teto, a conferência fecha");
        (await CursorAsync(account, NoticeCursorKinds.Mark))!.Cursor.Should().Be("1:0", "a posição fica guardada para a próxima");
        (await RecoveredAsync(account)).Should().ContainSingle(e => e.EventType == ChannelNoticeTopics.Order);

        (await RunMissedOnceAsync(account, seller, onePage)).Error.Should().BeNull();
        (await RecoveredAsync(account)).Should().Contain(e => e.EventType == ChannelNoticeTopics.Listing, "a próxima conferência leu os anúncios, não recomeçou dos pedidos");
        (await CursorAsync(account, NoticeCursorKinds.Mark))!.Cursor.Should().Be("2:0");

        (await RunMissedOnceAsync(account, seller, onePage)).Error.Should().BeNull();
        (await CursorAsync(account, NoticeCursorKinds.Mark))!.Cursor.Should().BeNull("depois do último tópico, a próxima recomeça do início");
    }
}
