using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Catalog.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.ListingDraftHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Conector de teste de variações (MKT-06e): publica nos dois formatos, com o formato da conta trocável por vendedor (<see cref="Shapes"/>), "mesmo preço para
/// todas" no anúncio com variações e um roteiro por SKU (<c>Ok</c>, <c>Lost</c> = cria e não responde, <c>Reject</c>). Procura pelo SKU. Nenhum canal real.
/// </summary>
internal sealed class VariationTestConnector(string channel) : IMarketplaceConnector
{
    public const string ChannelCode = "vrn";

    public const string Host = "vrn.example";

    public enum CreateMode
    {
        Ok,
        Lost,
        Reject,
    }

    public static ConcurrentDictionary<string, VariationShape> Shapes { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, CreateMode> Modes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>MKT-06h2 (revisão M3): vendedores ou SKUs cuja criação o canal recusa porque o formato da conta mudou (nada é criado).</summary>
    public static ConcurrentDictionary<string, bool> ShapeRefused { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, ConcurrentBag<(ListingData Listing, DateTimeOffset CreatedAt, string Key)>> Shelf { get; } = new(StringComparer.Ordinal);

    public static ConcurrentQueue<(string Seller, ListingDraftData Data)> Creates { get; } = new();

    /// <summary>SKUs que a procura ainda não acha (o anúncio criado demora a aparecer no canal).</summary>
    public static ConcurrentDictionary<string, bool> Hidden { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A procura por um SKU devolve o anúncio de outro, com o SKU procurado (SKU trocado no canal: o anúncio é o da variação irmã).</summary>
    public static ConcurrentDictionary<string, string> Alias { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static TimeProvider Clock { get; set; } = TimeProvider.System;

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste de variações";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.ListingPublish | ConnectorCapabilities.Variations;

    public VariationPublishRules VariationRules { get; } = new(10, 3, true, 6);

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
        Task.FromResult(ConnectorResult<PublishProfile>.Ok(new PublishProfile(Shapes.GetValueOrDefault(call.Account.SellerId, VariationShape.InListing), false, 60)));

    public Task<ConnectorResult<ListingData>> CreateListingAsync(ChannelCall call, ListingDraftData draft, Guid attemptKey, CancellationToken cancellationToken = default)
    {
        var seller = call.Account.SellerId;
        Creates.Enqueue((seller, draft));
        var mode = Modes.GetValueOrDefault(draft.Sku);
        if (ShapeRefused.ContainsKey(seller) || ShapeRefused.ContainsKey(draft.Sku))
        {
            return Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Conflict(PublishSupport.ShapeChangedCode)));
        }

        if (mode == CreateMode.Reject)
        {
            return Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Rejected("bad", "Variação recusada")));
        }

        var id = "VRN" + Guid.NewGuid().ToString("N")[..10];
        var variations = draft.Variations.Select((v, i) => new ListingVariationData(id + "-" + i, v.Sku, v.Barcode, [], v.Price, v.Quantity)).ToList();
        var listing = new ListingData(id, seller, "Camiseta no canal", draft.Sku, draft.Barcode, ListingStatus.Active, ListingFulfillment.Seller, false, draft.Price,
            draft.Quantity, $"https://{Host}/item/{id}", variations);
        Shelf.GetOrAdd(seller, _ => []).Add((listing, Clock.GetUtcNow(), attemptKey.ToString()));
        return Task.FromResult(mode == CreateMode.Lost ? ConnectorResult<ListingData>.Fail(ConnectorError.Transient()) : ConnectorResult<ListingData>.Ok(listing));
    }

    public Task<ConnectorResult<IReadOnlyList<ChannelListingMatch>>> FindListingsBySkuAsync(ChannelCall call, string sku, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ChannelListingMatch>>.Ok(Shelf.GetValueOrDefault(call.Account.SellerId)?
            .Where(s => s.Listing.SellerSku == Alias.GetValueOrDefault(sku, sku) && s.CreatedAt >= since && !Hidden.ContainsKey(sku))
            .Select(s => new ChannelListingMatch(s.Listing with { SellerSku = sku }, s.CreatedAt, null, s.Key)).ToList() ?? []));

    public Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelDescriptionWrite>.Ok(new(true)));
}

/// <summary>
/// Variações (MKT-06e) com o conector de teste "vrn": a grade montada no banco (pai com variações, cada uma com item, preço, mínimo e estoque próprios), a
/// escolha padrão, o mesmo preço para todas, os dois formatos (anúncio com variações e família), a criação incerta numa variação, o parcial com "Tentar de novo
/// só as que faltam", o formato que mudou, a variação nova depois de publicado e IDOR.
/// </summary>
public class ListingDraftVariationsTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingDraftHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Draft(Guid account, Guid draft) => $"/api/v1/marketplaces/accounts/{account}/drafts/{draft}";

    private sealed record Variant(Guid Product, Guid Item, string Code);

    /// <summary>Pai de grade com as variações (cor, preço, estoque), mínimo 50 em cada; conta "vrn" no formato dado, a ficha criada. </summary>
    private async Task<(Guid Account, string Seller, Guid Draft, Guid Parent, Guid List, List<Variant> Variants, HttpClient Client)> GradeAsync(
        VariationShape shape, params (string Color, decimal Price, decimal Stock)[] grade)
    {
        var (parent, list, variants) = await ParentAsync(grade);
        var (account, seller) = await _h.AccountAsync(A, list, channel: VariationTestConnector.ChannelCode);
        VariationTestConnector.Shapes[seller] = shape;
        var client = await _h.ClientAsync(A);
        var draft = (await JsonAsync(await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts",
            new { productId = parent, confirmOtherType = true }))).GetProperty("id").GetGuid();
        await _h.RunAsync(A, account);
        return (account, seller, draft, parent, list, variants, client);
    }

    private async Task<(Guid Parent, Guid List, List<Variant> Variants)> ParentAsync(params (string Color, decimal Price, decimal Stock)[] grade)
    {
        VariationTestConnector.Clock = _h.Clock;
        var (parent, _, _) = await _h.ProductAsync(A, 0m);
        var variants = new List<Variant>();
        foreach (var (color, _, stock) in grade)
        {
            var (product, item, code) = await _h.ProductAsync(A, stock);
            TestMinimumPrices.Minimums[item] = 50m;
            await _h.WithDbAsync(A, async db =>
            {
                var row = await db.Products.SingleAsync(p => p.Id == product);
                row.VariantOfProductId = parent;
                row.VariantAttributes = new Dictionary<string, string> { ["Cor"] = color };
                await db.SaveChangesAsync();
                return 0;
            });
            variants.Add(new Variant(product, item, code));
        }

        await _h.WithDbAsync(A, async db =>
        {
            (await db.Products.SingleAsync(p => p.Id == parent)).HasVariants = true;
            await db.SaveChangesAsync();
            return 0;
        });
        var list = await _h.PriceListAsync(A, variants.Select((v, i) => (v.Product, grade[i].Price)).ToDictionary(p => p.Product, p => p.Item2));
        return (parent, list, variants);
    }

    private static async Task<JsonElement> VariationsAsync(HttpClient client, Guid account, Guid draft) =>
        await JsonAsync(await client.GetAsync(Draft(account, draft) + "/variations"));

    private static async Task<HttpResponseMessage> PublishAsync(HttpClient client, Guid account, Guid draft)
    {
        var preview = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/preview"));
        preview.GetProperty("canPublish").GetBoolean().Should().BeTrue(preview.ToString());
        return await client.PostAsJsonAsync(Draft(account, draft) + "/publish",
            new { version = preview.GetProperty("version").GetUInt32(), previewVersion = preview.GetProperty("previewVersion").GetString() });
    }

    private static int CreatesOf(string seller, string sku) => VariationTestConnector.Creates.Count(c => c.Seller == seller && c.Data.Sku == sku);

    [Fact]
    public async Task Anuncio_com_variacoes_marca_as_com_estoque_e_cada_variacao_nasce_vinculada()
    {
        var (account, seller, draft, _, _, variants, client) = await GradeAsync(VariationShape.InListing, ("Azul", 90m, 5m), ("Preto", 90m, 3m), ("Verde", 90m, 0m));

        // CA 1: marcadas por padrão as que têm estoque publicado; a sem estoque, desmarcada com o motivo. A leitura não grava.
        var section = await VariationsAsync(client, account, draft);
        var lines = section.GetProperty("variations").EnumerateArray().ToList();
        lines.Should().HaveCount(3);
        lines.Single(l => l.GetProperty("label").GetString() == "Verde").GetProperty("selected").GetBoolean().Should().BeFalse();
        lines.Single(l => l.GetProperty("label").GetString() == "Verde").GetProperty("reason").GetString().Should().Be("Sem estoque para publicar.");
        lines.Where(l => l.GetProperty("label").GetString() != "Verde").Should().OnlyContain(l => l.GetProperty("selected").GetBoolean());
        (await _h.WithDbAsync(A, db => db.ListingDraftVariations.CountAsync(v => v.DraftId == draft))).Should().Be(0, "GET nunca grava");
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Ready);

        // CA 6: um anúncio só, com as duas variações; cada uma ganha o vínculo confirmado (fonte Published) com o produto dela e o estado publicado.
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _h.RunAsync(A, account);
        var created = VariationTestConnector.Creates.Where(c => c.Seller == seller).Select(c => c.Data).ToList();
        created.Should().ContainSingle();
        created[0].Variations.Select(v => v.Sku).Should().BeEquivalentTo([variants[0].Code, variants[1].Code]);
        created[0].Variations.Should().OnlyContain(v => v.Price == 90m);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Published);
        var links = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.AccountId == account && !k.IsDeleted).ToListAsync());
        links.Should().HaveCount(2).And.OnlyContain(k => k.VariationId != null && k.Source == ListingLinkSource.Published && k.IsConfirmed);
        links.Select(k => k.ProductId).Should().BeEquivalentTo([variants[0].Product, variants[1].Product]);
        var ids = links.Select(k => k.Id).ToList();
        (await _h.WithDbAsync(A, db => db.PublishedStates.CountAsync(s => ids.Contains(s.LinkId)))).Should().Be(2);

        // CA 10: variação nova no produto depois de publicado: sugerida, nunca acrescentada sozinha.
        var (extra, item, _) = await _h.ProductAsync(A, 4m);
        TestMinimumPrices.Minimums[item] = 50m;
        var parent = (await _h.DraftAsync(A, draft)).ProductId;
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.Products.SingleAsync(p => p.Id == extra);
            row.VariantOfProductId = parent;
            row.VariantAttributes = new Dictionary<string, string> { ["Cor"] = "Rosa" };
            await db.SaveChangesAsync();
            return 0;
        });
        var after = await VariationsAsync(client, account, draft);
        after.GetProperty("nextStep").GetString().Should().Be("Ver as variações no canal");
        var rosa = after.GetProperty("variations").EnumerateArray().Single(l => l.GetProperty("label").GetString() == "Rosa");
        rosa.GetProperty("suggestion").GetString().Should().Be("Nova variação no produto: Rosa");
        rosa.GetProperty("suggestionAction").GetString().Should().Be("Acrescentar ao anúncio");
        VariationTestConnector.Creates.Count(c => c.Seller == seller).Should().Be(1);
    }

    /// <summary>A impressão digital do conteúdo confirmado no "Enviar alterações" (MKT-06f, revisão M2) e a do plano inteiro, calculadas agora.</summary>
    private async Task<(string Confirmed, string Plan)> FingerprintsAsync(Guid account, Guid draft)
    {
        await using var scope = await _h.ScopeAsync(A);
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        var row = await db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == account);
        var ficha = await db.ListingDrafts.AsNoTracking().SingleAsync(d => d.Id == draft);
        var plan = await scope.ServiceProvider.GetRequiredService<ListingPublishPlanner>().PlanAsync(row, ficha);
        return (ListingUpdateExecutor.ConfirmedFingerprint(plan, ficha), plan.ContentFingerprint);
    }

    [Fact]
    public async Task Grade_publicada_preco_e_estoque_das_variacoes_nao_cancelam_o_envio_confirmado()
    {
        var (account, _, draft, _, list, variants, client) = await GradeAsync(VariationShape.InListing, ("Azul", 90m, 5m), ("Preto", 90m, 3m));
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _h.RunAsync(A, account);
        (await _h.DraftAsync(A, draft)).IsPublishedEditable.Should().BeTrue("a grade com anúncio único é editada");
        var before = await FingerprintsAsync(account, draft);

        // MKT-06f (revisão M2): o preço e o estoque de uma variação mudam depois da confirmação; o conteúdo confirmado continua o mesmo (o envio sai).
        await _h.SetPriceAsync(A, list, variants[0].Product, 95m);
        await using (var scope = await _h.ScopeAsync(A))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            var location = await _h.ReadyAsync(A);
            await using var transaction = await db.Database.BeginTransactionAsync();
            (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
                .PostAsync(new StockPosting(StockMovementType.Receipt, variants[1].Item, location, null, 7m, 40m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        await _h.RunAsync(A, account);
        var after = await FingerprintsAsync(account, draft);
        after.Confirmed.Should().Be(before.Confirmed);

        // O conteúdo da ficha mudando, sim, muda o confirmado.
        await _h.WithDbAsync(A, db => db.ListingDrafts.Where(d => d.Id == draft).ExecuteUpdateAsync(u => u.SetProperty(d => d.Title, "Camiseta trocada no meio")));
        (await FingerprintsAsync(account, draft)).Confirmed.Should().NotBe(before.Confirmed);
    }

    [Fact]
    public async Task Precos_diferentes_no_anuncio_com_variacoes_viram_pendencia_e_a_pessoa_escolhe()
    {
        var (account, seller, draft, _, _, variants, client) = await GradeAsync(VariationShape.InListing, ("Azul", 89.90m, 5m), ("Preto", 99.90m, 3m));

        // CA 5: o ERP nunca escolhe o preço; a prévia mostra a pendência com a saída.
        var preview = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/preview"));
        preview.GetProperty("canPublish").GetBoolean().Should().BeFalse();
        var blocker = preview.GetProperty("blockers").EnumerateArray().Single(b => b.GetProperty("code").GetString() == "variations_price_differs");
        blocker.GetProperty("message").GetString().Should()
            .Be("Este canal exige o mesmo preço para todas as variações neste formato: as variações custam de R$ 89,90 a R$ 99,90.");
        blocker.GetProperty("actionLabel").GetString().Should().Be("Publicar só as de R$ 89,90");

        // "Publicar só as de R$ 89,90": a pessoa desmarca as outras; aí publica.
        var section = await VariationsAsync(client, account, draft);
        (await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft) + "/variations",
            new { productIds = new[] { variants[0].Product }, version = section.GetProperty("version").GetUInt32() }))).GetProperty("variations")
            .EnumerateArray().Count(l => l.GetProperty("selected").GetBoolean()).Should().Be(1);
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _h.RunAsync(A, account);
        VariationTestConnector.Creates.Single(c => c.Seller == seller).Data.Variations.Should().ContainSingle(v => v.Sku == variants[0].Code && v.Price == 89.90m);
    }

    [Fact]
    public async Task Familia_publica_uma_por_variacao_confere_a_incerta_e_tenta_so_as_que_faltam()
    {
        var (account, seller, draft, _, _, variants, client) = await GradeAsync(VariationShape.ListingPerVariation, ("Azul", 90m, 5m), ("Preto", 95m, 3m), ("Verde", 99m, 2m));
        VariationTestConnector.Modes[variants[1].Code] = VariationTestConnector.CreateMode.Lost;
        VariationTestConnector.Modes[variants[2].Code] = VariationTestConnector.CreateMode.Reject;

        // CA 7: preços diferentes não impedem a família; cada variação vira um anúncio, com chave própria.
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 6; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        // A incerta foi achada pela conferência (nunca recriada); a recusada ficou com o motivo: "Publicado em parte: 2 de 3".
        CreatesOf(seller, variants[0].Code).Should().Be(1);
        CreatesOf(seller, variants[1].Code).Should().Be(1, "R-05 por variação: a criação sem resposta é procurada, nunca repetida");
        CreatesOf(seller, variants[2].Code).Should().Be(1);
        var published = await _h.DraftAsync(A, draft);
        published.Status.Should().Be(ListingDraftStatus.Published);
        published.PublishNote.Should().StartWith("Publicado em parte: 2 de 3.");
        var preview = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/preview"));
        preview.GetProperty("progress").GetString().Should().Be("2 de 3 publicadas");
        preview.GetProperty("canRetryMissing").GetBoolean().Should().BeTrue();
        var links = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.AccountId == account && !k.IsDeleted).ToListAsync());
        links.Should().HaveCount(2).And.OnlyContain(k => k.VariationId == null && k.Source == ListingLinkSource.Published);
        links.Select(k => k.ProductId).Should().BeEquivalentTo([variants[0].Product, variants[1].Product]);

        // CA 8: "Tentar de novo só as que faltam" não repete o que já foi publicado.
        VariationTestConnector.Modes[variants[2].Code] = VariationTestConnector.CreateMode.Ok;
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/variations/retry", new { version = published.Version }))).GetProperty("status")
            .GetString().Should().Be("Publishing");
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        CreatesOf(seller, variants[0].Code).Should().Be(1);
        CreatesOf(seller, variants[1].Code).Should().Be(1);
        CreatesOf(seller, variants[2].Code).Should().Be(2);
        var done = await _h.DraftAsync(A, draft);
        done.Status.Should().Be(ListingDraftStatus.Published);
        done.PublishNote.Should().BeNull();
    }

    [Fact]
    public async Task Familia_com_variacao_conferindo_e_a_proxima_fora_da_regra_nao_volta_a_rascunho_nem_recria()
    {
        var (account, seller, draft, _, _, variants, client) = await GradeAsync(VariationShape.ListingPerVariation, ("Azul", 90m, 5m), ("Preto", 95m, 3m));

        // As duas sem resposta e ainda não achadas: a ordem entre elas é a das linhas; a que sair primeiro fica conferindo.
        foreach (var v in variants)
        {
            VariationTestConnector.Modes[v.Code] = VariationTestConnector.CreateMode.Lost;
            VariationTestConnector.Hidden[v.Code] = true;
        }

        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        await _h.RunAsync(A, account);
        var checking = await _h.WithDbAsync(A, db => db.ListingDraftVariations.SingleAsync(v => v.DraftId == draft && v.Status == DraftVariationStatus.Checking));
        var first = variants.Single(v => v.Product == checking.ProductId);
        var next = variants.Single(v => v.Product != checking.ProductId);

        // A próxima saiu da regra (o mínimo passou do preço) com a primeira ainda conferindo: só ela fica "Não publicada"; a ficha segue publicando.
        TestMinimumPrices.Minimums[next.Item] = 200m;
        for (var i = 0; i < 2; i++)
        {
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
            await _h.RunAsync(A, account);
        }

        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Publishing);
        (await _h.WithDbAsync(A, db => db.ListingDraftVariations.SingleAsync(v => v.DraftId == draft && v.ProductId == next.Product))).Status
            .Should().Be(DraftVariationStatus.Failed);
        var reopened = await client.PostAsJsonAsync(Draft(account, draft) + "/reopen", new { version = (await _h.DraftAsync(A, draft)).Version });
        reopened.StatusCode.Should().Be(HttpStatusCode.Conflict, "com variação enviada ao canal a ficha não volta a Rascunho");

        // A conferência acha o anúncio da primeira: publicada em parte, sem criar de novo.
        VariationTestConnector.Hidden.TryRemove(first.Code, out _);
        for (var i = 0; i < 3; i++)
        {
            _h.Clock.Advance(TimeSpan.FromMinutes(16));
            await _h.RunAsync(A, account);
        }

        CreatesOf(seller, first.Code).Should().Be(1);
        CreatesOf(seller, next.Code).Should().Be(0);
        var done = await _h.DraftAsync(A, draft);
        done.Status.Should().Be(ListingDraftStatus.Published);
        done.PublishNote.Should().StartWith("Publicado em parte: 1 de 2.");
    }

    [Fact]
    public async Task Formato_que_mudou_no_tentar_so_as_que_faltam_nao_volta_a_rascunho()
    {
        var (account, seller, draft, _, _, variants, client) = await GradeAsync(VariationShape.ListingPerVariation, ("Azul", 90m, 5m), ("Preto", 95m, 3m));
        VariationTestConnector.Modes[variants[1].Code] = VariationTestConnector.CreateMode.Reject;
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        var partial = await _h.DraftAsync(A, draft);
        partial.Status.Should().Be(ListingDraftStatus.Published);

        // O canal mudou de formato antes do "só as que faltam": nada novo é criado e a ficha fica publicada em parte, com o motivo.
        VariationTestConnector.Shapes[seller] = VariationShape.InListing;
        VariationTestConnector.Modes[variants[1].Code] = VariationTestConnector.CreateMode.Ok;
        (await client.PostAsJsonAsync(Draft(account, draft) + "/variations/retry", new { version = partial.Version })).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        CreatesOf(seller, variants[0].Code).Should().Be(1);
        CreatesOf(seller, variants[1].Code).Should().Be(1);
        var done = await _h.DraftAsync(A, draft);
        done.Status.Should().Be(ListingDraftStatus.Published);
        done.PublishNote.Should().Contain(ListingVariationRules.ShapeChangedNote);
    }

    [Fact]
    public async Task Variacao_enviada_sem_resposta_e_nunca_achada_trava_corrigir_e_excluir_mas_encerra_sem_nada_publicado()
    {
        var (account, seller, draft, _, _, variants, client) = await GradeAsync(VariationShape.ListingPerVariation, ("Azul", 90m, 5m), ("Preto", 95m, 3m));
        VariationTestConnector.Modes[variants[0].Code] = VariationTestConnector.CreateMode.Lost;
        VariationTestConnector.Hidden[variants[0].Code] = true;
        VariationTestConnector.Modes[variants[1].Code] = VariationTestConnector.CreateMode.Reject;
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 8; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(61));
        }

        // As 4 conferências não acharam a primeira: a ficha fica "Não publicado: erro", mas a variação foi enviada (a marca permanente fica).
        var failed = await _h.DraftAsync(A, draft);
        failed.Status.Should().Be(ListingDraftStatus.Failed);
        (await _h.WithDbAsync(A, db => db.ListingDraftVariations.SingleAsync(v => v.DraftId == draft && v.ProductId == variants[0].Product))).FirstSentAt
            .Should().NotBeNull();
        var reopen = await client.PostAsJsonAsync(Draft(account, draft) + "/reopen", new { version = failed.Version });
        reopen.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await reopen.Content.ReadAsStringAsync()).Should().Contain("variations_sent");
        (await client.PostAsJsonAsync(Draft(account, draft) + "/delete", new { version = failed.Version })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // De outra conta, a mesma ficha é 404 (nunca 409, que diria que ela existe).
        var (otherAccount, _) = await _h.AccountAsync(A, channel: VariationTestConnector.ChannelCode);
        (await client.PostAsJsonAsync(Draft(otherAccount, draft) + "/reopen", new { version = failed.Version })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // "Tentar de novo" procura antes de criar: achou a primeira, nada em dobro.
        VariationTestConnector.Hidden.TryRemove(variants[0].Code, out _);
        (await client.PostAsJsonAsync(Draft(account, draft) + "/retry", new { version = failed.Version })).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        CreatesOf(seller, variants[0].Code).Should().Be(1, "a variação enviada é procurada, nunca recriada às cegas");
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Published);
    }

    [Fact]
    public async Task Ficha_com_tudo_recusado_encerra_e_a_publicada_nao()
    {
        var (account, _, draft, _, _, variants, client) = await GradeAsync(VariationShape.ListingPerVariation, ("Azul", 90m, 5m));
        VariationTestConnector.Modes[variants[0].Code] = VariationTestConnector.CreateMode.Reject;
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        // Recusada pelo canal antes de criar: nada ficou no ar, a ficha encerra.
        var failed = await _h.DraftAsync(A, draft);
        failed.Status.Should().Be(ListingDraftStatus.Failed);
        (await client.PostAsJsonAsync(Draft(account, draft) + "/close", new { version = failed.Version })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Closed);
    }

    [Fact]
    public async Task Procura_que_acha_o_anuncio_da_variacao_irma_nao_religa_o_vinculo()
    {
        var (account, seller, draft, _, _, variants, client) = await GradeAsync(VariationShape.ListingPerVariation, ("Azul", 90m, 5m), ("Preto", 95m, 3m));
        VariationTestConnector.Modes[variants[1].Code] = VariationTestConnector.CreateMode.Reject;
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        // M2: no "só as que faltam", a procura pelo SKU da Preto devolve o anúncio da Azul (já ligado a ela): a Preto fica com o motivo, o vínculo da Azul fica.
        var partial = await _h.DraftAsync(A, draft);
        VariationTestConnector.Alias[variants[1].Code] = variants[0].Code;
        VariationTestConnector.Modes[variants[1].Code] = VariationTestConnector.CreateMode.Ok;
        (await client.PostAsJsonAsync(Draft(account, draft) + "/variations/retry", new { version = partial.Version })).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        var links = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.AccountId == account && !k.IsDeleted).ToListAsync());
        links.Should().ContainSingle().Which.ProductId.Should().Be(variants[0].Product);
        (await _h.WithDbAsync(A, db => db.ListingDraftVariations.SingleAsync(v => v.DraftId == draft && v.ProductId == variants[1].Product))).Status
            .Should().Be(DraftVariationStatus.Failed);
        CreatesOf(seller, variants[1].Code).Should().Be(1);
    }

    [Fact]
    public async Task Produto_com_grade_em_canal_sem_variacoes_nao_ganha_ficha()
    {
        var (parent, list, _) = await ParentAsync(("Azul", 90m, 5m));
        var (account, _) = await _h.AccountAsync(A, list, channel: PublishTestConnector.ChannelCode);
        var client = await _h.ClientAsync(A);
        var response = await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts", new { productId = parent, confirmOtherType = true });
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).Should().Contain("variations_not_supported");
    }

    [Fact]
    public async Task Formato_que_mudou_entre_a_previa_e_a_execucao_nao_cria_nada()
    {
        var (account, seller, draft, _, _, _, client) = await GradeAsync(VariationShape.InListing, ("Azul", 90m, 5m), ("Preto", 90m, 3m));
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);

        // CA 9 (R-19): o canal passou a "um anúncio por variação" depois da prévia.
        VariationTestConnector.Shapes[seller] = VariationShape.ListingPerVariation;
        await _h.RunAsync(A, account);
        VariationTestConnector.Creates.Count(c => c.Seller == seller).Should().Be(0);
        var stopped = await _h.DraftAsync(A, draft);
        stopped.Status.Should().Be(ListingDraftStatus.Ready);
        stopped.PublishNote.Should().Be(ListingVariationRules.ShapeChangedNote);
    }

    [Fact]
    public async Task Anuncio_unico_recusado_porque_o_formato_mudou_para_com_a_nota_e_nao_cria_nada()
    {
        // MKT-06h2 CA 3 (revisão M3): a prévia e a execução concordam no formato, mas o canal recusa a criação dizendo que o formato da conta mudou.
        var (account, seller, draft, _, _, _, client) = await GradeAsync(VariationShape.InListing, ("Azul", 90m, 5m), ("Preto", 90m, 3m));
        VariationTestConnector.ShapeRefused[seller] = true;
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 3; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        VariationTestConnector.Creates.Count(c => c.Seller == seller).Should().Be(1, "a recusa é resposta certa: nada a conferir nem a repetir");
        VariationTestConnector.Shelf.GetValueOrDefault(seller).Should().BeNullOrEmpty();
        var stopped = await _h.DraftAsync(A, draft);
        stopped.Status.Should().Be(ListingDraftStatus.Ready);
        stopped.PublishNote.Should().Be(ListingVariationRules.ShapeChangedNote);
        (await _h.WithDbAsync(A, db => db.ListingLinks.CountAsync(k => k.AccountId == account && !k.IsDeleted))).Should().Be(0);
        (await _h.WithDbAsync(A, db => db.Listings.CountAsync(l => l.AccountId == account))).Should().Be(0);
    }

    [Fact]
    public async Task Familia_com_variacao_recusada_porque_o_formato_mudou_marca_so_ela_e_termina_o_resto()
    {
        // MKT-06h2 CA 3 (revisão M3): no meio da família, o canal recusa uma variação pelo formato; só ela fica "Não publicada" com a nota e as outras seguem.
        var (account, seller, draft, _, _, variants, client) = await GradeAsync(VariationShape.ListingPerVariation, ("Azul", 90m, 5m), ("Preto", 95m, 3m), ("Verde", 99m, 2m));
        VariationTestConnector.ShapeRefused[variants[1].Code] = true;
        (await PublishAsync(client, account, draft)).StatusCode.Should().Be(HttpStatusCode.OK);
        for (var i = 0; i < 6; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        CreatesOf(seller, variants[0].Code).Should().Be(1);
        CreatesOf(seller, variants[1].Code).Should().Be(1, "recusada antes de criar: nunca repetida nem conferida");
        CreatesOf(seller, variants[2].Code).Should().Be(1);
        var rows = await _h.WithDbAsync(A, db => db.ListingDraftVariations.AsNoTracking().Where(v => v.DraftId == draft).ToListAsync());
        var refused = rows.Single(v => v.ProductId == variants[1].Product);
        refused.Status.Should().Be(DraftVariationStatus.Failed);
        rows.Where(v => v.ProductId != variants[1].Product).Should().OnlyContain(v => v.Status != DraftVariationStatus.Failed && v.Status != DraftVariationStatus.Checking);
        var done = await _h.DraftAsync(A, draft);
        done.Status.Should().Be(ListingDraftStatus.Published);
        done.PublishNote.Should().StartWith("Publicado em parte: 2 de 3.");
        var links = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.AccountId == account && !k.IsDeleted).ToListAsync());
        links.Select(k => k.ProductId).Should().BeEquivalentTo([variants[0].Product, variants[2].Product]);
    }

    [Fact]
    public async Task Variacao_de_outro_produto_conta_ou_empresa_e_404()
    {
        var (account, _, draft, _, _, _, client) = await GradeAsync(VariationShape.InListing, ("Azul", 90m, 5m));
        var (other, _, _) = await _h.ProductAsync(A, 1m);
        var version = (await VariationsAsync(client, account, draft)).GetProperty("version").GetUInt32();

        // CA 12: variação que não é do pai da ficha: 404 igual ao de inexistente.
        (await client.PutAsJsonAsync(Draft(account, draft) + "/variations", new { productIds = new[] { other }, version })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PutAsJsonAsync(Draft(account, draft) + "/variations", new { productIds = new[] { Guid.NewGuid() }, version })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);

        // A ficha noutra conta da mesma empresa, ou noutra empresa: 404.
        var (otherAccount, _) = await _h.AccountAsync(A, channel: VariationTestConnector.ChannelCode);
        (await client.GetAsync(Draft(otherAccount, draft) + "/variations")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var outsider = await _h.ClientAsync(B);
        (await outsider.GetAsync(Draft(account, draft) + "/variations")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Familia_pesa_as_variacoes_nos_tetos_no_lote_e_no_tentar_so_as_que_faltam()
    {
        var (account, seller, draft, parent, _, variants, client) = await GradeAsync(VariationShape.ListingPerVariation, ("Azul", 90m, 5m), ("Preto", 95m, 3m), ("Verde", 99m, 2m));
        VariationTestConnector.Modes[variants[2].Code] = VariationTestConnector.CreateMode.Reject;
        var batches = $"/api/v1/marketplaces/accounts/{account}/listing-batches";
        // A ficha de grade entra num lote (ligada no banco: o job pula a ficha já aberta).
        var batch = (await JsonAsync(await client.PostAsJsonAsync(batches, new { productIds = new[] { parent } }))).GetProperty("id").GetGuid();
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<ListingBatchFiller>().FillAsync(batch);
        }

        await _h.WithDbAsync(A, db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE marketplaces.listing_drafts SET batch_id = {batch} WHERE id = {draft}"));

        // Revisão M2: a família de 3 variações cria 3 anúncios: com teto 2 (por envio e por dia), não cabe no lote nem uma a uma.
        await SetCapsAsync(client, account, 2, 2);
        var preview = await JsonAsync(await client.PostAsJsonAsync($"{batches}/{batch}/preview", new { draftIds = new[] { draft } }));
        (preview.GetProperty("now").GetInt32(), preview.GetProperty("later").GetInt32()).Should().Be((0, 1));
        (await JsonAsync(await client.PostAsJsonAsync($"{batches}/{batch}/publish", new { draftIds = new[] { draft }, previewVersion = preview.GetProperty("previewVersion").GetString() }),
            HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingBatchRules.SendCapCode);
        (await JsonAsync(await PublishAsync(client, account, draft), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingBatchRules.DayCapCode);

        // Com teto 3, o lote leva a ficha e a janela conta os 3 anúncios.
        await SetCapsAsync(client, account, 3, 3);
        preview = await JsonAsync(await client.PostAsJsonAsync($"{batches}/{batch}/preview", new { draftIds = new[] { draft } }));
        (preview.GetProperty("now").GetInt32(), preview.GetProperty("later").GetInt32()).Should().Be((1, 0));
        (await JsonAsync(await client.PostAsJsonAsync($"{batches}/{batch}/publish", new { draftIds = new[] { draft }, previewVersion = preview.GetProperty("previewVersion").GetString() })))
            .GetProperty("sent").GetInt32().Should().Be(1);
        (await CapsAsync(client, account)).GetProperty("sentInWindow").GetInt32().Should().Be(3);
        for (var i = 0; i < 4; i++)
        {
            await _h.RunAsync(A, account);
            _h.Clock.Advance(TimeSpan.FromMinutes(2));
        }

        var published = await _h.DraftAsync(A, draft);
        published.PublishNote.Should().StartWith("Publicado em parte: 2 de 3.");

        // Revisão M3: "Tentar de novo só as que faltam" passa pelo teto do dia (as publicadas contam; a que volta pesa 1): com teto 2, 409 e nada muda.
        VariationTestConnector.Modes[variants[2].Code] = VariationTestConnector.CreateMode.Ok;
        await SetCapsAsync(client, account, 2, 2);
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/variations/retry", new { version = published.Version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingBatchRules.DayCapCode);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Published);
        (await _h.WithDbAsync(A, db => db.ListingDraftVariations.SingleAsync(v => v.DraftId == draft && v.ProductId == variants[2].Product))).Status
            .Should().Be(DraftVariationStatus.Failed);
        await SetCapsAsync(client, account, 3, 3);
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/variations/retry", new { version = published.Version }))).GetProperty("status")
            .GetString().Should().Be("Publishing");
        (await CapsAsync(client, account)).GetProperty("sentInWindow").GetInt32().Should().Be(3, "a variação que voltou conta uma vez, pela tentativa nova");
        CreatesOf(seller, variants[0].Code).Should().Be(1);
    }

    private static async Task<JsonElement> CapsAsync(HttpClient client, Guid account) =>
        await JsonAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{account}/publish-caps"));

    private static async Task SetCapsAsync(HttpClient client, Guid account, int perSend, int perDay)
    {
        var caps = await CapsAsync(client, account);
        await JsonAsync(await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/publish-caps",
            new { publishPerSendMax = perSend, publishPerDayMax = perDay, version = caps.GetProperty("version").GetUInt32() }));
    }
}
