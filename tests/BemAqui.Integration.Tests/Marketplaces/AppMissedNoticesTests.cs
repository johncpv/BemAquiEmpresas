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
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Canal falso do Mercado Livre da classe da conferência por aplicativo (um por fixture).</summary>
public sealed class AppMissedNoticesHostState
{
    internal FakeMercadoLivre Channel { get; } = new();
}

/// <summary>
/// MKT-01b2 com o conector real do Mercado Livre e o canal falso: <b>uma</b> conferência da lista de perdidos por aplicativo, com o acesso do dono do
/// aplicativo; cada aviso vai à caixa de entrada e o job de entrega o leva só à empresa dona pelo índice de vendedores; vendedor desconhecido é descartado;
/// nada entra duas vezes (nem o que a rota já trouxe); módulo desligado e conta pausada deixam o aviso "Ignorado"; o token do dono não vai a log.
/// </summary>
public class AppMissedNoticesTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Channel = MercadoLivreConnector.ChannelCode;
    private const string OurApp = "1234567890";

    private readonly MarketplacesHarness _h = new(tenancy, nameof(AppMissedNoticesTests), releaseModules: true, b =>
    {
        b.UseSetting("Marketplaces:Notices:Enabled", "true");
        b.UseSetting("Marketplaces:Notices:MinResponseMilliseconds", "0");
        b.UseSetting("Marketplaces:Queue:MissedNoticesEnabled", "true");
        b.ConfigureTestServices(s =>
        {
            s.AddHttpClient(ChannelConnectors.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => tenancy.State<AppMissedNoticesHostState>().Channel.Handler());
            s.RemoveAll<Hangfire.IBackgroundJobClient>();
            s.AddSingleton<Hangfire.IBackgroundJobClient>(tenancy.State<BemAqui.Integration.Tests.Messaging.CapturingJobClient>());
        });
    });

    private FakeMercadoLivre Fake => tenancy.State<AppMissedNoticesHostState>().Channel;

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    /// <summary>
    /// Canal liberado só na empresa A (B tem só o módulo base: o aviso dela fica "Ignorado"); o aplicativo com o nosso id numérico (fictício) e o segredo
    /// canário; a conferência do aplicativo zerada (sem marca, sem reserva), para cada teste começar do zero.
    /// </summary>
    private async Task ReadyAsync()
    {
        await _h.ReadyAsync();
        await _h.AppAsync(Channel, MarketplaceAppStatus.Active);
        await _h.WithCatalogAsync(async db =>
        {
            (await db.MarketplaceApps.SingleAsync(a => a.Channel == Channel)).ClientId = OurApp;
            await db.MarketplaceMissedNoticeRuns.Where(r => r.Channel == Channel).ExecuteDeleteAsync();
            return await db.SaveChangesAsync();
        });
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>()
            .SaveAsync(A.Id, [new ModuleReleaseChange(ModuleCatalog.MercadoLivreCode, true)], null, null)).IsSuccess.Should().BeTrue();
        _h.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        Fake.Missed.Clear();
        Fake.MissedFailAt.Clear();
        Fake.MissedRefused = false;
        Fake.AppAccessRefused = false;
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

    private static string Missed(string topic, string resource, string seller, string? app = OurApp, TimeSpan? ago = null) =>
        FakeMercadoLivre.Notice(topic, resource, seller, app, Sent(ago ?? TimeSpan.FromMinutes(20)));

    private async Task<MissedNoticeRunResult> ConferAsync(IOptions<ChannelQueueOptions>? options = null)
    {
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var connector = services.GetRequiredService<ConnectorRegistry>().Find(Channel)!;
        var conference = options is null
            ? services.GetRequiredService<AppMissedNoticesConference>()
            : ActivatorUtilities.CreateInstance<AppMissedNoticesConference>(services, options);
        return await conference.RunChannelAsync(connector);
    }

    /// <summary>Faz a conferência ficar devida de novo (a marca e a tentativa vão para antes do intervalo).</summary>
    private Task<int> MakeDueAsync() => _h.WithCatalogAsync(db => db.MarketplaceMissedNoticeRuns.Where(r => r.Channel == Channel)
        .ExecuteUpdateAsync(u => u.SetProperty(r => r.CheckedAt, DateTimeOffset.UtcNow.AddDays(-1)).SetProperty(r => r.AttemptAt, (DateTimeOffset?)null)));

    private Task<MarketplaceMissedNoticeRun> RunRowAsync() =>
        _h.WithCatalogAsync(db => db.MarketplaceMissedNoticeRuns.AsNoTracking().SingleAsync(r => r.Channel == Channel));

    private Task<List<MarketplaceNoticeInboxEntry>> InboxAsync(params string[] sellers) =>
        _h.WithCatalogAsync(db => db.MarketplaceNoticeInbox.AsNoTracking().Where(e => e.Channel == Channel && sellers.Contains(e.SellerId)).ToListAsync());

    private async Task DeliverAsync()
    {
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MarketplaceNoticeDelivery>().RunAsync();
    }

    /// <summary>Os avisos recuperados entregues à empresa (o id da entrega começa por <c>missed:</c>), de qualquer conta dela.</summary>
    private Task<List<WebhookEvent>> RecoveredAsync(Tenant tenant) =>
        _h.WithDbAsync(tenant, db => db.WebhookEvents.AsNoTracking()
            .Where(e => e.Provider == Channel && EF.Functions.Like(e.ExternalId, NoticeSyncKinds.MissedExternalIdPrefix + "%")).ToListAsync());

    /// <summary>Todos os avisos do canal entregues à empresa nesta conta (recebidos e recuperados).</summary>
    private Task<List<WebhookEvent>> EventsOfAsync(Tenant tenant, Guid account) =>
        _h.WithDbAsync(tenant, db => db.WebhookEvents.AsNoTracking().Where(e => e.Provider == Channel && e.ScopeId == account).ToListAsync());

    private async Task<WebhookEvent> ProcessAsync(Tenant tenant, Guid eventId)
    {
        var job = ActivatorUtilities.CreateInstance<ProcessWebhookEventJob>(_h.Factory.Services);
        await job.ExecuteAsync(tenant.Id, new WebhookEventJobArgs(eventId), CancellationToken.None);
        return await _h.WithDbAsync(tenant, db => db.WebhookEvents.AsNoTracking().SingleAsync(e => e.Id == eventId));
    }

    private int CallsTo(string path) => Fake.Calls.Count(c => c.Uri.AbsolutePath == path);

    // ---- CA 1, 2, 3 e 5: uma conferência por aplicativo, cada aviso só na empresa dona, vendedor desconhecido descartado, token fora do log.

    [Fact]
    public async Task Uma_conferencia_por_aplicativo_leva_cada_aviso_so_a_empresa_dona()
    {
        await ReadyAsync();
        var a1 = FakeMercadoLivre.NewSeller();
        var a2 = FakeMercadoLivre.NewSeller();
        var b1 = FakeMercadoLivre.NewSeller();
        var stranger = FakeMercadoLivre.NewSeller();
        var accountA1 = await AccountAsync(A, a1);
        var accountA2 = await AccountAsync(A, a2);
        var accountB1 = await AccountAsync(B, b1);
        var listingA2 = Listing();
        Fake.Missed["orders_v2"] = [Missed("orders_v2", "/orders/" + Number(), a1), Missed("orders_v2", "/orders/" + Number(), stranger)];
        Fake.Missed["items"] =
        [
            Missed("items", "/items/" + listingA2, a2),
            Missed("items", "/items/" + Listing(), b1),
            Missed("items", "/items/../../admin", a1), // recurso fora do formato
            Missed("items", "/items/" + Listing(), a1, "9876543210"), // outro aplicativo
            Missed("items", "/items/" + Listing(), a1, ago: TimeSpan.FromDays(5)), // fora da janela do canal
        ];
        var tokenCalls = CallsTo("/oauth/token");
        var listCalls = CallsTo("/missed_feeds");

        var run = await ConferAsync();

        run.Outcome.Should().Be(MissedNoticeRunResult.Done);
        run.Queued.Should().Be(4, "três avisos de vendedores conhecidos e um de vendedor desconhecido vão à caixa de entrada");
        run.Ignored.Should().Be(2, "outro aplicativo e fora da janela; o recurso fora do formato o conector já deixa de fora da página");
        (CallsTo("/oauth/token") - tokenCalls).Should().Be(1, "um acesso do dono do aplicativo por conferência");
        (CallsTo("/missed_feeds") - listCalls).Should().Be(MercadoLivreNotices.MissedTopics.Count, "uma leitura por tópico para o aplicativo inteiro, não por conta nem por empresa");
        Fake.Calls.Where(c => c.Uri.AbsolutePath == "/missed_feeds").Should().OnlyContain(c => c.Authorization!.StartsWith("Bearer " + FakeMercadoLivre.OwnerPrefix, StringComparison.Ordinal));
        (await InboxAsync(a1, a2, b1, stranger)).Should().HaveCount(4).And.OnlyContain(e => e.MissedKey != null && e.Status == MarketplaceNoticeStatus.Pending);

        await DeliverAsync();

        var inA1 = await EventsOfAsync(A, accountA1);
        var inA2 = await EventsOfAsync(A, accountA2);
        inA1.Should().ContainSingle().Which.EventType.Should().Be(ChannelNoticeTopics.Order);
        inA2.Should().ContainSingle().Which.EventType.Should().Be(ChannelNoticeTopics.Listing);
        inA1.Concat(inA2).Should().OnlyContain(e => e.ExternalId.StartsWith(NoticeSyncKinds.MissedExternalIdPrefix, StringComparison.Ordinal), "a Saúde conta como recuperado");
        (await EventsOfAsync(B, accountB1)).Should().ContainSingle().Which.EventType.Should().Be(ChannelNoticeTopics.Listing);
        (await _h.WithDbAsync(B, db => db.WebhookEvents.AsNoTracking().AnyAsync(e => e.ScopeId == accountA1 || e.ScopeId == accountA2)))
            .Should().BeFalse("nenhum aviso de A nasce em B");
        (await _h.WithDbAsync(A, db => db.WebhookEvents.AsNoTracking().AnyAsync(e => e.ScopeId == accountB1))).Should().BeFalse("nenhum aviso de B nasce em A");
        (await InboxAsync(stranger)).Should().ContainSingle().Which.Should().Match<MarketplaceNoticeInboxEntry>(e =>
            e.Status == MarketplaceNoticeStatus.Discarded && e.Reason == NoticeDiscardReasons.UnknownSeller, "vendedor sem conta é descartado sem tocar em empresa");

        // O aviso recuperado segue o caminho do que chegou pela rota: na empresa dona, vira só o pedido de reconsulta.
        var listingEvent = inA2.Single();
        (await ProcessAsync(A, listingEvent.Id)).Status.Should().Be(WebhookEventStatus.Processed);
        (await _h.WithDbAsync(A, db => db.SyncRequests.AsNoTracking().AnyAsync(r => r.Kind == ListingSyncKinds.Fetch && r.Key == listingA2 && r.Origin == SyncRequestOrigin.Webhook)))
            .Should().BeTrue();
        (await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().CountAsync(l => l.AccountId == accountA1))).Should().Be(0, "nada nasce do aviso");

        // CA 5: o token do dono e o segredo do aplicativo não vão a log.
        var logs = _h.RenderedLogs();
        logs.Should().NotContain(FakeMercadoLivre.OwnerPrefix).And.NotContain(MarketplacesHarness.AppSecretCanary);

        // Dentro do intervalo, nada; depois dele, a mesma lista não traz nada de novo (CA 4).
        (await ConferAsync()).Outcome.Should().Be(MissedNoticeRunResult.NotDue);
        await MakeDueAsync();
        var again = await ConferAsync();
        again.Queued.Should().Be(0);
        (again.Duplicate + again.AlreadyReceived).Should().Be(4);
        (await InboxAsync(a1, a2, b1, stranger)).Should().HaveCount(4);
    }

    // ---- CA 4: o que a rota já trouxe depois do envio não entra de novo; o que ela trouxe antes, entra.

    [Fact]
    public async Task Aviso_que_a_rota_ja_trouxe_depois_do_envio_nao_entra_de_novo()
    {
        await ReadyAsync();
        var seller = FakeMercadoLivre.NewSeller();
        await AccountAsync(A, seller);
        var early = Listing();
        var late = Listing();
        await using (var scope = _h.Factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IMarketplaceDirectory>();
            (await directory.EnqueueNoticeAsync(Channel, seller, ChannelNoticeTopics.Listing, early, DateTimeOffset.UtcNow.AddHours(-2))).Should().BeTrue();
            (await directory.EnqueueNoticeAsync(Channel, seller, ChannelNoticeTopics.Listing, late, DateTimeOffset.UtcNow.AddMinutes(-5))).Should().BeTrue();
        }

        await DeliverAsync();

        // Revisão do PR #448, M1: linha da rota descartada (tentativas esgotadas) depois do envio não pediu reconsulta nenhuma e não segura a recuperação.
        var dropped = Listing();
        await using (var scope = _h.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<IMarketplaceDirectory>().EnqueueNoticeAsync(Channel, seller, ChannelNoticeTopics.Listing, dropped, DateTimeOffset.UtcNow.AddMinutes(-5)))
                .Should().BeTrue();
        }

        await _h.WithCatalogAsync(db => db.MarketplaceNoticeInbox.Where(e => e.Channel == Channel && e.ResourceId == dropped).ExecuteUpdateAsync(u => u
            .SetProperty(e => e.Status, MarketplaceNoticeStatus.Discarded).SetProperty(e => e.Reason, NoticeDiscardReasons.MaxAttempts).SetProperty(e => e.ProcessedAt, DateTimeOffset.UtcNow)));
        Fake.Missed["items"] =
        [
            Missed("items", "/items/" + early, seller, ago: TimeSpan.FromMinutes(30)),
            Missed("items", "/items/" + late, seller, ago: TimeSpan.FromMinutes(30)),
            Missed("items", "/items/" + dropped, seller, ago: TimeSpan.FromMinutes(30)),
        ];

        var run = await ConferAsync();

        run.AlreadyReceived.Should().Be(1, "a rota trouxe o anúncio depois do envio do aviso perdido: a reconsulta já foi pedida");
        run.Queued.Should().Be(2, "a rota trouxe um antes do envio, e o outro foi descartado: os dois avisos perdidos são novidade");
        (await InboxAsync(seller)).Where(e => e.MissedKey != null).Select(e => e.ResourceId).Should().BeEquivalentTo([early, dropped]);
    }

    // ---- CA 6: módulo desligado e conta pausada deixam o aviso "Ignorado".

    [Fact]
    public async Task Modulo_do_canal_desligado_ou_conta_pausada_deixa_o_aviso_ignorado()
    {
        await ReadyAsync();
        var paused = FakeMercadoLivre.NewSeller();
        var off = FakeMercadoLivre.NewSeller();
        var pausedAccount = await AccountAsync(A, paused);
        var offAccount = await AccountAsync(B, off);
        await _h.WithDbAsync(A, async db =>
        {
            (await db.ChannelAccounts.SingleAsync(a => a.Id == pausedAccount)).Pause(Guid.NewGuid(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            return await db.SaveChangesAsync();
        });
        Fake.Missed["items"] = [Missed("items", "/items/" + Listing(), paused), Missed("items", "/items/" + Listing(), off)];

        (await ConferAsync()).Queued.Should().Be(2);
        await DeliverAsync();

        var inA = (await RecoveredAsync(A)).Single(e => e.ScopeId == pausedAccount);
        var processedA = await ProcessAsync(A, inA.Id);
        processedA.Status.Should().Be(WebhookEventStatus.Ignored);
        processedA.LastError.Should().Be(ChannelNoticeHandler.AccountPaused);

        var inB = (await RecoveredAsync(B)).Single(e => e.ScopeId == offAccount);
        (await ProcessAsync(B, inB.Id)).Status.Should().Be(WebhookEventStatus.Ignored, "a empresa B não tem o módulo do canal liberado");
        (await _h.WithDbAsync(A, db => db.SyncRequests.AsNoTracking().AnyAsync(r => r.AccountId == pausedAccount))).Should().BeFalse();
        (await _h.WithDbAsync(B, db => db.SyncRequests.AsNoTracking().AnyAsync(r => r.AccountId == offAccount))).Should().BeFalse();
    }

    // ---- CA 7: desligada por padrão.

    [Fact]
    public async Task Desligada_nao_pede_acesso_nao_chama_o_canal_e_nao_grava()
    {
        await ReadyAsync();
        var calls = Fake.Calls.Count;

        var run = await ConferAsync(Options.Create(new ChannelQueueOptions()));

        run.Outcome.Should().Be(MissedNoticeRunResult.Disabled);
        Fake.Calls.Count.Should().Be(calls);
        (await _h.WithCatalogAsync(db => db.MarketplaceMissedNoticeRuns.AnyAsync(r => r.Channel == Channel))).Should().BeFalse();
    }

    // ---- CA 8: falha conta como tentativa; posição recusada recomeça; a conferência continua de onde parou.

    [Fact]
    public async Task Falha_conta_como_tentativa_espera_o_intervalo_e_a_posicao_recusada_recomeca()
    {
        await ReadyAsync();
        Fake.AppAccessRefused = true;
        var listCalls = CallsTo("/missed_feeds");

        var refused = await ConferAsync();

        refused.Outcome.Should().Be("app_unauthorized");
        CallsTo("/missed_feeds").Should().Be(listCalls, "sem o acesso do dono, a lista nem é pedida");
        var row = await RunRowAsync();
        row.AttemptAt.Should().NotBeNull();
        row.CheckedAt.Should().BeNull("a marca é só da conferência fechada");
        row.LastError.Should().Be("app_unauthorized");
        row.RunningUntil.Should().BeNull();
        (await ConferAsync()).Outcome.Should().Be(MissedNoticeRunResult.NotDue, "a falha espera o intervalo");
        _h.RenderedLogs().Should().NotContain(MarketplacesHarness.AppSecretCanary);

        // Lista recusada pelo canal: também tentativa.
        Fake.AppAccessRefused = false;
        Fake.MissedRefused = true;
        await MakeDueAsync();
        (await ConferAsync()).Outcome.Should().NotBe(MissedNoticeRunResult.Done);
        Fake.MissedRefused = false;

        // Posição gravada fora da forma: a próxima recomeça do início.
        await _h.WithCatalogAsync(db => db.MarketplaceMissedNoticeRuns.Where(r => r.Channel == Channel).ExecuteUpdateAsync(u => u.SetProperty(r => r.Cursor, "9:0")));
        await MakeDueAsync();
        (await ConferAsync()).Outcome.Should().Be("invalid_response");
        (await RunRowAsync()).Cursor.Should().BeNull();

        // Posição guardada (teto de páginas da conferência anterior): continua dali, sem reler os tópicos de antes.
        await _h.WithCatalogAsync(db => db.MarketplaceMissedNoticeRuns.Where(r => r.Channel == Channel).ExecuteUpdateAsync(u => u.SetProperty(r => r.Cursor, "1:0")));
        await MakeDueAsync();
        var before = Fake.Calls.Count;
        (await ConferAsync()).Outcome.Should().Be(MissedNoticeRunResult.Done);
        Fake.Calls.Skip(before).Where(c => c.Uri.AbsolutePath == "/missed_feeds").Should().NotContain(c => c.Uri.Query.Contains("topic=orders_v2", StringComparison.Ordinal));
        (await RunRowAsync()).Cursor.Should().BeNull("depois do último tópico, a próxima recomeça do início");
    }

    // ---- CA 9: dois trabalhadores, uma conferência.

    [Fact]
    public async Task Dois_trabalhadores_so_um_reserva_a_conferencia()
    {
        await ReadyAsync();
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<IMarketplaceDirectory>();
        var now = DateTimeOffset.UtcNow;
        var interval = MercadoLivreLimits.Defaults.MissedNoticeInterval;

        var claims = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var own = _h.Factory.Services.CreateAsyncScope();
            return await own.ServiceProvider.GetRequiredService<IMarketplaceDirectory>().ClaimMissedNoticeRunAsync(Channel, interval, AppMissedNoticesConference.Lease, now);
        }));
        claims.Count(c => c is not null).Should().Be(1);

        var first = claims.Single(c => c is not null)!;

        // Reserva vencida (o trabalhador morreu): outro pode conferir, e quem perdeu a reserva não fecha a conferência do outro (revisão do PR #448, B1).
        var later = now + AppMissedNoticesConference.Lease + TimeSpan.FromSeconds(1);
        var second = await directory.ClaimMissedNoticeRunAsync(Channel, interval, AppMissedNoticesConference.Lease, later);
        second.Should().NotBeNull();
        (await directory.FinishMissedNoticeRunAsync(Channel, first.Token, null, 0, now, later)).Should().BeFalse();
        (await directory.FailMissedNoticeRunAsync(Channel, first.Token, "error", true, later)).Should().BeFalse();
        (await RunRowAsync()).RunToken.Should().Be(second!.Token);
        (await directory.FinishMissedNoticeRunAsync(Channel, second.Token, null, 0, later, later)).Should().BeTrue();
        (await RunRowAsync()).RunToken.Should().BeNull();

        // Revisão do PR #448, B6: o INSERT ... ON CONFLICT DO NOTHING da conferência vale para estes únicos da caixa, e só para eles.
        var unique = await _h.WithCatalogAsync(db => db.Database.SqlQuery<string>($@"SELECT indexname AS ""Value"" FROM pg_indexes
            WHERE schemaname = {"catalog"} AND tablename = {"marketplace_notice_inbox"} AND indexdef LIKE {"CREATE UNIQUE%"}").ToListAsync());
        unique.Should().BeEquivalentTo(["pk_marketplace_notice_inbox", MarketplaceNoticeInboxEntry.PendingIndex, MarketplaceNoticeInboxEntry.MissedIndex]);
        MarketplaceNoticeDelivery.MissedExternalIdPrefix.Should().Be(NoticeSyncKinds.MissedExternalIdPrefix, "a Saúde da empresa conta o recuperado pelo mesmo prefixo");
    }
}
