using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.Integration.Tests.Tenancy;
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
/// Conector de teste de fotos e descrição (MKT-06c): recebe a foto <b>pelos bytes</b> (conta chamadas, bytes e o hash do que chegou), recusa ou falha por hash
/// quando o teste pede, e grava a descrição do anúncio criado. Regras: pelo menos 1 foto, 6 sem categoria, 500 px, JPEG ou PNG, descrição obrigatória até 60
/// caracteres e "estoque" proibido no título. Nenhum canal real; nenhum endereço de foto existe no contrato.
/// </summary>
internal sealed class PictureTestConnector(string channel) : IMarketplaceConnector
{
    public const string ChannelCode = "pic";

    public static readonly string Storage = Directory.CreateTempSubdirectory("bemaqui-ficha-fotos-").FullName;

    public static ConcurrentQueue<(string Seller, string Sha256, int Bytes, string ContentType)> Uploads { get; } = new();

    public static ConcurrentDictionary<string, ConnectorError> FailPicture { get; } = new(StringComparer.Ordinal);

    public static ConcurrentQueue<(string Seller, string ListingId, string Text)> Descriptions { get; } = new();

    /// <summary>Hashes para os quais o canal diz que recebeu, mas devolve um id fora da forma (achado B2).</summary>
    public static ConcurrentBag<string> InvalidId { get; } = [];

    public static ConcurrentDictionary<string, ConnectorError> FailDescription { get; } = new(StringComparer.Ordinal);

    public string Channel { get; } = channel;

    public string DisplayName => "Canal de teste das fotos";

    public string RequiredModule => "partner_apps";

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.ListingPublish | ConnectorCapabilities.PictureUpload;

    public ConnectorLimits Limits { get; } = new(1000, null, TimeSpan.FromHours(6), TimeSpan.FromSeconds(5), TimeSpan.FromDays(2), 50, "teste: valores montados");

    public ListingMediaRules MediaRules { get; } = new(1, 6, 500, 5 * 1024 * 1024, ["image/jpeg", "image/png"], ["gold_pro"], 60, true, ["estoque"]);

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];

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

    public async Task<ConnectorResult<ChannelPictureData>> UploadPictureAsync(ChannelCall call, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken = default)
    {
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        var sha = Convert.ToHexStringLower(SHA256.HashData(content.Span));
        Uploads.Enqueue((call.Account.SellerId, sha, content.Length, contentType));
        return FailPicture.TryGetValue(sha, out var error) ? ConnectorResult<ChannelPictureData>.Fail(error)
            : ConnectorResult<ChannelPictureData>.Ok(new(InvalidId.Contains(sha) ? "id com espaço" : "PIC-" + sha[..12]));
    }

    public Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, CancellationToken cancellationToken = default)
    {
        Descriptions.Enqueue((call.Account.SellerId, listingId, text));
        return Task.FromResult(FailDescription.TryGetValue(call.Account.SellerId, out var error)
            ? ConnectorResult<ChannelDescriptionWrite>.Fail(error)
            : ConnectorResult<ChannelDescriptionWrite>.Ok(new(true)));
    }
}

/// <summary>
/// Fotos e descrição da ficha (MKT-06c) com o conector de teste "pic": escolher e ordenar só fotos limpas da galeria do produto, envio pelos bytes lidos pelo
/// Catálogo, reaproveitamento por hash na mesma conta (e novo envio em outra), recusa sem nova tentativa, falha passageira com nova tentativa, galeria que
/// mudou, descrição própria com avisos e reenvio, e IDOR.
/// </summary>
public class ListingDraftPicturesTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingDraftHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Draft(Guid account, Guid draft) => $"/api/v1/marketplaces/accounts/{account}/drafts/{draft}";

    private static string[] Codes(JsonElement media) => media.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()!).ToArray();

    private static JsonElement Picture(JsonElement media, Guid attachment) =>
        media.GetProperty("pictures").EnumerateArray().Single(p => p.GetProperty("attachmentId").GetGuid() == attachment);

    /// <summary>Conta "pic" com tabela (150) e mínimo (100), e o produto com estoque. Devolve (conta, vendedor, produto).</summary>
    private async Task<(Guid Account, string Seller, Guid Product)> ScenarioAsync(Tenant tenant)
    {
        var (product, item, _) = await _h.ProductAsync(tenant, 10m);
        TestMinimumPrices.Minimums[item] = 100m;
        var list = await _h.PriceListAsync(tenant, new Dictionary<Guid, decimal> { [product] = 150m });
        var (account, seller) = await _h.AccountAsync(tenant, list, channel: PictureTestConnector.ChannelCode);
        return (account, seller, product);
    }

    /// <summary>Uma foto na galeria do produto, gravada como o caminho seguro da CAT-10b deixa (arquivo no armazenamento, anexo com hash e situação do antivírus).</summary>
    private Task<(Guid Attachment, string Sha256, int Bytes)> PhotoAsync(Tenant tenant, Guid product, int width, int height, string type = "image/png",
        ScanStatus scan = ScanStatus.Clean) => _h.WithDbAsync(tenant, async db =>
    {
        var bytes = Parties.TestImages.Png(width, height);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await using var scope = await _h.ScopeAsync(tenant);
        string path;
        using (var stream = new MemoryStream(bytes))
        {
            path = await scope.ServiceProvider.GetRequiredService<IFileStorage>().SaveAsync(stream);
        }

        var attachment = new Attachment
        {
            OwnerType = "ProductPhoto", OwnerId = product, FileName = "foto.png", ContentType = type, Size = bytes.Length, Sha256 = sha, StoragePath = path,
            ScanStatus = scan, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Attachments.Add(attachment);
        var position = await db.ProductPhotos.CountAsync(p => p.ProductId == product);
        db.ProductPhotos.Add(new ProductPhoto
        {
            ProductId = product, AttachmentId = attachment.Id, Position = position, ContentType = type, Width = width, Height = height, FileName = "foto.png", Sha256 = sha,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
        return (attachment.Id, sha, bytes.Length);
    });

    private static async Task<Guid> CreateAsync(HttpClient client, Guid account, Guid product, string? type = null, bool confirm = false) =>
        (await JsonAsync(await client.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts", new { productId = product, listingType = type, confirmOtherType = confirm })))
        .GetProperty("id").GetGuid();

    private static async Task<JsonElement> MediaAsync(HttpClient client, Guid account, Guid draft) => await JsonAsync(await client.GetAsync(Draft(account, draft) + "/media"));

    private static async Task<HttpResponseMessage> PicturesAsync(HttpClient client, Guid account, Guid draft, params Guid[] ids)
    {
        var version = (await MediaAsync(client, account, draft)).GetProperty("version").GetUInt32();
        return await client.PutAsJsonAsync(Draft(account, draft) + "/pictures", new { attachmentIds = ids, version });
    }

    private static int UploadsOf(string seller) => PictureTestConnector.Uploads.Count(u => u.Seller == seller);

    private static int UploadsOf(string seller, string sha256) => PictureTestConnector.Uploads.Count(u => u.Seller == seller && u.Sha256 == sha256);

    [Fact]
    public async Task Escolhe_e_ordena_so_foto_limpa_envia_pelos_bytes_e_reaproveita_por_hash_na_conta()
    {
        var (account, seller, product) = await ScenarioAsync(A);
        var big = await PhotoAsync(A, product, 800, 800);
        var wide = await PhotoAsync(A, product, 900, 700);
        var small = await PhotoAsync(A, product, 420, 380);
        var pending = await PhotoAsync(A, product, 600, 600, scan: ScanStatus.Pending);
        var webp = await PhotoAsync(A, product, 700, 700, "image/webp");
        await PhotoAsync(A, product, 650, 650, scan: ScanStatus.Infected);
        var client = await _h.ClientAsync(A);
        var draft = await CreateAsync(client, account, product);

        // CA 1: a ficha vem com as que servem, na ordem da galeria; quem não serve aparece com o motivo; a infectada nunca existiu.
        var media = await MediaAsync(client, account, draft);
        media.GetProperty("pictures").GetArrayLength().Should().Be(5);
        (media.GetProperty("selectedCount").GetInt32(), media.GetProperty("maxPictures").GetInt32()).Should().Be((2, 6));
        Picture(media, big.Attachment).GetProperty("principal").GetBoolean().Should().BeTrue();
        Picture(media, small.Attachment).GetProperty("problem").GetString().Should().Be("Pequena: 420 × 380 px, o canal pede 500 px");
        Picture(media, pending.Attachment).GetProperty("chip").GetString().Should().Be("pending");
        Picture(media, webp.Attachment).GetProperty("chip").GetString().Should().Be("format");
        media.GetRawText().Should().NotContain(big.Sha256, "o hash nunca sai na API (CA 11)");
        Codes(media).Should().BeEmpty();
        media.GetProperty("nextStep").GetString().Should().Be(ListingMediaService.NextStepDone);

        // Não serve, de outro produto ou de outra empresa: recusada sem gravar.
        (await JsonAsync(await PicturesAsync(client, account, draft, big.Attachment, small.Attachment), HttpStatusCode.UnprocessableEntity))
            .GetProperty("code").GetString().Should().Be(ListingMediaService.PictureNotUsableCode);
        var (otherProduct, _, _) = await _h.ProductAsync(A, 1m);
        var foreign = await PhotoAsync(A, otherProduct, 800, 801);
        (await PicturesAsync(client, account, draft, foreign.Attachment)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _h.RequestsAsync(A, account)).Should().NotContain(r => r.Kind == ListingMediaSyncKinds.Picture);

        // Reordenar (a principal é a primeira) sem mexer na galeria; a ficha "Pronta" pede um envio por foto.
        media = await JsonAsync(await PicturesAsync(client, account, draft, wide.Attachment, big.Attachment));
        (Picture(media, wide.Attachment).GetProperty("position").GetInt32(), Picture(media, big.Attachment).GetProperty("position").GetInt32()).Should().Be((0, 1));
        (await _h.WithDbAsync(A, db => db.ProductPhotos.AsNoTracking().Where(p => p.ProductId == product).OrderBy(p => p.Position).Select(p => p.AttachmentId).FirstAsync()))
            .Should().Be(big.Attachment, "a galeria do produto não muda");
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Ready);
        (await _h.RequestsAsync(A, account)).Where(r => r.Kind == ListingMediaSyncKinds.Picture).Select(r => r.Key)
            .Should().BeEquivalentTo([ListingMediaSyncKinds.PictureKey(account, big.Sha256), ListingMediaSyncKinds.PictureKey(account, wide.Sha256)]);

        // CA 4: os bytes do arquivo chegam ao canal (mesmo hash, mesmo tamanho), uma chamada por foto; o id fica por conta e hash.
        await _h.RunAsync(A, account);
        PictureTestConnector.Uploads.Where(u => u.Seller == seller).Select(u => (u.Sha256, u.Bytes, u.ContentType))
            .Should().BeEquivalentTo([(big.Sha256, big.Bytes, "image/png"), (wide.Sha256, wide.Bytes, "image/png")]);
        (await _h.WithDbAsync(A, db => db.ChannelPictures.AsNoTracking().Where(c => c.AccountId == account).Select(c => c.ExternalId).ToListAsync()))
            .Should().BeEquivalentTo(["PIC-" + big.Sha256[..12], "PIC-" + wide.Sha256[..12]]);
        Picture(await MediaAsync(client, account, draft), big.Attachment).GetProperty("chip").GetString().Should().Be("sent");

        // CA 5: outra ficha da mesma conta com a mesma foto não sobe de novo; em outra conta, sobe.
        var second = await CreateAsync(client, account, product, "premium", confirm: true);
        (await PicturesAsync(client, account, second, big.Attachment)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        UploadsOf(seller).Should().Be(2);
        var (otherAccount, otherSeller) = await _h.AccountAsync(A, (await _h.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == account))).PriceListId,
            channel: PictureTestConnector.ChannelCode);
        var third = await CreateAsync(client, otherAccount, product);
        (await PicturesAsync(client, otherAccount, third, big.Attachment)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, otherAccount);
        PictureTestConnector.Uploads.Where(u => u.Seller == otherSeller).Select(u => u.Sha256).Should().Equal(big.Sha256);
    }

    [Fact]
    public async Task Recusa_fica_sem_nova_tentativa_e_falha_passageira_volta_para_a_fila()
    {
        var (account, seller, product) = await ScenarioAsync(A);
        var refused = await PhotoAsync(A, product, 820, 820);
        var flaky = await PhotoAsync(A, product, 830, 830);
        PictureTestConnector.FailPicture[refused.Sha256] = ConnectorError.Rejected("bad_picture", "Imagem com <b>marca d'água</b> https://x.com");
        PictureTestConnector.FailPicture[flaky.Sha256] = ConnectorError.Transient();
        var client = await _h.ClientAsync(A);
        var draft = await CreateAsync(client, account, product);

        // A passageira não grava nada e o pedido continua na fila para nova tentativa.
        (await PicturesAsync(client, account, draft, flaky.Attachment)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        (await _h.RequestsAsync(A, account)).Single(r => r.Key == ListingMediaSyncKinds.PictureKey(account, flaky.Sha256)).Status.Should().Be(BemAqui.Marketplaces.Domain.SyncRequestStatus.Pending);
        (await _h.WithDbAsync(A, db => db.ChannelPictures.AsNoTracking().CountAsync(c => c.AccountId == account && c.Sha256 == flaky.Sha256))).Should().Be(0);

        (await PicturesAsync(client, account, draft, refused.Attachment, flaky.Attachment)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);

        // CA 6: a recusada fica "Recusada pelo canal: {motivo}" (texto limpo), a ficha volta a ter pendência, e nada pede novo envio dela.
        var media = await MediaAsync(client, account, draft);
        Picture(media, refused.Attachment).GetProperty("chip").GetString().Should().Be("rejected");
        Picture(media, refused.Attachment).GetProperty("channelReason").GetString().Should().Be("Imagem com marca d'água");
        Codes(media).Should().Contain("picture_rejected");
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Draft);

        (await _h.RequestsAsync(A, account)).Single(r => r.Key == ListingMediaSyncKinds.PictureKey(account, refused.Sha256)).Status.Should().Be(BemAqui.Marketplaces.Domain.SyncRequestStatus.Done);

        var before = UploadsOf(seller, refused.Sha256);
        (await PicturesAsync(client, account, draft, flaky.Attachment, refused.Attachment)).EnsureSuccessStatusCode();
        (await _h.RequestsAsync(A, account)).Count(r => r.Key == ListingMediaSyncKinds.PictureKey(account, refused.Sha256)).Should().Be(1, "recusada não volta à fila");
        UploadsOf(seller, refused.Sha256).Should().Be(before);

        // B1 (06d): "Tentar de novo" só com marketplaces.publish e depois de 15 minutos da recusa; aí a foto volta à fila.
        var version = (await _h.DraftAsync(A, draft)).Version;
        var editor = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await editor.PostAsJsonAsync(Draft(account, draft) + "/pictures/retry", new { version })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/pictures/retry", new { version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingMediaService.PictureRetryWaitCode);
        _h.Clock.Advance(TimeSpan.FromMinutes(16));
        PictureTestConnector.FailPicture.TryRemove(refused.Sha256, out _);
        PictureTestConnector.InvalidId.Add(refused.Sha256);
        (await client.PostAsJsonAsync(Draft(account, draft) + "/pictures/retry", new { version })).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        UploadsOf(seller, refused.Sha256).Should().Be(before + 1);

        // B2: o canal disse que recebeu, mas o id veio fora da forma: fica recusada, e salvar a ficha não reenvia.
        Picture(await MediaAsync(client, account, draft), refused.Attachment).GetProperty("channelReason").GetString().Should().Be(ListingPictureExecutor.InvalidIdReason);
        (await PicturesAsync(client, account, draft, refused.Attachment, flaky.Attachment)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        UploadsOf(seller, refused.Sha256).Should().Be(before + 1);
    }

    [Fact]
    public async Task Galeria_que_mudou_tira_a_foto_da_ficha_e_avisa()
    {
        var (account, _, product) = await ScenarioAsync(A);
        var first = await PhotoAsync(A, product, 840, 840);
        var second = await PhotoAsync(A, product, 850, 850);
        var client = await _h.ClientAsync(A);
        var draft = await CreateAsync(client, account, product);
        (await PicturesAsync(client, account, draft, second.Attachment, first.Attachment)).EnsureSuccessStatusCode();

        // A foto escolhida sai da galeria (excluída no produto) e o aviso do produto chega.
        await _h.WithDbAsync(A, async db =>
        {
            db.ProductPhotos.Remove(await db.ProductPhotos.SingleAsync(p => p.AttachmentId == second.Attachment));
            return await db.SaveChangesAsync();
        });
        var version = (await _h.DraftAsync(A, draft)).Version;
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<ListingDraftConsumers>(scope.ServiceProvider).HandleAsync(new ProductChanged(product), CancellationToken.None);
        }

        var media = await MediaAsync(client, account, draft);
        media.GetProperty("galleryChanged").GetBoolean().Should().BeTrue();
        Codes(media).Should().Contain("gallery_changed");
        Picture(media, first.Attachment).GetProperty("principal").GetBoolean().Should().BeTrue();
        (await _h.WithDbAsync(A, db => db.ListingDraftPictures.AsNoTracking().CountAsync(p => p.DraftId == draft))).Should().Be(1);

        // Aviso de novo sem mudança: nada é gravado.
        var changed = (await _h.DraftAsync(A, draft)).Version;
        changed.Should().NotBe(version);
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<ListingDraftConsumers>(scope.ServiceProvider).HandleAsync(new ProductChanged(product), CancellationToken.None);
        }

        (await _h.DraftAsync(A, draft)).Version.Should().Be(changed);

        // Conferir e salvar as fotos tira o aviso.
        Codes(await JsonAsync(await PicturesAsync(client, account, draft, first.Attachment))).Should().NotContain("gallery_changed");
    }

    [Fact]
    public async Task Descricao_propria_com_avisos_volta_a_do_produto_e_reenvio_so_com_publish()
    {
        var (account, seller, product) = await ScenarioAsync(A);
        await PhotoAsync(A, product, 860, 860);
        var client = await _h.ClientAsync(A);
        var draft = await CreateAsync(client, account, product);

        // CA 8: vem a descrição de venda do produto; editar na ficha vira "Própria deste anúncio", cortada no limite do conector (60).
        var media = await MediaAsync(client, account, draft);
        (media.GetProperty("description").GetProperty("text").GetString(), media.GetProperty("description").GetProperty("own").GetBoolean())
            .Should().Be(("Mesa de madeira maciça.\nSeis lugares.", false));
        var version = media.GetProperty("version").GetUInt32();
        media = await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft) + "/description",
            new { text = "Ligue (11) 98765-4321.\r\nVeja www.loja.com.br\u0007 " + new string('x', 80), version }));
        media.GetProperty("description").GetProperty("own").GetBoolean().Should().BeTrue();
        media.GetProperty("description").GetProperty("length").GetInt32().Should().Be(60);

        // CA 9: os avisos não bloqueiam (a descrição não vira pendência).
        media.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()).Should().BeEquivalentTo(["phone", "link"]);
        Codes(media).Should().BeEmpty();

        media = await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft) + "/description", new { text = (string?)null, useProduct = true, version = media.GetProperty("version").GetUInt32() }));
        (media.GetProperty("description").GetProperty("own").GetBoolean(), media.GetProperty("warnings").GetArrayLength()).Should().Be((false, 0));

        // CA 10: antes de publicar não há o que reenviar; depois, o reenvio é pela fila, só com marketplaces.publish, e a recusa fica na ficha.
        version = media.GetProperty("version").GetUInt32();
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/description/resend", new { version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingMediaService.NotPublishedCode);
        var external = "PUB" + Guid.NewGuid().ToString("N")[..10];
        await _h.WithDbAsync(A, async db =>
        {
            var listing = Listing.Create(account, new ListingSnapshot(external, "Mesa", null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 150m, 1m, null, null, []),
                "h" + external, false, _h.Clock.GetUtcNow());
            db.Listings.Add(listing);
            db.Entry(listing).Property(nameof(Listing.DraftId)).CurrentValue = draft;
            db.Entry(listing).Property(nameof(Listing.Origin)).CurrentValue = ListingOrigin.PublishedBySystem;
            return await db.SaveChangesAsync();
        });
        var editor = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await editor.PostAsJsonAsync(Draft(account, draft) + "/description/resend", new { version })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // A descrição sai com a publicação (06d); sem recusa, não há o que reenviar (achado B3).
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/description/resend", new { version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingMediaService.ResendNotNeededCode);
        PictureTestConnector.FailDescription[seller] = ConnectorError.Rejected("bad_text", "Texto <i>proibido</i>");
        await using (var scope = await _h.ScopeAsync(A))
        {
            await scope.ServiceProvider.GetRequiredService<BemAqui.Marketplaces.Application.Queue.ISyncQueue>().EnqueueAsync(new BemAqui.Marketplaces.Application.Queue.SyncEnqueueRequest(
                account, ListingMediaSyncKinds.Description, draft.ToString(), BemAqui.Marketplaces.Domain.SyncRequestOrigin.System));
        }

        await _h.RunAsync(A, account);
        PictureTestConnector.Descriptions.Where(d => d.Seller == seller).Select(d => (d.ListingId, d.Text)).Should().Equal((external, "Mesa de madeira maciça.\nSeis lugares."));
        (await MediaAsync(client, account, draft)).GetProperty("description").GetProperty("error").GetString().Should().Be("Texto proibido");

        // Recusada: o reenvio espera 10 minutos desde a última resposta do canal.
        PictureTestConnector.FailDescription.TryRemove(seller, out _);
        version = (await _h.DraftAsync(A, draft)).Version;
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/description/resend", new { version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingMediaService.ResendWaitCode);
        _h.Clock.Advance(TimeSpan.FromMinutes(11));
        (await client.PostAsJsonAsync(Draft(account, draft) + "/description/resend", new { version })).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        var sent = (await MediaAsync(client, account, draft)).GetProperty("description");
        (sent.GetProperty("error").ValueKind, sent.GetProperty("sentAt").ValueKind).Should().Be((JsonValueKind.Null, JsonValueKind.String));
    }

    [Fact]
    public async Task Ficha_de_outra_conta_ou_empresa_e_404()
    {
        var (account, _, product) = await ScenarioAsync(A);
        var photo = await PhotoAsync(A, product, 870, 870);
        var (accountB, _, _) = await ScenarioAsync(B);
        var clientA = await _h.ClientAsync(A);
        var clientB = await _h.ClientAsync(B);
        var draft = await CreateAsync(clientA, account, product);
        var (otherAccount, _) = await _h.AccountAsync(A, null, channel: PictureTestConnector.ChannelCode);

        (await clientA.GetAsync(Draft(otherAccount, draft) + "/media")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync(Draft(accountB, draft) + "/media")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.PutAsJsonAsync(Draft(accountB, draft) + "/pictures", new { attachmentIds = new[] { photo.Attachment }, version = 0 }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.PutAsJsonAsync(Draft(accountB, draft) + "/description", new { text = "x", version = 0 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
