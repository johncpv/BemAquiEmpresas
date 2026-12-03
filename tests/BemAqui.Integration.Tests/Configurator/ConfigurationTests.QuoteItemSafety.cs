using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-03b, correções da revisão de segurança: o produto do item configurado só muda pelo "Configurar" (B-1), o calcular usa a perda como o aplicar (B-2),
/// a cópia não leva hash aplicado (B-3), o vendedor não lê o motivo cru do motor (I-1), desvincular pede o configurador e tira as linhas não validadas
/// (I-2) e as linhas do memorial não mudam na composição (I-3).
/// </summary>
public partial class ConfigurationTests
{
    private static async Task<int> SetDefaultPctAsync(HttpClient owner, decimal? pct)
    {
        var parameters = await JsonAsync(await owner.GetAsync("/api/v1/commercial/parameters"));
        var validity = parameters.GetProperty("validityDays").GetInt32();
        var saved = await owner.PutAsJsonAsync("/api/v1/commercial/parameters", new { defaultPct = pct, validityDays = validity });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        return validity;
    }

    /// <summary>Um orçamento com o perfil a R$ 10: vira o "último custo" do material para os orçamentos seguintes.</summary>
    private static async Task SeedLastCostAsync(HttpClient owner, Item material, decimal unitCost)
    {
        var (quote, detail) = await NewQuoteAsync(owner);
        var added = await owner.PostAsJsonAsync($"{Quotes}/{quote}/items", new { kind = "Product", itemId = (Guid?)null, description = "Base de custo", quantity = 1m, unitPrice = (decimal?)null, resetPrice = false, version = Version(detail) });
        added.StatusCode.Should().Be(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
        var withItem = await JsonAsync(added);
        var costs = await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{ItemOf(withItem).GetProperty("id").GetGuid()}/costs", new
        {
            lines = new[] { new { costType = "Material", description = (string?)null, itemId = material.Id, workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity = 1m, unitCost = unitCost } },
            pct = (decimal?)null, version = Version(withItem),
        });
        costs.StatusCode.Should().Be(HttpStatusCode.OK, await costs.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> CostLinesAsync(HttpClient owner, Guid quote, Guid itemId)
    {
        var costs = await JsonAsync(await owner.GetAsync($"{Quotes}/{quote}/costs"));
        return costs.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("itemId").GetGuid() == itemId).GetProperty("lines");
    }

    [Fact]
    public async Task Calcular_e_aplicar_dao_o_mesmo_preco_com_perda_e_o_vendedor_nao_le_o_motivo_do_motor()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main, profileScrapPct: 10m);
        await SetDefaultPctAsync(owner, 30m);
        try
        {
            await SeedLastCostAsync(owner, b.Component, 10m);
            var (quote, detail) = await NewQuoteAsync(owner);
            var calculated = await owner.PostAsJsonAsync($"{Quotes}/{quote}/configuration/calculate", new { configuratorId = b.Id, itemId = (Guid?)null, answers = new Dictionary<string, object> { ["largura_mm"] = 1000 } });
            calculated.StatusCode.Should().Be(HttpStatusCode.OK, await calculated.Content.ReadAsStringAsync());
            var result = await JsonAsync(calculated);
            // B-2: perfil = área 2000 com 10% de perda = 2200 a R$ 10 (dobradiça e montante sem custo).
            result.GetProperty("unitCost").GetDecimal().Should().Be(22000m);
            var price = result.GetProperty("suggestedUnitPrice").GetDecimal();
            price.Should().BeGreaterThan(0m);

            var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 1000));
            var item = ItemOf(applied);
            item.GetProperty("unitPrice").GetDecimal().Should().Be(price, "o preço do passo 2 é o que o aplicar grava (B-2)");
            var lines = await CostLinesAsync(owner, quote, item.GetProperty("id").GetGuid());
            lines.EnumerateArray().Single(l => l.GetProperty("itemId").GetGuid() == b.Component.Id).GetProperty("quantity").GetDecimal().Should().Be(2200m);

            // I-1: fora das regras, o vendedor lê o texto fixo, nunca o motivo do cadastro ("Largura acima de 5000", "Medir no local").
            var outside = await owner.PostAsJsonAsync($"{Quotes}/{quote}/configuration/calculate", new { configuratorId = b.Id, itemId = (Guid?)null, answers = new Dictionary<string, object> { ["largura_mm"] = 5200 } });
            outside.StatusCode.Should().Be(HttpStatusCode.OK, await outside.Content.ReadAsStringAsync());
            var text = await outside.Content.ReadAsStringAsync();
            foreach (var raw in new[] { "Largura acima de 5000", "Medir no local", "tabela", "Fora das regras", "Valor não cadastrado" })
            {
                text.Should().NotContain(raw);
            }

            var problems = (await JsonAsync(outside)).GetProperty("problems").EnumerateArray().Select(p => p.GetProperty("message").GetString()).ToList();
            problems.Should().Contain("Depende da Engenharia: produto fora do que está cadastrado para estas medidas.");
            problems.Should().Contain("Depende da Engenharia: medida fora do que está cadastrado.");
        }
        finally
        {
            await SetDefaultPctAsync(owner, null);
        }
    }

    [Fact]
    public async Task Item_configurado_nao_troca_o_produto_fora_do_configurar_e_continua_dependendo_da_engenharia()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var (quote, detail) = await NewQuoteAsync(owner);
        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 5200));
        var itemId = ItemOf(applied).GetProperty("id").GetGuid();
        ItemOf(applied).GetProperty("configuration").GetProperty("state").GetString().Should().Be("NeedsEngineering");

        // B-1: pôr um produto à mão no item que depende da Engenharia é recusado; trocar o tipo também.
        var forged = await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{itemId}", new { kind = "Equipment", itemId = b.Finished.Id, description = "Portão", quantity = 1m, unitPrice = 1000m, resetPrice = false, version = Version(applied) });
        forged.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await forged.Content.ReadAsStringAsync());
        (await forged.Content.ReadAsStringAsync()).Should().Contain("Troque o produto pelo Configurar");
        var kind = await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{itemId}", new { kind = "Product", itemId = (Guid?)null, description = "Portão", quantity = 1m, unitPrice = 1000m, resetPrice = false, version = Version(applied) });
        kind.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Descrição, quantidade e preço continuam livres; o chip segue "Depende da Engenharia".
        var priced = await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{itemId}", new { kind = "Equipment", itemId = (Guid?)null, description = "Portão especial", quantity = 2m, unitPrice = 1000m, resetPrice = false, version = Version(applied) });
        priced.StatusCode.Should().Be(HttpStatusCode.OK, await priced.Content.ReadAsStringAsync());
        ItemOf(await JsonAsync(priced)).GetProperty("configuration").GetProperty("state").GetString().Should().Be("NeedsEngineering");

        // Mesmo com o produto gravado no item por fora (dado antigo), a situação vem da fonte.
        await WithDbAsync(main, async db =>
        {
            var row = await db.QuoteItems.SingleAsync(i => i.Id == itemId);
            row.ItemId = b.Finished.Id;
            return await db.SaveChangesAsync();
        });
        var fresh = await JsonAsync(await owner.GetAsync($"{Quotes}/{quote}"));
        ItemOf(fresh).GetProperty("configuration").GetProperty("state").GetString().Should().Be("NeedsEngineering");
    }

    [Fact]
    public async Task Linhas_do_memorial_nao_mudam_na_composicao_e_desvincular_pede_o_configurador_e_tira_as_nao_validadas()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var (quote, detail) = await NewQuoteAsync(owner);
        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 1000));
        var itemId = ItemOf(applied).GetProperty("id").GetGuid();
        var lines = (await CostLinesAsync(owner, quote, itemId)).EnumerateArray().ToList();
        lines.Should().NotBeEmpty().And.OnlyContain(l => l.GetProperty("origin").GetString() == "Configuration");

        object Input(JsonElement l) => new
        {
            costType = l.GetProperty("costType").GetString(), description = l.GetProperty("description").GetString(), itemId = l.GetProperty("itemId").GetGuid(), workCenterId = (Guid?)null,
            positionId = (Guid?)null, partyId = (Guid?)null, quantity = l.GetProperty("quantity").GetDecimal(), unitCost = (decimal?)l.GetProperty("unitCost").GetDecimal(),
        };
        object Other() => new { costType = "Other", description = "Frete", itemId = (Guid?)null, workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity = 1m, unitCost = (decimal?)50m };

        // I-3: tirar uma linha do memorial é recusado.
        var removed = await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{itemId}/costs", new { lines = lines.Skip(1).Select(Input).ToArray(), pct = (decimal?)null, version = Version(applied) });
        removed.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await removed.Content.ReadAsStringAsync());
        // Mudar a quantidade também.
        var first = lines[0];
        var changedQty = new[] { (object)new { costType = "Material", description = (string?)null, itemId = first.GetProperty("itemId").GetGuid(), workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity = first.GetProperty("quantity").GetDecimal() + 1m, unitCost = (decimal?)first.GetProperty("unitCost").GetDecimal() } }
            .Concat(lines.Skip(1).Select(Input)).ToArray();
        (await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{itemId}/costs", new { lines = changedQty, pct = (decimal?)null, version = Version(applied) })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Mandar as linhas do memorial como estão e acrescentar outra natureza vale; as do memorial seguem marcadas.
        var kept = await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{itemId}/costs", new { lines = lines.Select(Input).Append(Other()).ToArray(), pct = (decimal?)30m, version = Version(applied) });
        kept.StatusCode.Should().Be(HttpStatusCode.OK, await kept.Content.ReadAsStringAsync());
        var after = (await CostLinesAsync(owner, quote, itemId)).EnumerateArray().ToList();
        after.Count(l => l.GetProperty("origin").GetString() == "Configuration").Should().Be(lines.Count);
        after.Should().ContainSingle(l => l.GetProperty("costType").GetString() == "Other");

        // I-2: desvincular sem "configurar" do configurador é recusado (com o módulo liberado).
        Guid group;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync((await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(main.Id))!))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var created = new Group { Name = "Orçamento sem configurador " + Guid.NewGuid().ToString("N")[..6] };
            db.Groups.Add(created);
            db.GroupModules.Add(new GroupModule { GroupId = created.Id, ModuleCode = "quotes", Enabled = true });
            db.GroupPermissions.Add(new GroupGrant { GroupId = created.Id, ModuleCode = "quotes", Action = "view" });
            db.GroupPermissions.Add(new GroupGrant { GroupId = created.Id, ModuleCode = "quotes", Action = "edit" });
            await db.SaveChangesAsync();
            group = created.Id;
        }

        var current = await JsonAsync(await owner.GetAsync($"{Quotes}/{quote}"));
        var seller = await ActorAsync(main, Host, groupId: group);
        var denied = await seller.SendAsync(Post($"{Quotes}/{quote}/items/{itemId}/configuration/unlink", new { version = Version(current) }));
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Memorial não validado: ao desvincular, as linhas dele saem da composição (o frete fica).
        var unlinked = await owner.SendAsync(Post($"{Quotes}/{quote}/items/{itemId}/configuration/unlink", new { version = Version(current) }));
        unlinked.StatusCode.Should().Be(HttpStatusCode.OK, await unlinked.Content.ReadAsStringAsync());
        var left = (await CostLinesAsync(owner, quote, itemId)).EnumerateArray().ToList();
        left.Should().ContainSingle().Which.GetProperty("costType").GetString().Should().Be("Other");
    }

    [Fact]
    public async Task Copia_do_orcamento_pede_atualizar_o_item_e_sem_clone_o_item_fica_para_reconfigurar()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var (quote, detail) = await NewQuoteAsync(owner);
        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 1000));
        var number = ItemOf(applied).GetProperty("configuration").GetProperty("number").GetString();

        // B-3: o memorial é clonado, mas as linhas e o preço ainda são os do original: o item copiado pede "Atualizar o item".
        var copied = await owner.SendAsync(Post($"{Quotes}/{quote}/copy", new { partyId = (Guid?)null, contactId = (Guid?)null, siteAddressId = (Guid?)null }));
        copied.StatusCode.Should().Be(HttpStatusCode.Created, await copied.Content.ReadAsStringAsync());
        var copy = ItemOf(await JsonAsync(copied));
        copy.GetProperty("configuration").GetProperty("number").GetString().Should().NotBe(number);
        copy.GetProperty("configuration").GetProperty("changed").GetBoolean().Should().BeTrue();
        var copyId = copy.GetProperty("id").GetGuid();
        (await WithDbAsync(main, db => db.QuoteItems.Where(i => i.Id == copyId).Select(i => new { i.AppliedResultHash, i.AppliedContentHash }).SingleAsync()))
            .Should().BeEquivalentTo(new { AppliedResultHash = (string?)null, AppliedContentHash = (string?)null });

        // Sem revisão liberada para clonar: o item vem sem as linhas do memorial e fica "Reconfigurar" (a trava o bloqueia).
        await WithDbAsync(main, async db =>
        {
            (await db.Configurators.SingleAsync(c => c.Id == b.Id)).IsActive = false;
            return await db.SaveChangesAsync();
        });
        var orphan = await owner.SendAsync(Post($"{Quotes}/{quote}/copy", new { partyId = (Guid?)null, contactId = (Guid?)null, siteAddressId = (Guid?)null }));
        orphan.StatusCode.Should().Be(HttpStatusCode.Created, await orphan.Content.ReadAsStringAsync());
        var orphanQuote = await JsonAsync(orphan);
        var orphanItem = ItemOf(orphanQuote);
        orphanItem.GetProperty("configuration").GetProperty("state").GetString().Should().Be("Reconfigure");
        (await WithDbAsync(main, db => db.QuoteItemCosts.CountAsync(c => c.QuoteItemId == orphanItem.GetProperty("id").GetGuid()))).Should().Be(0);
    }
}
