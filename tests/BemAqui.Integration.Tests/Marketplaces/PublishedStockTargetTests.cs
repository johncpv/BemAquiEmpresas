using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.PublishedStockHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00g1, cálculo do estoque publicado com PostgreSQL real: a fórmula com o saldo do Estoque lido na hora (físico − reservado), a reserva de segurança só em
/// unidades com a exceção por produto, a quantidade por unidade vendida, o kit pelo menor componente, o mesmo disponível para duas contas do mesmo local, os motivos de
/// "não entra", o produto desativado, a leitura do canal malformada e o IDOR. Nenhuma chamada ao canal.
/// </summary>
public class PublishedStockTargetTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly PublishedStockHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Account(Guid id) => $"/api/v1/marketplaces/accounts/{id}";

    // ---- CA 2, 3 e 20: a conta feita com o saldo lido na hora
    [Fact]
    public async Task Alvo_e_o_disponivel_do_local_menos_a_reserva_e_o_bloco_mostra_a_conta()
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("PE"));
        await _h.ReceiveAsync(A, product, location, 14m);
        await _h.ReserveAsync(A, product, location, 4m);
        var account = await _h.AccountAsync(A, location, safety: 2m);
        var listing = await _h.ListingAsync(A, account, 5m);
        await _h.LinkAsync(A, account, listing.Id, product);

        var line = await ListingStockAsync(owner, account, listing.Id);
        (line.GetProperty("onHand").GetDecimal(), line.GetProperty("reserved").GetDecimal(), line.GetProperty("available").GetDecimal()).Should().Be((14m, 4m, 10m));
        line.GetProperty("safety").GetDecimal().Should().Be(2m);
        line.GetProperty("target").GetDecimal().Should().Be(8m, "Físico 14 − reservado 4 = disponível 10 · − reserva de segurança 2 = 8 no canal");
        line.GetProperty("state").GetString().Should().Be("WouldPublish", "com a chave desligada, \"Seria publicado\"");

        // O disponível é lido na hora: uma entrada nova muda o alvo sem gravar nada.
        await _h.ReceiveAsync(A, product, location, 3m);
        (await ListingStockAsync(owner, account, listing.Id)).GetProperty("target").GetDecimal().Should().Be(11m);

        // A lista de anúncios traz a mesma coluna.
        var page = await JsonAsync(await owner.GetAsync(Account(account) + "/listings"));
        page.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == listing.Id).GetProperty("stock").GetProperty("target").GetDecimal().Should().Be(11m);
        (await _h.StatesAsync(A, account)).Should().BeEmpty("ler não grava alvo");
        await _h.NoChannelCallAsync(A, account);
    }

    // ---- CA 2, 3 e 4: a tabela de casos da fórmula, com a exceção por produto vencendo a da conta
    [Theory]
    [InlineData(10, 2, 1, 8)]
    [InlineData(1, 2, 1, 0)]
    [InlineData(20, 0, 6, 3)]
    [InlineData(23, 2, 6, 3)]
    [InlineData(0, 0, 1, 0)]
    public async Task Formula_por_caso(int available, int safety, int units, int expected)
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("PF"));
        if (available > 0)
        {
            await _h.ReceiveAsync(A, product, location, available);
        }

        var account = await _h.AccountAsync(A, location, safety: 100m);
        var listing = await _h.ListingAsync(A, account, 1m);
        await _h.LinkAsync(A, account, listing.Id, product, units);
        await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/safety-stock-overrides/{product}", new { units = (decimal)safety, previewId = (string?)null }));

        (await ListingStockAsync(owner, account, listing.Id)).GetProperty("target").GetDecimal().Should().Be(expected, "a exceção do produto vence a reserva 100 da conta");
    }

    // ---- CA 3: só unidades; a API recusa fracionário, negativo e o campo de tipo
    [Fact]
    public async Task Reserva_so_em_unidades_a_api_recusa_fracionario_negativo_e_o_campo_de_tipo()
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var account = await _h.AccountAsync(A, location);
        var version = await VersionAsync(owner, account);
        foreach (var bad in new[] { 2.5m, -1m })
        {
            var refused = await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/stock-parameters",
                new { stockLocationId = location, safetyStockUnits = bad, previewId = (string?)null, version }), HttpStatusCode.UnprocessableEntity);
            refused.GetProperty("errors").TryGetProperty("safetyStockUnits", out _).Should().BeTrue();
        }

        (await owner.PutAsJsonAsync($"{Account(account)}/stock-parameters",
            new { stockLocationId = location, safetyStockUnits = 2m, safetyStockKind = "Percent", previewId = (string?)null, version })).StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "não existe reserva em percentual (U-12)");
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("PR"));
        (await owner.PutAsJsonAsync($"{Account(account)}/safety-stock-overrides/{product}", new { units = 1.5m, previewId = (string?)null })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);

        var saved = await JsonAsync(await owner.PutAsJsonAsync($"{Account(account)}/stock-parameters",
            new { stockLocationId = location, safetyStockUnits = 2m, previewId = (string?)null, version }));
        saved.GetProperty("safetyStockUnits").GetDecimal().Should().Be(2m);
        var audit = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().Where(e => e.Entity == "ChannelAccount" && e.EntityId == account.ToString()).ToListAsync());
        audit.Should().Contain(e => e.Changes.Contains("safetyStockUnits"), "a mudança da reserva é auditada com antes e depois");
    }

    // ---- CA 5: kit pelo menor componente, reserva sobre os kits e o componente que limita
    [Fact]
    public async Task Kit_usa_os_kits_inteiros_pelo_menor_componente_e_mostra_quem_limita()
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var motorCode = ListingLinkHarness.Code("MOT");
        var parafusoCode = ListingLinkHarness.Code("PAR");
        var motor = await ListingLinkHarness.ProductAsync(owner, motorCode);
        var parafuso = await ListingLinkHarness.ProductAsync(owner, parafusoCode);
        var kit = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("KIT"));
        var kitVersion = (await JsonAsync(await owner.GetAsync($"/api/v1/catalog/products/{kit}/kit"))).GetProperty("version").GetUInt32();
        await JsonAsync(await owner.PutAsJsonAsync($"/api/v1/catalog/products/{kit}/kit", new
        {
            isKit = true,
            components = new[] { new { itemId = await _h.ItemOfAsync(A, motor), quantity = 1m }, new { itemId = await _h.ItemOfAsync(A, parafuso), quantity = 2m } },
            version = kitVersion,
        }));
        await _h.ReceiveAsync(A, motor, location, 5m);
        await _h.ReceiveAsync(A, parafuso, location, 7m);
        var account = await _h.AccountAsync(A, location, safety: 1m);
        var listing = await _h.ListingAsync(A, account, 3m);
        await _h.LinkAsync(A, account, listing.Id, kit);

        var line = await ListingStockAsync(owner, account, listing.Id);
        line.GetProperty("isKit").GetBoolean().Should().BeTrue();
        line.GetProperty("available").GetDecimal().Should().Be(3m, "7 parafusos ÷ 2 por kit = 3 kits inteiros (5 motores dariam 5)");
        line.GetProperty("target").GetDecimal().Should().Be(2m, "a reserva de segurança 1 é aplicada sobre os kits");
        line.GetProperty("limitingCode").GetString().Should().Be(parafusoCode);
        line.GetProperty("limitingAvailable").GetDecimal().Should().Be(7m);
    }

    // ---- CA 6: duas contas no mesmo local partem do mesmo disponível
    [Fact]
    public async Task Duas_contas_no_mesmo_local_partem_do_mesmo_disponivel()
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("PD"));
        await _h.ReceiveAsync(A, product, location, 10m);
        var first = await _h.AccountAsync(A, location, safety: 2m);
        var second = await _h.AccountAsync(A, location, safety: 0m);
        var l1 = await _h.ListingAsync(A, first, 1m);
        var l2 = await _h.ListingAsync(A, first, 1m);
        var l3 = await _h.ListingAsync(A, second, 1m);
        await _h.LinkAsync(A, first, l1.Id, product, 1);
        await _h.LinkAsync(A, first, l2.Id, product, 2);
        await _h.LinkAsync(A, second, l3.Id, product, 1);

        (await ListingStockAsync(owner, first, l1.Id)).GetProperty("target").GetDecimal().Should().Be(8m);
        (await ListingStockAsync(owner, first, l2.Id)).GetProperty("target").GetDecimal().Should().Be(4m);
        (await ListingStockAsync(owner, second, l3.Id)).GetProperty("target").GetDecimal().Should().Be(10m, "não há quota por canal");
    }

    // ---- CA 7: os motivos de "não entra" e o produto desativado
    [Fact]
    public async Task Sem_vinculo_envio_desligado_e_centro_do_canal_ficam_fora_com_o_motivo()
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("PM"));
        await _h.ReceiveAsync(A, product, location, 10m);
        var account = await _h.AccountAsync(A, location);
        var unlinked = await _h.ListingAsync(A, account, 2m);
        var disabled = await _h.ListingAsync(A, account, 2m);
        var full = await _h.ListingAsync(A, account, 2m, ListingFulfillment.Channel);
        var normal = await _h.ListingAsync(A, account, 2m);
        var disabledLink = await _h.LinkAsync(A, account, disabled.Id, product, publishStock: false);
        var fullLink = await _h.LinkAsync(A, account, full.Id, product);
        await _h.LinkAsync(A, account, normal.Id, product);

        (await ListingStockAsync(owner, account, unlinked.Id)).GetProperty("state").GetString().Should().Be("Unlinked");
        (await ListingStockAsync(owner, account, disabled.Id)).GetProperty("state").GetString().Should().Be("Off");
        var fullLine = await ListingStockAsync(owner, account, full.Id);
        (fullLine.GetProperty("state").GetString(), fullLine.GetProperty("reason").GetString()).Should().Be(("Off", "Enviado pelo canal (Full)"));

        var preview = await PreviewAsync(owner, account, "?group=Excluded");
        Count(preview, "Excluded").Should().Be(3);
        preview.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("excludedReason").GetString())
            .Should().BeEquivalentTo(["Sem vínculo", "Fora do envio de estoque", "Enviado pelo canal (Full)"]);

        await JsonAsync(await TurnOnAsync(owner, account));
        var states = (await _h.StatesAsync(A, account)).ToDictionary(s => s.LinkId);
        (states[disabledLink].StockStatus, states[disabledLink].StockSkipReason, states[disabledLink].StockTarget).Should().Be((PublishedStockStatus.Skipped, PublishedStockSkipReason.Disabled, (decimal?)null));
        (states[fullLink].StockStatus, states[fullLink].StockSkipReason).Should().Be((PublishedStockStatus.Skipped, PublishedStockSkipReason.ChannelFulfillment));
        states.Values.Should().ContainSingle(s => s.StockStatus == PublishedStockStatus.Pending && s.StockTarget == 10m);
        await _h.NoChannelCallAsync(A, account);
    }

    [Fact]
    public async Task Produto_desativado_leva_o_alvo_a_zero_e_abre_a_pendencia()
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("PX"));
        await _h.ReceiveAsync(A, product, location, 10m);
        var account = await _h.AccountAsync(A, location);
        var listing = await _h.ListingAsync(A, account, 6m);
        var link = await _h.LinkAsync(A, account, listing.Id, product);
        await JsonAsync(await TurnOnAsync(owner, account));
        (await _h.StatesAsync(A, account)).Single().StockTarget.Should().Be(10m);

        (await owner.PostAsync($"/api/v1/catalog/products/{product}/inactivate", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<ProductLinkConsumer>(scope.ServiceProvider).HandleAsync(new BemAqui.Catalog.Contracts.ProductChanged(product), CancellationToken.None);
        }

        var state = (await _h.StatesAsync(A, account)).Single();
        (state.StockTarget, state.StockStatus).Should().Be((0m, PublishedStockStatus.Pending));
        (await _h.WithDbAsync(A, db => db.ListingLinkIssues.AsNoTracking().AnyAsync(i => i.LinkId == link && i.Kind == ListingLinkIssueKinds.ProductInactive && i.ResolvedAt == null)))
            .Should().BeTrue();
        (await ListingStockAsync(owner, account, listing.Id)).GetProperty("target").GetDecimal().Should().Be(0m);
        await _h.NoChannelCallAsync(A, account);
    }

    // ---- CA 19: a leitura do canal não é confiável
    [Fact]
    public async Task Leitura_do_canal_malformada_vira_nao_lido_e_nunca_fica_igual()
    {
        var owner = await _h.OwnerAsync(A);
        var location = await _h.LocationAsync(A);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("PL"));
        await _h.ReceiveAsync(A, product, location, 4m);
        var account = await _h.AccountAsync(A, location);
        var ids = new List<Guid>();
        foreach (var raw in new decimal?[] { -4m, 4.5m, 5_000_000m, null })
        {
            var listing = await _h.ListingAsync(A, account, 4m);
            await _h.LinkAsync(A, account, listing.Id, product);
            await _h.WithDbAsync(A, db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE marketplaces.listings SET channel_quantity = {raw} WHERE id = {listing.Id}"));
            ids.Add(listing.Id);
        }

        var preview = await PreviewAsync(owner, account, "?group=Unread");
        Count(preview, "Unread").Should().Be(4);
        Count(preview, "Same").Should().Be(0, "o alvo é 4, mas nenhuma leitura malformada entra em \"ficam iguais\"");
        preview.GetProperty("items").EnumerateArray().Should().OnlyContain(i => !i.GetProperty("channelQuantityRead").GetBoolean());
        var fields = preview.GetProperty("items").EnumerateArray().First().EnumerateObject().Select(p => p.Name).ToList();
        fields.Should().NotContain(f => f.Contains("buyer", StringComparison.OrdinalIgnoreCase) || f.Contains("nickname", StringComparison.OrdinalIgnoreCase)
            || f.Contains("document", StringComparison.OrdinalIgnoreCase), "a prévia leva só ids, textos do anúncio e números");
    }

    // ---- CA 18: IDOR entre contas e entre empresas
    [Fact]
    public async Task Ids_de_outra_conta_ou_outra_empresa_respondem_404_e_local_de_fora_422()
    {
        var owner = await _h.OwnerAsync(A);
        var ownerB = await _h.OwnerAsync(B);
        var location = await _h.LocationAsync(A);
        var locationB = await _h.LocationAsync(B);
        var inactive = await _h.LocationAsync(A, active: false);
        var product = await ListingLinkHarness.ProductAsync(owner, ListingLinkHarness.Code("PI"));
        var productB = await ListingLinkHarness.ProductAsync(ownerB, ListingLinkHarness.Code("PB"));
        var account = await _h.AccountAsync(A, location);
        var other = await _h.AccountAsync(A, location);
        var accountB = await _h.AccountAsync(B, locationB);
        var listing = await _h.ListingAsync(A, account, 1m);
        var link = await _h.LinkAsync(A, account, listing.Id, product);

        (await owner.GetAsync($"{Account(other)}/listings/{listing.Id}/published-stock")).StatusCode.Should().Be(HttpStatusCode.NotFound, "anúncio de outra conta");
        (await owner.GetAsync($"{Account(accountB)}/stock-preview")).StatusCode.Should().Be(HttpStatusCode.NotFound, "conta de outra empresa");
        (await owner.GetAsync($"{Account(accountB)}/safety-stock-overrides")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PutAsJsonAsync($"{Account(other)}/links/{link}/publish-stock", new { enabled = false, version = 0u })).StatusCode.Should().Be(HttpStatusCode.NotFound,
            "vínculo de outra conta");
        (await owner.PutAsJsonAsync($"{Account(account)}/safety-stock-overrides/{productB}", new { units = 1m, previewId = (string?)null })).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "produto de outra empresa é igual ao inexistente");
        (await owner.PutAsJsonAsync($"{Account(accountB)}/publish-stock", new { enabled = true, previewId = "x", zeroDecision = "Zero", otherSystem = "No", understood = false, version = 0u }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var version = await VersionAsync(owner, account);
        foreach (var bad in new[] { locationB, inactive, Guid.NewGuid() })
        {
            (await owner.PutAsJsonAsync($"{Account(account)}/stock-parameters", new { stockLocationId = bad, safetyStockUnits = 0m, previewId = (string?)null, version }))
                .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "o local precisa existir e estar ativo na empresa");
        }

        // A prévia de uma conta nunca confirma a chave de outra.
        var otherListing = await _h.ListingAsync(A, other, 1m);
        await _h.LinkAsync(A, other, otherListing.Id, product);
        var previewOfAccount = (await PreviewAsync(owner, account)).GetProperty("previewId").GetString();
        (await JsonAsync(await TurnOnAsync(owner, other, previewId: previewOfAccount), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("preview_stale");
        (await _h.AccountRowAsync(A, other)).PublishStockEnabled.Should().BeFalse();
    }
}
