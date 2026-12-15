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
/// CFG-03b: "Configurar" no item do orçamento, pela API, com o mesmo configurador fictício "Portão sob medida": calcular sem gravar, aplicar, reconfigurar,
/// "Depende da Engenharia", atualizar o item, desvincular, trava de validação (enviar), permissão do configurador, módulo desligado e item de outro orçamento.
/// </summary>
public partial class ConfigurationTests
{
    private const string Quotes = "/api/v1/quotes";

    private static async Task<(Guid Id, JsonElement Detail)> NewQuoteAsync(HttpClient owner)
    {
        var party = await owner.PostAsJsonAsync("/api/v1/parties", new { kind = "PJ", document = (string?)null, legalName = "Cliente " + Guid.NewGuid().ToString("N")[..6], roles = new[] { "Customer" } });
        party.StatusCode.Should().Be(HttpStatusCode.Created, await party.Content.ReadAsStringAsync());
        var created = await owner.SendAsync(Post(Quotes, new { partyId = (await JsonAsync(party)).GetProperty("id").GetGuid(), contactId = (Guid?)null, siteAddressId = (Guid?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = await JsonAsync(created);
        return (detail.GetProperty("id").GetGuid(), detail);
    }

    private static object ApplyBody(Built b, uint version, decimal width, Guid? itemId = null, decimal? height = null, Guid? product = null, bool confirm = false, bool discard = false) => new
    {
        configuratorId = b.Id,
        itemId,
        answers = height is { } h ? new Dictionary<string, object> { ["largura_mm"] = width, ["altura_mm"] = h } : new Dictionary<string, object> { ["largura_mm"] = width },
        version,
        productItemId = product,
        confirmProductOverride = confirm,
        discardAdjustments = discard,
    };

    private static async Task<JsonElement> ApplyOkAsync(HttpClient client, Guid quote, object body)
    {
        var response = await client.SendAsync(Post($"{Quotes}/{quote}/configuration/apply", body));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    private static JsonElement ItemOf(JsonElement quote, int index = 0) => quote.GetProperty("items")[index];

    private Task<Guid> CurrentMemorialAsync(Tenant t, Guid quoteItemId) =>
        WithDbAsync(t, db => db.Configurations.Where(c => c.QuoteItemId == quoteItemId && c.IsCurrent).Select(c => c.Id).SingleAsync());

    [Fact]
    public async Task Orcamento_calcula_sem_gravar_e_aplica_ao_item_com_o_memorial()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var (quote, detail) = await NewQuoteAsync(owner);

        async Task<(int Memorials, int Audit, int Outbox, int Items)> Snapshot() => await WithDbAsync(main, async db =>
            (await db.Configurations.CountAsync(), await db.AuditEntries.CountAsync(), await db.OutboxMessages.CountAsync(), await db.QuoteItems.CountAsync(i => i.QuoteId == quote)));

        var before = await Snapshot();
        var calculated = await owner.PostAsJsonAsync($"{Quotes}/{quote}/configuration/calculate", new { configuratorId = b.Id, itemId = (Guid?)null, answers = new Dictionary<string, object> { ["largura_mm"] = 1000 } });
        calculated.StatusCode.Should().Be(HttpStatusCode.OK, await calculated.Content.ReadAsStringAsync());
        var result = await JsonAsync(calculated);
        (await Snapshot()).Should().Be(before, "calcular não grava memorial, item, evento nem auditoria (CA 5)");
        result.GetProperty("productCode").GetString().Should().Be(b.Finished.Code);
        result.GetProperty("blocked").GetBoolean().Should().BeFalse();
        result.GetProperty("estimatedCount").GetInt32().Should().Be(1);
        result.GetProperty("materials").GetArrayLength().Should().Be(3, "o dono vê a lista de materiais (S-2)");

        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 1000));
        var item = ItemOf(applied);
        item.GetProperty("itemId").GetGuid().Should().Be(b.Finished.Id);
        var configuration = item.GetProperty("configuration");
        configuration.GetProperty("state").GetString().Should().Be("Suggested");
        configuration.GetProperty("number").GetString().Should().StartWith("CFG-");
        configuration.GetProperty("changed").GetBoolean().Should().BeFalse();
        var itemId = item.GetProperty("id").GetGuid();
        var memorialId = await CurrentMemorialAsync(main, itemId);
        memorialId.Should().NotBeEmpty();

        // CA 16: reconfigurar o mesmo item cria revisão do mesmo memorial (mesmo número), não um item novo.
        var again = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(applied), 1500, itemId));
        again.GetProperty("items").GetArrayLength().Should().Be(1);
        ItemOf(again).GetProperty("configuration").GetProperty("number").GetString().Should().Be(configuration.GetProperty("number").GetString());
        (await WithDbAsync(main, db => db.Configurations.Where(c => c.QuoteItemId == itemId).Select(c => c.RootId).Distinct().CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task Fora_das_regras_vira_depende_da_engenharia_e_desvincular_mantem_o_item()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var (quote, detail) = await NewQuoteAsync(owner);

        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 5200));
        var item = ItemOf(applied);
        item.GetProperty("configuration").GetProperty("state").GetString().Should().Be("NeedsEngineering");

        var unlinked = await owner.SendAsync(Post($"{Quotes}/{quote}/items/{item.GetProperty("id").GetGuid()}/configuration/unlink", new { version = Version(applied) }));
        unlinked.StatusCode.Should().Be(HttpStatusCode.OK, await unlinked.Content.ReadAsStringAsync());
        var after = await JsonAsync(unlinked);
        after.GetProperty("items").GetArrayLength().Should().Be(1);
        var configuration = ItemOf(after).TryGetProperty("configuration", out var c) ? c : default;
        (configuration.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined).Should().BeTrue("sem vínculo, o item volta a ser comum");
    }

    [Fact]
    public async Task Mudanca_do_memorial_depois_de_aplicado_pede_atualizar_o_item()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var (quote, detail) = await NewQuoteAsync(owner);

        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 4800));
        var itemId = ItemOf(applied).GetProperty("id").GetGuid();
        var memorial = await JsonAsync(await owner.GetAsync($"{Memorials}/{await CurrentMemorialAsync(main, itemId)}"));

        // A Engenharia resolve a linha "Fora das regras" no memorial; o item do orçamento passa a mostrar "O memorial mudou".
        var post = LineOf(memorial, b.Post);
        await OkAsync(await AdjustAsync(owner, memorial, new { version = Version(memorial), kind = "Change", lineId = post.GetProperty("id").GetGuid(), itemId = b.Post.Id, quantity = 2150m, reason = "Medido no local" }));
        var fresh = await JsonAsync(await owner.GetAsync($"{Quotes}/{quote}"));
        ItemOf(fresh).GetProperty("configuration").GetProperty("changed").GetBoolean().Should().BeTrue();

        var preview = await owner.GetAsync($"{Quotes}/{quote}/items/{itemId}/configuration/update-preview");
        preview.StatusCode.Should().Be(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        (await JsonAsync(preview)).GetProperty("after").GetProperty("productName").GetString().Should().NotBeNullOrEmpty();

        var updated = await owner.SendAsync(Post($"{Quotes}/{quote}/items/{itemId}/configuration/update", new { version = Version(fresh) }));
        updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        ItemOf(await JsonAsync(updated)).GetProperty("configuration").GetProperty("changed").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Trava_antes_de_enviar_recusa_memorial_nao_validado_e_o_parametro_muda_a_regra()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        await SetGateAsync(owner, "BeforeSend");
        var (quote, detail) = await NewQuoteAsync(owner);

        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 1000));
        var itemId = ItemOf(applied).GetProperty("id").GetGuid();
        var priced = await owner.PutAsJsonAsync($"{Quotes}/{quote}/items/{itemId}", new { kind = "Equipment", itemId = b.Finished.Id, description = "Portão", quantity = 1m, unitPrice = 1000m, resetPrice = false, version = Version(applied) });
        priced.StatusCode.Should().Be(HttpStatusCode.OK, await priced.Content.ReadAsStringAsync());
        var current = await JsonAsync(priced);
        var conditions = await owner.PutAsJsonAsync($"{Quotes}/{quote}/conditions", new
        {
            milestones = new object[] { new { description = "Sinal", percent = 100m, trigger = "Event", triggerEvent = "Signature", dueDate = (string?)null, daysAfterEvent = 0 } },
            validUntil = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), version = Version(current),
        });
        conditions.StatusCode.Should().Be(HttpStatusCode.OK, await conditions.Content.ReadAsStringAsync());
        current = await JsonAsync(await owner.GetAsync($"{Quotes}/{quote}"));

        var refused = await owner.PostAsJsonAsync($"{Quotes}/{quote}/send", new { version = Version(current) });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
        Code(await JsonAsync(refused)).Should().Be("configuration_not_validated");

        // Só o parâmetro (com o módulo liberado) muda a regra: "Antes de aprovar" deixa enviar.
        var parameters = await JsonAsync(await owner.GetAsync("/api/v1/commercial/parameters"));
        parameters.GetProperty("configurationGate").GetString().Should().Be("BeforeSend");
        var validity = parameters.GetProperty("validityDays").GetInt32();
        var saved = await owner.PutAsJsonAsync("/api/v1/commercial/parameters", new { defaultPct = (decimal?)null, validityDays = validity, configurationGate = "BeforeApprove" });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await JsonAsync(saved)).GetProperty("configurationGate").GetString().Should().Be("BeforeApprove");
        var sent = await owner.PostAsJsonAsync($"{Quotes}/{quote}/send", new { version = Version(current) });
        sent.StatusCode.Should().Be(HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());

        // Enviado, o orçamento não aceita novo "Configurar" (CA 12).
        var blocked = await owner.SendAsync(Post($"{Quotes}/{quote}/configuration/apply", ApplyBody(b, Version(await JsonAsync(sent)), 1200, itemId)));
        blocked.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var invalid = await owner.PutAsJsonAsync("/api/v1/commercial/parameters", new { defaultPct = (decimal?)null, validityDays = validity, configurationGate = "Qualquer" });
        invalid.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PutAsJsonAsync("/api/v1/commercial/parameters", new { defaultPct = (decimal?)null, validityDays = validity, configurationGate = "BeforeSend" })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Sem_a_permissao_do_configurador_o_orcamento_recusa_configurar_e_o_item_de_outro_orcamento_nao_e_achado()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var (quote, detail) = await NewQuoteAsync(owner);
        var applied = await ApplyOkAsync(owner, quote, ApplyBody(b, Version(detail), 1000));
        var itemId = ItemOf(applied).GetProperty("id").GetGuid();

        // Grupo com orçamentos (ver e editar) e sem "configurar" do configurador.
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

        var seller = await ActorAsync(main, Host, groupId: group);
        var denied = await seller.SendAsync(Post($"{Quotes}/{quote}/configuration/apply", ApplyBody(b, Version(applied), 1100, itemId)));
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(denied)).Should().Be("forbidden");

        // IDOR: o item de um orçamento não é achado pelo caminho de outro.
        var (other, otherDetail) = await NewQuoteAsync(owner);
        var wrong = await owner.SendAsync(Post($"{Quotes}/{other}/configuration/apply", ApplyBody(b, Version(otherDetail), 1100, itemId)));
        wrong.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Code(await JsonAsync(wrong)).Should().Be("quote_item_not_found");
    }

    [Fact]
    public async Task Com_o_modulo_desligado_o_orcamento_recusa_com_403_e_o_parametro_nao_aparece()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var off = await tenancy.FindAsync("cfg-mem-off");
        var offOwner = await ActorAsync(off, Off);
        var (quote, detail) = await NewQuoteAsync(offOwner);

        var apply = await offOwner.SendAsync(Post($"{Quotes}/{quote}/configuration/apply", ApplyBody(b, Version(detail), 1000)));
        apply.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(apply)).Should().Be("module_not_released");

        var parameters = await JsonAsync(await offOwner.GetAsync("/api/v1/commercial/parameters"));
        (parameters.TryGetProperty("configurationGate", out var gate) ? gate.ValueKind : JsonValueKind.Null).Should().Be(JsonValueKind.Null);
        var toggled = await offOwner.PutAsJsonAsync("/api/v1/commercial/parameters", new { defaultPct = (decimal?)null, validityDays = 15, configurationGate = "BeforeSend" });
        toggled.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
