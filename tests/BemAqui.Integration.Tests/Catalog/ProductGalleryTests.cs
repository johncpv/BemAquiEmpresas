using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Attachments;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Catalog;

/// <summary>
/// CAT-10b: galeria de fotos do produto pelo caminho seguro dos anexos. Teto da galeria em 3 fotos nesta classe (o parâmetro); antivírus falso que o
/// teste controla; armazenamento numa pasta temporária, para conferir que o arquivo sai na exclusão e que nada fica nas recusas. Os tenants A e B recebem
/// o perfil Comércio (B só para o teste entre empresas).
/// </summary>
public sealed class ProductGalleryTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Products = "/api/v1/catalog/products";
    private const string GpsMarker = "GPS -23.5505,-46.6333";

    private static readonly string Storage = Directory.CreateTempSubdirectory("bemaqui-galeria-").FullName;

    private readonly FakeScanner _scanner = tenancy.State<FakeScanner>();
    private WebApplicationFactory<Program>? _factory;
    private bool _retail;

    private WebApplicationFactory<Program> Factory => _factory ??= tenancy.Shared(nameof(ProductGalleryTests), b => b.UseSetting("Catalog:Photos:MaxPhotos", "3")
        .ConfigureTestServices(s =>
        {
            s.AddSingleton<IVirusScanner>(tenancy.State<FakeScanner>());
            s.Configure<FileStorageOptions>(o => o.Root = Storage);
        }));

    private static int StoredFiles() => Directory.EnumerateFiles(Storage, "*", SearchOption.AllDirectories).Count();

    private static MultipartFormDataContent File(string name, byte[] bytes, string type) => new() { { new ByteArrayContent(bytes) { Headers = { ContentType = new(type) } }, "file", name } };

    private static byte[] Png(int width, int height) => Parties.TestImages.Png(width, height);

    private static byte[] Segment(byte marker, byte[] payload) => [0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2), .. payload];

    /// <summary>WebP com o cabeçalho VP8X (largura e altura) e um VP8L mínimo: o servidor lê as dimensões e regrava sem metadados, sem decodificar.</summary>
    private static byte[] WebP(int width, int height)
    {
        static byte[] Chunk(string fourcc, byte[] data) => [.. Encoding.ASCII.GetBytes(fourcc), .. BitConverter.GetBytes((uint)data.Length), .. data, .. data.Length % 2 == 1 ? new byte[] { 0 } : []];
        byte[] vp8x = [0, 0, 0, 0, (byte)(width - 1), (byte)((width - 1) >> 8), (byte)((width - 1) >> 16), (byte)(height - 1), (byte)((height - 1) >> 8), (byte)((height - 1) >> 16)];
        byte[] body = [.. Chunk("VP8X", vp8x), .. Chunk("VP8L", [0x2F, 0, 0, 0, 0])];
        return [.. "RIFF"u8.ToArray(), .. BitConverter.GetBytes((uint)(4 + body.Length)), .. "WEBP"u8.ToArray(), .. body];
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()!;

    private async Task RetailAsync()
    {
        if (_retail)
        {
            return;
        }

        await using var scope = tenancy.Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>();
        foreach (var tenant in new[] { tenancy.TenantA, tenancy.TenantB })
        {
            (await service.ApplyProfileAsync(tenant.Id, BusinessProfileCatalog.Retail, "counter", null)).IsSuccess.Should().BeTrue();
        }

        scope.ServiceProvider.GetRequiredService<ITenantResolver>().Invalidate();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        _retail = true;
    }

    private async Task<AsyncServiceScope> ScopeAsync(Tenant? tenant = null)
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync((tenant ?? tenancy.TenantA).Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    /// <summary>Usuário no Proprietário (<c>owner</c>) ou num grupo só do catálogo com as ações dadas.</summary>
    private async Task<(Guid Id, HttpClient Client)> ActorAsync(string actions, Tenant? tenant = null)
    {
        await RetailAsync();
        var target = tenant ?? tenancy.TenantA;
        var host = target == tenancy.TenantB ? "b.localhost" : "a.localhost";
        var (id, stamp) = await tenancy.SeedUserAsync(target, "g" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync(target))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            Guid groupId;
            if (actions == "owner")
            {
                groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var group = new Group { Name = "Catálogo " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(group);
                db.GroupModules.Add(new GroupModule { GroupId = group.Id, ModuleCode = "catalog", Enabled = true });
                db.GroupPermissions.AddRange(actions.Split(',').Select(a => new GroupGrant { GroupId = group.Id, ModuleCode = "catalog", Action = a }));
                groupId = group.Id;
            }

            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(target.Id, host, userId: id, stamp: stamp));
        return (id, client);
    }

    private static async Task<Guid> ProductAsync(HttpClient client, string name = "Caneca")
    {
        var unit = (await client.GetFromJsonAsync<JsonElement>("/api/v1/catalog/units")).EnumerateArray().First(u => u.GetProperty("code").GetString() == "UN").GetProperty("id").GetGuid();
        var created = await client.PostAsJsonAsync(Products, new
        {
            saleName = name + " " + Guid.NewGuid().ToString("N")[..6], categoryId = (Guid?)null, itemId = (Guid?)null, newItem = new { code = (string?)null, unitId = unit, ncm = (string?)null },
            plu = (string?)null, isWeighable = false, sellablePos = true, sellableOnline = false, price = (decimal?)null, barcodes = Array.Empty<object>(),
        });
        return (await JsonAsync(created)).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> UploadAsync(HttpClient client, Guid productId, string name, byte[] content, string type = "image/png")
    {
        var response = await client.PostAsync($"{Products}/{productId}/photos", File(name, content, type));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    private static Task<JsonElement> GalleryAsync(HttpClient client, Guid productId) => client.GetFromJsonAsync<JsonElement>($"{Products}/{productId}/photos");

    private static Guid? PhotoId(JsonElement product) => product.GetProperty("photoId").ValueKind == JsonValueKind.Null ? null : product.GetProperty("photoId").GetGuid();

    /// <summary>
    /// CA 2, 3 e 4: envia várias (entram no fim; a primeira é a principal e é a foto do produto), teto do parâmetro (422), ordem inteira com a versão
    /// (409 com a versão velha), exclusão com o arquivo (a ordem fecha o buraco, a seguinte vira a principal e a auditoria guarda o hash, sem o arquivo).
    /// </summary>
    [Fact]
    public async Task Envia_ordena_com_a_versao_e_exclui_com_o_arquivo()
    {
        _scanner.Verdict = ScanVerdict.Clean;
        var (_, owner) = await ActorAsync("owner");
        var id = await ProductAsync(owner);
        var files = StoredFiles();

        var first = (await UploadAsync(owner, id, "frente.png", Png(600, 600))).GetProperty("photo");
        var second = (await UploadAsync(owner, id, "lado.png", Png(640, 600))).GetProperty("photo");
        var third = (await UploadAsync(owner, id, "costas.png", Png(700, 600))).GetProperty("photo");
        StoredFiles().Should().Be(files + 3);
        var full = await owner.PostAsync($"{Products}/{id}/photos", File("mais.png", Png(600, 600), "image/png"));
        full.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await full.Content.ReadAsStringAsync()).Should().Contain("A galeria aceita até 3 fotos.");
        StoredFiles().Should().Be(files + 3, "acima do teto nada é gravado");

        var gallery = await GalleryAsync(owner, id);
        gallery.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("position").GetInt32()).Should().Equal(0, 1, 2);
        gallery.GetProperty("photos")[0].GetProperty("isPrincipal").GetBoolean().Should().BeTrue();
        gallery.GetProperty("photos")[0].GetProperty("width").GetInt32().Should().Be(600, "dimensões lidas pelo cabeçalho");
        PhotoId(await owner.GetFromJsonAsync<JsonElement>($"{Products}/{id}")).Should().Be(first.GetProperty("attachmentId").GetGuid());

        var stale = gallery.GetProperty("version").GetString();
        var order = new[] { third.GetProperty("id").GetGuid(), first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid() };
        var reordered = await JsonAsync(await owner.PutAsJsonAsync($"{Products}/{id}/photos/order", new { photoIds = order, version = stale }));
        reordered.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).Should().Equal(order);
        var conflict = await owner.PutAsJsonAsync($"{Products}/{id}/photos/order", new { photoIds = order.Reverse(), version = stale });
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict, "outra pessoa mudou a galeria");
        PhotoId(await owner.GetFromJsonAsync<JsonElement>($"{Products}/{id}")).Should().Be(third.GetProperty("attachmentId").GetGuid(), "a principal é a posição 0");

        (await owner.DeleteAsync($"{Products}/{id}/photos/{third.GetProperty("id").GetGuid()}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        StoredFiles().Should().Be(files + 2, "o arquivo sai do armazenamento");
        var after = await GalleryAsync(owner, id);
        after.GetProperty("photos").EnumerateArray().Select(p => (p.GetProperty("id").GetGuid(), p.GetProperty("position").GetInt32()))
            .Should().Equal((first.GetProperty("id").GetGuid(), 0), (second.GetProperty("id").GetGuid(), 1));
        PhotoId(await owner.GetFromJsonAsync<JsonElement>($"{Products}/{id}")).Should().Be(first.GetProperty("attachmentId").GetGuid(), "a seguinte vira a principal");
        (await owner.GetAsync($"{Products}/{id}/photo/{third.GetProperty("attachmentId").GetGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var removed = await db.Attachments.AsNoTracking().SingleAsync(a => a.Id == third.GetProperty("attachmentId").GetGuid());
        removed.ContentRemovedAt.Should().NotBeNull("o arquivo sai; a linha fica marcada para o limite por hora");
        removed.FileName.Should().Be("Foto excluída");
        var deleted = await db.AuditEntries.AsNoTracking().SingleAsync(a => a.Entity == "ProductPhoto" && a.EntityId == third.GetProperty("id").GetGuid().ToString() && a.Action == "Deleted");
        deleted.Changes.Should().Contain("costas.png").And.MatchRegex("[0-9a-f]{64}", "a auditoria guarda o hash");
    }

    /// <summary>
    /// CA 8 e 9: marca de variação (só valor que existe na grade), a variação vê a foto do valor dela primeiro, envio pela variação grava no pai já
    /// marcado, valor que saiu da grade ganha o chip, e o contrato dos canais devolve só limpas em JPEG ou PNG, na ordem da variação.
    /// </summary>
    [Fact]
    public async Task Foto_da_variacao_e_envio_pela_variacao()
    {
        _scanner.Verdict = ScanVerdict.Clean;
        var (_, owner) = await ActorAsync("owner");
        var id = await ProductAsync(owner, "Camiseta");
        var grade = await JsonAsync(await owner.PostAsJsonAsync($"{Products}/{id}/variants", new
        {
            attributes = new[] { new { name = "Cor", values = new[] { "Azul", "Preto" } }, new { name = "Tamanho", values = new[] { "P" } } }, price = (decimal?)null,
        }));
        var variants = grade.GetProperty("variants").EnumerateArray().ToList();
        Guid Variant(string color) => variants.Single(v => v.GetProperty("saleName").GetString()!.EndsWith(color + " P", StringComparison.Ordinal)).GetProperty("id").GetGuid();
        var (azul, preto) = (Variant("Azul"), Variant("Preto"));

        var blue = (await UploadAsync(owner, id, "azul.png", Png(800, 800))).GetProperty("photo");
        (await owner.PutAsJsonAsync($"{Products}/{id}/photos/{blue.GetProperty("id").GetGuid()}/variant", new { attribute = "Cor", value = "Verde" }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "valor que não existe na grade");
        await JsonAsync(await owner.PutAsJsonAsync($"{Products}/{id}/photos/{blue.GetProperty("id").GetGuid()}/variant", new { attribute = "Cor", value = "Azul" }));
        PhotoId(await owner.GetFromJsonAsync<JsonElement>($"{Products}/{preto}")).Should().BeNull("a principal é de outra cor: a variação fica sem foto (revisão B4)");
        var cover = (await UploadAsync(owner, id, "capa.png", Png(800, 800))).GetProperty("photo");

        PhotoId(await owner.GetFromJsonAsync<JsonElement>($"{Products}/{azul}")).Should().Be(blue.GetProperty("attachmentId").GetGuid(), "a variação Azul mostra a foto dela primeiro");
        PhotoId(await owner.GetFromJsonAsync<JsonElement>($"{Products}/{preto}")).Should().Be(cover.GetProperty("attachmentId").GetGuid(), "sem foto do valor, a sem marca");

        var viaVariant = await UploadAsync(owner, preto, "preta.jpg", Assets.AssetTests.JpegWithGps(), "image/jpeg");
        viaVariant.GetProperty("savedOnParent").GetBoolean().Should().BeTrue();
        viaVariant.GetProperty("message").GetString().Should().Be("Foto gravada no produto pai, marcada como Cor: Preto.");
        var parentGallery = await GalleryAsync(owner, id);
        parentGallery.GetProperty("photos").GetArrayLength().Should().Be(3, "gravou no pai");
        var variantGallery = await GalleryAsync(owner, preto);
        variantGallery.GetProperty("fromParent").GetBoolean().Should().BeTrue();
        variantGallery.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("fileName").GetString()).Should().Equal("preta.jpg", "capa.png");

        await using (var scope = await ScopeAsync())
        {
            var channel = await scope.ServiceProvider.GetRequiredService<IProductPhotos>().PhotosForChannelAsync(id, azul);
            channel.Select(p => p.AttachmentId).Should().Equal(blue.GetProperty("attachmentId").GetGuid(), cover.GetProperty("attachmentId").GetGuid());
            channel.Should().OnlyContain(p => p.Width == 800 && !p.TooSmall);
            (await scope.ServiceProvider.GetRequiredService<IProductPhotos>().PhotosForChannelAsync(id, Guid.NewGuid())).Should().BeEmpty("variação de outro pai");
            (await scope.ServiceProvider.GetRequiredService<IProductPhotos>().PhotosForChannelAsync(azul, null)).Select(p => p.AttachmentId)
                .Should().Equal([blue.GetProperty("attachmentId").GetGuid(), cover.GetProperty("attachmentId").GetGuid()], "a variação pedida direto usa a ordem dela (revisão B5)");

            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var marked = await db.ProductPhotos.SingleAsync(p => p.Id == blue.GetProperty("id").GetGuid());
            marked.VariantValue = "Verde"; // o valor saiu da grade
            await db.SaveChangesAsync();
        }

        var missing = (await GalleryAsync(owner, id)).GetProperty("photos").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == blue.GetProperty("id").GetGuid());
        missing.GetProperty("variantValueMissing").GetBoolean().Should().BeTrue("a foto fica, com o chip");
        missing.GetProperty("variantValue").GetString().Should().Be("Verde");
    }

    /// <summary>
    /// CA 6, 7, 10 e 12: WebP pela API é aceito com a marca de formato (fora da lista dos canais); foto pequena ganha a marca; nenhuma recusa de segurança
    /// deixa arquivo nem foto; a pendente de antivírus aparece "Em verificação", não é servida nem vai para os canais; o arquivo guardado não tem EXIF nem GPS.
    /// </summary>
    [Fact]
    public async Task Formatos_recusas_de_seguranca_pendente_e_sem_exif()
    {
        _scanner.Verdict = ScanVerdict.Clean;
        var (_, owner) = await ActorAsync("owner");
        var id = await ProductAsync(owner);
        var files = StoredFiles();
        byte[] bomb = [0xFF, 0xD8, .. Segment(0xC0, [0x08, 0x17, 0x70, 0x1F, 0x40, 0x01, 0x01, 0x11, 0x00]), .. Segment(0xDA, [0x01, 0x01, 0x00, 0x00, 0x3F, 0x00]), 0x12, 0xFF, 0xD9];
        byte[] broken = [0xFF, 0xD8, .. Segment(0xC0, [0x08, 0x02, 0x58, 0x02, 0x58, 0x01, 0x01, 0x11, 0x00]), 0x00, 0x01, 0x02, 0x03];
        var refusals = new (string Name, byte[] Content, string Type, string Code)[]
        {
            ("nota.jpg", "MZ executavel disfarcado"u8.ToArray(), "image/jpeg", "attachment.type_not_allowed"),
            ("logo.png", "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"1\" height=\"1\"/></svg>"u8.ToArray(), "image/png", "attachment.svg_not_accepted"),
            ("poliglota.jpg", [.. "%PDF-1.7\n"u8.ToArray(), .. Png(600, 600)], "image/jpeg", "attachment.type_not_allowed"),
            ("enorme.jpg", bomb, "image/jpeg", "attachment.image_too_many_pixels"),
            ("quebrada.jpg", broken, "image/jpeg", "attachment.image_unreadable"),
        };
        foreach (var (name, content, type, code) in refusals)
        {
            var refused = await owner.PostAsync($"{Products}/{id}/photos", File(name, content, type));
            refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, name);
            (await CodeAsync(refused)).Should().Be(code, name);
        }

        byte[] tooBig = [.. Png(600, 600), .. new byte[5 * 1024 * 1024]];
        (await CodeAsync(await owner.PostAsync($"{Products}/{id}/photos", File("grande.png", tooBig, "image/png")))).Should().Be("attachment.size", "recusada antes de ler (revisão B3)");

        _scanner.Verdict = ScanVerdict.Infected;
        (await CodeAsync(await owner.PostAsync($"{Products}/{id}/photos", File("virus.png", Png(600, 600), "image/png")))).Should().Be("attachment.infected");
        StoredFiles().Should().Be(files, "nada fica no armazenamento");
        (await GalleryAsync(owner, id)).GetProperty("photos").GetArrayLength().Should().Be(0, "nada entra na galeria");

        _scanner.Verdict = ScanVerdict.Clean;
        var webp = (await UploadAsync(owner, id, "foto.webp", WebP(800, 600), "image/webp")).GetProperty("photo");
        webp.GetProperty("formatNotAcceptedByChannels").GetBoolean().Should().BeTrue();
        var camera = (await UploadAsync(owner, id, "camera.jpg", Assets.AssetTests.JpegWithGps(), "image/jpeg")).GetProperty("photo");
        camera.GetProperty("tooSmallForChannels").GetBoolean().Should().BeTrue("16 × 16 px");
        var stored = await (await owner.GetAsync($"{Products}/{id}/photo/{camera.GetProperty("attachmentId").GetGuid()}")).Content.ReadAsByteArrayAsync();
        Encoding.Latin1.GetString(stored).Should().NotContain(GpsMarker, "EXIF e GPS saem antes do armazenamento").And.NotContain("exif:GPSLatitude");

        _scanner.Verdict = ScanVerdict.Unavailable;
        var pending = (await UploadAsync(owner, id, "pendente.png", Png(600, 600))).GetProperty("photo");
        _scanner.Verdict = ScanVerdict.Clean;
        pending.GetProperty("pending").GetBoolean().Should().BeTrue("aparece \"Em verificação\"");
        (await owner.GetAsync($"{Products}/{id}/photo/{pending.GetProperty("attachmentId").GetGuid()}")).StatusCode.Should().Be(HttpStatusCode.Conflict, "não é servida");

        await using var scope = await ScopeAsync();
        var channel = await scope.ServiceProvider.GetRequiredService<IProductPhotos>().PhotosForChannelAsync(id, null);
        channel.Should().ContainSingle("só a JPEG limpa; nem WebP nem pendente").Which.AttachmentId.Should().Be(camera.GetProperty("attachmentId").GetGuid());
        channel[0].TooSmall.Should().BeTrue();
    }

    /// <summary>
    /// CA 11 e 13: foto de outro produto e de outra empresa responde 404 como inexistente; a rota genérica recusa o dono; ler com view, gravar com edit;
    /// o limite de envios por hora aparece na galeria e o servidor recusa com 429 o que passa.
    /// </summary>
    [Fact]
    public async Task Idor_permissoes_e_limite_de_envios()
    {
        _scanner.Verdict = ScanVerdict.Clean;
        var (_, owner) = await ActorAsync("owner");
        var (a, b) = (await ProductAsync(owner), await ProductAsync(owner));
        var photo = (await UploadAsync(owner, a, "a.png", Png(600, 600))).GetProperty("photo");
        var (photoId, attachmentId) = (photo.GetProperty("id").GetGuid(), photo.GetProperty("attachmentId").GetGuid());
        var version = (await GalleryAsync(owner, b)).GetProperty("version").GetString();

        (await owner.GetAsync($"{Products}/{b}/photo/{attachmentId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PutAsJsonAsync($"{Products}/{b}/photos/{photoId}/variant", new { attribute = (string?)null, value = (string?)null })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.DeleteAsync($"{Products}/{b}/photos/{photoId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PutAsJsonAsync($"{Products}/{b}/photos/order", new { photoIds = new[] { photoId }, version })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "a foto não é deste produto");
        (await owner.PostAsync($"/api/v1/attachments/ProductPhoto/{a}", File("a.png", Png(600, 600), "image/png"))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "só pela rota do produto (CheckedOnly)");
        (await owner.GetAsync($"/api/v1/attachments/ProductPhoto/{a}")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a lista genérica também recusa");
        (await owner.GetAsync($"/api/v1/attachments/{attachmentId}/content")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "o download genérico também recusa");

        var (_, otherCompany) = await ActorAsync("owner", tenancy.TenantB);
        (await otherCompany.GetAsync($"{Products}/{a}/photos")).StatusCode.Should().Be(HttpStatusCode.NotFound, "outra empresa");
        (await otherCompany.GetAsync($"{Products}/{a}/photo/{attachmentId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (_, viewer) = await ActorAsync("view");
        (await viewer.GetAsync($"{Products}/{a}/photo/{attachmentId}")).StatusCode.Should().Be(HttpStatusCode.OK, "ler com catalog.view");
        (await viewer.PostAsync($"{Products}/{a}/photos", File("a.png", Png(600, 600), "image/png"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.DeleteAsync($"{Products}/{a}/photos/{photoId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (editorId, editor) = await ActorAsync("view,edit");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.Attachments.AddRange(Enumerable.Range(0, 28).Select(i => new Attachment
            {
                OwnerType = "Teste", OwnerId = Guid.NewGuid(), FileName = "x.png", ContentType = "image/png", Sha256 = new string('0', 64), StoragePath = "x/" + i,
                ScanStatus = ScanStatus.Clean, CreatedAt = now, UploadedBy = editorId,
            }));
            await db.SaveChangesAsync();
        }

        (await GalleryAsync(editor, b)).GetProperty("uploadsLeftThisHour").GetInt32().Should().Be(2, "a tela avisa antes do lote");
        // Revisão M1: enviar e excluir em loop não devolve o envio ao limite (a linha do anexo excluído continua contando).
        for (var i = 0; i < 2; i++)
        {
            var sent = (await UploadAsync(editor, b, $"b{i}.png", Png(600, 600))).GetProperty("photo").GetProperty("id").GetGuid();
            (await editor.DeleteAsync($"{Products}/{b}/photos/{sent}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        (await GalleryAsync(editor, b)).GetProperty("uploadsLeftThisHour").GetInt32().Should().Be(0, "os excluídos continuam contando");
        var limited = await editor.PostAsync($"{Products}/{b}/photos", File("c.png", Png(600, 600), "image/png"));
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    /// <summary>
    /// Revisão M2: foto infectada na nova varredura (ou com o conteúdo removido) some da galeria, não conta no teto nem trava a ordem; a seguinte vira a
    /// principal e a linha sai na próxima mudança.
    /// </summary>
    [Fact]
    public async Task Foto_recusada_depois_sai_da_galeria_sem_travar_a_ordem()
    {
        _scanner.Verdict = ScanVerdict.Clean;
        var (_, owner) = await ActorAsync("owner");
        var id = await ProductAsync(owner);
        var first = (await UploadAsync(owner, id, "um.png", Png(600, 600))).GetProperty("photo");
        var second = (await UploadAsync(owner, id, "dois.png", Png(600, 600))).GetProperty("photo");
        var third = (await UploadAsync(owner, id, "tres.png", Png(600, 600))).GetProperty("photo");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            (await db.Attachments.SingleAsync(a => a.Id == first.GetProperty("attachmentId").GetGuid())).ScanStatus = ScanStatus.Infected;
            (await db.Attachments.SingleAsync(a => a.Id == third.GetProperty("attachmentId").GetGuid())).ContentRemovedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        var gallery = await GalleryAsync(owner, id);
        var photos = gallery.GetProperty("photos").EnumerateArray().ToList();
        photos.Should().ContainSingle().Which.GetProperty("id").GetGuid().Should().Be(second.GetProperty("id").GetGuid());
        photos[0].GetProperty("isPrincipal").GetBoolean().Should().BeTrue("a seguinte vira a principal");
        PhotoId(await owner.GetFromJsonAsync<JsonElement>($"{Products}/{id}")).Should().Be(second.GetProperty("attachmentId").GetGuid());

        var ordered = await JsonAsync(await owner.PutAsJsonAsync($"{Products}/{id}/photos/order",
            new { photoIds = new[] { second.GetProperty("id").GetGuid() }, version = gallery.GetProperty("version").GetString() }));
        ordered.GetProperty("photos")[0].GetProperty("position").GetInt32().Should().Be(0);
        await UploadAsync(owner, id, "quatro.png", Png(600, 600));
        await UploadAsync(owner, id, "cinco.png", Png(600, 600)); // teto 3: as recusadas não contam

        await using var check = await ScopeAsync();
        var rows = await check.ServiceProvider.GetRequiredService<TenantDbContext>().ProductPhotos.AsNoTracking().Where(p => p.ProductId == id).OrderBy(p => p.Position).ToListAsync();
        rows.Select(p => p.Position).Should().Equal(0, 1, 2);
        rows.Select(p => p.FileName).Should().Equal("dois.png", "quatro.png", "cinco.png");
    }

    /// <summary>CA 1: a migration leva a foto de hoje (a limpa mais recente, sem copiar o arquivo) para a posição 0; o produto continua com a mesma foto.</summary>
    [Fact]
    public async Task Migracao_leva_a_foto_atual_para_a_principal()
    {
        _scanner.Verdict = ScanVerdict.Clean;
        var (_, owner) = await ActorAsync("owner");
        var id = await ProductAsync(owner);
        var older = (await UploadAsync(owner, id, "antiga.png", Png(600, 600))).GetProperty("photo").GetProperty("attachmentId").GetGuid();
        var current = (await UploadAsync(owner, id, "atual.png", Png(900, 600))).GetProperty("photo").GetProperty("attachmentId").GetGuid();
        await using (var scope = await ScopeAsync())
        {
            // Como antes da galeria: só os anexos do dono, sem as linhas da galeria; a foto atual era a mais recente.
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            db.ProductPhotos.RemoveRange(await db.ProductPhotos.Where(p => p.ProductId == id).ToListAsync());
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync(BemAqui.Host.Persistence.Migrations.ProductGalleryCat10b.BackfillSql);
            await db.Database.ExecuteSqlRawAsync(BemAqui.Host.Persistence.Migrations.ProductGalleryCat10b.BackfillSql); // idempotente
            var migrated = await db.ProductPhotos.AsNoTracking().Where(p => p.ProductId == id).ToListAsync();
            migrated.Should().ContainSingle().Which.Should().Match<BemAqui.Catalog.Domain.ProductPhoto>(p => p.AttachmentId == current && p.Position == 0 && p.Id == current);
            (await db.Attachments.CountAsync(a => a.Id == older || a.Id == current)).Should().Be(2, "nenhum anexo muda");
        }

        PhotoId(await owner.GetFromJsonAsync<JsonElement>($"{Products}/{id}")).Should().Be(current);
        var photo = (await GalleryAsync(owner, id)).GetProperty("photos").EnumerateArray().Single();
        photo.GetProperty("width").GetInt32().Should().Be(900, "a foto migrada tem as dimensões lidas do cabeçalho");
    }
}
