using System.Net;
using System.Net.Http.Headers;
using BemAqui.Integration.Tests.Parties;
using BemAqui.Integration.Tests.Tenancy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Purchasing;

/// <summary>CAD-07 CA 8: logo do fornecedor no PDF do pedido de compra, congelado na aprovação; o pedido de outro fornecedor não muda.</summary>
public class PurchaseOrderPartyLogoTests(TenancyFixture tenancy) : PurchaseOrderDispatchTestBase(tenancy), IClassFixture<TenancyFixture>
{
    private static MultipartFormDataContent LogoFile(byte[] content)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "logo.png");
        return form;
    }

    private static async Task<List<(int W, int H)>> ImagesAsync(HttpClient client, Guid order)
    {
        var response = await client.GetAsync($"{Base}/{order}/pdf");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var document = PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());
        return document.GetPage(1).GetImages().Select(i => (i.WidthInSamples, i.HeightInSamples)).ToList();
    }

    [Fact]
    public async Task Logo_do_fornecedor_no_pedido_congelado_na_aprovacao()
    {
        var (_, owner) = await ActorAsync("owner");
        var (_, buyer) = await ActorAsync(Buyer);
        var supplier = await SupplierWithContactAsync(owner);
        var plain = await SupplierWithContactAsync(owner);

        var sent = await owner.PostAsync($"/api/v1/parties/{supplier}/logo", LogoFile(TestImages.Png(60, 30)));
        sent.StatusCode.Should().Be(HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());

        var order = Id(await ApprovedAsync(owner, buyer, supplier));
        var without = Id(await ApprovedAsync(owner, buyer, plain));
        (await WithDbAsync(db => db.PurchaseOrders.Where(o => o.Id == order).Select(o => o.PartyLogoId).SingleAsync())).Should().NotBeNull();
        (await ImagesAsync(buyer, order)).Should().Contain((60, 30));
        (await ImagesAsync(buyer, without)).Should().NotContain((60, 30), "CA 9: fornecedor sem logo, PDF como antes");

        // Troca depois da aprovação: o pedido aprovado continua com o logo da aprovação.
        (await owner.PostAsync($"/api/v1/parties/{supplier}/logo", LogoFile(TestImages.Png(30, 60)))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ImagesAsync(buyer, order)).Should().Contain((60, 30)).And.NotContain((30, 60));
    }
}
