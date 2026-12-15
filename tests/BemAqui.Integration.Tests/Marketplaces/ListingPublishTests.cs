using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.ListingDraftHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Conector de teste de publicar (MKT-06d): cria o anúncio numa vitrine em memória por vendedor, e o roteiro por vendedor diz como a criação responde: <c>Ok</c>,
/// <c>Lost</c> (cria e não responde), <c>Vanish</c> (não cria e não responde) ou <c>Reject</c>. Procura pelo SKU, revisão e tarifas montadas. Nenhum canal real.
/// </summary>
internal sealed class PublishTestConnector(string channel) : IMarketplaceConnector
{
    public const string ChannelCode = "pub";

    public const string Host = "pub.example";

    public enum CreateMode
    {
        Ok,
        Lost,
        Vanish,
        Reject,
    }

    public static ConcurrentDictionary<string, CreateMode> Modes { get; } = new(StringComparer.Ordinal);

    /// <summary>Vendedores cujo anúncio nasce "em revisão" no canal.</summary>
    public static ConcurrentDictionary<string, bool> Review { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, ConcurrentBag<(ListingData Listing, DateTimeOffset CreatedAt, string? Type, string Key)>> Shelf { get; } =
        new(StringComparer.Ordinal);

    public static ConcurrentQueue<(string Seller, ListingDraftData Data)> Creates { get; } = new();

    public static ConcurrentDictionary<string, ChannelModerationData> Moderation { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, ListingStatus> Status { get; } = new(StringComparer.Ordinal);

    public static ConcurrentQueue<(string Seller, string ListingId)> Descriptions { get; } = new();

    /// <summary>Preço e quantidade que o canal mostra no anúncio criado, por vendedor (revisão M3: diferentes do enviado).</summary>
    public static ConcurrentDictionary<string, (decimal Price, int Quantity)> Shown { get; } = new(StringComparer.Ordinal);

    public static TimeProvider Clock { get; set; } = TimeProvider.System;

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste de publicar";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.ListingPublish;

    public ConnectorLimits Limits { get; } = new(1000, null, TimeSpan.FromHours(6), TimeSpan.FromSeconds(5), TimeSpan.FromDays(2), 50, "teste: valores montados");

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

    public IReadOnlyCollection<string> ChannelHosts { get; } = [Host];

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();

    public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<SellerInfo>.Ok(new SellerInfo(call.Account.SellerId, "Loja", null)));

    public Task<ConnectorResult<PublishProfile>> GetPublishProfileAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<PublishProfile>.Ok(new PublishProfile(VariationShape.InListing, false, 60)));

    public Task<ConnectorResult<ListingData>> CreateListingAsync(ChannelCall call, ListingDraftData draft, Guid attemptKey, CancellationToken cancellationToken = default)
    {
        var seller = call.Account.SellerId;
        Creates.Enqueue((seller, draft));
        var mode = Modes.GetValueOrDefault(seller);
        if (mode == CreateMode.Reject)
        {
            return Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Rejected("bad", "Título com <b>palavra proibida</b> https://x.com")));
        }

        if (mode == CreateMode.Vanish)
        {
            return Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Transient()));
        }

        var id = "PUB" + Guid.NewGuid().ToString("N")[..10];
        var (price, quantity) = Shown.GetValueOrDefault(seller, (draft.Price, draft.Quantity));
        var listing = Listing(seller, id, draft.Sku, Review.ContainsKey(seller) ? ListingStatus.UnderReview : ListingStatus.Active, price, quantity);
        Shelf.GetOrAdd(seller, _ => []).Add((listing, Clock.GetUtcNow(), draft.ListingType, attemptKey.ToString()));
        return Task.FromResult(mode == CreateMode.Lost ? ConnectorResult<ListingData>.Fail(ConnectorError.Transient()) : ConnectorResult<ListingData>.Ok(listing));
    }

    public Task<ConnectorResult<IReadOnlyList<ChannelListingMatch>>> FindListingsBySkuAsync(ChannelCall call, string sku, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ChannelListingMatch>>.Ok(Shelf.GetValueOrDefault(call.Account.SellerId)?
            .Where(s => s.Listing.SellerSku == sku && s.CreatedAt >= since).Select(s => new ChannelListingMatch(s.Listing, s.CreatedAt, s.Type, s.Key)).ToList() ?? []));

    public Task<ConnectorResult<ChannelModerationData>> GetModerationAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Moderation.TryGetValue(listingId, out var moderation)
            ? ConnectorResult<ChannelModerationData>.Ok(moderation)
            : ConnectorResult<ChannelModerationData>.Ok(new ChannelModerationData(ChannelModerationState.Pending, null, null, null)));

    public Task<ConnectorResult<ListingData>> GetListingAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default)
    {
        var found = Shelf.GetValueOrDefault(call.Account.SellerId)?.FirstOrDefault(s => s.Listing.ExternalId == listingId).Listing;
        return Task.FromResult(found is null ? ConnectorResult<ListingData>.Fail(ConnectorError.NotFound())
            : ConnectorResult<ListingData>.Ok(found with { Status = Status.GetValueOrDefault(listingId, found.Status) }));
    }

    public Task<ConnectorResult<IReadOnlyList<ChannelFeeEstimate>>> EstimateFeesAsync(
        ChannelCall call, string? categoryId, IReadOnlyList<string> listingTypes, decimal price, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ChannelFeeEstimate>>.Ok(
            listingTypes.Select(t => new ChannelFeeEstimate(t, Math.Round(price * 0.12m, 2), "BRL")).Append(new ChannelFeeEstimate("other", 1m, "USD")).ToList()));

    public Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, CancellationToken cancellationToken = default)
    {
        Descriptions.Enqueue((call.Account.SellerId, listingId));
        return Task.FromResult(ConnectorResult<ChannelDescriptionWrite>.Ok(new(true)));
    }

    private static ListingData Listing(string seller, string id, string sku, ListingStatus status, decimal price, int quantity) =>
        new(id, seller, "Mesa no canal", sku, null, status, ListingFulfillment.Seller, false, price, quantity, $"https://{Host}/item/{id}", []);
}

/// <summary>
/// Publicar e acompanhar a moderação (MKT-06d) com o conector de teste "pub": prévia com tarifa, publicar com a prévia vista, o vínculo nascendo da publicação,
/// a criação sem resposta indo para "Conferindo no canal" (nunca recria), as quatro conferências, "Tentar de novo" procurando antes, o preço abaixo do mínimo e
/// a prévia vencida parando sem chamar o canal, a revisão do canal e IDOR.
/// </summary>
public class ListingPublishTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingDraftHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Draft(Guid account, Guid draft) => $"/api/v1/marketplaces/accounts/{account}/drafts/{draft}";

    /// <summary>Conta "pub" com tabela (150) e mínimo (100), produto com estoque e a ficha criada e Pronta (perfil lido). Devolve (conta, vendedor, ficha, tabela, produto).</summary>
    private async Task<(Guid Account, string Seller, Guid Draft, Guid List, Guid Product, HttpClient Client)> ScenarioAsync(
        PublishTestConnector.CreateMode mode = PublishTestConnector.CreateMode.Ok, bool review = false)
    {
        PublishTestConnector.Clock = _h.Clock;
        var (product, item, _) = await _h.ProductAsync(A, 10m);
        TestMinimumPrices.Minimums[item] = 100m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 150m });
        var (account, seller) = await _h.AccountAsync(A, list, channel: PublishTestConnector.ChannelCode);
        PublishTestConnector.Modes[seller] = mode;
        if (review)
        {
            PublishTestConnector.Review[seller] = true;
        }

        var client = await _h.ClientAsync(A);
        var draft = (await JsonAsync(await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts",
            new { productId = product, listingType = "gold", confirmOtherType = true }))).GetProperty("id").GetGuid();
        await _h.RunAsync(A, account);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Ready);
        return (account, seller, draft, list, product, client);
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient client, Guid account, Guid draft) => await JsonAsync(await client.GetAsync(Draft(account, draft) + "/preview"));

    private static async Task<HttpResponseMessage> PublishAsync(HttpClient client, Guid account, Guid draft, JsonElement? seen = null)
    {
        var preview = seen ?? await PreviewAsync(client, account, draft);
        return await client.PostAsJsonAsync(Draft(account, draft) + "/publish",
            new { version = preview.GetProperty("version").GetUInt32(), previewVersion = preview.GetProperty("previewVersion").GetString() });
    }

    private static int CreatesOf(string seller) => PublishTestConnector.Creates.Count(c => c.Seller == seller);

    [Fact]
    public async Task Previa_com_tarifa_publica_com_a_previa_vista_e_o_vinculo_nasce_da_publicacao()
    {
        var (account, seller, draft, _, product, client) = await ScenarioAsync();

        // CA 2: a leitura da prévia não grava nem chama o canal; a tarifa vem pelo pedido de atualização (fila), só em real.
        var preview = await PreviewAsync(client, account, draft);
        preview.GetProperty("feesState").GetString().Should().Be("Loading");
        preview.GetProperty("canPublish").GetBoolean().Should().BeTrue();
        preview.GetProperty("twoFactorRequired").GetBoolean().Should().BeFalse("a publicação não pede 2FA enquanto o PO não decidir");
        (await client.PostAsync(Draft(account, draft) + "/preview/refresh", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        preview = await PreviewAsync(client, account, draft);
        preview.GetProperty("feesState").GetString().Should().Be("Estimated");
        var gold = preview.GetProperty("options").EnumerateArray().Single(o => o.GetProperty("listingType").GetString() == "gold");
        gold.GetProperty("fee").GetDecimal().Should().Be(18m);
        preview.GetProperty("options").EnumerateArray().Should().NotContain(o => o.GetProperty("listingType").GetString() == "other");
        (preview.GetProperty("price").GetDecimal(), preview.GetProperty("quantity").GetInt32()).Should().Be((150m, 9), "o estoque publicado desconta a reserva de segurança da conta (1)");

        // Sem marketplaces.publish, 403; prévia de outra empresa, 404; prévia vencida (versão errada), 409 e nada sai.
        var viewer = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await PublishAsync(viewer, account, draft, preview)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await (await _h.ClientAsync(B)).GetAsync(Draft(account, draft) + "/preview")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/publish",
                new { version = preview.GetProperty("version").GetUInt32(), previewVersion = "000000000000000000000000" }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingPublishService.PreviewStaleCode);

        // CA 4 e 5: publicar entra na fila; a fila cria uma vez, e o anúncio, o vínculo e o estado publicado nascem juntos; a descrição vai em seguida.
        var started = await JsonAsync(await PublishAsync(client, account, draft, preview));
        started.GetProperty("status").GetString().Should().Be("Publishing");
        await _h.RunAsync(A, account);
        await _h.RunAsync(A, account);
        CreatesOf(seller).Should().Be(1);
        PublishTestConnector.Creates.Single(c => c.Seller == seller).Data.Price.Should().Be(150m);
        var done = await _h.DraftAsync(A, draft);
        done.Status.Should().Be(ListingDraftStatus.Published);
        await _h.WithDbAsync(A, async db =>
        {
            var listing = await db.Listings.AsNoTracking().SingleAsync(l => l.AccountId == account && l.DraftId == draft);
            listing.Origin.Should().Be(ListingOrigin.PublishedBySystem);
            var link = await db.ListingLinks.AsNoTracking().SingleAsync(k => k.ListingId == listing.Id && !k.IsDeleted);
            (link.ProductId, link.Source, link.UnitsPerSale, link.Status).Should().Be((product, ListingLinkSource.Published, 1, ListingLinkStatus.Confirmed));
            PublishTestConnector.Descriptions.Should().Contain((seller, listing.ExternalId));
            return 0;
        });

        // Nenhum efeito financeiro nem de estoque: publicar não move saldo (CA 6).
        (await _h.WithDbAsync(A, db => db.StockMovements.AsNoTracking().CountAsync(m => m.SourceId == draft))).Should().Be(0);
        (await PreviewAsync(client, account, draft)).GetProperty("listingUrl").GetString().Should().StartWith("https://" + PublishTestConnector.Host + "/");
    }

    [Fact]
    public async Task Criacao_sem_resposta_confere_no_canal_e_nunca_recria()
    {
        var (account, seller, draft, _, _, client) = await ScenarioAsync(PublishTestConnector.CreateMode.Lost);
        PublishTestConnector.Shown[seller] = (90m, 50); // M3: o canal mostra preço abaixo do mínimo (100) e mais que o disponível (9)
        (await PublishAsync(client, account, draft)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Checking);
        CreatesOf(seller).Should().Be(1);

        // A conferência acha pela chave da tentativa e segue com ele; a criação nunca é repetida.
        _h.Clock.Advance(TimeSpan.FromMinutes(2));
        await _h.RunAsync(A, account);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Published);
        CreatesOf(seller).Should().Be(1);
        (await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().CountAsync(l => l.AccountId == account && l.DraftId == draft))).Should().Be(1);

        // M3: a adoção grava como publicado o que o canal mostra e como alvo o plano (com o mínimo): nada fica "Em dia" com valor que o canal não tem.
        var state = await _h.WithDbAsync(A, async db =>
        {
            var listingId = await db.Listings.AsNoTracking().Where(l => l.AccountId == account && l.DraftId == draft).Select(l => l.Id).SingleAsync();
            var linkId = await db.ListingLinks.AsNoTracking().Where(k => k.ListingId == listingId && !k.IsDeleted).Select(k => k.Id).SingleAsync();
            return await db.PublishedStates.AsNoTracking().SingleAsync(p => p.LinkId == linkId);
        });
        (state.PricePublished, state.PriceTarget, state.PriceMinimum, state.StockPublished, state.StockTarget).Should().Be(((decimal?)90m, (decimal?)150m, (decimal?)100m, (decimal?)50m, (decimal?)9m));
        state.PriceStatus.Should().NotBe(PublishedPriceStatus.InSync);
        state.StockStatus.Should().NotBe(PublishedStockStatus.InSync);
    }

    [Fact]
    public async Task Publicando_parado_volta_pela_conferencia_diaria_e_tentativas_esgotadas_viram_erro()
    {
        // M1 (a): o pedido de publicar se perdeu (conta desconectada com ele na fila); a conferência diária põe de novo depois de 2 h, e a fila publica uma vez.
        var (account, seller, draft, _, _, client) = await ScenarioAsync();
        (await PublishAsync(client, account, draft)).EnsureSuccessStatusCode();
        await _h.WithDbAsync(A, async db =>
        {
            (await db.SyncRequests.SingleAsync(r => r.AccountId == account && r.Kind == ListingPublishSyncKinds.Publish && r.Key == draft.ToString())).Complete(_h.Clock.GetUtcNow());
            return await db.SaveChangesAsync();
        });
        _h.Clock.Advance(TimeSpan.FromHours(3));
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<ListingPublishTracker>().DailyAsync();
        }

        (await _h.DraftAsync(A, draft)).FollowUpAt.Should().BeCloseTo(_h.Clock.GetUtcNow(), TimeSpan.FromMilliseconds(1), "B3: a rodada carimba a conferência");
        await _h.RunAsync(A, account);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Published);
        CreatesOf(seller).Should().Be(1);

        // M1 (b): as tentativas esgotaram com a ficha em "Publicando": vai a "Não publicado: erro" com o motivo, e "Tentar de novo" fica à mão.
        var (other, _, stuck, _, _, otherClient) = await ScenarioAsync();
        (await PublishAsync(otherClient, other, stuck)).EnsureSuccessStatusCode();
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetServices<ISyncExecutor>().Single(e => e.Kind == ListingPublishSyncKinds.Publish).OnDeadLetteredAsync(other, stuck.ToString(), CancellationToken.None);
        }

        var failed = await _h.DraftAsync(A, stuck);
        (failed.Status, failed.PublishNote).Should().Be((ListingDraftStatus.Failed, "O canal não respondeu depois de várias tentativas. Confira no canal e use Tentar de novo."));
    }

    [Fact]
    public async Task Quatro_conferencias_sem_achar_viram_erro_e_tentar_de_novo_procura_antes()
    {
        var (account, seller, draft, _, _, client) = await ScenarioAsync(PublishTestConnector.CreateMode.Vanish);
        (await PublishAsync(client, account, draft)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        foreach (var minutes in new[] { 2, 5, 11, 46 })
        {
            (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Checking);
            _h.Clock.Advance(TimeSpan.FromMinutes(minutes));
            await _h.RunAsync(A, account);
        }

        var failed = await _h.DraftAsync(A, draft);
        failed.Status.Should().Be(ListingDraftStatus.Failed, "na quarta conferência sem achar, nunca sai sozinha");
        CreatesOf(seller).Should().Be(1);

        // "Tentar de novo" (CA 8): procura antes; sem achar, cria com chave nova.
        PublishTestConnector.Modes[seller] = PublishTestConnector.CreateMode.Ok;
        (await client.PostAsJsonAsync(Draft(account, draft) + "/retry", new { version = failed.Version })).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        await _h.RunAsync(A, account);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Published);
        CreatesOf(seller).Should().Be(2);
    }

    [Fact]
    public async Task Abaixo_do_minimo_nao_publica_e_preco_que_cai_depois_da_previa_para_sem_chamar_o_canal()
    {
        var (account, seller, draft, list, product, client) = await ScenarioAsync();

        // A prévia foi vista a 150; o preço cai a 90 (abaixo do mínimo 100) antes da fila rodar: para sem chamar o canal.
        var preview = await PreviewAsync(client, account, draft);
        (await PublishAsync(client, account, draft, preview)).EnsureSuccessStatusCode();
        await _h.SetPriceAsync(A, list, product, 90m);
        await _h.RunAsync(A, account);
        CreatesOf(seller).Should().Be(0);
        var stopped = await _h.DraftAsync(A, draft);
        stopped.Status.Should().Be(ListingDraftStatus.Draft);
        stopped.PublishNote.Should().StartWith("A publicação parou");

        // Agora a ficha está abaixo do mínimo: a prévia não deixa publicar e a rota recusa.
        preview = await PreviewAsync(client, account, draft);
        (preview.GetProperty("canPublish").GetBoolean(), preview.GetProperty("previewVersion").ValueKind).Should().Be((false, JsonValueKind.Null));
        (await client.PostAsJsonAsync(Draft(account, draft) + "/publish", new { version = preview.GetProperty("version").GetUInt32(), previewVersion = "x" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Revisao_do_canal_reprova_com_texto_limpo_e_aprovacao_pelo_aviso_publica()
    {
        var (account, seller, draft, _, _, client) = await ScenarioAsync(review: true);
        (await PublishAsync(client, account, draft)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.UnderReview);
        var external = PublishTestConnector.Shelf[seller].Single().Listing.ExternalId;

        // CA 10: o canal pede correção; o motivo chega limpo (sem HTML nem link), com a parte da ficha apontada.
        PublishTestConnector.Moderation[external] = new ChannelModerationData(ChannelModerationState.NeedsChange, "Foto com <b>marca d'água</b> www.loja.com.br",
            "Troque a foto principal", ListingModerationSection.Pictures);
        _h.Clock.Advance(TimeSpan.FromMinutes(6));
        await _h.RunAsync(A, account);
        var rejected = await _h.DraftAsync(A, draft);
        (rejected.Status, rejected.ModerationReason, rejected.ModerationSection).Should().Be((ListingDraftStatus.Rejected, "Foto com marca d'água", "media"));
        var preview = await PreviewAsync(client, account, draft);
        preview.GetProperty("statusLabel").GetString().Should().Be("Reprovado pelo canal");
        preview.GetProperty("moderationRemedy").GetString().Should().Be("Troque a foto principal");

        // CA 11: o aviso do canal relê o anúncio; ativo = "Publicado". Aviso repetido sem mudança não grava.
        PublishTestConnector.Status[external] = ListingStatus.Active;
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(account, ListingSyncKinds.Fetch, external, SyncRequestOrigin.System));
        }

        await _h.RunAsync(A, account);
        var published = await _h.DraftAsync(A, draft);
        (published.Status, published.ModerationReason).Should().Be((ListingDraftStatus.Published, (string?)null));
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<ListingPublishTracker>().OnListingReadAsync(account, external);
        }

        (await _h.DraftAsync(A, draft)).Version.Should().Be(published.Version);
    }
}
