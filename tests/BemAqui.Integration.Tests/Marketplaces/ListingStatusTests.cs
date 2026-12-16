using System.Net;
using System.Net.Http.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Marketplaces.ListingDraftHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Pausar, reativar e encerrar (MKT-06f CA 7 a 10 e 12) com o conector "edt": "Pausado por você", reativar com a regra do mínimo, encerrar com 2FA (a ficha e o
/// vínculo param), o lote retido para quem aprova, o importado mudando de situação e IDOR.
/// </summary>
public class ListingStatusTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingDraftHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Listing(Guid account, Guid listing) => $"{ListingEditScenario.Listings(account)}/{listing}";

    private Task<Listing> ListingAsync(Guid listing) => _h.WithDbAsync(A, db => db.Listings.AsNoTracking().SingleAsync(l => l.Id == listing));

    [Fact]
    public async Task Pausa_reativa_e_encerra_com_2FA()
    {
        var (account, seller, draft, listing, external, _, client) = await new ListingEditScenario(_h, A).PublishedAsync();

        // CA 7: pausar entra na fila; aceito, "Pausado por você" e as ações do pausado.
        var paused = await JsonAsync(await client.PostAsync(Listing(account, listing) + "/pause", null));
        paused.GetProperty("state").GetString().Should().Be("Queued");
        (await ListingAsync(listing)).RequestedStatus.Should().Be(ListingStatusChange.Pause);
        await _h.RunAsync(A, account);
        EditTestConnector.StatusCalls.Should().ContainSingle(c => c.Seller == seller).Which.Should().Be((seller, external, ListingStatusChange.Pause));
        var row = await JsonAsync(await client.GetAsync(Listing(account, listing)));
        (row.GetProperty("statusLabel").GetString(), row.GetProperty("status").GetString()).Should().Be(("Pausado por você", "Paused"));
        row.GetProperty("actions").EnumerateArray().Select(a => a.GetString()).Should().Equal("Activate", "Close");

        // Pausar de novo: a situação não aceita (409) e nada sai.
        (await JsonAsync(await client.PostAsync(Listing(account, listing) + "/pause", null), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(ListingStatusRules.InvalidCode);

        // CA 8: reativar volta a "Ativo" (o vínculo tem mínimo e preço acima dele).
        (await client.PostAsync(Listing(account, listing) + "/activate", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        var active = await ListingAsync(listing);
        (active.Status, active.PausedByUser).Should().Be((ListingStatus.Active, false));

        // CA 9: encerrar pede o 2FA no ato; sem a prova recente, 403 two_factor_required e nada sai.
        (await JsonAsync(await client.PostAsync(Listing(account, listing) + "/close", null), HttpStatusCode.Forbidden)).GetProperty("code").GetString()
            .Should().Be("two_factor_required");
        (await ListingAsync(listing)).RequestedStatus.Should().BeNull();
        var confirmed = await _h.ClientAsync(A, otpAt: _h.Clock.GetUtcNow());
        (await confirmed.PostAsync(Listing(account, listing) + "/close", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);

        // Aceito: "Encerrado", a ficha também, o vínculo para de receber estoque e preço e fica como histórico; nunca "Reativar".
        (await ListingAsync(listing)).Status.Should().Be(ListingStatus.Closed);
        (await _h.DraftAsync(A, draft)).Status.Should().Be(ListingDraftStatus.Closed);
        var link = await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().SingleAsync(k => k.ListingId == listing));
        (link.IsDeleted, link.PublishStock).Should().Be((false, false));
        row = await JsonAsync(await client.GetAsync(Listing(account, listing)));
        row.GetProperty("actions").GetArrayLength().Should().Be(0);
        (await client.PostAsync(Listing(account, listing) + "/activate", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        EditTestConnector.StatusCalls.Count(c => c.Seller == seller).Should().Be(3);
    }

    [Fact]
    public async Task Importado_muda_de_situacao_e_reativar_segue_a_regra_do_minimo()
    {
        var (product, _, _) = await _h.ProductAsync(A, 5m);
        var (account, seller) = await _h.AccountAsync(A, channel: EditTestConnector.ChannelCode);
        var listing = await _h.LinkedListingAsync(A, account, product, "Mesa importada");
        var client = await _h.ClientAsync(A);

        // CA 11: o importado pausa (P6-05); a recusa do canal fica como motivo no anúncio, sem nova tentativa.
        EditTestConnector.Reject[seller] = true;
        (await client.PostAsync(Listing(account, listing) + "/pause", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        var refused = await ListingAsync(listing);
        (refused.Status, refused.RequestedStatus).Should().Be((ListingStatus.Active, (ListingStatusChange?)null));
        refused.StatusNote.Should().StartWith("O canal recusou pausar: ");
        EditTestConnector.Reject.TryRemove(seller, out _);
        (await client.PostAsync(Listing(account, listing) + "/pause", null)).EnsureSuccessStatusCode();
        await _h.RunAsync(A, account);
        (await ListingAsync(listing)).Status.Should().Be(ListingStatus.Paused);

        // CA 8: sem preço mínimo do produto, reativar é recusado com o motivo (a mesma regra de publicar).
        (await JsonAsync(await client.PostAsync(Listing(account, listing) + "/activate", null), HttpStatusCode.Conflict)).GetProperty("detail").GetString()
            .Should().Contain("mínimo");

        // CA 12: anúncio de outra empresa, 404; sem marketplaces.publish, 403.
        (await (await _h.ClientAsync(tenancy.TenantB)).PostAsync(Listing(account, listing) + "/pause", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await (await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"])).PostAsync(Listing(account, listing) + "/activate", null)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Lote_acima_do_limite_fica_retido_ate_quem_aprova_confirmar()
    {
        var (product, _, _) = await _h.ProductAsync(A, 5m);
        var (account, seller) = await _h.AccountAsync(A, channel: EditTestConnector.ChannelCode);
        await _h.WithDbAsync(A, async db =>
        {
            var row = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            row.SetBreakerLimits(row.StockRiseLimitUnits, row.StockRiseLimitFactor, 1, 100000, 100m, 1000).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            return 0;
        });
        var ids = new List<Guid>();
        for (var i = 0; i < 2; i++)
        {
            ids.Add(await _h.LinkedListingAsync(A, account, product, "Mesa " + i));
        }

        // CA 10: quem só publica pede pausar 2 (limite 1): o pedido fica retido e nada sai.
        var publisher = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.publish"]);
        var held = await JsonAsync(await publisher.PostAsJsonAsync(ListingEditScenario.Listings(account) + "/batch-status", new { action = "Pause", listingIds = ids }));
        held.GetProperty("state").GetString().Should().Be("Held");
        await _h.RunAsync(A, account);
        EditTestConnector.StatusCalls.Should().NotContain(c => c.Seller == seller);
        (await publisher.PostAsJsonAsync(ListingEditScenario.Listings(account) + "/batch-status", new { action = "Close", listingIds = ids })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity, "encerrar em lote vai pela rota com 2FA");

        // Quem aprova vê a lista e confirma; os dois vão para o canal.
        var approver = await _h.ClientAsync(A);
        var list = await JsonAsync(await approver.GetAsync($"/api/v1/marketplaces/accounts/{account}/listing-requests"));
        var request = list.EnumerateArray().Single();
        request.GetProperty("listings").GetArrayLength().Should().Be(2);
        (await publisher.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/listing-requests/{request.GetProperty("id").GetGuid()}/approve",
            new { version = request.GetProperty("version").GetUInt32() })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "sem marketplaces.approve");
        var approved = await JsonAsync(await approver.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/listing-requests/{request.GetProperty("id").GetGuid()}/approve",
            new { version = request.GetProperty("version").GetUInt32() }));
        (approved.GetProperty("state").GetString(), approved.GetProperty("accepted").GetInt32()).Should().Be(("Approved", 2));
        await _h.RunAsync(A, account);
        EditTestConnector.StatusCalls.Count(c => c.Seller == seller && c.Change == ListingStatusChange.Pause).Should().Be(2);

        // Encerrar em lote retido: quem aprova também confirma o 2FA.
        var closer = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.publish"], otpAt: _h.Clock.GetUtcNow());
        (await JsonAsync(await closer.PostAsJsonAsync(ListingEditScenario.Listings(account) + "/batch-close", new { listingIds = ids }))).GetProperty("state").GetString()
            .Should().Be("Held");
        request = (await JsonAsync(await approver.GetAsync($"/api/v1/marketplaces/accounts/{account}/listing-requests"))).EnumerateArray().Single();
        (await approver.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/listing-requests/{request.GetProperty("id").GetGuid()}/approve",
            new { version = request.GetProperty("version").GetUInt32() })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "sem a prova recente de quem aprova");
        (await _h.WithDbAsync(A, db => db.ListingStatusRequests.AsNoTracking().CountAsync(r => r.AccountId == account))).Should().Be(2);
    }
}
