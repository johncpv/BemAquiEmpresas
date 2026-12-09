using System.Net;
using System.Net.Http.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Marketplaces.PublishedStockHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00g1, revisão de segurança (achado 1, Alto): o "Aguardando aprovação" não pode ser contornado ligando em lotes menores. Com limite de lote 200 e 500
/// vínculos, tirar 300 do envio, ligar "Enviar estoque" com os 200 e religar os 300 um a um, tudo só com <c>marketplaces.edit</c>, leva a conta a "Aguardando
/// aprovação": os vínculos que passam a receber estoque contam numa janela de 24 h por conta. Nenhuma chamada ao canal.
/// </summary>
public class PublishedStockBatchWindowTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const int Limit = 200;

    private readonly PublishedStockHarness _h = new(tenancy, Limit);

    private Tenant A => tenancy.TenantA;

    private static string Account(Guid id) => $"/api/v1/marketplaces/accounts/{id}";

    [Fact]
    public async Task Tirar_ligar_e_religar_aos_poucos_so_com_edit_cai_em_aprovacao()
    {
        var owner = await _h.OwnerAsync(A);
        var editor = await _h.UserAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("BW"));
        await _h.ReceiveAsync(A, product, location, 10m);
        var account = await _h.AccountAsync(A, location);

        // 500 anúncios vinculados (todos ficariam iguais: 10 no canal, 10 publicados); 300 tirados do envio.
        var off = await _h.WithDbAsync(A, async db =>
        {
            var ids = new List<Guid>();
            for (var i = 0; i < 500; i++)
            {
                var external = "MLW" + Guid.NewGuid().ToString("N")[..10];
                var listing = Listing.Create(account, new ListingSnapshot(external, "Anúncio " + external, null, null, ListingStatus.Active, ListingFulfillment.Seller, false, 10m,
                    10m, null, null, []), "h" + external, false, DateTimeOffset.UtcNow);
                db.Listings.Add(listing);
                var link = ListingLink.Confirm(account, listing.Id, null, product, 1, ListingLinkSource.Manual, Guid.NewGuid(), DateTimeOffset.UtcNow);
                if (i < 300)
                {
                    link.SetPublishStock(false, "Tirado do envio de estoque à mão.");
                    ids.Add(link.Id);
                }

                db.ListingLinks.Add(link);
            }

            await db.SaveChangesAsync();
            return ids;
        });

        var preview = await PreviewAsync(editor, account);
        (preview.GetProperty("toSend").GetInt32(), preview.GetProperty("needsApproval").GetBoolean()).Should().Be((Limit, false), "200 cabem no lote");
        var on = await JsonAsync(await TurnOnAsync(editor, account, zeroDecision: null, previewId: preview.GetProperty("previewId").GetString()));
        on.GetProperty("publishStockEnabled").GetBoolean().Should().BeTrue();

        // Religar os 300, um a um, com a prévia de cada vínculo: o primeiro já passa do lote da janela de 24 h e a conta cai em aprovação.
        var religados = 0;
        foreach (var linkId in off)
        {
            var version = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().Where(k => k.Id == linkId).Select(k => k.Version).SingleAsync());
            var linkPreview = (await PreviewAsync(editor, account, $"?linkId={linkId}")).GetProperty("previewId").GetString();
            await JsonAsync(await editor.PutAsJsonAsync($"{Account(account)}/links/{linkId}/publish-stock", new { enabled = true, version, previewId = linkPreview }),
                HttpStatusCode.NoContent);
            religados++;
            if ((await _h.AccountRowAsync(A, account)).IsStockApprovalPending)
            {
                break;
            }
        }

        var row = await _h.AccountRowAsync(A, account);
        (row.PublishStockEnabled, row.IsStockApprovalPending).Should().Be((false, true), "religar aos poucos não contorna a aprovação");
        religados.Should().Be(1, "200 já receberam estoque nas últimas 24 h; o 201º passa do limite");
        (await _h.StatesAsync(A, account)).Should().OnlyContain(s => s.StockStatus == PublishedStockStatus.Skipped, "nada é enviado até alguém aprovar");
        await _h.NoChannelCallAsync(A, account);
    }
}
