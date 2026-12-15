using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Text.Json;
using BemAqui.Catalog.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.ListingLinkHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00e2: vincular anúncios com PostgreSQL real, o conector de teste e o relógio controlado. Sugestões refeitas a cada importação, lote com "Desfazer", vínculo à
/// mão, quantidade inteira (S-4), variação, kit, centro do canal, trocar e desvincular com versão, IDOR, planilha (ida e volta), ordem por vendas e a pendência do
/// produto inativo.
/// </summary>
public class ListingLinkTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingLinkHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Links(Guid account) => $"/api/v1/marketplaces/accounts/{account}/links";

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static object Link(Guid listing, Guid product, string units = "1", Guid? variation = null) =>
        new { listingId = listing, variationId = variation, productId = product, unitsPerSale = units };

    // ---- CA 3, 4 e 5: as três sugestões e o que não sugere
    [Fact]
    public async Task Importacao_sugere_por_sku_igual_codigo_de_barras_e_quase_igual_e_nao_sugere_sem_sku_ou_com_produto_inativo()
    {
        var owner = await _h.OwnerAsync(A);
        var exact = Code("SKU");
        var near = Code("NEAR");
        var inactiveCode = Code("OFF");
        var gtin = Gtin13();
        var pExact = await ProductAsync(owner, exact);
        var pBarcode = await ProductAsync(owner, Code("BAR"), gtin);
        var pNear = await ProductAsync(owner, near);
        var pOff = await ProductAsync(owner, inactiveCode);
        (await owner.PostAsync($"/api/v1/catalog/products/{pOff}/inactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages =
        [[
            Listing("L1", seller, exact),
            Listing("L2", seller, "sem-produto", gtin),
            Listing("L3", seller, " " + near.ToLowerInvariant().Replace("-", " -", StringComparison.Ordinal) + " "),
            Listing("L4", seller, null),
            Listing("L5", seller, "x", "7891234567894"),
            Listing("L6", seller, inactiveCode),
        ]];
        await _h.ImportAsync(A, account);

        var links = await _h.LinksAsync(A, account);
        var byListing = new Dictionary<string, ListingLink>();
        foreach (var l in links)
        {
            var listing = await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().SingleAsync(x => x.Id == l.ListingId));
            byListing[listing.ExternalId] = l;
        }

        byListing["L1"].Should().Match<ListingLink>(k => k.ProductId == pExact && k.Source == ListingLinkSource.SkuMatch && k.Status == ListingLinkStatus.Suggested && k.UnitsPerSale == 1);
        byListing["L2"].Should().Match<ListingLink>(k => k.ProductId == pBarcode && k.Source == ListingLinkSource.BarcodeMatch);
        byListing["L3"].Should().Match<ListingLink>(k => k.ProductId == pNear && k.Source == ListingLinkSource.SkuNormalized);
        byListing.Should().NotContainKeys(["L4", "L5", "L6"], "SKU vazio, código de barras inválido e produto inativo não sugerem");

        var preview = await JsonAsync(await owner.PostAsync(Links(account) + "/suggestions/preview", null));
        var rows = preview.GetProperty("rows").EnumerateArray().ToList();
        rows.Single(r => r.GetProperty("productId").ValueKind != JsonValueKind.Null && r.GetProperty("productId").GetGuid() == pExact).GetProperty("preselected").GetBoolean().Should().BeTrue();
        rows.Single(r => r.GetProperty("productId").ValueKind != JsonValueKind.Null && r.GetProperty("productId").GetGuid() == pBarcode).GetProperty("reason").GetString().Should().Be("Código de barras igual");
        var nearRow = rows.Single(r => r.GetProperty("productId").ValueKind != JsonValueKind.Null && r.GetProperty("productId").GetGuid() == pNear);
        nearRow.GetProperty("preselected").GetBoolean().Should().BeFalse("\"Quase igual: confira\" nunca vem marcada");
        nearRow.GetProperty("reason").GetString().Should().Be("Quase igual: confira");
        nearRow.GetProperty("productCode").GetString().Should().Be(near, "os dois códigos lado a lado");
        var conflict = rows.Single(r => r.GetProperty("conflict").ValueKind == JsonValueKind.String);
        conflict.GetProperty("conflict").GetString().Should().Be(LinkSuggester.InactiveProduct);
        conflict.GetProperty("linkId").ValueKind.Should().Be(JsonValueKind.Null, "linha com conflito vem sem caixa");
    }

    // ---- CA 6: reimportar não toca o confirmado; sugestão cujo SKU mudou é refeita ou some
    [Fact]
    public async Task Reimportar_nao_toca_vinculo_confirmado_e_refaz_a_sugestao_que_mudou()
    {
        var owner = await _h.OwnerAsync(A);
        var c1 = Code("RA");
        var c2 = Code("RB");
        var p1 = await ProductAsync(owner, c1);
        var p2 = await ProductAsync(owner, c2);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, c1), Listing("L2", seller, c1), Listing("L3", seller, c1)]];
        await _h.ImportAsync(A, account);
        var l1 = await _h.ListingAsync(A, account, "L1");
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(l1.Id, p1)), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("Confirmed");

        script.Pages = [[Listing("L1", seller, c2), Listing("L2", seller, c2), Listing("L3", seller, "nada")]];
        _h.Clock.Advance(TimeSpan.FromMinutes(1));
        await _h.ImportAsync(A, account);
        var links = await _h.LinksAsync(A, account);
        var l2 = await _h.ListingAsync(A, account, "L2");
        var l3 = await _h.ListingAsync(A, account, "L3");
        links.Single(k => k.ListingId == l1.Id).Should().Match<ListingLink>(k => k.ProductId == p1 && k.Status == ListingLinkStatus.Confirmed && k.Source == ListingLinkSource.Manual);
        links.Single(k => k.ListingId == l2.Id).ProductId.Should().Be(p2, "a sugestão é refeita");
        links.Should().NotContain(k => k.ListingId == l3.Id, "a sugestão que não se sustenta some");
        (await _h.WithDbAsync(A, db => ListingLinkQueries.Effective(db).CountAsync(k => k.AccountId == account))).Should().Be(1, "sugestão não vale para nada");
    }

    // ---- CA 7, 8 e 9: prévia, lote com resultado e "Desfazer" com o relógio
    [Fact]
    public async Task Lote_de_sugestoes_confirma_as_marcadas_devolve_as_que_nao_puderam_e_desfazer_tem_prazo()
    {
        var owner = await _h.OwnerAsync(A);
        var c1 = Code("LA");
        var c2 = Code("LB");
        var p1 = await ProductAsync(owner, c1);
        var p2 = await ProductAsync(owner, c2);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, c1), Listing("L2", seller, c2)]];
        await _h.ImportAsync(A, account);
        var preview = await JsonAsync(await owner.PostAsync(Links(account) + "/suggestions/preview", null));
        var ids = preview.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("linkId").GetGuid()).ToList();
        ids.Should().HaveCount(2);
        preview.GetProperty("exact").GetInt32().Should().Be(2);

        (await owner.PostAsync($"/api/v1/catalog/products/{p2}/inactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK, "o produto muda no meio do caminho");
        var applied = await JsonAsync(await owner.PostAsJsonAsync(Links(account) + "/suggestions/apply", new { linkIds = ids }));
        applied.GetProperty("linked").GetInt32().Should().Be(1);
        applied.GetProperty("failed").EnumerateArray().Single().GetProperty("reason").GetString()
            .Should().MatchRegex("inativo|não encontrada", "a sugestão do produto inativo já pode ter saído (CA 18) ou ser recusada na hora de gravar");
        var batch = applied.GetProperty("batchId").GetGuid();
        var confirmed = (await _h.LinksAsync(A, account)).Single(k => k.ProductId == p1);
        confirmed.Status.Should().Be(ListingLinkStatus.Confirmed);
        confirmed.ConfirmedBy.Should().NotBeNull();
        confirmed.ConfirmedAt.Should().NotBeNull();

        (await JsonAsync(await owner.PostAsJsonAsync(Links(account) + "/suggestions/apply", new { linkIds = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()) }), HttpStatusCode.UnprocessableEntity))
            .GetProperty("detail").GetString().Should().Contain("500", "o lote tem teto por chamada");

        (await JsonAsync(await owner.PostAsync($"{Links(account)}/batches/{batch}/undo", null))).GetProperty("reverted").GetInt32().Should().Be(1);
        (await _h.LinksAsync(A, account)).Single(k => k.ProductId == p1).Status.Should().Be(ListingLinkStatus.Suggested, "o lote inteiro volta a sugestão");
        var audit = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().CountAsync(e => e.EntityId == confirmed.Id.ToString()));
        audit.Should().BeGreaterThanOrEqualTo(2, "confirmar e desfazer ficam na auditoria");

        var again = await JsonAsync(await owner.PostAsJsonAsync(Links(account) + "/suggestions/apply", new { linkIds = new[] { confirmed.Id } }));
        _h.Clock.Advance(TimeSpan.FromMinutes(11));
        (await JsonAsync(await owner.PostAsync($"{Links(account)}/batches/{again.GetProperty("batchId").GetGuid()}/undo", null), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingLinkService.UndoExpiredCode);
    }

    // ---- CA 10 e 11: vincular à mão e a quantidade por unidade (S-4)
    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("1,5")]
    [InlineData("abc")]
    [InlineData("1001")]
    public async Task Quantidade_invalida_responde_422_e_nao_grava(string units)
    {
        var owner = await _h.OwnerAsync(A);
        var product = await ProductAsync(owner, Code("Q"));
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "sem")]];
        await _h.ImportAsync(A, account);
        var listing = await _h.ListingAsync(A, account, "L1");
        var problem = await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, product, units)), HttpStatusCode.UnprocessableEntity);
        problem.GetProperty("detail").GetString().Should().Be("Informe um número inteiro a partir de 1");
        (await _h.LinksAsync(A, account)).Should().BeEmpty();
    }

    [Fact]
    public async Task Vincular_a_mao_nasce_confirmado_manual_e_o_segundo_vinculo_e_recusado()
    {
        var owner = await _h.OwnerAsync(A);
        var product = await ProductAsync(owner, Code("M"));
        var otherProduct = await ProductAsync(owner, Code("N"));
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "sem"), Listing("L2", seller, "sem2", fulfillment: ListingFulfillment.Channel)]];
        await _h.ImportAsync(A, account);
        var l1 = await _h.ListingAsync(A, account, "L1");
        var l2 = await _h.ListingAsync(A, account, "L2");

        var link = await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(l1.Id, product, "6")));
        link.GetProperty("status").GetString().Should().Be("Confirmed");
        link.GetProperty("source").GetString().Should().Be("Manual");
        link.GetProperty("unitsPerSale").GetInt32().Should().Be(6);
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(l1.Id, product)), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(ListingLinkService.AlreadyLinkedCode);
        (await owner.PostAsJsonAsync(Links(account), Link(l2.Id, product))).StatusCode.Should().Be(HttpStatusCode.OK, "anúncio enviado pelo canal pode ser vinculado (D-15)");
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(l2.Id, otherProduct)), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(ListingLinkService.AlreadyLinkedCode);
    }

    // ---- CA 12: variação, kit e produto inexistente
    [Fact]
    public async Task Anuncio_com_variacoes_so_por_variacao_e_kit_mostra_os_componentes()
    {
        var owner = await _h.OwnerAsync(A);
        var motor = await ProductAsync(owner, Code("MOT"));
        var controle = await ProductAsync(owner, Code("CTL"));
        var kit = await ProductAsync(owner, Code("KIT"));
        var items = await _h.WithDbAsync(A, db => db.Products.AsNoTracking().Where(p => p.Id == motor || p.Id == controle).ToDictionaryAsync(p => p.Id, p => p.ItemId));
        var version = (await JsonAsync(await owner.GetAsync($"/api/v1/catalog/products/{kit}/kit"))).GetProperty("version").GetUInt32();
        await JsonAsync(await owner.PutAsJsonAsync($"/api/v1/catalog/products/{kit}/kit",
            new { isKit = true, components = new[] { new { itemId = items[motor], quantity = 1m }, new { itemId = items[controle], quantity = 2m } }, version }));

        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, null, variations: [new ListingVariationData("V1", null, null, [new ListingAttributeData("Cor", "Azul")], 10m, 1m)])]];
        await _h.ImportAsync(A, account);
        var listing = await _h.ListingAsync(A, account, "L1");
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, kit)), HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString()
            .Should().Be(ListingLinkService.HasVariationsMessage);
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, Guid.NewGuid(), variation: listing.Variations[0].Id)), HttpStatusCode.UnprocessableEntity))
            .GetProperty("detail").GetString().Should().Be(ListingLinkService.ProductUnavailableMessage);
        var link = await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, kit, variation: listing.Variations[0].Id)));
        link.GetProperty("isKit").GetBoolean().Should().BeTrue();
        link.GetProperty("kitComponents").EnumerateArray().Select(c => c.GetProperty("quantity").GetDecimal()).Should().BeEquivalentTo([1m, 2m]);
    }

    // ---- CA 13: trocar e desvincular com versão e auditoria
    [Fact]
    public async Task Trocar_e_desvincular_sao_auditados_e_duas_mudancas_juntas_dao_409()
    {
        var owner = await _h.OwnerAsync(A);
        var p1 = await ProductAsync(owner, Code("T1"));
        var p2 = await ProductAsync(owner, Code("T2"));
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "sem")]];
        await _h.ImportAsync(A, account);
        var listing = await _h.ListingAsync(A, account, "L1");
        var link = await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, p1)));
        var id = link.GetProperty("id").GetGuid();
        var version = link.GetProperty("version").GetUInt32();

        var swapped = await JsonAsync(await owner.PutAsJsonAsync($"{Links(account)}/{id}", new { productId = p2, unitsPerSale = "2", version }));
        swapped.GetProperty("productId").GetGuid().Should().Be(p2);
        (await JsonAsync(await owner.PutAsJsonAsync($"{Links(account)}/{id}", new { productId = p1, unitsPerSale = "1", version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("concurrency_conflict");
        (await owner.PostAsJsonAsync($"{Links(account)}/{id}/unlink", new { version = swapped.GetProperty("version").GetUInt32() })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _h.LinksAsync(A, account)).Should().BeEmpty("desvincular tira o vínculo da lista");
        var deleted = await _h.WithDbAsync(A, db => db.ListingLinks.IgnoreQueryFilters().AsNoTracking().SingleAsync(k => k.Id == id));
        deleted.IsDeleted.Should().BeTrue("nada é apagado");
        var actions = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(e => e.EntityId == id.ToString()).Select(e => e.Action).ToListAsync());
        actions.Should().Contain(["Created", "Updated", "Deleted"]);
    }

    // ---- CA 14: IDOR entre contas e entre empresas
    [Fact]
    public async Task Outra_conta_ou_outra_empresa_respondem_404()
    {
        var owner = await _h.OwnerAsync(A);
        var ownerB = await _h.OwnerAsync(B);
        var product = await ProductAsync(owner, Code("I"));
        var (account, seller, script) = await _h.AccountAsync(A);
        var (other, otherSeller, otherScript) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "sem")]];
        otherScript.Pages = [[Listing("L9", otherSeller, "sem")]];
        await _h.ImportAsync(A, account);
        await _h.ImportAsync(A, other);
        var listing = await _h.ListingAsync(A, account, "L1");
        var link = await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, product)));
        var id = link.GetProperty("id").GetGuid();
        var version = link.GetProperty("version").GetUInt32();

        (await owner.PostAsJsonAsync(Links(other), Link(listing.Id, product))).StatusCode.Should().Be(HttpStatusCode.NotFound, "anúncio de outra conta");
        (await owner.PutAsJsonAsync($"{Links(other)}/{id}", new { productId = product, unitsPerSale = "1", version })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PostAsJsonAsync($"{Links(other)}/{id}/unlink", new { version })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.PostAsJsonAsync(Links(account), Link(listing.Id, product))).StatusCode.Should().Be(HttpStatusCode.NotFound, "conta de outra empresa");
        (await ownerB.GetAsync(Links(account) + "/export")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ownerB.PostAsJsonAsync($"{Links(account)}/{id}/unlink", new { version })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var form = SheetForm(Sheet(("L1", null, "X", "1")));
        (await ownerB.PostAsync(Links(account) + "/sheet/preview", form)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await JsonAsync(await owner.PostAsJsonAsync(Links(other), Link((await _h.ListingAsync(A, other, "L9")).Id, Guid.NewGuid())), HttpStatusCode.UnprocessableEntity))
            .GetProperty("detail").GetString().Should().Be(ListingLinkService.ProductUnavailableMessage, "produto de outra empresa é só inexistente");
    }

    // ---- CA 15: exportar com célula neutralizada, auditado
    [Fact]
    public async Task Exportar_neutraliza_titulo_e_sku_perigosos_e_fica_na_auditoria()
    {
        var owner = await _h.OwnerAsync(A);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "-SKU", title: "=CMD(\"calc\")")]];
        await _h.ImportAsync(A, account);
        var response = await owner.GetAsync(Links(account) + "/export");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var workbook = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        var sheet = workbook.Worksheet(LinkSheetService.SheetName);
        sheet.Cell(2, 3).HasFormula.Should().BeFalse();
        // O apóstrofo vira o "prefixo de texto" da célula (o ClosedXML o tira do valor): vale como texto, nunca como fórmula.
        sheet.Cell(2, 3).GetString().Should().Be("=CMD(\"calc\")");
        sheet.Cell(2, 3).Style.IncludeQuotePrefix.Should().BeTrue();
        sheet.Cell(2, 6).GetString().Should().Be("-SKU");
        sheet.Cell(2, 6).Style.IncludeQuotePrefix.Should().BeTrue();
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().AnyAsync(e => e.EntityId == account.ToString("D") && e.Action == "Exported"))).Should().BeTrue();
    }

    // ---- CA 16: importar a planilha (válida, com erros, gigante e de outro tipo)
    [Fact]
    public async Task Planilha_mostra_a_previa_sem_gravar_e_confirmada_vale_como_lote_com_desfazer()
    {
        var owner = await _h.OwnerAsync(A);
        var c1 = Code("PL");
        var c2 = Code("PL");
        var off = Code("PL");
        await ProductAsync(owner, c1);
        var p2 = await ProductAsync(owner, c2);
        var pOff = await ProductAsync(owner, off);
        (await owner.PostAsync($"/api/v1/catalog/products/{pOff}/inactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "a"), Listing("L2", seller, "b"), Listing("L3", seller, "c"),
            Listing("L4", seller, null, variations: [new ListingVariationData("V1", null, null, [new ListingAttributeData("Cor", "Azul")], 10m, 1m)])]];
        await _h.ImportAsync(A, account);

        using var form = SheetForm(Sheet(("L1", null, c1, "6"), ("L2", null, "NAO-EXISTE", "1"), ("L3", null, off, "1"), ("L9", null, c2, "1"), ("L2", null, c2, "1,5"),
            ("L4", null, c2, "1"), ("L4", "V1", c2, "2")));
        var preview = await JsonAsync(await owner.PostAsync(Links(account) + "/sheet/preview", form));
        preview.GetProperty("create").GetInt32().Should().Be(2);
        var errors = preview.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("message").GetString()).ToList();
        errors.Should().Contain("Linha 3: produto não encontrado.").And.Contain("Linha 4: produto inativo.").And.Contain("Linha 5: anúncio não encontrado nesta conta.")
            .And.Contain(e => e!.StartsWith("Linha 6: informe um número inteiro", StringComparison.Ordinal)).And.Contain(e => e!.StartsWith("Linha 7: este anúncio tem variações", StringComparison.Ordinal));
        (await _h.LinksAsync(A, account)).Should().BeEmpty("nada é gravado antes de \"Vincular N anúncios\"");

        var items = preview.GetProperty("rows").EnumerateArray().Select(r => new
        {
            listingId = r.GetProperty("listingId").GetGuid(), variationId = r.GetProperty("variationId").ValueKind == JsonValueKind.Null ? (Guid?)null : r.GetProperty("variationId").GetGuid(),
            productId = r.GetProperty("productId").GetGuid(), unitsPerSale = r.GetProperty("unitsPerSale").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture),
            version = r.GetProperty("version").ValueKind == JsonValueKind.Null ? (uint?)null : r.GetProperty("version").GetUInt32(),
        }).ToList();
        var applied = await JsonAsync(await owner.PostAsJsonAsync(Links(account) + "/sheet/apply", new { items }));
        applied.GetProperty("linked").GetInt32().Should().Be(2);
        (await _h.LinksAsync(A, account)).Should().OnlyContain(k => k.Status == ListingLinkStatus.Confirmed && k.Source == ListingLinkSource.Spreadsheet);
        (await _h.LinksAsync(A, account)).Should().Contain(k => k.UnitsPerSale == 6);
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().AnyAsync(e => e.EntityId == account.ToString("D") && e.Action == "Imported"))).Should().BeTrue();
        (await owner.PostAsync($"{Links(account)}/batches/{applied.GetProperty("batchId").GetGuid()}/undo", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _h.LinksAsync(A, account)).Should().BeEmpty("o que nasceu no lote sai ao desfazer");

        using var csv = new MultipartFormDataContent { { new ByteArrayContent("Código do anúncio;Código do produto\nL1;X"u8.ToArray()), "file", "vinculos.csv" } };
        (await JsonAsync(await owner.PostAsync(Links(account) + "/sheet/preview", csv), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be(LinkSheetService.InvalidFileCode);
        using var giant = new MultipartFormDataContent { { new ByteArrayContent(new byte[2 * 1024 * 1024 + 10 * 1024]), "file", "grande.xlsx" } };
        (await JsonAsync(await owner.PostAsync(Links(account) + "/sheet/preview", giant), HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Contain("passa de");
        using var huge = new MultipartFormDataContent { { new ByteArrayContent(new byte[5 * 1024 * 1024]), "file", "enorme.xlsx" } };
        (await owner.PostAsync(Links(account) + "/sheet/preview", huge)).IsSuccessStatusCode.Should().BeFalse("a rota recusa o corpo acima do limite da rota (413 ou 400), sem ler o arquivo todo");
        var many = Enumerable.Range(0, 2001).Select(i => ("L" + i, (string?)null, "X", "1")).ToArray();
        using var tooMany = SheetForm(Sheet(many));
        (await JsonAsync(await owner.PostAsync(Links(account) + "/sheet/preview", tooMany), HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString().Should().Contain("linhas");
    }

    // ---- Revisão de segurança B1: o que mudou depois da prévia não é sobrescrito
    [Fact]
    public async Task Gravar_a_planilha_depois_que_o_vinculo_mudou_responde_409_e_nao_grava()
    {
        var owner = await _h.OwnerAsync(A);
        var c1 = Code("CC");
        var c2 = Code("CC");
        var p1 = await ProductAsync(owner, c1);
        var p2 = await ProductAsync(owner, c2);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "a"), Listing("L2", seller, "b")]];
        await _h.ImportAsync(A, account);
        var l2 = await _h.ListingAsync(A, account, "L2");
        var first = await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(l2.Id, p1)));

        using var form = SheetForm(Sheet(("L1", null, c1, "1"), ("L2", null, c2, "1")));
        var preview = await JsonAsync(await owner.PostAsync(Links(account) + "/sheet/preview", form));
        preview.GetProperty("create").GetInt32().Should().Be(1);
        preview.GetProperty("swap").GetInt32().Should().Be(1);
        object Items() => new
        {
            items = preview.GetProperty("rows").EnumerateArray().Select(r => new
            {
                listingId = r.GetProperty("listingId").GetGuid(), variationId = (Guid?)null, productId = r.GetProperty("productId").GetGuid(), unitsPerSale = "1",
                version = r.GetProperty("version").ValueKind == JsonValueKind.Null ? (uint?)null : r.GetProperty("version").GetUInt32(),
            }).ToList(),
        };

        // O L2 foi trocado por outra pessoa depois da prévia: a gravação recusa tudo.
        var changed = await JsonAsync(await owner.PutAsJsonAsync($"{Links(account)}/{first.GetProperty("id").GetGuid()}", new { productId = p2, unitsPerSale = "3", version = first.GetProperty("version").GetUInt32() }));
        changed.GetProperty("unitsPerSale").GetInt32().Should().Be(3);
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account) + "/sheet/apply", Items()), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code);
        (await _h.LinksAsync(A, account)).Should().ContainSingle("nada da planilha foi gravado").Which.UnitsPerSale.Should().Be(3);

        // Refeita a prévia, a gravação passa.
        using var again = SheetForm(Sheet(("L1", null, c1, "1"), ("L2", null, c1, "1")));
        preview = await JsonAsync(await owner.PostAsync(Links(account) + "/sheet/preview", again));
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account) + "/sheet/apply", Items()))).GetProperty("linked").GetInt32().Should().Be(2);

        // Um vínculo que nasceu depois da prévia (anúncio sem vínculo na prévia) também é recusado.
        var (account2, seller2, script2) = await _h.AccountAsync(A);
        script2.Pages = [[Listing("M1", seller2, "z")]];
        await _h.ImportAsync(A, account2);
        var m1 = await _h.ListingAsync(A, account2, "M1");
        using var form2 = SheetForm(Sheet(("M1", null, c1, "1")));
        preview = await JsonAsync(await owner.PostAsync(Links(account2) + "/sheet/preview", form2));
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account2), Link(m1.Id, p2)))).GetProperty("status").GetString().Should().Be("Confirmed");
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account2) + "/sheet/apply", Items()), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code);
    }

    [Fact]
    public async Task Lote_de_sugestoes_com_a_sugestao_mudada_depois_da_previa_responde_409()
    {
        var owner = await _h.OwnerAsync(A);
        var c1 = Code("VS");
        await ProductAsync(owner, c1);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, c1)]];
        await _h.ImportAsync(A, account);
        var preview = await JsonAsync(await owner.PostAsync(Links(account) + "/suggestions/preview", null));
        var row = preview.GetProperty("rows").EnumerateArray().Single();
        var id = row.GetProperty("linkId").GetGuid();
        var version = row.GetProperty("version").GetUInt32();

        await _h.WithDbAsync(A, async db =>
        {
            var link = await db.ListingLinks.SingleAsync(k => k.Id == id);
            link.Resuggest(Guid.NewGuid(), ListingLinkSource.BarcodeMatch).Should().BeTrue();
            await db.SaveChangesAsync();
            return 0;
        });
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account) + "/suggestions/apply", new { linkIds = new[] { id }, versions = new[] { version } }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code);
        (await _h.LinksAsync(A, account)).Should().OnlyContain(k => k.Status == ListingLinkStatus.Suggested);
    }

    // ---- Revisão de segurança M1: "Desfazer" não faz valer um vínculo com produto inativo
    [Fact]
    public async Task Desfazer_a_troca_para_produto_inativo_reabre_a_pendencia_e_o_vinculo_nao_vale()
    {
        var owner = await _h.OwnerAsync(A);
        var p = await ProductAsync(owner, Code("UP"));
        var cq = Code("UQ");
        var q = await ProductAsync(owner, cq);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "sem")]];
        await _h.ImportAsync(A, account);
        var listing = await _h.ListingAsync(A, account, "L1");
        var link = await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, p)));
        var linkId = link.GetProperty("id").GetGuid();
        (await owner.PostAsync($"/api/v1/catalog/products/{p}/inactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        await HandleAsync(A, p);
        (await _h.WithDbAsync(A, db => db.ListingLinkIssues.AsNoTracking().CountAsync(i => i.LinkId == linkId && i.ResolvedAt == null))).Should().Be(1);

        // O lote da planilha troca o vínculo para Q: a pendência fecha e o vínculo vale.
        var version = (await _h.LinksAsync(A, account)).Single().Version;
        var applied = await JsonAsync(await owner.PostAsJsonAsync(Links(account) + "/sheet/apply", new { items = new[] { new { listingId = listing.Id, variationId = (Guid?)null, productId = q, unitsPerSale = "1", version = (uint?)version } } }));
        applied.GetProperty("linked").GetInt32().Should().Be(1);
        (await _h.WithDbAsync(A, db => db.ListingLinkIssues.AsNoTracking().CountAsync(i => i.LinkId == linkId && i.ResolvedAt == null))).Should().Be(0);
        (await _h.WithDbAsync(A, db => ListingLinkQueries.Effective(db).AnyAsync(k => k.Id == linkId))).Should().BeTrue();

        // Desfazer devolve o vínculo ao produto inativo: a pendência reabre e o vínculo deixa de valer.
        (await owner.PostAsync($"{Links(account)}/batches/{applied.GetProperty("batchId").GetGuid()}/undo", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _h.LinksAsync(A, account)).Single().ProductId.Should().Be(p);
        (await _h.WithDbAsync(A, db => db.ListingLinkIssues.AsNoTracking().CountAsync(i => i.LinkId == linkId && i.Kind == ListingLinkIssueKinds.ProductInactive && i.ResolvedAt == null))).Should().Be(1);
        (await _h.WithDbAsync(A, db => ListingLinkQueries.Effective(db).AnyAsync(k => k.Id == linkId))).Should().BeFalse("o produto de volta está inativo");
    }

    // ---- Revisão de segurança B2: zip forjado (tamanho declarado pequeno, conteúdo grande)
    [Fact]
    public async Task Zip_forjado_com_tamanho_declarado_pequeno_e_recusado_sem_estourar_memoria()
    {
        var owner = await _h.OwnerAsync(A);
        var (account, _, _) = await _h.AccountAsync(A);
        var forged = ForgedZip(entryBytes: 64 * 1024 * 1024, declared: 100);
        forged.Length.Should().BeLessThan(2 * 1024 * 1024, "o deflate de zeros é minúsculo");
        using var form = SheetForm(forged);
        var response = await JsonAsync(await owner.PostAsync(Links(account) + "/sheet/preview", form), HttpStatusCode.UnprocessableEntity);
        response.GetProperty("code").GetString().Should().Be(LinkSheetService.InvalidFileCode);
        // O .NET lê cada entrada só até o tamanho declarado no diretório central (nunca os 64 MB reais do deflate): a leitura é truncada e a planilha, ilegível.
        // Se um runtime futuro deixar passar do declarado, o teto de 4 MB descompactado e o limite de 2 MB do corpo continuam valendo e este teste acusa a mudança.
    }

    private static byte[] ForgedZip(int entryBytes, int declared)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry("[Content_Types].xml", CompressionLevel.SmallestSize).Open();
            var chunk = new byte[1024 * 1024];
            for (var written = 0; written < entryBytes; written += chunk.Length)
            {
                entry.Write(chunk, 0, chunk.Length);
            }
        }

        var bytes = stream.ToArray();
        for (var i = 0; i < bytes.Length - 30; i++)
        {
            // Cabeçalho local (PK 03 04): tamanho descompactado em +22; diretório central (PK 01 02): em +24.
            var offset = (bytes[i], bytes[i + 1], bytes[i + 2], bytes[i + 3]) switch { (0x50, 0x4B, 0x03, 0x04) => 22, (0x50, 0x4B, 0x01, 0x02) => 24, _ => 0 };
            if (offset > 0)
            {
                BitConverter.GetBytes((uint)declared).CopyTo(bytes, i + offset);
            }
        }

        return bytes;
    }

    // ---- CA 17 e 20: abas com contagem, ordem por vendas e o peso dos sem vínculo
    [Fact]
    public async Task Abas_contam_no_servidor_e_sem_vinculo_vem_pelas_vendas_com_o_peso()
    {
        var owner = await _h.OwnerAsync(A);
        var code = Code("AB");
        var product = await ProductAsync(owner, code);
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "x", title: "A primeiro"), Listing("L2", seller, "y", title: "B segundo"), Listing("L3", seller, code, title: "C sugerido"),
            Listing("L4", seller, "z", title: "D vinculado")]];
        await _h.ImportAsync(A, account);
        var l1 = await _h.ListingAsync(A, account, "L1");
        var l2 = await _h.ListingAsync(A, account, "L2");
        var l4 = await _h.ListingAsync(A, account, "L4");
        await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(l4.Id, product)));

        var list = await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/listings?tab=unlinked"));
        list.GetProperty("header").GetProperty("linkCounts").GetProperty("unlinked").GetInt32().Should().Be(2);
        list.GetProperty("header").GetProperty("linkCounts").GetProperty("suggested").GetInt32().Should().Be(1);
        list.GetProperty("header").GetProperty("linkCounts").GetProperty("linked").GetInt32().Should().Be(1);
        list.GetProperty("header").GetProperty("unlinkedWeight").ValueKind.Should().Be(JsonValueKind.Null, "sem dado de venda: ordem alfabética e sem a frase");
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("externalId").GetString()).Should().Equal("L1", "L2");

        TestListingSales.ByAccount[account] = new Dictionary<Guid, ListingSales> { [l1.Id] = new(10m, 100m), [l2.Id] = new(24m, 240m), [l4.Id] = new(66m, 660m) };
        list = await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/listings?tab=unlinked"));
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("externalId").GetString()).Should().Equal("L2", "L1");
        list.GetProperty("items")[0].GetProperty("soldUnits30d").GetDecimal().Should().Be(24m);
        var weight = list.GetProperty("header").GetProperty("unlinkedWeight");
        weight.GetProperty("listings").GetInt32().Should().Be(2);
        weight.GetProperty("percent").GetInt32().Should().Be(34);

        (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/listings?q={code}"))).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("externalId").GetString()).Should().BeEquivalentTo(["L3", "L4"], "a busca aceita o código do produto");
    }

    // ---- CA 18: produto desativado abre a pendência; reativado, fecha
    [Fact]
    public async Task Produto_desativado_abre_pendencia_e_reativado_fecha()
    {
        var owner = await _h.OwnerAsync(A);
        var product = await ProductAsync(owner, Code("PC"));
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "sem")]];
        await _h.ImportAsync(A, account);
        var listing = await _h.ListingAsync(A, account, "L1");
        var link = await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, product)));

        (await owner.PostAsync($"/api/v1/catalog/products/{product}/inactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        await HandleAsync(A, product);
        var withIssue = await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/listings?tab=issues"));
        withIssue.GetProperty("items")[0].GetProperty("link").GetProperty("issue").GetString().Should().Be("Produto vinculado está inativo");
        (await _h.WithDbAsync(A, db => ListingLinkQueries.Effective(db).AnyAsync(k => k.Id == link.GetProperty("id").GetGuid()))).Should().BeFalse("deixa de valer");

        (await owner.PostAsync($"/api/v1/catalog/products/{product}/reactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        await HandleAsync(A, product);
        (await _h.WithDbAsync(A, db => db.ListingLinkIssues.AsNoTracking().CountAsync(i => i.LinkId == link.GetProperty("id").GetGuid() && i.ResolvedAt == null))).Should().Be(0);
    }

    // ---- CA 21: conta pausada deixa tudo em leitura, com o motivo
    [Fact]
    public async Task Conta_pausada_fica_em_leitura()
    {
        var owner = await _h.OwnerAsync(A);
        var product = await ProductAsync(owner, Code("PA"));
        var (account, seller, script) = await _h.AccountAsync(A);
        script.Pages = [[Listing("L1", seller, "sem")]];
        await _h.ImportAsync(A, account);
        var listing = await _h.ListingAsync(A, account, "L1");
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            row.Pause(Guid.NewGuid(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            return await db.SaveChangesAsync();
        });
        (await JsonAsync(await owner.PostAsJsonAsync(Links(account), Link(listing.Id, product)), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(ListingLinkService.AccountReadOnlyCode);
        (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/listings"))).GetProperty("header").GetProperty("linkReadOnlyReason").GetString()
            .Should().Contain("pausada");
    }

    private async Task HandleAsync(Tenant tenant, Guid product)
    {
        await using var scope = await _h.ScopeAsync(tenant);
        await ActivatorUtilities.CreateInstance<ProductLinkConsumer>(scope.ServiceProvider).HandleAsync(new ProductChanged(product), CancellationToken.None);
    }

    private static byte[] Sheet(params (string Listing, string? Variation, string Product, string Units)[] rows)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(LinkSheetService.SheetName);
        sheet.Cell(1, 1).Value = LinkSheetService.ListingHeader;
        sheet.Cell(1, 2).Value = LinkSheetService.VariationHeader;
        sheet.Cell(1, 3).Value = LinkSheetService.ProductHeader;
        sheet.Cell(1, 4).Value = LinkSheetService.UnitsHeader;
        for (var i = 0; i < rows.Length; i++)
        {
            sheet.Cell(i + 2, 1).Value = rows[i].Listing;
            sheet.Cell(i + 2, 2).Value = rows[i].Variation;
            sheet.Cell(i + 2, 3).Value = rows[i].Product;
            sheet.Cell(i + 2, 4).Value = rows[i].Units;
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static MultipartFormDataContent SheetForm(byte[] content)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        return new MultipartFormDataContent { { file, "file", "vinculos.xlsx" } };
    }
}
