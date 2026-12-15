using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Parties;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// CAD-07 (com as regras da UX-01): logo do cliente pela rota do terceiro (IDOR, rota genérica fechada, SVG e imagem grande recusados), na
/// ficha e na lista, no PDF do orçamento e do contrato, congelado na aprovação; sem logo, o PDF sai como antes.
/// </summary>
public partial class QuoteTests
{
    private static MultipartFormDataContent LogoFile(byte[] content, string name)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);
        return form;
    }

    /// <summary>Envia o logo e o marca limpo (sem ClamAV no teste, o envio ficaria pendente).</summary>
    private async Task<Guid> CleanLogoAsync(HttpClient owner, Guid party, byte[] png)
    {
        var sent = await owner.PostAsync($"/api/v1/parties/{party}/logo", LogoFile(png, "logo.png"));
        sent.StatusCode.Should().Be(HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
        var id = (await JsonAsync(sent)).GetProperty("logoId").GetGuid();
        await WithDbAsync(db => db.Attachments.Where(a => a.Id == id).ExecuteUpdateAsync(u => u.SetProperty(a => a.ScanStatus, ScanStatus.Clean)));
        return id;
    }

    /// <summary>Dimensões das imagens da página 1 do PDF.</summary>
    private static async Task<List<(int W, int H)>> PdfImagesAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
        return document.GetPage(1).GetImages().Select(i => (i.WidthInSamples, i.HeightInSamples)).ToList();
    }

    [Fact]
    public async Task Logo_do_cliente_no_pdf_congelado_na_aprovacao_e_com_IDOR()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (id, quote, customer) = await SentQuoteAsync(owner, canary: false);
        var other = await CustomerAsync(owner);
        var pdfUrl = $"{Base}/{id}/pdf";

        // CA 9: sem logo de terceiro, o PDF sai como antes (só o que já tinha).
        var baseline = await PdfImagesAsync(owner, pdfUrl);
        baseline.Should().NotContain((60, 30));

        // CA 3 e UX-01 CA 8 (revisão de segurança C1): SVG nunca (nem o PoC de <use> encadeado), imagem acima do limite e tipo trocado são recusados.
        foreach (var svg in new[] { Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\"><rect width=\"1\" height=\"1\"/></svg>"), TestImages.UseBombSvg() })
        {
            var refused = await owner.PostAsync($"/api/v1/parties/{customer}/logo", LogoFile(svg, "logo.svg"));
            refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await refused.Content.ReadAsStringAsync()).Should().Contain("O sistema converte o SVG automaticamente quando você usa a tela.");
        }

        (await owner.PostAsync($"/api/v1/parties/{customer}/logo", LogoFile(TestImages.Png(1500, 10), "logo.png"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PostAsync($"/api/v1/parties/{customer}/logo", LogoFile(TestImages.Png(10, 10), "logo.pdf"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var first = await CleanLogoAsync(owner, customer, TestImages.Png(60, 30));
        var detail = await JsonAsync(await owner.GetAsync($"/api/v1/parties/{customer}"));
        detail.GetProperty("logo").GetProperty("logoId").GetGuid().Should().Be(first, "CA 1: ficha com o logo limpo");
        var list = await JsonAsync(await owner.GetAsync("/api/v1/parties?pageSize=200"));
        list.GetProperty("items").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == customer).GetProperty("logoId").GetGuid().Should().Be(first, "CA 2: lista");

        // IDOR: o logo só sai pela rota do próprio terceiro; as rotas genéricas de anexos não servem de atalho.
        var download = await owner.GetAsync($"/api/v1/parties/{customer}/logo/{first}");
        download.StatusCode.Should().Be(HttpStatusCode.OK);
        download.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("sandbox");
        (await owner.GetAsync($"/api/v1/parties/{other}/logo/{first}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/attachments/{first}/content")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await owner.PostAsync($"/api/v1/attachments/PartyLogo/{customer}", LogoFile(TestImages.Png(10, 10), "logo.png"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // CA 6: orçamento enviado com o logo atual do cliente, ao lado do da empresa.
        (await PdfImagesAsync(owner, pdfUrl)).Should().Contain((60, 30)).And.HaveCount(baseline.Count + 1);

        // CA 7: aprovado, congela no orçamento e no contrato; trocar e remover depois não muda o PDF.
        var (contractId, _) = await ApproveAsync(owner, id, quote, Today);
        (await WithDbAsync(db => db.Quotes.Where(q => q.Id == id).Select(q => q.PartyLogoId).SingleAsync())).Should().Be(first);
        (await WithDbAsync(db => db.Contracts.Where(c => c.Id == contractId).Select(c => c.PartyLogoId).SingleAsync())).Should().Be(first);
        var second = await CleanLogoAsync(owner, customer, TestImages.Png(30, 60));
        (await PdfImagesAsync(owner, pdfUrl)).Should().Contain((60, 30)).And.NotContain((30, 60));
        (await PdfImagesAsync(owner, $"/api/v1/contracts/{contractId}/pdf")).Should().Contain((60, 30)).And.NotContain((30, 60));

        // Um orçamento novo (rascunho) do mesmo cliente já sai com o logo novo.
        var draft = await JsonAsync(await owner.SendAsync(Post(Base, new { partyId = customer, contactId = (Guid?)null, siteAddressId = (Guid?)null })));
        (await PdfImagesAsync(owner, $"{Base}/{draft.GetProperty("id").GetGuid()}/pdf")).Should().Contain((30, 60));

        // Remover: o cadastro fica sem logo (auditado), o aprovado continua com o congelado.
        var removed = await owner.DeleteAsync($"/api/v1/parties/{customer}/logo");
        removed.StatusCode.Should().Be(HttpStatusCode.OK, await removed.Content.ReadAsStringAsync());
        var cleared = await JsonAsync(await owner.GetAsync($"/api/v1/parties/{customer}"));
        (!cleared.TryGetProperty("logo", out var logo) || logo.ValueKind == JsonValueKind.Null).Should().BeTrue("sem logo no cadastro");
        (await PdfImagesAsync(owner, pdfUrl)).Should().Contain((60, 30));

        // Revisão de segurança B3: o logo trocado que o aprovado congelou fica; o removido que nenhum aprovado congelou tem o arquivo apagado.
        (await WithDbAsync(db => db.Attachments.Where(a => a.Id == first).Select(a => a.ContentRemovedAt).SingleAsync())).Should().BeNull();
        (await WithDbAsync(db => db.Attachments.Where(a => a.Id == second).Select(a => a.ContentRemovedAt).SingleAsync())).Should().NotBeNull();
        var third = await CleanLogoAsync(owner, customer, TestImages.Png(20, 20));
        await CleanLogoAsync(owner, customer, TestImages.Png(21, 21));
        (await WithDbAsync(db => db.Attachments.Where(a => a.Id == third).Select(a => a.ContentRemovedAt).SingleAsync())).Should().NotBeNull("trocado sem documento aprovado");
        var audit =await WithDbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == "Party" && a.EntityId == customer.ToString()).Select(a => a.Changes).ToListAsync());
        audit.Count(c => c.Contains("LogoAttachmentId", StringComparison.OrdinalIgnoreCase)).Should().BeGreaterThanOrEqualTo(3, "CA 5: envio, troca e remoção no histórico");
        second.Should().NotBe(first);
    }
}
