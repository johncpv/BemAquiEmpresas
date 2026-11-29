using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Engineering.Contracts;
using BemAqui.Engineering.Domain;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Production;

/// <summary>
/// ENG-03: estrutura padrão do produto acabado (Engenharia), ponto de partida da BOM da OS (ENG-02) e material da ficha de custo (PRC-02) pelo
/// <see cref="IStandardBoms"/>; com a regressão do perfil <c>factory</c> (sem estrutura, a BOM da OS segue como antes). Classe própria: a política
/// de preço é uma por tenant e não pode vazar para as outras classes da Fábrica.
/// </summary>
public sealed class FabricationStandardBomTests(TenancyFixture tenancy) : FabricationTestBase(tenancy), IClassFixture<TenancyFixture>
{
    private const string Standard = "/api/v1/engineering/standard-boms";

    private static async Task<JsonElement> CreatedStandardAsync(HttpClient client, Guid item, Guid? copyFromBomId = null)
    {
        var created = await client.SendAsync(Post(Standard, new { itemId = item, copyFromBomId }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return await JsonAsync(created);
    }

    private static async Task<HttpResponseMessage> SaveStandardAsync(HttpClient client, JsonElement bom, params object[] lines) =>
        await client.PutAsJsonAsync($"{Standard}/{bom.GetProperty("id").GetGuid()}", new { lines, version = Version(bom) });

    private static async Task<HttpResponseMessage> ReleaseStandardAsync(HttpClient client, JsonElement bom) =>
        await client.PostAsJsonAsync($"{Standard}/{bom.GetProperty("id").GetGuid()}/release", new { version = Version(bom) });

    /// <summary>Estrutura liberada com as linhas dadas (cria, salva e libera).</summary>
    private static async Task<JsonElement> ReleasedStandardAsync(HttpClient client, Guid item, params object[] lines)
    {
        var bom = await OkAsync(await SaveStandardAsync(client, await CreatedStandardAsync(client, item), lines));
        return await OkAsync(await ReleaseStandardAsync(client, bom));
    }

    [Fact]
    public async Task Criar_salvar_liberar_revisar_e_descartar_com_a_quantidade_por_unidade_na_unidade_de_estoque()
    {
        var (engineerId, engineer) = await ActorAsync("engineering");
        var product = await ProductAsync("Elevador padrão");
        var steel = await MaterialAsync("Chapa estrutura");
        var bolt = await MaterialAsync("Parafuso estrutura");
        await ConversionAsync(bolt, "PC", "KG", 0.025m);
        var pc = await UnitIdAsync("PC");

        var bom = await CreatedStandardAsync(engineer, product);
        bom.GetProperty("revision").GetInt32().Should().Be(0);
        bom.GetProperty("status").GetString().Should().Be("Draft");

        bom = await OkAsync(await SaveStandardAsync(engineer, bom, BomLine(steel, 2m, 5m), BomLine(bolt, 10m, unit: pc)));
        var lines = bom.GetProperty("lines").EnumerateArray().ToList();
        lines[0].GetProperty("quantityPerUnit").GetDecimal().Should().Be(2.1m, "2 × (1 + 5%) na unidade de estoque (CA 3)");
        lines[1].GetProperty("quantityPerUnit").GetDecimal().Should().Be(0.25m, "10 PC × 0,025 KG");

        // Versão antiga: 409; a liberada não muda (CA 3 e 4).
        (await engineer.PutAsJsonAsync($"{Standard}/{bom.GetProperty("id").GetGuid()}", new { lines = Array.Empty<object>(), version = Version(bom) + 1 })).StatusCode
            .Should().Be(HttpStatusCode.Conflict);
        var released = await OkAsync(await ReleaseStandardAsync(engineer, bom));
        released.GetProperty("status").GetString().Should().Be("Released");
        (await SaveStandardAsync(engineer, released, BomLine(steel, 1m))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var events = (await WithDbAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.Type == typeof(StandardBomReleased).FullName).ToListAsync()))
            .Select(m => JsonSerializer.Deserialize<StandardBomReleased>(m.Payload)!).Where(e => e.ItemId == product).ToList();
        events.Should().ContainSingle().Which.Should().Match<StandardBomReleased>(e => e.Revision == 0 && e.PreviousStandardBomId == null);

        // Revisar: rev. 1 em rascunho com as linhas; a rev. 0 continua valendo até a nova ser liberada.
        var revision = await engineer.SendAsync(Post($"{Standard}/{released.GetProperty("id").GetGuid()}/revise", new { version = Version(released) }));
        revision.StatusCode.Should().Be(HttpStatusCode.Created);
        var draft = await JsonAsync(revision);
        draft.GetProperty("revision").GetInt32().Should().Be(1);
        draft.GetProperty("lines").GetArrayLength().Should().Be(2);
        var contract = await ContractAsync(product);
        contract.Revision.Should().Be(0);
        contract.Components.Select(c => (c.ItemId, c.QuantityPerUnit)).Should().Equal((steel, 2.1m), (bolt, 0.25m));

        draft = await OkAsync(await SaveStandardAsync(engineer, draft, BomLine(steel, 3m)));
        var second = await OkAsync(await ReleaseStandardAsync(engineer, draft));
        second.GetProperty("releasedByName").ValueKind.Should().NotBe(JsonValueKind.Undefined);
        (await ContractAsync(product)).Should().Match<ReleasedStandardBom>(s => s.Revision == 1 && s.Components.Count == 1 && s.Components[0].QuantityPerUnit == 3m);
        var stored = await WithDbAsync(db => db.StandardBoms.AsNoTracking().Where(b => b.ItemId == product).OrderBy(b => b.Revision).ToListAsync());
        stored.Select(b => b.Status).Should().Equal(BomStatus.Superseded, BomStatus.Released);
        stored[1].ReleasedBy.Should().Be(engineerId);

        // Descartar só o rascunho; a liberada continua.
        var third = await JsonAsync(await engineer.SendAsync(Post($"{Standard}/{second.GetProperty("id").GetGuid()}/revise", new { version = Version(second) })));
        (await engineer.PostAsJsonAsync($"{Standard}/{third.GetProperty("id").GetGuid()}/discard", new { version = Version(third) })).IsSuccessStatusCode.Should().BeTrue();
        var view = await OkAsync(await engineer.GetAsync($"{Standard}/items/{product}"));
        view.GetProperty("draft").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("released").GetProperty("revision").GetInt32().Should().Be(1);
        view.GetProperty("revisions").GetArrayLength().Should().Be(2);

        // Lista (CA 1) e auditoria (CA 10).
        var list = await OkAsync(await engineer.GetAsync($"{Standard}?q=Elevador padr"));
        list.GetProperty("items").EnumerateArray().Should().Contain(r => r.GetProperty("itemId").GetGuid() == product && r.GetProperty("releasedRevision").GetInt32() == 1);
        var history = await OkAsync(await engineer.GetAsync($"{Standard}/items/{product}/history"));
        history.GetProperty("total").GetInt32().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Regras_404_409_e_422_da_estrutura()
    {
        var (_, engineer) = await ActorAsync("engineering");
        var product = await ProductAsync("Elevador regras");
        var steel = await MaterialAsync("Chapa regras");
        var service = await MaterialAsync("Serviço regras", ItemType.Service, "UN");

        (await engineer.SendAsync(Post(Standard, new { itemId = steel, copyFromBomId = (Guid?)null }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "só produto acabado");
        (await engineer.SendAsync(Post(Standard, new { itemId = Guid.NewGuid(), copyFromBomId = (Guid?)null }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await engineer.GetAsync($"{Standard}/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var bom = await CreatedStandardAsync(engineer, product);
        var again = await engineer.SendAsync(Post(Standard, new { itemId = product, copyFromBomId = (Guid?)null }));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(again)).Should().Be("standard_bom_exists");

        var self = await SaveStandardAsync(engineer, bom, BomLine(product, 1m));
        self.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await self.Content.ReadAsStringAsync()).Should().Contain("própria estrutura");
        (await SaveStandardAsync(engineer, bom, BomLine(service, 1m))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ReleaseStandardAsync(engineer, bom)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "estrutura sem componente não é liberada");

        // Sem engineering.approve, não libera (só view e edit).
        bom = await OkAsync(await SaveStandardAsync(engineer, bom, BomLine(steel, 1m)));
        var (_, editor) = await ActorAsync("engineering:view,edit");
        (await ReleaseStandardAsync(editor, bom)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task BOM_da_OS_nasce_da_estrutura_liberada_com_a_necessidade_da_OS()
    {
        var (_, order, product, _) = await BomOrderAsync(quantity: 3m);
        var (_, engineer) = await ActorAsync("engineering");
        var steel = await MaterialAsync("Chapa OS estrutura");
        var standard = await ReleasedStandardAsync(engineer, product!.Value, BomLine(steel, 2m, 5m, notes: "corte a laser"));
        var standardId = standard.GetProperty("id").GetGuid();

        var view = await OkAsync(await engineer.GetAsync($"{Boms}/orders/{order}"));
        view.GetProperty("standardBom").GetProperty("revision").GetInt32().Should().Be(0);
        view.GetProperty("standardBom").GetProperty("lineCount").GetInt32().Should().Be(1);

        var created = await engineer.SendAsync(Post(Boms, new { productionOrderId = order, copyFromBomId = (Guid?)null, copyFromStandardBomId = standardId }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var bom = await JsonAsync(created);
        bom.GetProperty("copiedFromStandardRevision").GetInt32().Should().Be(0);
        var line = bom.GetProperty("lines")[0];
        line.GetProperty("itemId").GetGuid().Should().Be(steel);
        line.GetProperty("requiredQuantity").GetDecimal().Should().Be(6.3m, "2 × 3 unidades da OS × (1 + 5%)");
        line.GetProperty("notes").GetString().Should().Be("corte a laser");

        // Copiar da estrutura para dentro do rascunho: só a liberada vigente do produto da OS (CA 5).
        bom = await OkAsync(await SaveBomAsync(engineer, bom));
        bom.GetProperty("lines").GetArrayLength().Should().Be(0);
        var copied = await OkAsync(await engineer.PostAsJsonAsync($"{Boms}/{bom.GetProperty("id").GetGuid()}/copy-standard", new { standardBomId = standardId, version = Version(bom) }));
        copied.GetProperty("lines").GetArrayLength().Should().Be(1);

        var other = await ReleasedStandardAsync(engineer, await ProductAsync("Outro produto"), BomLine(steel, 1m));
        (await engineer.PostAsJsonAsync($"{Boms}/{copied.GetProperty("id").GetGuid()}/copy-standard", new { standardBomId = other.GetProperty("id").GetGuid(), version = Version(copied) }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "estrutura de outro produto");
    }

    [Fact]
    public async Task Regressao_factory_sem_estrutura_liberada_a_BOM_da_OS_segue_como_antes()
    {
        var (_, order, product, _) = await BomOrderAsync();
        var (_, engineer) = await ActorAsync("engineering");
        var steel = await MaterialAsync("Chapa regressão");

        // Só rascunho de estrutura: nunca oferecido nem copiado (CA 6).
        var draft = await OkAsync(await SaveStandardAsync(engineer, await CreatedStandardAsync(engineer, product!.Value), BomLine(steel, 1m)));
        var view = await OkAsync(await engineer.GetAsync($"{Boms}/orders/{order}"));
        view.GetProperty("standardBom").ValueKind.Should().Be(JsonValueKind.Null);
        (await engineer.SendAsync(Post(Boms, new { productionOrderId = order, copyFromBomId = (Guid?)null, copyFromStandardBomId = draft.GetProperty("id").GetGuid() })))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // O corpo de antes (sem o campo novo) cria a BOM vazia, sem origem.
        var bom = await CreatedBomAsync(engineer, order);
        bom.GetProperty("lines").GetArrayLength().Should().Be(0);
        bom.GetProperty("copiedFromStandardBomId").ValueKind.Should().Be(JsonValueKind.Null);
        (await BomsOfAsync(order)).Should().ContainSingle().Which.CopiedFromStandardBomId.Should().BeNull();

        // OS sem item de estoque: sem estrutura a oferecer.
        var (_, loose, _, _) = await BomOrderAsync(withProduct: false);
        (await OkAsync(await engineer.GetAsync($"{Boms}/orders/{loose}"))).GetProperty("standardBom").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Ficha_de_custo_le_o_material_da_estrutura_sem_copiar_e_o_orcamento_leva_junto()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, engineer) = await ActorAsync("engineering");
        var product = await ProductAsync("Elevador ficha");
        var steel = await MaterialAsync("Chapa ficha");
        await ReceiveStockAsync(steel, 10m, 50m);
        var policy = await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
        {
            costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 0m, commissionPct = 0m, expensesPct = 0m, rounding = "Cent", minMarginPct = 15m,
            costAlertPct = 5m, version = (uint?)null,
        });
        policy.StatusCode.Should().Be(HttpStatusCode.OK, await policy.Content.ReadAsStringAsync());
        var sheetUrl = $"/api/v1/pricing/items/{product}/cost-sheet";

        // Sem estrutura liberada: a ficha do acabado é a de antes, e ligar a estrutura dá 422.
        var before = await OkAsync(await owner.GetAsync(sheetUrl));
        before.GetProperty("useStandardBom").GetBoolean().Should().BeFalse();
        before.GetProperty("standardBom").ValueKind.Should().Be(JsonValueKind.Null);
        (await owner.PutAsJsonAsync(sheetUrl, new { lines = Array.Empty<object>(), useStandardBom = true })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        await ReleasedStandardAsync(engineer, product, BomLine(steel, 2m, 5m));
        var proposal = await OkAsync(await owner.GetAsync(sheetUrl));
        proposal.GetProperty("saved").GetBoolean().Should().BeFalse();
        proposal.GetProperty("useStandardBom").GetBoolean().Should().BeTrue("o acabado com estrutura liberada nasce usando a estrutura (propositivo)");
        proposal.GetProperty("standardBom").GetProperty("revision").GetInt32().Should().Be(0);

        var manualLine = new { costType = "Freight", description = "Frete", itemId = (Guid?)null, workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity = 1m, unitCost = 10m };
        var saved = await OkAsync(await owner.PutAsJsonAsync(sheetUrl, new { lines = new[] { manualLine }, useStandardBom = true }));
        var standardLine = saved.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("standardBomRevision").ValueKind == JsonValueKind.Number);
        standardLine.GetProperty("itemId").GetGuid().Should().Be(steel);
        standardLine.GetProperty("quantity").GetDecimal().Should().Be(2.1m);
        standardLine.GetProperty("unitCost").GetDecimal().Should().Be(50m);
        saved.GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(115m, "2,1 × 50 + frete 10");
        var sheetId = saved.GetProperty("id").GetGuid();
        (await WithDbAsync(db => db.CostSheetLines.CountAsync(l => l.CostSheetId == sheetId))).Should().Be(1, "o material da estrutura não é copiado (CA 7)");

        // O orçamento (IItemPricing) leva o material da estrutura com o custo de agora (CA 8).
        await using (var scope = await ScopeAsync())
        {
            var snapshot = await scope.ServiceProvider.GetRequiredService<IItemPricing>().ForItemAsync(product);
            snapshot!.Lines.Should().Contain(l => l.ItemId == steel && l.Quantity == 2.1m && l.UnitCost == 50m);
            snapshot.ReferenceCost.Should().Be(115m);
        }

        // Nova revisão liberada vale na ficha na hora (sem regravar).
        var (_, engineer2) = await ActorAsync("engineering");
        var current = await OkAsync(await engineer2.GetAsync($"{Standard}/items/{product}"));
        var released = current.GetProperty("released");
        var revised = await JsonAsync(await engineer2.SendAsync(Post($"{Standard}/{released.GetProperty("id").GetGuid()}/revise", new { version = Version(released) })));
        revised = await OkAsync(await SaveStandardAsync(engineer2, revised, BomLine(steel, 4m)));
        await OkAsync(await ReleaseStandardAsync(engineer2, revised));
        var live = await OkAsync(await owner.GetAsync(sheetUrl));
        live.GetProperty("result").GetProperty("referenceCost").GetDecimal().Should().Be(210m, "4 × 50 + frete 10");
    }

    private async Task<ReleasedStandardBom> ContractAsync(Guid item)
    {
        await using var scope = await ScopeAsync();
        return (await scope.ServiceProvider.GetRequiredService<IStandardBoms>().ReleasedForItemsAsync([item]))[item];
    }
}
