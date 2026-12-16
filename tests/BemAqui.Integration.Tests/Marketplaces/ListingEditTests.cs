using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Marketplaces.ListingDraftHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Conector de teste de editar e mudar a situação (MKT-06f): publica como o "pub" (mesma vitrine em memória) e acrescenta o conteúdo do anúncio, as travas, o
/// envio de alterações (contado por campo) e pausar, reativar e encerrar. O conteúdo é montado pelo teste. Nenhum canal real.
/// </summary>
internal sealed class EditTestConnector(string channel) : IMarketplaceConnector
{
    public const string ChannelCode = "edt";

    private readonly PublishTestConnector _inner = new(channel);

    /// <summary>O conteúdo que o canal mostra, por anúncio.</summary>
    public static ConcurrentDictionary<string, ListingContent> Contents { get; } = new(StringComparer.Ordinal);

    /// <summary>As travas do canal, por vendedor.</summary>
    public static ConcurrentDictionary<string, ListingEditRules> Rules { get; } = new(StringComparer.Ordinal);

    /// <summary>Vendedores cujo envio de alterações ou mudança de situação o canal recusa.</summary>
    public static ConcurrentDictionary<string, bool> Reject { get; } = new(StringComparer.Ordinal);

    public static ConcurrentQueue<(string Seller, string ListingId, ListingChanges Changes)> Updates { get; } = new();

    public static ConcurrentQueue<(string Seller, string ListingId, ListingStatusChange Change)> StatusCalls { get; } = new();

    /// <summary>Roda antes da resposta de mudar a situação, por anúncio no canal (simula a importação gravando o anúncio no meio, revisão M4).</summary>
    public static ConcurrentDictionary<string, Func<Task>> DuringStatus { get; } = new(StringComparer.Ordinal);

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste de editar";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.ListingPublish | ConnectorCapabilities.ListingEdit | ConnectorCapabilities.ListingStatus;

    public ConnectorLimits Limits => _inner.Limits;

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

    public IReadOnlyCollection<string> ChannelHosts => _inner.ChannelHosts;

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();

    public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) => _inner.GetSellerAsync(call, cancellationToken);

    public Task<ConnectorResult<PublishProfile>> GetPublishProfileAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        _inner.GetPublishProfileAsync(call, cancellationToken);

    public Task<ConnectorResult<ListingData>> CreateListingAsync(ChannelCall call, ListingDraftData draft, Guid attemptKey, CancellationToken cancellationToken = default) =>
        _inner.CreateListingAsync(call, draft, attemptKey, cancellationToken);

    public Task<ConnectorResult<IReadOnlyList<ChannelListingMatch>>> FindListingsBySkuAsync(ChannelCall call, string sku, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        _inner.FindListingsBySkuAsync(call, sku, since, cancellationToken);

    public Task<ConnectorResult<ChannelModerationData>> GetModerationAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default) =>
        _inner.GetModerationAsync(call, listingId, cancellationToken);

    public Task<ConnectorResult<IReadOnlyList<ChannelFeeEstimate>>> EstimateFeesAsync(
        ChannelCall call, string? categoryId, IReadOnlyList<string> listingTypes, decimal price, CancellationToken cancellationToken = default) =>
        _inner.EstimateFeesAsync(call, categoryId, listingTypes, price, cancellationToken);

    public Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, CancellationToken cancellationToken = default) =>
        _inner.SetDescriptionAsync(call, listingId, text, cancellationToken);

    public async Task<ConnectorResult<ListingData>> GetListingAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default)
    {
        var found = await _inner.GetListingAsync(call, listingId, cancellationToken);
        return found.IsSuccess && found.Value is { } listing
            ? ConnectorResult<ListingData>.Ok(listing with
            {
                Content = Contents.GetValueOrDefault(listingId), EditRules = Rules.GetValueOrDefault(call.Account.SellerId, ListingEditRules.None),
            })
            : found;
    }

    public async Task<ConnectorResult<ListingData>> UpdateListingAsync(ChannelCall call, string listingId, ListingChanges changes, CancellationToken cancellationToken = default)
    {
        var seller = call.Account.SellerId;
        Updates.Enqueue((seller, listingId, changes));
        if (Reject.ContainsKey(seller))
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected("bad", "Título com palavra proibida"));
        }

        if (Contents.TryGetValue(listingId, out var content))
        {
            Contents[listingId] = content with
            {
                Title = changes.Title ?? content.Title, Description = changes.Description ?? content.Description, PictureIds = changes.PictureIds ?? content.PictureIds,
                Attributes = changes.Attributes?.Select(a => new ListingContentFeature(a.AttributeId, a.ValueId, a.Value)).ToList() ?? content.Attributes,
                ListingType = changes.ListingType ?? content.ListingType,
            };
        }

        return await GetListingAsync(call, listingId, cancellationToken);
    }

    public async Task<ConnectorResult<ChannelStatusWrite>> SetListingStatusAsync(ChannelCall call, string listingId, ListingStatusChange status, CancellationToken cancellationToken = default)
    {
        var seller = call.Account.SellerId;
        StatusCalls.Enqueue((seller, listingId, status));
        if (Reject.ContainsKey(seller))
        {
            return ConnectorResult<ChannelStatusWrite>.Fail(ConnectorError.Rejected("bad", "O anúncio tem uma venda em andamento"));
        }

        if (DuringStatus.TryRemove(listingId, out var during))
        {
            await during();
        }

        var target = ListingStatusRules.Target(status);
        PublishTestConnector.Status[listingId] = target;
        return ConnectorResult<ChannelStatusWrite>.Ok(new ChannelStatusWrite(target));
    }
}

/// <summary>Cenário comum: conta "edt" com tabela (150) e mínimo (100), produto com estoque e a ficha publicada; o canal mostra o conteúdo publicado.</summary>
internal sealed class ListingEditScenario(ListingDraftHarness h, Tenant tenant)
{
    public static string Listings(Guid account) => $"/api/v1/marketplaces/accounts/{account}/listings";

    public async Task<(Guid Account, string Seller, Guid Draft, Guid Listing, string ExternalId, Guid Product, HttpClient Client)> PublishedAsync()
    {
        PublishTestConnector.Clock = h.Clock;
        var (product, item, _) = await h.ProductAsync(tenant, 10m);
        TestMinimumPrices.Minimums[item] = 100m;
        var list = await h.PriceListAsync(tenant, new Dictionary<Guid, decimal> { [product] = 150m });
        var (account, seller) = await h.AccountAsync(tenant, list, channel: EditTestConnector.ChannelCode);
        var client = await h.ClientAsync(tenant);
        var draftsUrl = $"/api/v1/marketplaces/accounts/{account}/drafts";
        var draft = (await JsonAsync(await client.PostAsJsonAsync(draftsUrl, new { productId = product, listingType = "gold", confirmOtherType = true }))).GetProperty("id").GetGuid();
        await h.RunAsync(tenant, account);
        var preview = await JsonAsync(await client.GetAsync($"{draftsUrl}/{draft}/preview"));
        (await client.PostAsJsonAsync($"{draftsUrl}/{draft}/publish",
            new { version = preview.GetProperty("version").GetUInt32(), previewVersion = preview.GetProperty("previewVersion").GetString() })).EnsureSuccessStatusCode();
        await h.RunAsync(tenant, account);
        await h.RunAsync(tenant, account);
        (await h.DraftAsync(tenant, draft)).Status.Should().Be(ListingDraftStatus.Published);
        var (listing, external, published) = await h.WithDbAsync(tenant, async db =>
        {
            var l = await db.Listings.AsNoTracking().SingleAsync(x => x.AccountId == account && x.DraftId == draft);
            return (l.Id, l.ExternalId, await ListingContentStore.PublishedAsync(db, draft, CancellationToken.None));
        });
        published.Should().NotBeNull("a publicação grava o ponto de partida da comparação");
        EditTestConnector.Contents[external] = published!.Content;
        return (account, seller, draft, listing, external, product, client);
    }

    public static async Task<JsonElement> EditAsync(HttpClient client, Guid account, Guid listing) =>
        await JsonAsync(await client.GetAsync($"{Listings(account)}/{listing}/edit"));

    public static async Task RenameAsync(HttpClient client, Guid account, Guid draft, string title)
    {
        var current = await JsonAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{account}/drafts/{draft}"));
        (await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts/{draft}", new
        {
            title, groupName = (string?)null, condition = "New", warrantyMonths = 12, manufacturingDays = 5, listingType = "gold", description = (string?)null,
            version = current.GetProperty("version").GetUInt32(),
        })).EnsureSuccessStatusCode();
    }
}

/// <summary>
/// Editar o anúncio publicado (MKT-06f CA 1 a 6, 11 e 12) com o conector "edt": o que muda no canal, só o campo mudado indo, a trava do canal, a recusa, o
/// "Alterado no canal" (trazer e reenviar), o produto que mudou, o importado sem edição e IDOR.
/// </summary>
public class ListingEditTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingDraftHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Listing(Guid account, Guid listing) => $"{ListingEditScenario.Listings(account)}/{listing}";

    private static uint VersionOf(JsonElement edit) => edit.GetProperty("version").GetUInt32();

    [Fact]
    public async Task Envia_so_o_campo_que_mudou_e_o_publicado_passa_a_ser_o_enviado()
    {
        var s = new ListingEditScenario(_h, A);
        var (account, seller, draft, listing, external, _, client) = await s.PublishedAsync();

        // Sem mudança, nada a enviar (e a leitura não grava nem chama o canal).
        var edit = await ListingEditScenario.EditAsync(client, account, listing);
        edit.GetProperty("editable").GetBoolean().Should().BeTrue();
        edit.GetProperty("canSend").GetBoolean().Should().BeFalse();
        (await JsonAsync(await client.PostAsJsonAsync(Listing(account, listing) + "/send-changes", new { version = VersionOf(edit) }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingEditService.NothingToSendCode);

        // CA 1 e 2: o título muda na ficha; "O que muda no canal" mostra só ele; enviar entra na fila e só o título vai.
        await ListingEditScenario.RenameAsync(client, account, draft, "Mesa de jantar nova");
        edit = await ListingEditScenario.EditAsync(client, account, listing);
        edit.GetProperty("summary").GetString().Should().Be("Título: alterado");
        var sent = await JsonAsync(await client.PostAsJsonAsync(Listing(account, listing) + "/send-changes", new { version = VersionOf(edit) }));
        sent.GetProperty("sending").GetBoolean().Should().BeTrue();
        await _h.RunAsync(A, account);
        var update = EditTestConnector.Updates.Single(u => u.Seller == seller);
        (update.ListingId, update.Changes.Title, update.Changes.Description, update.Changes.PictureIds, update.Changes.Attributes).Should()
            .Be((external, "Mesa de jantar nova", (string?)null, (IReadOnlyList<string>?)null, (IReadOnlyList<ListingDraftFeature>?)null));
        edit = await ListingEditScenario.EditAsync(client, account, listing);
        (edit.GetProperty("sending").GetBoolean(), edit.GetProperty("canSend").GetBoolean(), edit.GetProperty("updateError").ValueKind).Should()
            .Be((false, false, JsonValueKind.Null));
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Published);

        // CA 2: a recusa do canal fica na ficha, sem nova tentativa; o publicado continua o de antes.
        EditTestConnector.Reject[seller] = true;
        await ListingEditScenario.RenameAsync(client, account, draft, "Mesa proibida");
        edit = await ListingEditScenario.EditAsync(client, account, listing);
        (await client.PostAsJsonAsync(Listing(account, listing) + "/send-changes", new { version = VersionOf(edit) })).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        await _h.RunAsync(A, account);
        EditTestConnector.Updates.Count(u => u.Seller == seller).Should().Be(2);
        edit = await ListingEditScenario.EditAsync(client, account, listing);
        edit.GetProperty("updateError").GetString().Should().StartWith("Alteração recusada pelo canal: ");
        edit.GetProperty("canSend").GetBoolean().Should().BeTrue("a pessoa corrige e envia de novo");
        EditTestConnector.Reject.TryRemove(seller, out _);

        // CA 1: o título travado pelo canal não vai: 422 com o motivo.
        EditTestConnector.Rules[seller] = new ListingEditRules("O título não muda depois da primeira venda.", null, null, []);
        (await _h.WithDbAsync(A, async db =>
        {
            await ListingContentStore.SaveChannelAsync(db, draft, new ChannelContentData(EditTestConnector.Contents[external], EditTestConnector.Rules[seller]), _h.Clock.GetUtcNow(),
                CancellationToken.None);
            return 0;
        })).Should().Be(0);
        edit = await ListingEditScenario.EditAsync(client, account, listing);
        edit.GetProperty("changes").EnumerateArray().Single(c => c.GetProperty("field").GetString() == "title").GetProperty("lockedReason").GetString().Should().Contain("venda");
        (await client.PostAsJsonAsync(Listing(account, listing) + "/send-changes", new { version = VersionOf(edit) })).StatusCode.Should()
            .Be(HttpStatusCode.UnprocessableEntity);
        EditTestConnector.Rules.TryRemove(seller, out _);

        // CA 12: de outra empresa, 404; sem marketplaces.publish, 403.
        (await (await _h.ClientAsync(tenancy.TenantB)).GetAsync(Listing(account, listing) + "/edit")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var editor = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await editor.PostAsJsonAsync(Listing(account, listing) + "/send-changes", new { version = VersionOf(edit) })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Alterado_no_canal_nunca_sobrescreve_e_traz_para_a_ficha_ou_reenvia()
    {
        var s = new ListingEditScenario(_h, A);
        var (account, seller, draft, listing, external, _, client) = await s.PublishedAsync();

        // CA 4: a releitura traz um título feito no painel do canal; o anúncio ganha "Alterado no canal" e nada é enviado.
        EditTestConnector.Contents[external] = EditTestConnector.Contents[external] with { Title = "Mesa feita no painel" };
        (await client.PostAsync(Listing(account, listing) + "/read-channel", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        var edit = await ListingEditScenario.EditAsync(client, account, listing);
        edit.GetProperty("changedInChannel").GetBoolean().Should().BeTrue();
        edit.GetProperty("channelSummary").GetString().Should().Be("Título: alterado");
        EditTestConnector.Updates.Should().NotContain(u => u.Seller == seller);
        (await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().SingleAsync(l => l.Id == listing))).ChangedInChannelAt.Should().NotBeNull();

        // Revisão M1: "Enviar alterações" fica parado com o motivo (409); só trazer ou reenviar resolvem.
        await ListingEditScenario.RenameAsync(client, account, draft, "Mesa da ficha");
        edit = await ListingEditScenario.EditAsync(client, account, listing);
        (edit.GetProperty("canSend").GetBoolean(), edit.GetProperty("blocker").GetString()).Should().Be((false, ListingEditService.ChangedInChannelMessage));
        (await JsonAsync(await client.PostAsJsonAsync(Listing(account, listing) + "/send-changes", new { version = VersionOf(edit) }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingEditService.ChangedInChannelCode);

        // CA 5: "Reenviar a ficha" manda o título da ficha de volta.
        (await client.PostAsJsonAsync(Listing(account, listing) + "/resend", new { version = VersionOf(edit) })).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        EditTestConnector.Updates.Single(u => u.Seller == seller).Changes.Title.Should().NotBe("Mesa feita no painel");
        (await ListingEditScenario.EditAsync(client, account, listing)).GetProperty("changedInChannel").GetBoolean().Should().BeFalse();

        // CA 5: de novo alterado; "Trazer para a ficha" leva o conteúdo do canal à ficha, sem enviar.
        EditTestConnector.Contents[external] = EditTestConnector.Contents[external] with { Title = "Mesa do painel 2" };
        (await client.PostAsync(Listing(account, listing) + "/read-channel", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        edit = await ListingEditScenario.EditAsync(client, account, listing);
        edit.GetProperty("changedInChannel").GetBoolean().Should().BeTrue();
        var brought = await JsonAsync(await client.PostAsJsonAsync(Listing(account, listing) + "/bring-from-channel", new { version = VersionOf(edit) }));
        brought.GetProperty("changedInChannel").GetBoolean().Should().BeFalse();
        brought.GetProperty("canSend").GetBoolean().Should().BeFalse("a ficha ficou igual ao canal");
        var after = await _h.DraftAsync(A, draft);
        (after.Title, after.PicturesFromChannel).Should().Be(("Mesa do painel 2", true));
        EditTestConnector.Updates.Count(u => u.Seller == seller).Should().Be(1);
    }

    [Fact]
    public async Task Ficha_que_muda_depois_da_confirmacao_nao_vai_ao_canal()
    {
        var (account, seller, draft, listing, _, _, client) = await new ListingEditScenario(_h, A).PublishedAsync();
        await ListingEditScenario.RenameAsync(client, account, draft, "Mesa confirmada");
        var edit = await ListingEditScenario.EditAsync(client, account, listing);
        (await client.PostAsJsonAsync(Listing(account, listing) + "/send-changes", new { version = VersionOf(edit) })).EnsureSuccessStatusCode();

        // Revisão M2: quem só tem marketplaces.edit muda o título com o envio na fila; a fila não manda o conteúdo que ninguém com publish confirmou.
        var editor = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        await ListingEditScenario.RenameAsync(editor, account, draft, "Mesa trocada no meio");
        await _h.RunAsync(A, account);
        EditTestConnector.Updates.Should().NotContain(u => u.Seller == seller);
        var after = await _h.DraftAsync(A, draft);
        (after.ChannelUpdateAt, after.ChannelUpdateError).Should().Be(((DateTimeOffset?)null, ListingDraft.ChangedAfterConfirmationMessage));
        edit = await ListingEditScenario.EditAsync(client, account, listing);
        edit.GetProperty("canSend").GetBoolean().Should().BeTrue("quem publica confere e envia de novo");
    }

    [Fact]
    public async Task Produto_que_mudou_marca_a_ficha_sem_enviar()
    {
        var s = new ListingEditScenario(_h, A);
        var (account, seller, draft, listing, _, product, client) = await s.PublishedAsync();

        // CA 6: o nome de venda muda no Catálogo; o evento marca "O produto mudou"; nada vai ao canal.
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.Products.SingleAsync(p => p.Id == product);
            row.SaleName = "Mesa de jantar renovada";
            await db.SaveChangesAsync();
            return 0;
        });
        await using (var scope = await _h.ScopeAsync(A))
        {
            await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ListingProductWatcher>(scope.ServiceProvider)
                .CheckAsync(product);
        }

        var edit = await ListingEditScenario.EditAsync(client, account, listing);
        edit.GetProperty("productChanged").GetBoolean().Should().BeTrue();
        edit.GetProperty("productSummary").GetString().Should().Contain("nome");
        EditTestConnector.Updates.Should().NotContain(u => u.Seller == seller);

        // "Atualizar a ficha com o produto": a ficha recebe o nome; o "O que muda no canal" mostra o título, para a pessoa enviar.
        var taken = await JsonAsync(await client.PostAsJsonAsync(Listing(account, listing) + "/take-from-product", new { version = VersionOf(edit) }));
        taken.GetProperty("productChanged").GetBoolean().Should().BeFalse();
        (await _h.DraftAsync(A, draft)).Title.Should().Be("Mesa de jantar renovada");
        taken.GetProperty("canSend").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Importado_nao_edita_o_conteudo()
    {
        var (product, _, _) = await _h.ProductAsync(A, 5m);
        var (account, _) = await _h.AccountAsync(A, channel: EditTestConnector.ChannelCode);
        var listing = await _h.LinkedListingAsync(A, account, product, "Mesa importada");
        var client = await _h.ClientAsync(A);

        // CA 11: "Feito no canal: edite o conteúdo lá"; enviar, 409 not_published_by_system.
        var edit = await ListingEditScenario.EditAsync(client, account, listing);
        (edit.GetProperty("editable").GetBoolean(), edit.GetProperty("origin").GetString()).Should().Be((false, "Imported"));
        (await JsonAsync(await client.PostAsJsonAsync(Listing(account, listing) + "/send-changes", new { version = 0 }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingEditService.NotPublishedBySystemCode);
    }
}
