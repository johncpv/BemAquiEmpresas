using System.Net;
using System.Net.Http.Json;
using BemAqui.Catalog.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.StockSendHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Correções da revisão de segurança da MKT-00h: aprovar fica preso ao valor visto (A1), retido só sai por aprovação (A2), tabela fora da vigência não publica nem
/// cai na padrão (A3), troca de tabela pede a prévia e a queda sem aprovação fica retida (M1), base ilegível retém (M3), preço no canal abaixo do mínimo alerta com a
/// chave desligada (M4) e conflito do canal tenta de novo (M5).
/// </summary>
public class PublishedPriceReviewTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly PublishedPriceHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Account(Guid id) => $"/api/v1/marketplaces/accounts/{id}";

    private async Task<(Guid Product, Guid Item)> ProductAsync(decimal minimum = 10m)
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[item] = minimum;
        return (product, item);
    }

    [Fact]
    public async Task Aprovar_com_o_valor_antigo_responde_409_quando_o_alvo_mudou_depois_da_lista()
    {
        var (product, _) = await ProductAsync();
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 70m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product);
        await _h.SweepAsync(A, account);
        var owner = await _h.Stock.OwnerAsync(A);
        var seen = await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/price-held?accountId={account}"));
        var seenAt = seen.GetProperty("latestHeldAt").GetDateTimeOffset();

        _h.Stock.Clock.Advance(TimeSpan.FromMinutes(1));
        await _h.SetPriceAsync(A, list, product, 61m);
        await _h.SweepAsync(A, account);
        (await _h.Stock.StateAsync(A, link))!.PriceTarget.Should().Be(61m);

        var stale = new { items = new[] { new { linkId = link, target = (decimal?)70m } } };
        (await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/price-held/approve", stale), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be("held_changed");
        (await JsonAsync(await owner.PostAsJsonAsync($"{Account(account)}/price-held/approve", new { all = true, heldUntil = seenAt }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("held_changed", "o retido mudou de valor depois da lista: \"Aprovar todos\" também não o cobre");
        script.PriceCalls.Should().Be(0);

        (await owner.PostAsJsonAsync($"{Account(account)}/price-held/approve", await _h.Stock.PriceHeldAsync(A, link))).StatusCode.Should().Be(HttpStatusCode.OK);
        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (external, 61m) });
    }

    [Fact]
    public async Task Retido_por_lote_nao_sai_com_aviso_de_queda_pequena()
    {
        var products = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            products.Add((await ProductAsync()).Product);
        }

        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [products[0]] = 90m, [products[1]] = 90m, [products[2]] = 130m });
        var (account, script) = await _h.AccountAsync(A, list, batchLimit: 2);
        var links = new List<Guid>();
        foreach (var product in products)
        {
            links.Add((await _h.LinkAsync(A, account, script, product)).Link);
        }

        await _h.SweepAsync(A, account);
        var held = (await _h.Stock.StateAsync(A, links[0]))!;
        (held.PriceStatus, held.PriceHeldKind).Should().Be((PublishedPriceStatus.Held, PriceHeldKinds.Batch));

        await _h.SetPriceAsync(A, list, products[0], 95m);
        await using (var scope = await _h.Stock.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<PriceCatalogConsumer>(scope.ServiceProvider)
                .HandleAsync(new PriceChanged(list, products[0], 90m, 95m, 2, DateTimeOffset.UtcNow), CancellationToken.None);
        }

        await _h.Stock.RunAsync(A, account);
        script.PriceCalls.Should().Be(1, "só a alta do primeiro lote saiu; o retido por lote só sai com aprovação, mesmo com a queda agora pequena");
        (await _h.Stock.StateAsync(A, links[0]))!.PriceStatus.Should().Be(PublishedPriceStatus.Held);
    }

    [Fact]
    public async Task Tabela_fora_da_vigencia_nao_publica_desliga_a_chave_e_nao_cai_na_padrao()
    {
        var (product, _) = await ProductAsync();
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 105m });
        var expired = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 104m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, link, _) = await _h.LinkAsync(A, account, script, product);
        await _h.Stock.WithDbAsync(A, async db =>
        {
            foreach (var l in await db.PriceLists.Where(l => l.Id == list || l.Id == expired).ToListAsync())
            {
                l.ValidTo = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-3);
            }

            await db.SaveChangesAsync();
            return 0;
        });

        await _h.SweepAsync(A, account);
        script.PriceCalls.Should().Be(0, "sem a tabela da conta, nada sai; a padrão nunca entra no lugar");
        (await _h.Stock.StateAsync(A, link))!.PriceSkipReason.Should().Be(PriceSkipReasons.PriceListUnavailable);
        (await _h.Stock.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == account))).PublishPriceEnabled.Should().BeFalse();
        (await _h.Stock.HealthAsync(A, account)).Should().Contain(h => h.Kind == HealthKinds.PriceListDeactivated && h.ResolvedAt == null);

        var owner = await _h.Stock.OwnerAsync(A);
        var version = (await JsonAsync(await owner.GetAsync($"{Account(account)}/price"))).GetProperty("version").GetUInt32();
        (await owner.PutAsJsonAsync($"{Account(account)}/price-list", new { priceListId = expired, version })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Trocar_a_tabela_com_a_chave_ligada_pede_a_previa_e_sem_approve_a_queda_fica_retida()
    {
        var (product, _) = await ProductAsync();
        var first = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 100m });
        var second = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 95m });
        var (account, script) = await _h.AccountAsync(A, first);
        var (_, link, _) = await _h.LinkAsync(A, account, script, product);
        await _h.SweepAsync(A, account);
        script.PriceCalls.Should().Be(0, "o canal já mostra R$ 100,00");

        var editor = await _h.Stock.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        var version = (await JsonAsync(await editor.GetAsync($"{Account(account)}/price"))).GetProperty("version").GetUInt32();
        (await JsonAsync(await editor.PutAsJsonAsync($"{Account(account)}/price-list", new { priceListId = second, version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("preview_required");
        var preview = await JsonAsync(await editor.GetAsync($"{Account(account)}/price-preview?priceListId={second}"));
        await JsonAsync(await editor.PutAsJsonAsync($"{Account(account)}/price-list", new { priceListId = second, version, previewId = preview.GetProperty("previewId").GetString() }));
        await _h.Stock.RunAsync(A, account);

        script.PriceCalls.Should().Be(0, "queda de 5% por troca de parâmetro sem marketplaces.approve fica retida");
        (await _h.Stock.StateAsync(A, link))!.PriceStatus.Should().Be(PublishedPriceStatus.Held);
    }

    [Fact]
    public async Task Sem_base_legivel_fica_retido_e_conflito_do_canal_tenta_de_novo()
    {
        var (unread, _) = await ProductAsync();
        var (conflict, _) = await ProductAsync();
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [unread] = 50m, [conflict] = 120m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, unreadLink, _) = await _h.LinkAsync(A, account, script, unread, channelPrice: 20_000_000m);
        var (_, conflictLink, conflictExternal) = await _h.LinkAsync(A, account, script, conflict);
        script.PriceFail = id => id == conflictExternal ? ConnectorError.Conflict("version_mismatch") : null;

        await _h.SweepAsync(A, account);
        (await _h.Stock.StateAsync(A, unreadLink))!.PriceStatus.Should().Be(PublishedPriceStatus.Held, "sem publicado e com a leitura fora da forma, não há base para medir a queda");
        (await _h.Stock.StateAsync(A, conflictLink))!.PriceStatus.Should().NotBe(PublishedPriceStatus.RejectedByChannel, "conflito é passageiro");
        (await _h.Stock.RequestsAsync(A, account)).Should().Contain(r => r.Kind == PriceSyncKinds.Publish && r.Key == PriceSyncKinds.KeyOf(conflictLink)
            && r.Status != SyncRequestStatus.Done && r.Status != SyncRequestStatus.DeadLettered, "a fila tenta de novo");
    }

    [Fact]
    public async Task Preco_no_canal_abaixo_do_minimo_alerta_com_a_chave_desligada_e_descartado_nao_se_reenvia()
    {
        var (product, _) = await ProductAsync(minimum: 30m);
        var (account, script) = await _h.AccountAsync(A, null);
        await _h.LinkAsync(A, account, script, product, channelPrice: 20m);
        await _h.SweepAsync(A, account);
        (await _h.Stock.HealthAsync(A, account)).Should().Contain(h => h.Kind == HealthKinds.PricePublishedBelowMinimum && h.ResolvedAt == null);

        var (drop, _) = await ProductAsync();
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [drop] = 60m });
        var (on, onScript) = await _h.AccountAsync(A, list);
        var (_, link, _) = await _h.LinkAsync(A, on, onScript, drop);
        await _h.SweepAsync(A, on);
        var owner = await _h.Stock.OwnerAsync(A);
        (await owner.PostAsJsonAsync($"{Account(on)}/price-held/discard", await _h.Stock.PriceHeldAsync(A, link))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(await owner.PostAsync($"{Account(on)}/links/{link}/resend-price", null), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be("price_discarded");
    }
}
