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
/// dado); outro aplicativo e vendedor desconhecido são descartados com a mesma resposta; a repetição junta; a empresa sem o canal liberado não pede nada. A
/// conferência dos avisos perdidos, uma por aplicativo, está em <see cref="AppMissedNoticesTests"/> (MKT-01b2).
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
    public async Task Empresa_sem_o_canal_liberado_nao_pede_reconsulta()
    {
        await ReadyAsync();
        var seller = FakeMercadoLivre.NewSeller();
        var account = await AccountAsync(B, seller);
        var listing = Listing();

        var evt = await RoundTripAsync(B, seller, "items", "/items/" + listing, listing);
        evt.Status.Should().Be(WebhookEventStatus.Ignored);
        (await RequestsAsync(B, account)).Should().BeEmpty();
    }
}
