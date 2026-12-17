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
/// Conector de teste da adoção (MKT-06i): a leitura do anúncio vem de <see cref="Reads"/> (montada pelo teste) e toda escrita no canal (criar, alterar, situação,
/// descrição, foto, estoque, preço) fica em <see cref="Writes"/>, que a adoção nunca pode tocar. Nenhum canal real.
/// </summary>
internal sealed class AdoptTestConnector(string channel) : IMarketplaceConnector
{
    public const string ChannelCode = "adp";

    /// <summary>O que o canal responde na leitura, por anúncio no canal.</summary>
    public static ConcurrentDictionary<string, ConnectorResult<ListingContentRead>> Reads { get; } = new(StringComparer.Ordinal);

    /// <summary>Toda escrita no canal: (vendedor, anúncio, o quê).</summary>
    public static ConcurrentQueue<(string Seller, string ListingId, string What)> Writes { get; } = new();

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste da adoção";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.ListingPublish | ConnectorCapabilities.ListingEdit | ConnectorCapabilities.ListingStatus;

    public ConnectorLimits Limits { get; } = new(1000, null, TimeSpan.FromHours(6), TimeSpan.FromSeconds(5), TimeSpan.FromDays(2), 50, "teste: valores montados");

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

    public int ReadListingContentCalls => 2;

    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();

    public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<ConnectorResult<ListingData>> GetListingAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Reads.TryGetValue(listingId, out var read)
            ? read.IsSuccess ? ConnectorResult<ListingData>.Ok(read.Value.Listing) : ConnectorResult<ListingData>.Fail(read.Error!)
            : ConnectorResult<ListingData>.Fail(ConnectorError.NotFound()));

    public Task<ConnectorResult<ListingContentRead>> ReadListingContentAsync(ChannelCall call, string listingId, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        meter.Count();
        meter.Count();
        return Task.FromResult(Reads.TryGetValue(listingId, out var read) ? read : ConnectorResult<ListingContentRead>.Fail(ConnectorError.NotFound()));
    }

    public Task<ConnectorResult<ListingData>> UpdateListingAsync(ChannelCall call, string listingId, ListingChanges changes, CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((call.Account.SellerId, listingId, "update"));
        return GetListingAsync(call, listingId, cancellationToken);
    }

    public Task<ConnectorResult<ChannelStatusWrite>> SetListingStatusAsync(ChannelCall call, string listingId, ListingStatusChange status, CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((call.Account.SellerId, listingId, "status"));
        return Task.FromResult(ConnectorResult<ChannelStatusWrite>.Ok(new ChannelStatusWrite(ListingStatusRules.Target(status))));
    }

    public Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((call.Account.SellerId, listingId, "description"));
        return Task.FromResult(ConnectorResult<ChannelDescriptionWrite>.Fail(ConnectorError.Rejected("bad", "teste")));
    }

    public Task<ConnectorResult<ListingData>> CreateListingAsync(ChannelCall call, ListingDraftData draft, Guid attemptKey, CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((call.Account.SellerId, "-", "create"));
        return Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Rejected("bad", "teste")));
    }

    public Task<ConnectorResult<ChannelPictureData>> UploadPictureAsync(ChannelCall call, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((call.Account.SellerId, "-", "picture"));
        return Task.FromResult(ConnectorResult<ChannelPictureData>.Fail(ConnectorError.Rejected("bad", "teste")));
    }

    public Task<ConnectorResult<ChannelStockWrite>> SetStockAsync(ChannelCall call, string listingId, string? variationId, int quantity, CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((call.Account.SellerId, listingId, "stock"));
        return Task.FromResult(ConnectorResult<ChannelStockWrite>.Fail(ConnectorError.Rejected("bad", "teste")));
    }

    public Task<ConnectorResult<ChannelPriceWrite>> SetPriceAsync(ChannelCall call, string listingId, string? variationId, decimal price, CancellationToken cancellationToken = default)
    {
        Writes.Enqueue((call.Account.SellerId, listingId, "price"));
        return Task.FromResult(ConnectorResult<ChannelPriceWrite>.Fail(ConnectorError.Rejected("bad", "teste")));
    }

    /// <summary>A leitura de um anúncio simples do vendedor: título, duas fotos, categoria, marca, descrição e condição.</summary>
    public static ConnectorResult<ListingContentRead> Read(
        string external, string seller, string title, bool groupTitle = false, string? description = "Dobradiça de aço inox.", IReadOnlyList<string>? unreadable = null) =>
        ConnectorResult<ListingContentRead>.Ok(new ListingContentRead(
            new ListingData(external, seller, title, "SKU-1", null, ListingStatus.Active, ListingFulfillment.Seller, false, 100m, 5m, null, [])
            {
                Content = new ListingContent(title, description, ["PIC-1", "PIC-2"], "CAT1", [new ListingContentFeature("BRAND", null, "Marca Teste")], "gold"),
                EditRules = ListingEditRules.None,
            },
            description, ListingCondition.New, groupTitle, unreadable ?? []));
}

/// <summary>
/// Adotar anúncio importado (MKT-06i) com o conector "adp": a leitura só pela fila, a prévia, a ficha criada sem nada no canal, o mínimo que bloqueia o envio, o
/// "Desfazer adoção", o lote (tetos, retenção, resumo), as respostas fora do esperado e IDOR entre empresas.
/// </summary>
public class ListingAdoptionTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingDraftHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Listings(Guid account) => $"/api/v1/marketplaces/accounts/{account}/listings";

    private static string Batches(Guid account) => $"/api/v1/marketplaces/accounts/{account}/adoption-batches";

    /// <summary>Conta "adp" com tabela (150) e mínimo (100); o produto tem estoque. Devolve a conta, o vendedor, o produto e o item.</summary>
    private async Task<(Guid Account, string Seller, Guid Product, Guid Item)> AccountAsync(Tenant tenant)
    {
        var (product, item, _) = await _h.ProductAsync(tenant, 10m);
        TestMinimumPrices.Minimums[item] = 100m;
        var list = await _h.PriceListAsync(tenant, new Dictionary<Guid, decimal> { [product] = 150m });
        var (account, seller) = await _h.AccountAsync(tenant, list, channel: AdoptTestConnector.ChannelCode);
        return (account, seller, product, item);
    }

    /// <summary>Anúncio importado vinculado ao produto; com <paramref name="minimum"/>, o estado publicado do vínculo tem o alvo 150 e esse mínimo.</summary>
    private async Task<(Guid Listing, string External)> ListingAsync(Tenant tenant, Guid account, string seller, Guid product, string title, decimal? minimum = 100m,
        bool groupTitle = false, IReadOnlyList<string>? unreadable = null)
    {
        var listing = await _h.LinkedListingAsync(tenant, account, product, title);
        var external = await _h.WithDbAsync(tenant, async db =>
        {
            var row = await db.Listings.AsNoTracking().SingleAsync(l => l.Id == listing);
            if (minimum is { } min)
            {
                var link = await db.ListingLinks.AsNoTracking().SingleAsync(k => k.ListingId == listing);
                var state = PublishedState.For(link.Id);
                ListingPublishAdopter.ApplyPublished(state, 100m, 5m, 150m, min, 10, _h.Clock.GetUtcNow());
                db.PublishedStates.Add(state);
                await db.SaveChangesAsync();
            }

            return row.ExternalId;
        });
        AdoptTestConnector.Reads[external] = AdoptTestConnector.Read(external, seller, title, groupTitle,
            unreadable?.Contains(AdoptionParts.Description) == true ? null : "Dobradiça de aço inox.", unreadable);
        return (listing, external);
    }

    private static async Task<JsonElement> AdoptionAsync(HttpClient client, Guid account, Guid listing) =>
        await JsonAsync(await client.GetAsync($"{Listings(account)}/{listing}/adoption"));

    /// <summary>Pede a leitura, roda a fila e confirma a adoção; devolve o resultado.</summary>
    private async Task<JsonElement> AdoptAsync(HttpClient client, Guid account, Guid listing, HttpStatusCode status = HttpStatusCode.OK)
    {
        (await client.PostAsync($"{Listings(account)}/{listing}/adoption/read", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        var ready = await AdoptionAsync(client, account, listing);
        ready.GetProperty("state").GetString().Should().Be("Ready");
        return await JsonAsync(await client.PostAsJsonAsync($"{Listings(account)}/{listing}/adopt",
            new { adoptionId = ready.GetProperty("adoptionId").GetGuid(), version = ready.GetProperty("version").GetUInt32() }), status);
    }

    [Fact]
    public async Task Adotar_le_pela_fila_cria_a_ficha_e_nao_muda_nada_no_canal()
    {
        var (account, seller, product, _) = await AccountAsync(A);
        var (listing, external) = await ListingAsync(A, account, seller, product, "Dobradiça antiga");
        var client = await _h.ClientAsync(A);

        // CA 1 e 2: elegível; "Adotar anúncio" só pede a leitura à fila (a chave é o id do anúncio no ERP, nenhum conteúdo na fila).
        var view = await AdoptionAsync(client, account, listing);
        (view.GetProperty("eligible").GetBoolean(), view.GetProperty("state").GetString(), view.GetProperty("confirm").GetString())
            .Should().Be((true, "None", ListingAdoptionRules.ConfirmMessage));
        (await client.PostAsync($"{Listings(account)}/{listing}/adoption/read", null)).EnsureSuccessStatusCode();
        var requests = await _h.RequestsAsync(A, account);
        requests.Should().ContainSingle().Which.Should().Match<SyncRequest>(r => r.Kind == ListingAdoptionSyncKinds.Adopt && r.Key == listing.ToString());

        // CA 2 e 3: a leitura chega; a prévia mostra o que foi lido (fotos só como referência) e o preço do canal e o do sistema.
        await _h.RunAsync(A, account);
        var ready = await AdoptionAsync(client, account, listing);
        ready.GetProperty("state").GetString().Should().Be("Ready");
        var preview = ready.GetProperty("preview");
        (preview.GetProperty("title").GetString(), preview.GetProperty("pictures").GetInt32(), preview.GetProperty("description").GetString())
            .Should().Be(("Dobradiça antiga", 2, "Dobradiça de aço inox."));
        preview.GetProperty("attributes").EnumerateArray().Single().GetProperty("origin").GetString().Should().Be("Do canal");
        (ready.GetProperty("price").GetProperty("channelPrice").GetDecimal(), ready.GetProperty("price").GetProperty("systemPrice").GetDecimal()).Should().Be((100m, 150m));

        // CA 3: confirmar cria a ficha em "Publicado", ligada ao anúncio; nada vai ao canal e nada novo entra na fila.
        var adopted = await JsonAsync(await client.PostAsJsonAsync($"{Listings(account)}/{listing}/adopt",
            new { adoptionId = ready.GetProperty("adoptionId").GetGuid(), version = ready.GetProperty("version").GetUInt32() }));
        adopted.GetProperty("state").GetString().Should().Be("Adopted");
        var draftId = adopted.GetProperty("draftId").GetGuid();
        var draft = await _h.DraftAsync(A, draftId);
        (draft.Status, draft.Title, draft.PicturesFromChannel, draft.ProductId, draft.AdoptedAt.HasValue).Should()
            .Be((ListingDraftStatus.Published, "Dobradiça antiga", true, product, true));
        var (row, link, state) = await _h.WithDbAsync(A, async db =>
        {
            var k = await db.ListingLinks.AsNoTracking().SingleAsync(x => x.ListingId == listing);
            return (await db.Listings.AsNoTracking().SingleAsync(l => l.Id == listing), k, await db.PublishedStates.AsNoTracking().SingleAsync(s => s.LinkId == k.Id));
        });
        (row.Origin, row.DraftId, row.ChannelPrice).Should().Be((ListingOrigin.Adopted, draftId, 100m));
        (link.Status, link.ProductId).Should().Be((ListingLinkStatus.Confirmed, product));
        (state.PriceTarget, state.PricePublished).Should().Be((150m, 100m), "adotar não muda preço nem estoque");
        (await _h.RequestsAsync(A, account)).Should().HaveCount(1);
        AdoptTestConnector.Writes.Should().NotContain(w => w.Seller == seller);

        // CA 4 e 5: a ficha passa a editar pela 06f; adotar de novo, 409.
        var edit = await JsonAsync(await client.GetAsync($"{Listings(account)}/{listing}/edit"));
        (edit.GetProperty("editable").GetBoolean(), edit.GetProperty("adopted").GetBoolean(), edit.GetProperty("canUndoAdoption").GetBoolean())
            .Should().Be((true, true, true));
        (await JsonAsync(await client.PostAsync($"{Listings(account)}/{listing}/adoption/read", null), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingAdoptionRules.NotEligibleCode);

        // CA 9: o canal mudou depois da adoção: a releitura marca "Alterado no canal" e nada é enviado.
        AdoptTestConnector.Reads[external] = AdoptTestConnector.Read(external, seller, "Dobradiça mudada no painel");
        (await client.PostAsync($"{Listings(account)}/{listing}/read-channel", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        (await JsonAsync(await client.GetAsync($"{Listings(account)}/{listing}/edit"))).GetProperty("changedInChannel").GetBoolean().Should().BeTrue();
        AdoptTestConnector.Writes.Should().NotContain(w => w.Seller == seller);

        // CA 17 e 19: de outra empresa, 404; só ver não pede leitura (403); editar sem publicar não envia ao canal (403).
        (await (await _h.ClientAsync(tenancy.TenantB)).GetAsync($"{Listings(account)}/{listing}/adoption")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var viewer = await _h.ClientAsync(A, ["marketplaces.view"]);
        (await viewer.PostAsync($"{Listings(account)}/{listing}/adoption/read", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var editor = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await editor.PostAsJsonAsync($"{Listings(account)}/{listing}/send-changes", new { version = 0 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Titulo_do_canal_vira_nome_do_grupo_e_descricao_que_nao_deu_para_ler_vem_do_produto()
    {
        var (account, seller, product, _) = await AccountAsync(A);
        var (listing, _) = await ListingAsync(A, account, seller, product, "Dobradiça montada pelo canal", groupTitle: true, unreadable: [AdoptionParts.Description]);
        var client = await _h.ClientAsync(A);

        (await client.PostAsync($"{Listings(account)}/{listing}/adoption/read", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        var preview = (await AdoptionAsync(client, account, listing)).GetProperty("preview");
        preview.GetProperty("groupTitle").GetBoolean().Should().BeTrue();
        preview.GetProperty("notes").EnumerateArray().Select(n => n.GetString()).Should().Contain(AdoptionParts.Note(AdoptionParts.Description));

        var draftId = (await AdoptAsync(client, account, listing)).GetProperty("draftId").GetGuid();
        var draft = await _h.DraftAsync(A, draftId);
        draft.GroupName.Should().Be("Dobradiça montada pelo canal");
        draft.Description.Should().Contain("Mesa de madeira", "sem a descrição do canal, a ficha começa com a do produto");
    }

    [Fact]
    public async Task Leitura_recusada_ou_de_outro_vendedor_nao_cria_ficha()
    {
        var (account, seller, product, _) = await AccountAsync(A);
        var client = await _h.ClientAsync(A);

        // CA 18: 403 no anúncio (vem como "não encontrado"): "Não adotado" com o motivo, sem ficha.
        var (forbidden, external) = await ListingAsync(A, account, seller, product, "Dobradiça bloqueada");
        AdoptTestConnector.Reads[external] = ConnectorResult<ListingContentRead>.Fail(ConnectorError.NotFound());
        (await client.PostAsync($"{Listings(account)}/{forbidden}/adoption/read", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        var view = await AdoptionAsync(client, account, forbidden);
        (view.GetProperty("state").GetString(), view.GetProperty("reason").GetString()).Should().Be(("NotAdopted", "Não adotado: " + ListingAdoptionRules.ForbiddenReason));

        // CA 18: resposta de outro vendedor: falha de integração, sem ficha.
        var (other, otherExternal) = await ListingAsync(A, account, seller, product, "Dobradiça de outro");
        AdoptTestConnector.Reads[otherExternal] = AdoptTestConnector.Read(otherExternal, "OUTRO", "Dobradiça de outro");
        (await client.PostAsync($"{Listings(account)}/{other}/adoption/read", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        (await AdoptionAsync(client, account, other)).GetProperty("reason").GetString().Should().Be("Não adotado: " + ListingAdoptionRules.IntegrationReason);
        (await _h.WithDbAsync(A, db => db.ListingDrafts.IgnoreQueryFilters().CountAsync(d => d.AccountId == account))).Should().Be(0);
        AdoptTestConnector.Writes.Should().NotContain(w => w.Seller == seller);
    }

    [Fact]
    public async Task Abaixo_do_minimo_adota_mas_nao_envia_e_a_segunda_ficha_do_produto_e_recusada()
    {
        var (account, seller, product, _) = await AccountAsync(A);
        var (listing, _) = await ListingAsync(A, account, seller, product, "Dobradiça sem mínimo", minimum: null);
        var client = await _h.ClientAsync(A);

        // CA 11 e 12: sem preço mínimo a adoção vale, o canal não muda, e o envio fica bloqueado com o motivo.
        var adopted = await AdoptAsync(client, account, listing);
        var draftId = adopted.GetProperty("draftId").GetGuid();
        var current = await JsonAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{account}/drafts/{draftId}"));
        (await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts/{draftId}", new
        {
            title = "Dobradiça renomeada", groupName = (string?)null, condition = "New", warrantyMonths = 12, manufacturingDays = 5, listingType = "gold",
            description = (string?)null, version = current.GetProperty("version").GetUInt32(),
        })).EnsureSuccessStatusCode();
        var edit = await JsonAsync(await client.GetAsync($"{Listings(account)}/{listing}/edit"));
        (edit.GetProperty("belowMinimum").GetString(), edit.GetProperty("canSend").GetBoolean()).Should().Be((ListingStatusService.NoMinimumMessage, false));
        (await client.PostAsJsonAsync($"{Listings(account)}/{listing}/send-changes", new { version = edit.GetProperty("version").GetUInt32() }))
            .IsSuccessStatusCode.Should().BeFalse();
        await _h.RunAsync(A, account);
        AdoptTestConnector.Writes.Should().NotContain(w => w.Seller == seller);

        // CA 13: outro anúncio do mesmo produto e tipo: 409 draft_exists, nada criado.
        var (second, _) = await ListingAsync(A, account, seller, product, "Dobradiça repetida");
        (await AdoptAsync(client, account, second, HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingDraftService.DraftExistsCode);
        (await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().SingleAsync(l => l.Id == second))).Origin.Should().Be(ListingOrigin.Imported);
    }

    [Fact]
    public async Task Desfazer_volta_a_importado_so_antes_de_editar()
    {
        var (account, seller, product, _) = await AccountAsync(A);
        var (listing, _) = await ListingAsync(A, account, seller, product, "Dobradiça para desfazer");
        var client = await _h.ClientAsync(A);

        // CA 16: antes de editar, "Desfazer adoção" apaga a ficha e o anúncio volta a importado, sem tocar o canal.
        var adopted = await AdoptAsync(client, account, listing);
        var batch = adopted.GetProperty("batchId").GetGuid();
        var undone = await JsonAsync(await client.PostAsync($"{Batches(account)}/{batch}/undo", null));
        undone.GetProperty("message").GetString().Should().StartWith("Adoção desfeita");
        var row = await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().SingleAsync(l => l.Id == listing));
        (row.Origin, row.DraftId).Should().Be((ListingOrigin.Imported, (Guid?)null));
        (await _h.DraftAsync(A, adopted.GetProperty("draftId").GetGuid())).IsDeleted.Should().BeTrue();
        (await AdoptionAsync(client, account, listing)).GetProperty("state").GetString().Should().Be("None");

        // Adotada de novo e editada: desfazer, 409 com o motivo.
        var again = await AdoptAsync(client, account, listing);
        var draftId = again.GetProperty("draftId").GetGuid();
        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        var current = await JsonAsync(await client.GetAsync($"/api/v1/marketplaces/accounts/{account}/drafts/{draftId}"));
        (await client.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts/{draftId}", new
        {
            title = "Dobradiça editada", groupName = (string?)null, condition = "New", warrantyMonths = 12, manufacturingDays = 5, listingType = "gold",
            description = (string?)null, version = current.GetProperty("version").GetUInt32(),
        })).EnsureSuccessStatusCode();
        (await JsonAsync(await client.PostAsync($"{Batches(account)}/{again.GetProperty("batchId").GetGuid()}/undo", null), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingDraft.UndoNotAllowedCode);
        AdoptTestConnector.Writes.Should().NotContain(w => w.Seller == seller);
    }

    [Fact]
    public async Task Lote_adota_os_elegiveis_respeita_os_tetos_e_retem_acima_do_limite()
    {
        var (account, seller, product, _) = await AccountAsync(A);
        var (first, _) = await ListingAsync(A, account, seller, product, "Dobradiça A");
        var (otherProduct, _, _) = await _h.ProductAsync(A, 3m);
        var (second, _) = await ListingAsync(A, account, seller, otherProduct, "Dobradiça B");
        var unlinked = await _h.WithDbAsync(A, async db =>
        {
            var l = Listing.Create(account, new ListingSnapshot("ADP" + Guid.NewGuid().ToString("N")[..10], "Dobradiça sem vínculo", null, null, ListingStatus.Active,
                ListingFulfillment.Seller, false, 80m, 2m, null, null, []), "hx", false, _h.Clock.GetUtcNow());
            db.Listings.Add(l);
            await db.SaveChangesAsync();
            return l.Id;
        });
        var client = await _h.ClientAsync(A);

        // CA 14: a prévia agrupada não grava nem chama o canal; acima do teto por lote, 422.
        var ids = new[] { first, second, unlinked };
        var preview = await JsonAsync(await client.PostAsJsonAsync($"{Listings(account)}/adopt-batch/preview", new { listingIds = ids }));
        (preview.GetProperty("eligible").GetInt32(), preview.GetProperty("notEligible").GetArrayLength(), preview.GetProperty("held").GetBoolean()).Should().Be((2, 1, false));
        preview.GetProperty("notEligible")[0].GetProperty("reason").GetString().Should().Be(ListingAdoptionRules.NoLinkMessage);
        (await _h.RequestsAsync(A, account)).Should().BeEmpty();
        (await client.PostAsJsonAsync($"{Listings(account)}/adopt-batch/preview",
            new { listingIds = Enumerable.Range(0, ListingAdoptionRules.DefaultPerBatch + 1).Select(_ => Guid.NewGuid()).ToArray() }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // CA 14 e 15: o lote lê cada anúncio pela fila e adota quando a leitura chega; o resumo conta adotados e não elegíveis.
        var batch = await JsonAsync(await client.PostAsJsonAsync($"{Listings(account)}/adopt-batch", new { listingIds = ids }));
        var batchId = batch.GetProperty("id").GetGuid();
        (await _h.RequestsAsync(A, account)).Select(r => r.Kind).Should().AllBe(ListingAdoptionSyncKinds.Adopt).And.HaveCount(2);
        await _h.RunAsync(A, account);
        var done = await JsonAsync(await client.GetAsync($"{Batches(account)}/{batchId}"));
        (done.GetProperty("summary").GetString(), done.GetProperty("canUndo").GetBoolean()).Should().Be(("2 adotados · 1 não elegível", true));
        AdoptTestConnector.Writes.Should().NotContain(w => w.Seller == seller);

        // CA 14: acima do limite de lote da conta, quem não aprova deixa o lote retido; outra pessoa aprova, quem pediu não.
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            row.SetBreakerLimits(10, 2m, 1, 1000, 10m, 1000).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            return 0;
        });
        var (third, _) = await ListingAsync(A, account, seller, (await _h.ProductAsync(A, 1m)).Product, "Dobradiça C");
        var (requester, requesterId) = await _h.ClientAndIdAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        var held = await JsonAsync(await requester.PostAsJsonAsync($"{Listings(account)}/adopt-batch", new { listingIds = new[] { third } }));
        (held.GetProperty("state").GetString(), held.GetProperty("requestedBy").GetGuid()).Should().Be(("Held", requesterId));
        (await _h.RequestsAsync(A, account)).Should().HaveCount(2, "o lote retido não lê nada");
        var approver = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.approve"]);
        var approved = await JsonAsync(await approver.PostAsJsonAsync($"{Batches(account)}/{held.GetProperty("id").GetGuid()}/approve",
            new { version = held.GetProperty("version").GetUInt32() }));
        approved.GetProperty("state").GetString().Should().Be("Approved");
        await _h.RunAsync(A, account);
        (await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().SingleAsync(l => l.Id == third))).Origin.Should().Be(ListingOrigin.Adopted);

        // CA 17: o lote de outra empresa não aparece.
        (await (await _h.ClientAsync(tenancy.TenantB)).GetAsync($"{Batches(account)}/{batchId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
