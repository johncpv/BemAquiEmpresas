using System.Net;
using System.Net.Http.Json;
using BemAqui.Catalog.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Price;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.StockSendHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Preço publicado no canal (MKT-00h), com o conector falso: o alvo vem da tabela da conta vezes as unidades por venda, nunca sai abaixo do mínimo nem sem mínimo,
/// queda grande fica retida até aprovar (alta passa), o lote acima do limite retém as quedas, a recusa do canal não se repete e não vira falha na Saúde, chave
/// desligada não envia, tabela desativada desliga a chave, e a tela pede a prévia atual antes de ligar.
/// </summary>
public class PublishedPriceTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly PublishedPriceHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private static string Account(Guid id) => $"/api/v1/marketplaces/accounts/{id}";

    [Fact]
    public async Task Alvo_e_o_preco_vezes_as_unidades_sai_uma_vez_e_o_mesmo_alvo_nao_reenvia()
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[item] = 40m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 45.5m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product, channelPrice: 100m, units: 2);

        await _h.SweepAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (external, 91.00m) }, "o kit de 2 sai por 2 × R$ 45,50");
        var state = (await _h.Stock.StateAsync(A, link))!;
        (state.PriceStatus, state.PricePublished, state.PriceTarget, state.PriceMinimum).Should().Be((PublishedPriceStatus.InSync, (decimal?)91m, (decimal?)91m, (decimal?)80m));
        var sent = (await _h.PriceLogsAsync(A, account)).Should().ContainSingle().Subject;
        (sent.Outcome, sent.FromQuantity, sent.ToQuantity).Should().Be((StockSendOutcomes.Sent, (decimal?)100m, (decimal?)91m));
        state.StockTarget.Should().BeNull("o preço não mexe no estoque publicado");

        await _h.SweepAsync(A, account);
        script.PriceCalls.Should().Be(1, "o mesmo alvo não chama o canal de novo");
        (await _h.Stock.WithDbAsync(A, db => db.StockSendLogs.AsNoTracking().CountAsync(l => l.AccountId == account && l.Kind == SendLogKinds.Stock))).Should().Be(0);
    }

    [Fact]
    public async Task Abaixo_do_minimo_nao_chama_o_canal_e_igual_ao_minimo_publica()
    {
        var (below, belowItem) = await _h.Stock.ProductAsync(A, 0m);
        var (equal, equalItem) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[belowItem] = 95m;
        TestMinimumPrices.Minimums[equalItem] = 120m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [below] = 90m, [equal] = 120m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, belowLink, belowExternal) = await _h.LinkAsync(A, account, script, below);
        var (_, equalLink, equalExternal) = await _h.LinkAsync(A, account, script, equal);

        await _h.SweepAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (equalExternal, 120m) }, "igual ao mínimo passa; abaixo, o canal não é chamado");
        script.Calls.Should().NotContain("price:" + belowExternal);
        (await _h.Stock.StateAsync(A, belowLink))!.PriceStatus.Should().Be(PublishedPriceStatus.BelowMinimum);
        (await _h.Stock.StateAsync(A, equalLink))!.PriceStatus.Should().Be(PublishedPriceStatus.InSync);
        (await _h.Stock.HealthAsync(A, account)).Should().ContainSingle(h => h.Kind == HealthKinds.PriceBelowMinimum && h.ResolvedAt == null);
    }

    [Fact]
    public async Task Sem_minimo_nao_envia_e_a_conferencia_envia_quando_o_minimo_chega()
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 110m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product);

        await _h.SweepAsync(A, account);
        script.PriceCalls.Should().Be(0, "sem mínimo, nada sai");
        var state = (await _h.Stock.StateAsync(A, link))!;
        (state.PriceStatus, state.PriceSkipReason).Should().Be((PublishedPriceStatus.Skipped, PriceSkipReasons.NoMinimumPrice));
        (await _h.Stock.HealthAsync(A, account)).Should().ContainSingle(h => h.Kind == HealthKinds.PriceWithoutMinimum && h.ResolvedAt == null);

        TestMinimumPrices.Minimums[item] = 60m;
        await _h.SweepAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (external, 110m) });
        (await _h.Stock.HealthAsync(A, account)).Where(h => h.Kind == HealthKinds.PriceWithoutMinimum).Should().OnlyContain(h => h.ResolvedAt != null);
    }

    [Fact]
    public async Task Produto_sem_preco_na_tabela_nem_na_padrao_nao_envia()
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        var (other, _) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[item] = 10m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [other] = 50m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, link, _) = await _h.LinkAsync(A, account, script, product);

        await _h.SweepAsync(A, account);
        script.PriceCalls.Should().Be(0);
        (await _h.Stock.StateAsync(A, link))!.PriceSkipReason.Should().Be(PriceSkipReasons.NoPrice);
    }

    [Fact]
    public async Task Queda_acima_do_limite_fica_retida_ate_aprovar_e_alta_passa()
    {
        var (drop, dropItem) = await _h.Stock.ProductAsync(A, 0m);
        var (rise, riseItem) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[dropItem] = 10m;
        TestMinimumPrices.Minimums[riseItem] = 10m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [drop] = 70m, [rise] = 180m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, dropLink, dropExternal) = await _h.LinkAsync(A, account, script, drop);
        var (_, riseLink, riseExternal) = await _h.LinkAsync(A, account, script, rise);

        await _h.SweepAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (riseExternal, 180m) }, "alta nunca fica retida; a queda de 30% passa do limite de 20%");
        (await _h.Stock.StateAsync(A, dropLink))!.PriceStatus.Should().Be(PublishedPriceStatus.Held);
        (await _h.Stock.StateAsync(A, riseLink))!.PriceStatus.Should().Be(PublishedPriceStatus.InSync);
        (await _h.Stock.HealthAsync(A, account)).Should().ContainSingle(h => h.Kind == HealthKinds.PricePublishHeld && h.ResolvedAt == null);

        var held = await JsonAsync(await (await _h.Stock.OwnerAsync(A)).GetAsync($"/api/v1/marketplaces/price-held?accountId={account}"));
        held.GetProperty("total").GetInt32().Should().Be(1);
        held.GetProperty("items")[0].GetProperty("target").GetDecimal().Should().Be(70m);

        var editor = await _h.Stock.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await editor.PostAsJsonAsync($"{Account(account)}/price-held/approve", await _h.Stock.PriceHeldAsync(A, dropLink))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var approver = await _h.Stock.ClientAsync(A, ["marketplaces.view", "marketplaces.approve"]);
        (await JsonAsync(await approver.PostAsJsonAsync($"{Account(account)}/price-held/approve", await _h.Stock.PriceHeldAsync(A, dropLink)))).GetProperty("count").GetInt32().Should().Be(1);
        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().Contain((dropExternal, 70m));
        (await _h.Stock.StateAsync(A, dropLink))!.PriceStatus.Should().Be(PublishedPriceStatus.InSync);
        (await _h.Stock.HealthAsync(A, account)).Where(h => h.Kind == HealthKinds.PricePublishHeld).Should().OnlyContain(h => h.ResolvedAt != null);
    }

    [Fact]
    public async Task Aprovado_que_caiu_abaixo_do_minimo_nao_sai()
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[item] = 50m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 60m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, link, _) = await _h.LinkAsync(A, account, script, product);
        await _h.SweepAsync(A, account);
        (await _h.Stock.StateAsync(A, link))!.PriceStatus.Should().Be(PublishedPriceStatus.Held);

        TestMinimumPrices.Minimums[item] = 65m;
        var owner = await _h.Stock.OwnerAsync(A);
        (await owner.PostAsJsonAsync($"{Account(account)}/price-held/approve", await _h.Stock.PriceHeldAsync(A, link))).StatusCode.Should().Be(HttpStatusCode.OK);
        await _h.Stock.RunAsync(A, account);
        script.PriceCalls.Should().Be(0, "a aprovação não passa por cima do mínimo: o executor confere de novo");
        (await _h.Stock.StateAsync(A, link))!.PriceStatus.Should().Be(PublishedPriceStatus.BelowMinimum);
    }

    [Fact]
    public async Task Lote_acima_do_limite_retem_as_quedas_e_deixa_a_alta()
    {
        var products = new List<(Guid Product, Guid Item)>();
        for (var i = 0; i < 3; i++)
        {
            products.Add(await _h.Stock.ProductAsync(A, 0m));
        }

        foreach (var (_, item) in products)
        {
            TestMinimumPrices.Minimums[item] = 10m;
        }

        // Duas quedas pequenas (10%, dentro do limite) e uma alta: três mudanças num lote de 2.
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [products[0].Product] = 90m, [products[1].Product] = 90m, [products[2].Product] = 130m });
        var (account, script) = await _h.AccountAsync(A, list, batchLimit: 2);
        var links = new List<(Guid Link, string External)>();
        foreach (var (product, _) in products)
        {
            var (_, link, external) = await _h.LinkAsync(A, account, script, product);
            links.Add((link, external));
        }

        await _h.SweepAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (links[2].External, 130m) });
        (await _h.Stock.StateAsync(A, links[0].Link))!.PriceStatus.Should().Be(PublishedPriceStatus.Held);
        (await _h.Stock.StateAsync(A, links[1].Link))!.PriceStatus.Should().Be(PublishedPriceStatus.Held);
        (await _h.PriceLogsAsync(A, account)).Count(l => l.Outcome == StockSendOutcomes.Held).Should().Be(2);
    }

    [Fact]
    public async Task Recusa_do_canal_nao_se_repete_nao_vai_para_a_saude_e_reenviar_tenta_de_novo()
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[item] = 10m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 105m });
        var (account, script) = await _h.AccountAsync(A, list);
        var (_, link, external) = await _h.LinkAsync(A, account, script, product);
        script.PriceFail = _ => ConnectorError.Rejected("price_rule", "O canal não aceita esse preço neste anúncio.");

        await _h.SweepAsync(A, account);
        await _h.SweepAsync(A, account);
        script.PriceCalls.Should().Be(1, "a recusa vale até o alvo ou o anúncio mudar");
        var state = (await _h.Stock.StateAsync(A, link))!;
        (state.PriceStatus, state.PriceRejectCode).Should().Be((PublishedPriceStatus.RejectedByChannel, "price_rule"));
        (await _h.Stock.HealthAsync(A, account)).Should().OnlyContain(h => h.Kind == HealthKinds.PriceRejected && h.Severity == HealthSeverity.Info,
            "recusa é estado do anúncio, não falha da conta: só o aviso informativo agrupado");

        script.PriceFail = null;
        (await (await _h.Stock.OwnerAsync(A)).PostAsync($"{Account(account)}/links/{link}/resend-price", null)).IsSuccessStatusCode.Should().BeTrue();
        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (external, 105m) });
    }

    [Fact]
    public async Task Chave_desligada_nao_envia_e_tabela_desativada_desliga_a_chave()
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[item] = 10m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 105m });
        var (off, offScript) = await _h.AccountAsync(A, list, publish: false);
        await _h.LinkAsync(A, off, offScript, product);
        await _h.SweepAsync(A, off);
        offScript.PriceCalls.Should().Be(0);
        (await _h.Stock.RequestsAsync(A, off)).Should().NotContain(r => r.Kind == PriceSyncKinds.Publish);

        var (on, _) = await _h.AccountAsync(A, list);
        await _h.Stock.WithDbAsync(A, async db =>
        {
            (await db.PriceLists.SingleAsync(l => l.Id == list)).IsActive = false;
            await db.SaveChangesAsync();
            return 0;
        });
        await using (var scope = await _h.Stock.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<PriceCatalogConsumer>(scope.ServiceProvider).HandleAsync(new PriceListRepriced(list, 2), CancellationToken.None);
        }

        var account = await _h.Stock.WithDbAsync(A, db => db.ChannelAccounts.AsNoTracking().SingleAsync(a => a.Id == on));
        (account.PublishPriceEnabled, account.PriceListId).Should().Be((false, (Guid?)list), "a chave desliga e a escolha fica para a pessoa trocar");
        (await _h.Stock.HealthAsync(A, on)).Should().ContainSingle(h => h.Kind == HealthKinds.PriceListDeactivated && h.Message == PriceSendSupport.DeactivatedMessage);
    }

    [Fact]
    public async Task Ligar_pede_a_previa_atual_e_a_tabela_precisa_ser_do_canal()
    {
        var (product, item) = await _h.Stock.ProductAsync(A, 0m);
        TestMinimumPrices.Minimums[item] = 10m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 112m });
        var pos = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 1m }, marketplace: false);
        var (account, script) = await _h.AccountAsync(A, null);
        var (_, _, external) = await _h.LinkAsync(A, account, script, product);
        var owner = await _h.Stock.OwnerAsync(A);

        var version = (await JsonAsync(await owner.GetAsync($"{Account(account)}/price"))).GetProperty("version").GetUInt32();
        (await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/publish-price", new { enabled = true, previewId = "x", version }), HttpStatusCode.UnprocessableEntity))
            .GetProperty("detail").GetString().Should().Be(ChannelAccount.PriceListRequiredMessage);
        (await owner.PutAsJsonAsync($"{Account(account)}/price-list", new { priceListId = pos, version })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PutAsJsonAsync($"{Account(account)}/price-list", new { priceListId = Guid.NewGuid(), version })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PutAsJsonAsync($"{Account(Guid.NewGuid())}/price-list", new { priceListId = list, version })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var viewer = await _h.Stock.ClientAsync(A, ["marketplaces.view"]);
        (await viewer.PutAsJsonAsync($"{Account(account)}/price-list", new { priceListId = list, version })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var editor = await _h.Stock.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await editor.PutAsJsonAsync($"{Account(account)}/price-breaker", new { priceDropLimitPercent = 50, version })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        version = (await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/price-list", new { priceListId = list, version }))).GetProperty("version").GetUInt32();
        var preview = await JsonAsync(await owner.GetAsync($"{Account(account)}/price-preview"));
        preview.GetProperty("changed").GetInt32().Should().Be(1);
        var line = preview.GetProperty("items")[0];
        (line.GetProperty("channelPrice").GetDecimal(), line.GetProperty("target").GetDecimal(), line.GetProperty("group").GetString()).Should().Be((100m, 112m, "Rise"));
        script.PriceCalls.Should().Be(0, "a prévia não chama o canal");

        (await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/publish-price", new { enabled = true, previewId = (string?)null, version }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be("preview_required");
        await _h.SetPriceAsync(A, list, product, 115m);
        (await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/publish-price", new { enabled = true, previewId = preview.GetProperty("previewId").GetString(), version }),
            HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("preview_stale");

        preview = await JsonAsync(await owner.GetAsync($"{Account(account)}/price-preview"));
        (await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/publish-price", new { enabled = true, previewId = preview.GetProperty("previewId").GetString(), version })))
            .GetProperty("publishPriceEnabled").GetBoolean().Should().BeTrue();
        await _h.Stock.RunAsync(A, account);
        script.PriceWrites.Should().Equal(new[] { (external, 115m) });
    }

    [Fact]
    public async Task No_marketplace_vale_a_tabela_da_conta_e_a_de_outra_conta_nao_entra()
    {
        var (product, _) = await _h.Stock.ProductAsync(A, 0m);
        var mine = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 77m });
        var other = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 55m });
        await using var scope = await _h.Stock.ScopeAsync(A);
        var defaults = scope.ServiceProvider.GetRequiredService<BemAqui.Catalog.Application.CatalogDefaults>();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        db.PriceListItems.Add(new BemAqui.Catalog.Domain.PriceListItem { PriceListId = (await defaults.DefaultPriceListAsync()).Id, ProductId = product, Price = 99m, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        var resolver = scope.ServiceProvider.GetRequiredService<IPriceResolver>();

        (await resolver.ResolveAsync([product], new PriceContext(SalesChannel.Marketplace, ChannelPriceListId: mine)))[product].Price.Should().Be(77m);
        (await resolver.ResolveAsync([product], new PriceContext(SalesChannel.Marketplace)))[product].Price.Should().Be(99m, "sem tabela da conta, nenhuma tabela de canal vale: fica a padrão");
        _ = other;
    }
}
