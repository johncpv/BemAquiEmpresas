using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Engineering.Domain;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Platform.Application.Modules;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Production;

/// <summary>
/// CFG-04a: a BOM da OS pelo memorial de cálculo validado do item do projeto ("Criar pelo memorial" e "Copiar do memorial"), com o rastro, as recusas (IDOR
/// entre projetos, revisão que não é a vigente, teto de 200, sem <c>configurator.view</c>), a concorrência e a regressão com o módulo desligado e sem memorial.
/// O memorial entra direto no banco (o cálculo tem os próprios testes); o fluxo completo pela aprovação está em <c>ConfigurationTests.Bom</c>. Classe própria:
/// liga e desliga o módulo <c>configurator</c> do tenant, o que não pode vazar para as outras classes da Fábrica.
/// </summary>
public sealed class FabricationConfigurationBomTests(TenancyFixture tenancy) : FabricationTestBase(tenancy), IClassFixture<TenancyFixture>
{
    private async Task SetConfiguratorAsync(bool released)
    {
        await using (var scope = Tenancy.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(Tenancy.TenantA.Id, [new ModuleReleaseChange("configurator", released)], null, null))
                .IsSuccess.Should().BeTrue();
        }

        Tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    /// <summary>A OS (id, projeto e item do projeto) de uma obra aprovada, com o produto e a quantidade dados.</summary>
    private async Task<(Guid Order, Guid Project, Guid ProjectItem, Guid Product)> OrderAsync(decimal quantity = 3m)
    {
        var (_, order, product, _) = await BomOrderAsync(quantity);
        var os = await WithDbAsync(db => db.ProductionOrders.AsNoTracking().SingleAsync(o => o.Id == order));
        return (order, os.ProjectId, os.ProjectItemId!.Value, product!.Value);
    }

    private sealed record MemorialLine(Guid Item, decimal Quantity, decimal Scrap = 0m, string? Adjust = null);

    /// <summary>
    /// Memorial validado (revisão 0) ligado ao item do projeto, gravado direto no banco como a aprovação deixaria (origem orçamento, projeto e item do projeto).
    /// Sem <paramref name="validate"/>, grava em sugestão; com <paramref name="reviseOf"/>, é a revisão seguinte (e, validada, a anterior vira substituída).
    /// </summary>
    private async Task<Configuration> MemorialAsync(Guid project, Guid projectItem, Guid? product, Guid validatedBy, MemorialLine[] lines, bool validate = true,
        Configuration? reviseOf = null)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
        var ids = lines.Select(l => l.Item).Distinct().ToList();
        var units = await db.Items.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.UnitId);
        var now = DateTimeOffset.UtcNow;
        Configuration memorial;
        if (reviseOf is null)
        {
            memorial = new Configuration
            {
                RootId = Guid.CreateVersion7(), Number = "CFG-2026-" + Random.Shared.Next(100000, 999999), Revision = 0, ConfiguratorId = Guid.NewGuid(), Origin = ConfigurationOrigin.Quote,
                QuoteItemId = Guid.NewGuid(), ProjectId = project, ProjectItemId = projectItem, CreatedAt = now,
            };
        }
        else
        {
            var source = await db.Configurations.SingleAsync(c => c.Id == reviseOf.Id);
            var next = await db.Configurations.Where(c => c.RootId == source.RootId).MaxAsync(c => c.Revision) + 1;
            memorial = source.Revise(next, now, validatedBy);
        }

        memorial.ApplyCalculation(new MemorialCalculation(Guid.NewGuid(), 1, "def", 1, [], [], "[]", "[]", "{}", "[]", 0, product, PendingKind.None, null, [], false, "result"), now, null);
        var rows = lines.Select((l, i) =>
        {
            var line = ConfigurationLine.FromRule(memorial.Id, new BemAqui.Configurator.Domain.Engine.MaterialLine(i + 1, null, l.Item, null, l.Quantity, units[l.Item], l.Scrap,
                PendingKind.None, null, null, []), null);
            if (l.Adjust is { } reason)
            {
                line.Adjust(l.Item, l.Quantity, units[l.Item], reason);
            }

            return line;
        }).ToList();
        memorial.Recount(rows);
        db.Configurations.Add(memorial);
        db.ConfigurationLines.AddRange(rows);
        await db.SaveChangesAsync();
        if (validate)
        {
            if (reviseOf is not null)
            {
                var previous = await db.Configurations.SingleAsync(c => c.Id == reviseOf.Id);
                previous.Supersede(now, validatedBy);
                await db.SaveChangesAsync();
            }

            memorial.Validate("hash-" + memorial.Id.ToString("N")[..8], null, null, now, validatedBy);
            await db.SaveChangesAsync();
        }

        return memorial;
    }

    private static async Task<HttpResponseMessage> CreateFromMemorialAsync(HttpClient client, Guid order, Guid configuration) =>
        await client.SendAsync(Post(Boms, new { productionOrderId = order, copyFromBomId = (Guid?)null, copyFromConfigurationId = configuration }));

    [Fact]
    public async Task Regressao_modulo_desligado_ou_item_sem_memorial_a_aba_e_o_corpo_sao_os_de_antes()
    {
        await SetConfiguratorAsync(false);
        var (order, project, projectItem, _) = await OrderAsync();
        var (engineerId, engineer) = await ActorAsync(Group.OwnerSeedKey);
        var steel = await MaterialAsync("Chapa regressão memorial");
        var memorial = await MemorialAsync(project, projectItem, null, engineerId, [new MemorialLine(steel, 1m)]);

        // CA 1: módulo desligado: sem a chave preenchida, e o corpo novo não passa (a ação não existe).
        var view = await OkAsync(await engineer.GetAsync($"{Boms}/orders/{order}"));
        view.GetProperty("configuration").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("draft").ValueKind.Should().Be(JsonValueKind.Null);
        (await CreateFromMemorialAsync(engineer, order, memorial.Id)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var bom = await CreatedBomAsync(engineer, order);
        bom.GetProperty("lines").GetArrayLength().Should().Be(0);
        bom.GetProperty("copiedFromConfigurationId").ValueKind.Should().Be(JsonValueKind.Null);
        bom.GetProperty("configuration").ValueKind.Should().Be(JsonValueKind.Null);

        // CA 2: módulo liberado e item sem memorial: a aba é a de antes.
        await SetConfiguratorAsync(true);
        var (loose, _, _, _) = await OrderAsync();
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        (await OkAsync(await owner.GetAsync($"{Boms}/orders/{loose}"))).GetProperty("configuration").ValueKind.Should().Be(JsonValueKind.Null);

        // CA 4 (consumidor): a mensagem antiga, sem a raiz, continua lida; a nova traz a raiz.
        JsonSerializer.Deserialize<ProjectItemCreated>(Payload(project, projectItem, null, 1m, "\"Kind\":\"Equipment\""))!.ConfigurationRootId.Should().BeNull();
        JsonSerializer.Deserialize<ProjectItemCreated>(Payload(project, projectItem, null, 1m, $"\"Kind\":\"Equipment\",\"ConfigurationRootId\":\"{memorial.RootId}\""))!
            .ConfigurationRootId.Should().Be(memorial.RootId);
    }

    [Fact]
    public async Task Criar_pelo_memorial_com_ajuste_manual_linhas_fora_a_necessidade_da_OS_o_rastro_e_a_liberacao_de_sempre()
    {
        await SetConfiguratorAsync(true);
        var (order, project, projectItem, product) = await OrderAsync(quantity: 3m);
        var (engineerId, engineer) = await ActorAsync(Group.OwnerSeedKey);
        var steel = await MaterialAsync("Chapa memorial");
        var bolt = await MaterialAsync("Parafuso memorial", ItemType.Component, "UN");
        var inactive = await MaterialAsync("Peça fora de linha memorial", active: false);
        var service = await MaterialAsync("Montagem memorial", ItemType.Service, "UN");
        var memorial = await MemorialAsync(project, projectItem, product, engineerId,
        [
            new MemorialLine(steel, 2.5m, 5m), new MemorialLine(bolt, 10m, Adjust: "Trocado pelo inox na visita"), new MemorialLine(inactive, 1m), new MemorialLine(service, 1m),
            new MemorialLine(product, 1m),
        ]);

        // CA 5, 15 e 16: a aba oferece o memorial, com as linhas que ficariam de fora e o produto igual ao da OS.
        var view = await OkAsync(await engineer.GetAsync($"{Boms}/orders/{order}"));
        var offer = view.GetProperty("configuration");
        offer.GetProperty("configurationId").GetGuid().Should().Be(memorial.Id);
        offer.GetProperty("rootId").GetGuid().Should().Be(memorial.RootId);
        offer.GetProperty("number").GetString().Should().Be(memorial.Number);
        offer.GetProperty("revision").GetInt32().Should().Be(0);
        offer.GetProperty("validatedHash").GetString().Should().Be(memorial.ValidatedHash);
        offer.GetProperty("lineCount").GetInt32().Should().Be(2);
        offer.GetProperty("productMismatch").GetBoolean().Should().BeFalse();
        offer.GetProperty("overLimit").GetBoolean().Should().BeFalse();
        offer.GetProperty("commercialChanged").GetBoolean().Should().BeFalse();
        offer.GetProperty("excluded").EnumerateArray().Select(e => e.GetProperty("reason").GetString())
            .Should().BeEquivalentTo("Item inativo no estoque.", "Serviço não entra na BOM.", "É o produto desta OS.");

        // CA 6, 7 e 8: nasce em rascunho, uma linha por item, a necessidade desta OS e a marca de ajuste manual com o motivo.
        var created = await CreateFromMemorialAsync(engineer, order, memorial.Id);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var bom = await JsonAsync(created);
        bom.GetProperty("status").GetString().Should().Be("Draft");
        bom.GetProperty("copiedFromConfigurationId").GetGuid().Should().Be(memorial.Id);
        bom.GetProperty("configuration").GetProperty("number").GetString().Should().Be(memorial.Number);
        bom.GetProperty("configurationExcluded").GetArrayLength().Should().Be(3);
        var lines = bom.GetProperty("lines").EnumerateArray().ToList();
        lines.Select(l => l.GetProperty("itemId").GetGuid()).Should().Equal(steel, bolt);
        lines[0].GetProperty("quantity").GetDecimal().Should().Be(2.5m);
        lines[0].GetProperty("scrapPct").GetDecimal().Should().Be(5m);
        lines[0].GetProperty("requiredQuantity").GetDecimal().Should().Be(7.875m, "2,5 × 3 unidades da OS × (1 + 5%)");
        lines[0].GetProperty("fromConfigurationOverride").GetBoolean().Should().BeFalse();
        lines[1].GetProperty("fromConfigurationOverride").GetBoolean().Should().BeTrue();
        lines[1].GetProperty("notes").GetString().Should().Be("Trocado pelo inox na visita");
        lines[1].GetProperty("requiredQuantity").GetDecimal().Should().Be(30m);
        (await BomsOfAsync(order)).Single().CopiedFromConfigurationId.Should().Be(memorial.Id);

        // CA 20: a tela do memorial acha a BOM criada dele pela leitura da Engenharia.
        var links = await OkAsync(await engineer.GetAsync($"{Boms}/memorial-links?projectId={project}&projectItemId={projectItem}"));
        links.EnumerateArray().Should().ContainSingle().Which.GetProperty("copiedFromConfigurationId").GetGuid().Should().Be(memorial.Id);
        (await OkAsync(await engineer.GetAsync($"{Boms}/memorial-links?projectId={Guid.NewGuid()}&projectItemId={projectItem}"))).GetArrayLength().Should().Be(0);

        // CA 10: o rascunho se edita como qualquer outro (a marca fica na linha que continua) e nada é liberado ou reservado só por criar.
        (await WithDbAsync(db => db.Boms.CountAsync(b => b.ProductionOrderId == order && b.Status == BomStatus.Released))).Should().Be(0);
        var edited = await OkAsync(await SaveBomAsync(engineer, bom, BomLine(steel, 3m, 5m, id: lines[0].GetProperty("id").GetGuid()),
            BomLine(bolt, 10m, id: lines[1].GetProperty("id").GetGuid(), notes: "Trocado pelo inox na visita")));
        edited.GetProperty("lines")[1].GetProperty("fromConfigurationOverride").GetBoolean().Should().BeTrue();
        var released = await ReleaseAsync(engineer, edited);
        released.GetProperty("status").GetString().Should().Be("Released");

        // CA 19: detalhe e PDF com a origem e quem validou; CA 21: a criação está na auditoria da BOM.
        var detail = await OkAsync(await engineer.GetAsync($"{Boms}/{released.GetProperty("id").GetGuid()}"));
        detail.GetProperty("configuration").GetProperty("revision").GetInt32().Should().Be(0);
        detail.GetProperty("configuration").GetProperty("validatedByName").GetString().Should().NotBeNullOrEmpty();
        var pdf = await engineer.GetAsync($"{Boms}/{released.GetProperty("id").GetGuid()}/pdf");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var document = PdfDocument.Open(await pdf.Content.ReadAsByteArrayAsync()))
        {
            var text = string.Concat(document.GetPages().Select(p => p.Text)).Replace(" ", string.Empty, StringComparison.Ordinal);
            text.Should().Contain("Domemorial").And.Contain(memorial.Number).And.Contain("Ajustemanual");
        }

        var history = await engineer.GetAsync($"{Boms}/orders/{order}/history");
        (await history.Content.ReadAsStringAsync()).Should().Contain(memorial.Id.ToString());
    }

    [Fact]
    public async Task Copiar_do_memorial_substitui_as_linhas_do_rascunho()
    {
        await SetConfiguratorAsync(true);
        var (order, project, projectItem, product) = await OrderAsync(quantity: 2m);
        var (engineerId, engineer) = await ActorAsync(Group.OwnerSeedKey);
        var old = await MaterialAsync("Chapa antiga");
        var steel = await MaterialAsync("Chapa do memorial copiar");
        var memorial = await MemorialAsync(project, projectItem, product, engineerId, [new MemorialLine(steel, 4m)]);

        var bom = await OkAsync(await SaveBomAsync(engineer, await CreatedBomAsync(engineer, order), BomLine(old, 1m)));
        var copied = await engineer.PostAsJsonAsync($"{Boms}/{bom.GetProperty("id").GetGuid()}/copy-configuration", new { configurationId = memorial.Id, version = Version(bom) });
        copied.StatusCode.Should().Be(HttpStatusCode.OK, await copied.Content.ReadAsStringAsync());
        var after = await JsonAsync(copied);
        after.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("itemId").GetGuid()).Should().Equal(steel);
        after.GetProperty("lines")[0].GetProperty("requiredQuantity").GetDecimal().Should().Be(8m);
        after.GetProperty("copiedFromConfigurationId").GetGuid().Should().Be(memorial.Id);

        // Versão antiga: 409 (a tela já trocou as linhas).
        (await engineer.PostAsJsonAsync($"{Boms}/{bom.GetProperty("id").GetGuid()}/copy-configuration", new { configurationId = memorial.Id, version = Version(bom) }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Recusa_memorial_de_outro_projeto_revisao_que_nao_e_a_vigente_e_quem_nao_ve_memorial()
    {
        await SetConfiguratorAsync(true);
        var (order, project, projectItem, product) = await OrderAsync();
        var (otherOrder, otherProject, otherItem, _) = await OrderAsync();
        var (engineerId, owner) = await ActorAsync(Group.OwnerSeedKey);
        var steel = await MaterialAsync("Chapa IDOR");
        var mine = await MemorialAsync(project, projectItem, product, engineerId, [new MemorialLine(steel, 1m)]);
        var foreign = await MemorialAsync(otherProject, otherItem, null, engineerId, [new MemorialLine(steel, 9m)]);

        // CA 14: memorial de outro projeto (IDOR): 422 no campo, conferido pelo item do projeto da OS.
        var idor = await CreateFromMemorialAsync(owner, order, foreign.Id);
        idor.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await idor.Content.ReadAsStringAsync()).Should().Contain("copyFromConfigurationId");
        (await CreateFromMemorialAsync(owner, otherOrder, mine.Id)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await CreateFromMemorialAsync(owner, order, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Revisão em sugestão (a vigente continua a validada) e, depois de validada a nova, a substituída: 422.
        var suggested = await MemorialAsync(project, projectItem, product, engineerId, [new MemorialLine(steel, 2m)], validate: false, reviseOf: mine);
        (await CreateFromMemorialAsync(owner, order, suggested.Id)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        await WithDbAsync(db => db.Configurations.Where(c => c.Id == suggested.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.Status, ConfigurationStatus.Cancelled)
            .SetProperty(x => x.CancelledAt, DateTimeOffset.UtcNow).SetProperty(x => x.CancelReason, "teste")));
        (await CreateFromMemorialAsync(owner, order, suggested.Id)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "cancelado");
        var second = await MemorialAsync(project, projectItem, product, engineerId, [new MemorialLine(steel, 3m)], reviseOf: mine);
        (await CreateFromMemorialAsync(owner, order, mine.Id)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "substituído");
        (await OkAsync(await owner.GetAsync($"{Boms}/orders/{order}"))).GetProperty("configuration").GetProperty("revision").GetInt32().Should().Be(second.Revision);

        // CA 17: com engineering.create e sem configurator.view, a ação não aparece e a rota responde 403 forbidden.
        var (_, engineerOnly) = await ActorAsync("engineering:view,create,edit");
        (await OkAsync(await engineerOnly.GetAsync($"{Boms}/orders/{order}"))).GetProperty("configuration").ValueKind.Should().Be(JsonValueKind.Null);
        var refused = await CreateFromMemorialAsync(engineerOnly, order, second.Id);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(refused)).Should().Be("forbidden");
        (await BomsOfAsync(order)).Should().BeEmpty();

        // Com a Engenharia e configurator.view, cria.
        var (_, reader) = await ActorAsync("engineering:view,create;configurator:view");
        (await CreateFromMemorialAsync(reader, order, second.Id)).StatusCode.Should().Be(HttpStatusCode.Created);
        var draft = (await BomsOfAsync(order)).Single();
        var (_, editorOnly) = await ActorAsync("engineering:view,edit");
        (await editorOnly.PostAsJsonAsync($"{Boms}/{draft.Id}/copy-configuration", new { configurationId = second.Id, version = draft.Version }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "copiar do memorial também pede configurator.view");
    }

    [Fact]
    public async Task Teto_de_200_linhas_produto_diferente_e_duas_criacoes_juntas()
    {
        await SetConfiguratorAsync(true);
        var (order, project, projectItem, _) = await OrderAsync();
        var (engineerId, owner) = await ActorAsync(Group.OwnerSeedKey);
        var other = await ProductAsync("Produto recomendado diferente");
        var many = new List<MemorialLine>();
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Inventory.Application.IInventoryDb>();
            var unit = await db.Units.Where(u => u.Code == "KG").Select(u => u.Id).SingleAsync();
            for (var i = 0; i < 201; i++)
            {
                var item = new BemAqui.Inventory.Domain.Item { Type = ItemType.RawMaterial, Code = "TETO-" + Guid.NewGuid().ToString("N")[..10], Name = "Teto " + i, UnitId = unit, Ncm = "72085100", IsActive = true, CreatedAt = DateTimeOffset.UtcNow };
                db.Items.Add(item);
                many.Add(new MemorialLine(item.Id, 1m));
            }

            await db.SaveChangesAsync();
        }

        // CA 11: acima do teto, 422 com a mensagem; a aba já avisa.
        var big = await MemorialAsync(project, projectItem, other, engineerId, [.. many]);
        var offer = (await OkAsync(await owner.GetAsync($"{Boms}/orders/{order}"))).GetProperty("configuration");
        offer.GetProperty("overLimit").GetBoolean().Should().BeTrue();
        // CA 16: o produto do memorial é outro: a aba avisa (a criação segue com a confirmação da tela).
        offer.GetProperty("productMismatch").GetBoolean().Should().BeTrue();
        offer.GetProperty("productName").GetString().Should().Be("Produto recomendado diferente");
        var refused = await CreateFromMemorialAsync(owner, order, big.Id);
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("no máximo 200 linhas");

        // M-1: o teto conta as linhas que a BOM teria, não os itens do memorial: com um dos 201 itens inativo (fica de fora), são 200 e a aba não avisa.
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Inventory.Application.IInventoryDb>();
            var first = many[0].Item;
            (await db.Items.SingleAsync(i => i.Id == first)).IsActive = false;
            await db.SaveChangesAsync();
        }

        var offerAfter = (await OkAsync(await owner.GetAsync($"{Boms}/orders/{order}"))).GetProperty("configuration");
        offerAfter.GetProperty("overLimit").GetBoolean().Should().BeFalse();
        offerAfter.GetProperty("lineCount").GetInt32().Should().Be(200);
        offerAfter.GetProperty("excluded").GetArrayLength().Should().Be(1);

        // CA 18: duas criações juntas para a mesma OS: uma grava e a outra recebe 409.
        var small = await MemorialAsync(project, projectItem, other, engineerId, [.. many.Take(3)], reviseOf: big);
        var results = await Task.WhenAll(CreateFromMemorialAsync(owner, order, small.Id), CreateFromMemorialAsync(owner, order, small.Id));
        results.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.Created, HttpStatusCode.Conflict]);
        (await BomsOfAsync(order)).Should().ContainSingle().Which.CopiedFromConfigurationId.Should().Be(small.Id);
    }
}
