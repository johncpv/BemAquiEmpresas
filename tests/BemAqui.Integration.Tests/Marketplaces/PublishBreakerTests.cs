using System.Net;
using System.Net.Http.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Marketplaces.StockSendHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// O disjuntor do envio de estoque (MKT-00g2 CA 15 a 19): a alta acima do limite fica retida e sai com o valor do momento depois de aprovada; a alta pequena e a queda
/// grande passam; a conferência que mudaria mais que o lote retém as altas; a rajada de movimentos acima do lote também; descartar deixa o canal com o publicado; e as
/// regras próprias de acesso (aprovar só com <c>marketplaces.approve</c>, conta de outra empresa 404, limite acima do teto 422, campo desconhecido 400).
/// </summary>
public class PublishBreakerTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly StockSendHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Account(Guid id) => $"/api/v1/marketplaces/accounts/{id}";

    [Fact]
    public async Task Alta_acima_do_limite_fica_retida_e_aprovada_sai_com_o_saldo_do_momento()
    {
        var (account, script) = await _h.AccountAsync(A, riseUnits: 5);
        var (product, item) = await _h.ProductAsync(A, 20m);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, 10m);
        await _h.IndexAsync(A, account);

        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        script.SetCalls.Should().Be(0, "a alta de 10 passa do limite de 5 unidades");
        var held = (await _h.StateAsync(A, link))!;
        (held.StockStatus, held.StockHeldCause, held.StockTarget).Should().Be((PublishedStockStatus.Held, StockCauses.Event, (decimal?)20m));
        (await _h.HealthAsync(A, account)).Should().Contain(h => h.Kind == HealthKinds.StockPublishHeld && h.ResolvedAt == null);

        var owner = await _h.OwnerAsync(A);
        var page = await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/stock-held?accountId={account}"));
        page.GetProperty("canApprove").GetBoolean().Should().BeTrue();
        var row = page.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        (row.GetProperty("linkId").GetGuid(), row.GetProperty("channelQuantity").GetDecimal(), row.GetProperty("target").GetDecimal(), row.GetProperty("difference").GetDecimal())
            .Should().Be((link, 10m, 20m, 10m));

        // Entre a retenção e a aprovação o saldo subiu: a aprovação vale até o alvo que a pessoa viu (20); acima dele, retém de novo (revisão M1).
        await _h.ReceiveAsync(A, item, 3m);
        (await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/stock-held/approve", await _h.StockHeldAsync(A, link)))).GetProperty("count").GetInt32().Should().Be(1);
        await _h.RunAsync(A, account);
        script.SetCalls.Should().Be(0, "23 passa do aprovado (20)");
        var again = (await _h.StateAsync(A, link))!;
        (again.StockStatus, again.StockTarget, again.IsApproved).Should().Be((PublishedStockStatus.Held, (decimal?)23m, false));

        // Aprovado de novo, com o 23 à vista: sai o valor do momento.
        (await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/stock-held/approve", await _h.StockHeldAsync(A, link)))).GetProperty("count").GetInt32().Should().Be(1);
        await _h.RunAsync(A, account);
        script.Writes.Should().Equal(new[] { (external, 23) });
        (await _h.StateAsync(A, link))!.StockStatus.Should().Be(PublishedStockStatus.InSync);
        (await _h.LogsAsync(A, account)).Select(l => l.Outcome).Should().ContainInOrder(StockSendOutcomes.Held, StockSendOutcomes.Approved, StockSendOutcomes.Sent);
        (await _h.HealthAsync(A, account)).Should().NotContain(h => h.Kind == HealthKinds.StockPublishHeld && h.ResolvedAt == null);
    }

    [Fact]
    public async Task Alta_pequena_e_queda_grande_passam()
    {
        var (account, script) = await _h.AccountAsync(A, riseUnits: 5);
        var (small, smallItem) = await _h.ProductAsync(A, 13m);
        var (drop, dropItem) = await _h.ProductAsync(A, 2m);
        var (_, _, smallExternal) = await _h.LinkAsync(A, account, script, small, 10m);
        var (_, _, dropExternal) = await _h.LinkAsync(A, account, script, drop, 100m);
        await _h.IndexAsync(A, account);

        await _h.MovedAsync(A, smallItem);
        await _h.MovedAsync(A, dropItem);
        await _h.RunAsync(A, account);
        script.Writes.Should().BeEquivalentTo(new[] { (smallExternal, 13), (dropExternal, 2) }, "baixar é a direção segura; a alta de 3 cabe no limite");
    }

    [Fact]
    public async Task Conferencia_acima_do_lote_retem_as_altas_descartar_e_aprovar_todos()
    {
        var (account, script) = await _h.AccountAsync(A, batchLimit: 3);
        var (product, _) = await _h.ProductAsync(A, 10m);
        var links = new List<(Guid Link, string External)>();
        for (var i = 0; i < 5; i++)
        {
            var (_, link, external) = await _h.LinkAsync(A, account, script, product, 5m);
            links.Add((link, external));
        }

        await _h.SweepAsync(A, account);
        script.SetCalls.Should().Be(0, "cinco mudanças passam do lote de três");
        (await _h.LogsAsync(A, account)).Where(l => l.Outcome == StockSendOutcomes.Held).Should().HaveCount(5).And.OnlyContain(l => l.Cause == StockCauses.Sweep);

        var owner = await _h.OwnerAsync(A);
        (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/stock-held?accountId={account}"))).GetProperty("total").GetInt32().Should().Be(5);
        var discarded = links[0].Link;
        (await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/stock-held/discard", await _h.StockHeldAsync(A, discarded)))).GetProperty("count").GetInt32().Should().Be(1);
        (await _h.StateAsync(A, discarded))!.StockStatus.Should().Be(PublishedStockStatus.Skipped);
        (await _h.WithDbAsync(A, db => db.ListingLinks.AsNoTracking().SingleAsync(k => k.Id == discarded))).PublishStock.Should().BeFalse("descartar tira o vínculo do envio");

        var seen = (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/stock-held?accountId={account}"))).GetProperty("latestHeldAt").GetDateTimeOffset();
        (await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/stock-held/approve", new { all = true, heldUntil = seen }))).GetProperty("count").GetInt32().Should().Be(4);
        await _h.RunAsync(A, account);
        script.Writes.Select(w => w.Listing).Should().BeEquivalentTo(links.Skip(1).Select(l => l.External));
        script.Writes.Should().OnlyContain(w => w.Quantity == 10);
    }

    [Fact]
    public async Task Rajada_de_movimentos_acima_do_lote_fica_retida()
    {
        var (account, script) = await _h.AccountAsync(A, batchLimit: 2);
        var (product, item) = await _h.ProductAsync(A, 10m);
        for (var i = 0; i < 3; i++)
        {
            await _h.LinkAsync(A, account, script, product, 10m);
        }

        await _h.IndexAsync(A, account);
        await _h.ReceiveAsync(A, item, 1m);
        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);

        script.Writes.Should().HaveCount(2).And.OnlyContain(w => w.Quantity == 11);
        (await _h.LogsAsync(A, account)).Should().ContainSingle(l => l.Outcome == StockSendOutcomes.Held && l.Cause == StockCauses.Burst);
    }

    [Fact]
    public async Task Acesso_aprovar_so_com_approve_conta_de_outra_empresa_404_e_limites_conferidos()
    {
        var (account, script) = await _h.AccountAsync(A, riseUnits: 5);
        var (product, item) = await _h.ProductAsync(A, 20m);
        var (listing, link, _) = await _h.LinkAsync(A, account, script, product, 10m);
        await _h.IndexAsync(A, account);
        await _h.MovedAsync(A, item);
        await _h.RunAsync(A, account);
        (await _h.StateAsync(A, link))!.StockStatus.Should().Be(PublishedStockStatus.Held);

        var editor = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await JsonAsync(await editor.GetAsync("/api/v1/marketplaces/stock-held"))).GetProperty("canApprove").GetBoolean().Should().BeFalse();
        (await editor.PostAsJsonAsync($"{Account(account)}/stock-held/approve", await _h.StockHeldAsync(A, link))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await editor.PostAsJsonAsync($"{Account(account)}/stock-held/discard", new { all = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await editor.PutAsJsonAsync($"{Account(account)}/stock-breaker", new { stockRiseLimitUnits = 10, stockRiseLimitFactor = 2m, publishBatchLimit = 10, version = 0u }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await JsonAsync(await editor.PostAsync($"{Account(account)}/links/{link}/resend-stock", null), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("stock_held", "retido só sai por aprovação");

        // Conta, vínculo e anúncio de outra empresa ou de outra conta: 404.
        var other = await _h.OwnerAsync(B);
        (await other.PostAsJsonAsync($"{Account(account)}/stock-held/approve", await _h.StockHeldAsync(A, link))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetAsync($"{Account(account)}/listings/{listing}/stock-history")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var owner = await _h.OwnerAsync(A);
        var (otherAccount, _) = await _h.AccountAsync(A);
        (await owner.PostAsJsonAsync($"{Account(otherAccount)}/stock-held/approve", await _h.StockHeldAsync(A, link))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"{Account(otherAccount)}/listings/{listing}/stock-history")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PostAsJsonAsync($"{Account(account)}/stock-held/approve", new { })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Limites: nunca desligam (acima do teto, 422), campo desconhecido 400, e o ajuste vale com a versão lida.
        var breaker = await JsonAsync(await owner.GetAsync($"{Account(account)}/stock-breaker"));
        var version = breaker.GetProperty("version").GetUInt32();
        (await owner.PutAsJsonAsync($"{Account(account)}/stock-breaker", new { stockRiseLimitUnits = 5000, stockRiseLimitFactor = 2m, publishBatchLimit = 10, version }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PutAsJsonAsync($"{Account(account)}/stock-breaker", new { stockRiseLimitUnits = 0, stockRiseLimitFactor = 2m, publishBatchLimit = 10, version }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PutAsJsonAsync($"{Account(account)}/stock-breaker", new { stockRiseLimitUnits = 10, stockRiseLimitFactor = 2m, publishBatchLimit = 10, version, off = true }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var saved = await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/stock-breaker",
            new { stockRiseLimitUnits = 20, stockRiseLimitFactor = 1.5m, publishBatchLimit = 10, version }));
        (saved.GetProperty("stockRiseLimitUnits").GetInt32(), saved.GetProperty("stockRiseLimitFactor").GetDecimal(), saved.GetProperty("publishBatchLimit").GetInt32())
            .Should().Be((20, 1.5m, 10));

        // O histórico do anúncio mostra a retenção.
        var history = await JsonAsync(await owner.GetAsync($"{Account(account)}/listings/{listing}/stock-history"));
        history.EnumerateArray().Should().Contain(h => h.GetProperty("outcome").GetString() == StockSendOutcomes.Held);
    }
}
