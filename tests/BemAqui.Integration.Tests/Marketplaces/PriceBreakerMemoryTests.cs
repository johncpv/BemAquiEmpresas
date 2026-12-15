using System.Net;
using System.Net.Http.Json;
using BemAqui.Catalog.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00h2 (revisão de segurança da MKT-00h, achado M2): quedas pequenas seguidas somam contra o maior publicado das últimas 24 h, a aprovação zera essa memória,
/// e as quedas avisadas produto a produto passam pelo lote da conta numa janela curta.
/// </summary>
public class PriceBreakerMemoryTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly PublishedPriceHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private async Task<Guid> ProductAsync()
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[item] = 10m;
        return product;
    }

    /// <summary>O preço do produto mudou na tabela e o aviso chegou (o caminho do evento, um <c>price.publish</c> por vínculo).</summary>
    private async Task PriceEventAsync(Guid list, Guid product, decimal price)
    {
        await _h.SetPriceAsync(A, list, product, price);
        await using var scope = await _h.Stock.ScopeAsync(A);
        await ActivatorUtilities.CreateInstance<PriceCatalogConsumer>(scope.ServiceProvider)
            .HandleAsync(new PriceChanged(list, product, null, price, 2, DateTimeOffset.UtcNow), CancellationToken.None);
    }

    /// <summary>A importação de anúncios releu o canal: o preço lido passa a ser o publicado (sem isso, a leitura antiga já seguraria a queda).</summary>
    private Task<int> ChannelShowsAsync(Guid listing, decimal price) =>
        _h.Stock.WithDbAsync(A, db => db.Database.ExecuteSqlAsync($"UPDATE marketplaces.listings SET channel_price = {price} WHERE id = {listing}"));

    [Fact]
    public async Task Preco_estavel_ha_mais_de_24_h_ainda_conta_nas_duas_quedas_seguintes()
    {
        var product = await ProductAsync();
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 100m });
        var (account, script) = await _h.AccountAsync(A, list, dropLimit: 20);
        var (listing, link, external) = await _h.LinkAsync(A, account, script, product, channelPrice: 100m);
        await _h.SweepAsync(A, account);
        // Publicado há 3 dias (a memória já venceu), sem mexer no relógio da fila.
        await _h.Stock.WithDbAsync(A, db => db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.published_states SET price_published_at = price_published_at - interval '3 days', price_peak_at = price_peak_at - interval '3 days' WHERE link_id = {link}"));

        await PriceEventAsync(list, product, 85m);
        await _h.Stock.RunAsync(A, account);
        await ChannelShowsAsync(listing, 85m);
        _h.Stock.Clock.Advance(TimeSpan.FromMinutes(5));

        await PriceEventAsync(list, product, 72m);
        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (external, 85m) }, "revisão A1: o 100 publicado há 3 dias não sai da memória ao ser substituído");
        (await _h.Stock.StateAsync(A, link))!.PriceStatus.Should().Be(PublishedPriceStatus.Held);
    }

    [Fact]
    public async Task Quedas_fatiadas_somam_nas_24_h_e_a_aprovacao_zera_a_memoria()
    {
        var product = await ProductAsync();
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 100m });
        var (account, script) = await _h.AccountAsync(A, list, dropLimit: 20);
        var (listing, link, external) = await _h.LinkAsync(A, account, script, product, channelPrice: 100m);
        await _h.SweepAsync(A, account);

        await PriceEventAsync(list, product, 85m);
        await _h.Stock.RunAsync(A, account);
        await ChannelShowsAsync(listing, 85m);
        _h.Stock.Clock.Advance(TimeSpan.FromHours(2));

        await PriceEventAsync(list, product, 72m);
        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (external, 85m) }, "de 85 para 72 é só −15%, mas contra os 100 publicados há 2 h é −28%");
        var held = (await _h.Stock.StateAsync(A, link))!;
        (held.PriceStatus, held.PriceHeldKind).Should().Be((PublishedPriceStatus.Held, PriceHeldKinds.Drop));
        var page = await StockSendHarness.JsonAsync(await (await _h.Stock.OwnerAsync(A)).GetAsync($"/api/v1/marketplaces/price-held?accountId={account}"));
        var row = page.GetProperty("items")[0];
        row.GetProperty("peakPublished").GetDecimal().Should().Be(100m);
        row.GetProperty("changePercent").GetDecimal().Should().Be(-28m, "a tela mostra a queda somada, a mesma que o disjuntor mediu");

        var owner = await _h.Stock.OwnerAsync(A);
        (await owner.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/price-held/approve", await _h.Stock.PriceHeldAsync(A, link))).StatusCode
            .Should().Be(HttpStatusCode.OK);
        await _h.Stock.RunAsync(A, account);
        await ChannelShowsAsync(listing, 72m);
        _h.Stock.Clock.Advance(TimeSpan.FromHours(1));

        await PriceEventAsync(list, product, 61m);
        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (external, 85m), (external, 72m), (external, 61m) },
            "quem aprovou assumiu a queda até 72: a memória zerou e de 72 para 61 (−15%) passa");

        _h.Stock.Clock.Advance(TimeSpan.FromHours(1));
        await ChannelShowsAsync(listing, 61m);
        await PriceEventAsync(list, product, 52m);
        await _h.Stock.RunAsync(A, account);
        (await _h.Stock.StateAsync(A, link))!.PriceStatus.Should().Be(PublishedPriceStatus.Held, "a memória recomeçou em 72: de 72 para 52 é −28%");
    }

    [Fact]
    public async Task Quedas_avisadas_produto_a_produto_acima_do_lote_ficam_retidas_por_lote()
    {
        var products = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            products.Add(await ProductAsync());
        }

        var list = await _h.PriceListAsync(A, products.ToDictionary(p => p, _ => 100m));
        var (account, script) = await _h.AccountAsync(A, list, batchLimit: 2);
        var links = new List<Guid>();
        foreach (var product in products)
        {
            links.Add((await _h.LinkAsync(A, account, script, product, channelPrice: 100m)).Link);
        }

        await _h.SweepAsync(A, account);
        foreach (var product in products)
        {
            await PriceEventAsync(list, product, 95m);
        }

        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().HaveCount(2, "o lote da conta é 2: as quedas de −5% avisadas uma a uma não passam dele na janela");
        var states = await _h.Stock.WithDbAsync(A, db => db.PublishedStates.AsNoTracking().Where(s => links.Contains(s.LinkId)).ToListAsync());
        states.Count(s => s.PriceStatus == PublishedPriceStatus.Held && s.PriceHeldKind == PriceHeldKinds.Batch).Should().Be(2);

        var sent = products[links.FindIndex(l => states.Single(s => s.LinkId == l).PriceStatus == PublishedPriceStatus.InSync)];
        await PriceEventAsync(list, sent, 120m);
        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().HaveCount(3, "alta nunca conta para o lote nem é retida");
    }
}
