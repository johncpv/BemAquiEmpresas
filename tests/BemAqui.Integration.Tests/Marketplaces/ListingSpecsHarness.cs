using System.Collections.Concurrent;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Conector de teste da ficha técnica (MKT-06b): uma árvore pequena montada por teste (cada teste cria as suas categorias com ids próprios), atributos de todos os
/// tipos e etiquetas, sugestões pelo título, tipos de anúncio por vendedor e a conferência com causas montadas. Nenhum canal real. O acesso do aplicativo é um token
/// fixo de teste, entregue só ao job de plataforma.
/// </summary>
internal sealed class SpecTestConnector(string channel) : IMarketplaceConnector
{
    public const string ChannelCode = "spc";
    public const string Root = "SPCROOT";

    public static ConcurrentDictionary<string, ChannelCategoryData> Categories { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, IReadOnlyList<ChannelAttributeData>> Attributes { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, IReadOnlyList<CategoryPredictionData>> Predictions { get; } = new(StringComparer.Ordinal);

    /// <summary>Categorias em que o canal recusa o acesso do aplicativo, com quantas chamadas chegaram (MKT-06h1 B4).</summary>
    public static ConcurrentDictionary<string, int> AppRefusedCategories { get; } = new(StringComparer.Ordinal);

    /// <summary>Títulos para os quais o canal recusa a sugestão (MKT-06h1 M1).</summary>
    public static ConcurrentDictionary<string, int> RefusedPredictions { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, IReadOnlyList<ListingTypeData>> ListingTypes { get; } = new(StringComparer.Ordinal);

    public static ConcurrentDictionary<string, IReadOnlyList<ListingCheckCauseData>> Causes { get; } = new(StringComparer.Ordinal);

    /// <summary>Quem chamou o canal para ler categoria: "app" (acesso do aplicativo) ou o vendedor da conta. O cache só pode ser escrito com "app".</summary>
    public static ConcurrentBag<string> CategoryCallers { get; } = [];

    public static ConcurrentDictionary<string, ListingDraftData> Validated { get; } = new(StringComparer.Ordinal);

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste da ficha técnica";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.ListingPublish | ConnectorCapabilities.CategoryPredict | ConnectorCapabilities.ListingValidate;

    public ConnectorLimits Limits { get; } = new(1000, null, TimeSpan.FromHours(6), TimeSpan.FromSeconds(5), TimeSpan.FromDays(2), 50, "teste: valores montados");

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

    public IReadOnlyCollection<string> ChannelHosts { get; } = ["canal.teste.com.br"];

    public Uri? CreateListingUrl => new("https://canal.teste.com.br/anunciar");

    public string CategorySite => "SPT";

    /// <summary>As regras declaradas pelo conector de teste (R-18): os números do canal moram aqui.</summary>
    public ListingSpecRules SpecRules { get; } = Rules;

    public static ListingSpecRules Rules { get; } = new(true,
        [
            new NeutralFieldMapping(NeutralField.Brand, "BRAND"),
            new NeutralFieldMapping(NeutralField.Barcode, "GTIN"),
            new NeutralFieldMapping(NeutralField.Sku, "SELLER_SKU"),
            new NeutralFieldMapping(NeutralField.WeightG, "PKG_WEIGHT", SpecUnit.Grams, RequiredForShipping: true),
            new NeutralFieldMapping(NeutralField.HeightCm, "PKG_HEIGHT", SpecUnit.Centimeters, "cm", RequiredForShipping: true),
            new NeutralFieldMapping(NeutralField.Condition, "ITEM_CONDITION"),
        ], 3, 90, 60, null, 255,
        new Dictionary<ListingCondition, string> { [ListingCondition.New] = "c-new", [ListingCondition.Used] = "c-used", [ListingCondition.Refurbished] = "c-ref" }, true);

    /// <summary>Atributos padrão de uma folha: lista obrigatória (marca), texto identificador (modelo), lista opcional (cor), "só para novo", número de envio etc.</summary>
    public static IReadOnlyList<ChannelAttributeData> LeafAttributes() =>
    [
        new("BRAND", "Marca", ChannelAttributeType.List, [], null, [ChannelAttributeTags.Required], [new("b-ferrax", "Ferrax"), new("b-bosch", "Bosch")]),
        new("MODEL", "Modelo", ChannelAttributeType.Text, [], 60, [ChannelAttributeTags.Required, ChannelAttributeTags.Identifier], []),
        new("COLOR", "Cor", ChannelAttributeType.List, [], null, [], [new("red", "Vermelho"), new("blue", "Azul")]),
        new("VOLTAGE", "Voltagem", ChannelAttributeType.List, [], null, [ChannelAttributeTags.NewRequired], [new("v110", "110 V"), new("v220", "220 V")]),
        new("GTIN", "Código de barras", ChannelAttributeType.Text, [], 20, [ChannelAttributeTags.ConditionalRequired, ChannelAttributeTags.Identifier], []),
        new("PKG_WEIGHT", "Peso da embalagem", ChannelAttributeType.Number, [], null, [], []),
        new("PKG_HEIGHT", "Altura da embalagem", ChannelAttributeType.NumberUnit, ["cm", "mm"], null, [], []),
        new("ITEM_CONDITION", "Condição", ChannelAttributeType.List, [], null, [ChannelAttributeTags.Required], [new("c-new", "Novo"), new("c-used", "Usado"), new("c-ref", "Recondicionado")]),
        new("HIDDEN_X", "Escondido", ChannelAttributeType.Text, [], null, [ChannelAttributeTags.Hidden], []),
        new("RO_X", "Só leitura", ChannelAttributeType.Text, [], null, [ChannelAttributeTags.ReadOnly], []),
        new("INF_X", "Inferido", ChannelAttributeType.Text, [], null, [ChannelAttributeTags.Inferred, ChannelAttributeTags.Required], []),
    ];

    /// <summary>Monta uma folha (com atributos) sob um galho novo; devolve o id da folha.</summary>
    public static string Leaf(string name = "Furadeiras", bool catalogOnly = false, IReadOnlyList<ChannelAttributeData>? attributes = null)
    {
        var branch = "SPB" + Guid.NewGuid().ToString("N")[..8];
        var leaf = "SPL" + Guid.NewGuid().ToString("N")[..8];
        Categories[branch] = new ChannelCategoryData(branch, "Ferramentas", [new(Root, "Casa", false), new(branch, "Ferramentas", false)], [new(leaf, name, true)], false, false,
            true, null, 60, 10, 6, 50, []);
        Categories[leaf] = new ChannelCategoryData(leaf, name, [new(Root, "Casa", false), new(branch, "Ferramentas", false), new(leaf, name, true)], [], true, catalogOnly, true,
            null, 60, 10, 6, 50, [ListingCondition.New, ListingCondition.Used, ListingCondition.Refurbished]);
        Attributes[leaf] = attributes ?? LeafAttributes();
        return leaf;
    }

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();

    /// <summary>O galho (pai) da folha montada por <see cref="Leaf"/>.</summary>
    public static string Branch(string leaf) => Categories[leaf].Path[1].Id;

    public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<SellerInfo>.Ok(new SellerInfo(call.Account.SellerId, "Loja", null)));

    public Task<ConnectorResult<ChannelTokens>> RequestAppAccessAsync(ChannelApp app, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelTokens>.Ok(new ChannelTokens(new Secret("token-do-aplicativo-de-teste"), null, TimeSpan.FromHours(1), null, null, null)));

    public Task<ConnectorResult<PublishProfile>> GetPublishProfileAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<PublishProfile>.Ok(new PublishProfile(VariationShape.InListing, false, 60)));

    public Task<ConnectorResult<IReadOnlyList<ChannelCategoryNodeData>>> ListRootCategoriesAsync(ChannelCall call, CancellationToken cancellationToken = default)
    {
        CategoryCallers.Add(Caller(call));
        return Task.FromResult(ConnectorResult<IReadOnlyList<ChannelCategoryNodeData>>.Ok([new(Root, "Casa", false), new("bad id!", "<b>Ruim</b>", true)]));
    }

    public Task<ConnectorResult<ChannelCategoryData>> GetCategoryAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default)
    {
        CategoryCallers.Add(Caller(call));
        if (AppRefusedCategories.ContainsKey(categoryId))
        {
            AppRefusedCategories.AddOrUpdate(categoryId, 1, (_, n) => n + 1);
            return Task.FromResult(ConnectorResult<ChannelCategoryData>.Fail(ConnectorError.AppUnauthorized()));
        }

        return Task.FromResult(Categories.TryGetValue(categoryId, out var category)
            ? ConnectorResult<ChannelCategoryData>.Ok(category)
            : ConnectorResult<ChannelCategoryData>.Fail(ConnectorError.NotFound()));
    }

    public Task<ConnectorResult<IReadOnlyList<ChannelAttributeData>>> GetCategoryAttributesAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default)
    {
        CategoryCallers.Add(Caller(call));
        return Task.FromResult(ConnectorResult<IReadOnlyList<ChannelAttributeData>>.Ok(Attributes.GetValueOrDefault(categoryId) ?? []));
    }

    public async Task<ConnectorResult<IReadOnlyList<CategoryPredictionData>>> PredictCategoryAsync(ChannelCall call, string title, int limit, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        if (RefusedPredictions.ContainsKey(title))
        {
            RefusedPredictions.AddOrUpdate(title, 1, (_, n) => n + 1);
            return ConnectorResult<IReadOnlyList<CategoryPredictionData>>.Fail(ConnectorError.Rejected("refused", "O canal recusou a sugestão."));
        }

        return ConnectorResult<IReadOnlyList<CategoryPredictionData>>.Ok(Predictions.GetValueOrDefault(title) ?? []);
    }

    public Task<ConnectorResult<IReadOnlyList<ListingTypeData>>> ListListingTypesAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ListingTypeData>>.Ok(ListingTypes.GetValueOrDefault(call.Account.SellerId)
            ?? [new("classic", "Clássico", "Exposição padrão"), new("premium", "Premium", "Mais exposição e parcelamento")]));

    public Task<ConnectorResult<IReadOnlyList<ListingCheckCauseData>>> ValidateListingAsync(ChannelCall call, ListingDraftData draft, CancellationToken cancellationToken = default)
    {
        Validated[call.Account.SellerId] = draft;
        return Task.FromResult(ConnectorResult<IReadOnlyList<ListingCheckCauseData>>.Ok(Causes.GetValueOrDefault(call.Account.SellerId) ?? []));
    }

    private static string Caller(ChannelCall call) => call.Account.AccountId == Guid.Empty ? "app" : call.Account.SellerId;
}

/// <summary>Apoio da ficha técnica (MKT-06b): o aplicativo do canal de teste no catálogo, o job de plataforma rodado à mão e a categoria posta no cache por ele.</summary>
internal sealed class ListingSpecsHarness(TenancyFixture tenancy)
{
    public ListingDraftHarness Drafts { get; } = new(tenancy);

    public const string Channel = SpecTestConnector.ChannelCode;

    public async Task AppAsync()
    {
        await using var scope = Drafts.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>();
        var app = await db.MarketplaceApps.FirstOrDefaultAsync(a => a.Channel == Channel);
        if (app is not null)
        {
            return;
        }

        app = new MarketplaceApp { Channel = Channel, CreatedAt = DateTimeOffset.UtcNow };
        db.MarketplaceApps.Add(app);
        app.ClientId = "cliente-" + Channel;
        app.RedirectUri = "https://integracoes.bemaquiapp.com.br/oauth/" + Channel + "/callback";
        app.Status = MarketplaceAppStatus.Active;
        app.CredentialsCipher = scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Security.ISecretProtector>()
            .Protect(BemAqui.BuildingBlocks.Security.SecretScope.Platform, BemAqui.BuildingBlocks.Security.SecretKind.MarketplaceAppCredentials, app.Id, new Secret("segredo-de-teste"));
        app.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
    }

    /// <summary>Roda o job de plataforma do canal de teste (fora de qualquer tenant).</summary>
    public async Task<ChannelCategoryRunResult> RunPlatformJobAsync()
    {
        await AppAsync();
        await using var scope = Drafts.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var connector = services.GetRequiredService<ConnectorRegistry>().Find(Channel)!;
        return await services.GetRequiredService<ChannelCategoryRefresh>().RunChannelAsync(connector);
    }

    /// <summary>Uma folha nova do conector de teste, posta no cache pelo job de plataforma (pedido + job).</summary>
    public async Task<string> CachedLeafAsync(string name = "Furadeiras", bool catalogOnly = false, IReadOnlyList<ChannelAttributeData>? attributes = null)
    {
        var leaf = SpecTestConnector.Leaf(name, catalogOnly, attributes);
        await RequestAsync(leaf);
        (await RunPlatformJobAsync()).Outcome.Should().Be(ChannelCategoryRunResult.Done);
        return leaf;
    }

    /// <summary>Pedido de leitura como se o id viesse do canal (uma sugestão): é o único jeito de um id novo entrar no cache (revisão M1).</summary>
    public async Task RequestAsync(string? categoryId)
    {
        await using var scope = Drafts.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Contracts.IChannelCategoryCatalog>().RequestAsync(Channel, categoryId, null, fromChannel: true, Drafts.Clock.GetUtcNow());
    }

    public async Task<T> WithCatalogAsync<T>(Func<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext, Task<T>> action)
    {
        await using var scope = Drafts.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Infrastructure.Catalog.CatalogDbContext>());
    }

    /// <summary>Conta do canal de teste, com tabela de preço (150) e mínimo (100) para o produto, pronta para a ficha.</summary>
    public async Task<(Guid Account, string Seller, Guid Product, Guid Item)> ScenarioAsync(Tenant tenant, Action<BemAqui.Catalog.Domain.Product>? product = null)
    {
        var (productId, item, _) = await Drafts.ProductAsync(tenant, 10m);
        TestMinimumPrices.Minimums[item] = 100m;
        if (product is not null)
        {
            await Drafts.WithDbAsync(tenant, async db =>
            {
                var p = await db.Products.SingleAsync(x => x.Id == productId);
                product(p);
                return await db.SaveChangesAsync();
            });
        }

        var list = await Drafts.PriceListAsync(tenant, new Dictionary<Guid, decimal> { [productId] = 150m });
        var (account, seller) = await Drafts.AccountAsync(tenant, list, channel: Channel);
        return (account, seller, productId, item);
    }
}
