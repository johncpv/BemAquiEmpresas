using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-02b: "Simular" e cenários pela API (Testcontainers). Produto fictício "Portão sob medida". Cobre: nada gravado, entradas por chave, bloqueio e alerta,
/// regra "Com erro", cenário e lista esperada guardados na definição (sem mudar o hash), comparação, liberada só leitura, "Revisar", permissões próprias,
/// IDOR, cota de taxa, semáforo e cálculo abortado.
/// </summary>
public class ConfiguratorSimulateTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "cfg-sim.localhost";
    private const string Other = "cfg-sim-b.localhost";
    private const string Api = "/api/v1/configurator/configurators";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Tenant? tenant;
    private static Tenant? otherTenant;

    private async Task<(Tenant Main, Tenant Foreign)> TenantsAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (tenant is null)
            {
                tenant = await tenancy.ProvisionAsync("cfg-sim", "Fábrica Simular Ltda", Host);
                otherTenant = await tenancy.ProvisionAsync("cfg-sim-b", "Fábrica Simular B Ltda", Other);
                foreach (var t in new[] { tenant, otherTenant })
                {
                    await using var scope = tenancy.Factory.Services.CreateAsyncScope();
                    (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(t.Id, [new ModuleReleaseChange("configurator", true)], null, null)).IsSuccess.Should().BeTrue();
                }

                tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            }

            return (tenant, otherTenant!);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<HttpClient> ActorAsync(Tenant t, string host, string seedKey = Group.OwnerSeedKey, WebApplicationFactory<Program>? factory = null, Guid? groupId = null)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(t, "s" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId ?? await db.Groups.Where(g => g.SeedKey == seedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = (factory ?? tenancy.Factory).CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(t.Id, host, userId: id, stamp: stamp, otpAt: DateTimeOffset.UtcNow));
        return client;
    }

    private async Task<Guid> GroupWithAsync(Tenant t, params string[] actions)
    {
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync((await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!);
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var group = new Group { Name = "Simular " + Guid.NewGuid().ToString("N")[..6] };
        db.Groups.Add(group);
        db.GroupModules.Add(new GroupModule { GroupId = group.Id, ModuleCode = "configurator", Enabled = true });
        foreach (var action in actions)
        {
            db.GroupPermissions.Add(new GroupGrant { GroupId = group.Id, ModuleCode = "configurator", Action = action });
        }

        await db.SaveChangesAsync();
        return group.Id;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static string RevisionUrl(Guid id, Guid revision) => $"{Api}/{id}/revisions/{revision}";

    private static uint Version(JsonElement e) => e.GetProperty("version").GetUInt32();

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private async Task<T> WithDbAsync<T>(Tenant t, Func<TenantDbContext, Task<T>> action)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private static object Part(string kind, object parameters) => new { ruleKind = kind, ruleKindVersion = 1, ruleParams = parameters };

    private static object Free(string formula) => Part("Free", new { formula });

    private static object FixedItem(Guid item) => Part("FixedItem", new { item = new { item } });

    private sealed record Item(Guid Id, string Code);

    private Task<(Item Finished, Item Component, Item Other)> SeedItemsAsync(Tenant t) => WithDbAsync(t, async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        BemAqui.Inventory.Domain.Item Make(BemAqui.Inventory.Contracts.ItemType type, string name) => new()
        {
            Type = type, Code = "SIM-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), Name = name, UnitId = unit, Ncm = "84313110", IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
        };
        var a = Make(BemAqui.Inventory.Contracts.ItemType.Finished, "Portão sob medida");
        var b = Make(BemAqui.Inventory.Contracts.ItemType.Component, "Perfil do portão");
        var c = Make(BemAqui.Inventory.Contracts.ItemType.Component, "Dobradiça do portão");
        db.Items.AddRange(a, b, c);
        await db.SaveChangesAsync();
        return (new Item(a.Id, a.Code), new Item(b.Id, b.Code), new Item(c.Id, c.Code));
    });

    private static object Question() => new
    {
        id = (Guid?)null, key = "largura_mm", label = "Largura", kind = "Decimal", unitLabel = "mm", isRequired = true, min = 500m, max = 6000m, options = (object?)null,
        defaultValue = "1000", groupName = (string?)null, answeredBy = "Sales", isCommercial = false, inSpecification = true, checkOnQuality = false, helpText = (string?)null,
    };

    private static object Save(uint version, object[] lines, object[]? checks = null, object[]? scenarios = null, object? product = null, object[]? variables = null) => new
    {
        version,
        definition = new
        {
            schemaVersion = 1,
            questions = new[] { Question() },
            constants = Array.Empty<object>(),
            variables = variables ?? [new { id = (Guid?)null, key = "area", label = "Área", ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula = "largura_mm * 2" }, inSpecification = true }],
            productRule = product,
            lines,
            checks = checks ?? [],
            scenarios = scenarios ?? [],
        },
        tables = Array.Empty<object>(),
        removedTableIds = Array.Empty<Guid>(),
    };

    private static object Line(object item, object quantity, object? when = null) => new { id = (Guid?)null, item, quantity, when };

    private static object Check(string formula, string severity, string message) => new { id = (Guid?)null, ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula }, severity, message };

    private sealed record Built(Guid Id, Guid Draft, Item Finished, Item Component, Item Other, JsonElement Saved);

    /// <summary>Configurador "Portão sob medida": produto fixo, perfil = área, dobradiça fixa de 4 e uma regra que só entra acima de 5.000 mm.</summary>
    private async Task<Built> BuildAsync(HttpClient owner, Tenant main, object[]? checks = null, object[]? scenarios = null, bool brokenRule = false)
    {
        var created = await owner.SendAsync(Post(Api, new { code = "PRT-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Portão sob medida", description = (string?)null, responsibilityNotice = (string?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = await JsonAsync(created);
        var (id, draft) = (detail.GetProperty("id").GetGuid(), detail.GetProperty("draftRevisionId").GetGuid());
        var (finished, component, other) = await SeedItemsAsync(main);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, draft)));
        var lines = new List<object>
        {
            Line(FixedItem(component.Id), Free("area")),
            Line(FixedItem(other.Id), Part("Fixed", new { quantity = 4 })),
            Line(FixedItem(other.Id), Part("Fixed", new { quantity = 1 }), Free("largura_mm > 5000")),
        };
        if (brokenRule)
        {
            lines.Add(Line(FixedItem(component.Id), Free("grandeza_que_nao_existe")));
        }

        var saved = await owner.PutAsJsonAsync(RevisionUrl(id, draft), Save(Version(view), [.. lines], checks, scenarios, FixedItem(finished.Id)));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        return new Built(id, draft, finished, component, other, await JsonAsync(saved));
    }

    private static Task<HttpResponseMessage> SimulateAsync(HttpClient client, Built b, object body, Guid? revision = null) =>
        client.PostAsJsonAsync($"{RevisionUrl(b.Id, revision ?? b.Draft)}/simulate", body);

    private static object Answers(decimal width) => new { answers = new Dictionary<string, object> { ["largura_mm"] = width } };

    [Fact]
    public async Task Simula_o_rascunho_salvo_com_o_por_que_e_nao_grava_nada()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main, [Check("largura_mm <= 4000", "Block", "A largura {largura_mm} passa de 4000.")]);

        async Task<(int Audit, int Outbox, int Sequences, uint Version, DateTimeOffset Updated)> Snapshot() => await WithDbAsync(main, async db =>
        {
            var revision = await db.ConfiguratorRevisions.AsNoTracking().SingleAsync(r => r.Id == b.Draft);
            return (await db.AuditEntries.CountAsync(), await db.OutboxMessages.CountAsync(), await db.NumberSequences.CountAsync(), revision.Version, revision.UpdatedAt);
        });

        var before = await Snapshot();
        var response = await SimulateAsync(owner, b, Answers(1000));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var raw = await response.Content.ReadAsStringAsync();
        (await Snapshot()).Should().Be(before, "simular não grava tabela, auditoria, evento nem número");

        var result = JsonDocument.Parse(raw).RootElement;
        result.GetProperty("product").GetProperty("item").GetProperty("code").GetString().Should().Be(b.Finished.Code);
        result.GetProperty("product").GetProperty("item").GetProperty("name").GetString().Should().Be("Portão sob medida");
        var lines = result.GetProperty("lines").EnumerateArray().ToList();
        lines.Should().HaveCount(2, "a regra acima de 5.000 mm não entra");
        lines.Single(l => l.GetProperty("item").GetProperty("code").GetString() == b.Component.Code).GetProperty("quantity").GetDecimal().Should().Be(2000m);
        lines.Single(l => l.GetProperty("item").GetProperty("code").GetString() == b.Other.Code).GetProperty("quantity").GetDecimal().Should().Be(4m);
        result.GetProperty("skipped").GetArrayLength().Should().Be(1);
        result.GetProperty("skipped")[0].GetProperty("reason").GetString().Should().Contain("Quando entra");
        result.GetProperty("blocked").GetBoolean().Should().BeFalse();
        result.GetProperty("specification").EnumerateArray().Select(s => s.GetProperty("key").GetString()).Should().Equal("largura_mm", "area");

        // O "Por quê?": a regra de quantidade usa o cálculo "area", que usa a largura.
        var whyId = lines.Single(l => l.GetProperty("item").GetProperty("code").GetString() == b.Component.Code).GetProperty("whyIds")[0].GetString()!;
        var why = result.GetProperty("why").GetProperty(whyId);
        var uses = why.GetProperty("parts").EnumerateArray().SelectMany(p => p.GetProperty("uses").EnumerateArray()).ToList();
        uses.Should().Contain(u => u.GetProperty("name").GetString() == "area" && u.GetProperty("whyId").GetString() == "calc:area");
        result.GetProperty("why").GetProperty("calc:area").GetProperty("parts")[0].GetProperty("uses").EnumerateArray()
            .Should().Contain(u => u.GetProperty("name").GetString() == "largura_mm" && u.GetProperty("label").GetString() == "Largura" && u.GetProperty("value").GetString() == "1000");

        // Nunca custo, preço ou saldo (CA 28).
        foreach (var forbidden in new[] { "cost", "price", "balance", "custo", "preco", "saldo" })
        {
            raw.Should().NotContainEquivalentOf("\"" + forbidden, "a resposta da simulação não leva custo, preço nem saldo");
        }
    }

    [Fact]
    public async Task Recusa_entrada_invalida_por_chave_e_corpo_com_campo_desconhecido()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);

        async Task<JsonElement> Refused(object body)
        {
            var r = await SimulateAsync(owner, b, body);
            r.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await r.Content.ReadAsStringAsync());
            return await JsonAsync(r);
        }

        (await Refused(new { answers = new Dictionary<string, object> { ["nao_existe"] = 1 } })).GetProperty("errors").GetProperty("inputs.nao_existe").GetArrayLength().Should().Be(1);
        (await Refused(new { answers = new Dictionary<string, object> { ["largura_mm"] = "mil" } })).GetProperty("errors").GetProperty("inputs.largura_mm").GetArrayLength().Should().Be(1);
        (await Refused(Answers(100))).GetProperty("errors").GetProperty("inputs.largura_mm")[0].GetString().Should().Contain("mínimo");
        (await Refused(Answers(9000))).GetProperty("errors").GetProperty("inputs.largura_mm")[0].GetString().Should().Contain("máximo");
        (await Refused(new { answers = new Dictionary<string, object>() })).GetProperty("errors").GetProperty("inputs.largura_mm")[0].GetString().Should().Contain("obrigatória");
        (await Refused(new { answers = new Dictionary<string, object> { ["largura_mm"] = 1000 }, definition = new { schemaVersion = 1 } })).GetProperty("errors").ToString().Should().Contain("definition");
        (await SimulateAsync(owner, b, new { scenarioId = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Corpo grande demais (16 KB): 413.
        var big = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/simulate", new { answers = new Dictionary<string, object> { ["largura_mm"] = new string('9', 20_000) } });
        big.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Bloqueio_e_alerta_vem_com_a_mensagem_montada_e_a_lista_continua()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main,
        [
            Check("largura_mm <= 4000", "Block", "A largura {largura_mm} passa de 4000."),
            Check("largura_mm <= 3000", "Warn", "Acima de 3000 pede reforço."),
        ]);

        var result = await JsonAsync(await SimulateAsync(owner, b, Answers(5500)));
        result.GetProperty("blocked").GetBoolean().Should().BeTrue();
        var checks = result.GetProperty("checks").EnumerateArray().ToList();
        checks.Single(c => c.GetProperty("severity").GetString() == "Block").GetProperty("message").GetString().Should().Be("A largura 5500 passa de 4000.");
        checks.Single(c => c.GetProperty("severity").GetString() == "Warn").GetProperty("state").GetString().Should().Be("Failed");
        result.GetProperty("lines").GetArrayLength().Should().Be(2, "a lista continua visível para conferência (as duas regras do mesmo item somam numa linha)");
        result.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("item").GetProperty("code").GetString() == b.Other.Code).GetProperty("quantity").GetDecimal().Should().Be(5m);

        var ok = await JsonAsync(await SimulateAsync(owner, b, Answers(2000)));
        ok.GetProperty("blocked").GetBoolean().Should().BeFalse();
        ok.GetProperty("checks").EnumerateArray().Should().OnlyContain(c => c.GetProperty("state").GetString() == "Passed");
    }

    [Fact]
    public async Task Rascunho_simulado_duas_vezes_compila_uma_vez_e_depois_de_salvar_compila_de_novo()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);
        var cache = tenancy.Factory.Services.GetRequiredService<BemAqui.Configurator.Application.ConfiguratorDefinitionCache>();
        var version = Version(b.Saved);
        var key = BemAqui.Configurator.Application.ConfiguratorDefinitionCache.KeyOfRevision(main.Id, b.Draft, version);
        cache.Find(key).Should().BeNull("antes da primeira simulação nada foi montado");

        (await SimulateAsync(owner, b, Answers(1000))).StatusCode.Should().Be(HttpStatusCode.OK);
        var first = cache.Find(key);
        first.Should().NotBeNull();
        (await SimulateAsync(owner, b, Answers(2000))).StatusCode.Should().Be(HttpStatusCode.OK);
        cache.Find(key).Should().BeSameAs(first, "sem gravação no meio, a segunda simulação reaproveita a definição montada");

        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(b.Id, b.Draft)));
        var saved = await owner.PutAsJsonAsync(RevisionUrl(b.Id, b.Draft), Save(Version(view), [Line(FixedItem(b.Component.Id), Part("Fixed", new { quantity = 7 }))], null, null, FixedItem(b.Finished.Id)));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var newKey = BemAqui.Configurator.Application.ConfiguratorDefinitionCache.KeyOfRevision(main.Id, b.Draft, Version(await JsonAsync(saved)));
        newKey.Should().NotBe(key, "a versão de gravação sobe a cada salvamento");
        cache.Find(newKey).Should().BeNull();
        var after = await JsonAsync(await SimulateAsync(owner, b, Answers(1000)));
        cache.Find(newKey).Should().NotBeNull().And.NotBeSameAs(first);
        after.GetProperty("lines").GetArrayLength().Should().Be(1, "o rascunho novo foi recompilado");
    }

    [Fact]
    public async Task Regra_com_erro_vira_pendencia_e_o_resto_e_calculado()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main, brokenRule: true);

        var response = await SimulateAsync(owner, b, Answers(1000));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await JsonAsync(response);
        result.GetProperty("rulesWithError").GetInt32().Should().Be(1);
        result.GetProperty("pendings").EnumerateArray().Should().Contain(p => p.GetProperty("source").GetString() == "rule_error" && p.GetProperty("ruleKind").GetString() == "line");
        result.GetProperty("lines").GetArrayLength().Should().Be(2, "o resto é calculado");
    }

    [Fact]
    public async Task Cenario_fica_na_definicao_sem_mudar_o_hash_e_a_diferenca_e_calculada()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);
        var hash = b.Saved.GetProperty("definitionHash").GetString();

        object Scenario(string name, decimal width, object[] expected, Guid? id = null) => new
        {
            id,
            name,
            notes = "Obra de teste",
            answers = new[] { new { key = "largura_mm", value = width.ToString(System.Globalization.CultureInfo.InvariantCulture) }, new { key = "pergunta_antiga", value = "1" } },
            expected,
        };

        var good = new object[] { new { itemId = b.Component.Id, quantity = 2000m }, new { itemId = b.Other.Id, quantity = 4m } };
        var scenario = Scenario("Portão de 1000", 1000, good);
        // Mantém os ids das regras e do cálculo gravados: o corpo manda a definição atual com os cenários.
        var current = b.Saved.GetProperty("definition");
        var withScenario = new
        {
            version = Version(b.Saved),
            definition = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(current.GetRawText())!.ToDictionary(p => p.Key, p => p.Key == "scenarios" ? JsonSerializer.SerializeToElement(new[] { scenario }) : p.Value),
            tables = Array.Empty<object>(),
            removedTableIds = Array.Empty<Guid>(),
        };
        var saved = await owner.PutAsJsonAsync(RevisionUrl(b.Id, b.Draft), withScenario);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var after = await JsonAsync(saved);
        after.GetProperty("definitionHash").GetString().Should().Be(hash, "cenário não entra no definition_hash");
        var stored = after.GetProperty("definition").GetProperty("scenarios")[0];
        var scenarioId = stored.GetProperty("id").GetGuid();
        scenarioId.Should().NotBeEmpty();
        stored.GetProperty("expected").GetArrayLength().Should().Be(2);

        var summary = await WithDbAsync(main, db => db.ConfiguratorRevisions.Where(r => r.Id == b.Draft).Select(r => r.LastChangeSummary).SingleAsync());
        summary.Should().Contain("scenario").And.Contain("Portão de 1000").And.NotContain("pergunta_antiga", "a auditoria guarda só o resumo");

        // Pelo id do cenário: as respostas dele (a pergunta que não existe mais é ignorada e contada) e a lista esperada igual.
        var run = await JsonAsync(await SimulateAsync(owner, b, new { scenarioId }));
        run.GetProperty("ignoredAnswers").GetInt32().Should().Be(1);
        run.GetProperty("comparison").GetProperty("status").GetString().Should().Be("Equal");
        run.GetProperty("comparison").GetProperty("totalRows").GetInt32().Should().Be(2);

        // Mudando a resposta mas mantendo o cenário: a diferença aparece (perfil 4000 em vez de 2000).
        var different = await JsonAsync(await SimulateAsync(owner, b, new { scenarioId, answers = new Dictionary<string, object> { ["largura_mm"] = 2000 } }));
        different.GetProperty("comparison").GetProperty("status").GetString().Should().Be("Different");
        different.GetProperty("comparison").GetProperty("rows").EnumerateArray()
            .Should().Contain(r => r.GetProperty("situation").GetString() == "QuantityDifferent" && r.GetProperty("difference").GetDecimal() == 2000m);

        // Item que não existe na lista esperada: 422 no caminho certo; mais de 100 cenários também.
        var invalid = new { version = Version(after), definition = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(after.GetProperty("definition").GetRawText())!.ToDictionary(p => p.Key, p => p.Key == "scenarios" ? JsonSerializer.SerializeToElement(new[] { Scenario("Ruim", 1000, [new { itemId = Guid.NewGuid(), quantity = 1m }]) }) : p.Value), tables = Array.Empty<object>(), removedTableIds = Array.Empty<Guid>() };
        var refused = await owner.PutAsJsonAsync(RevisionUrl(b.Id, b.Draft), invalid);
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(refused)).GetProperty("errors").ToString().Should().Contain("scenarios[0].expected[0].itemId");

        var many = new { version = Version(after), definition = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(after.GetProperty("definition").GetRawText())!.ToDictionary(p => p.Key, p => p.Key == "scenarios" ? JsonSerializer.SerializeToElement(Enumerable.Range(0, 101).Select(i => Scenario("C" + i, 1000, [])).ToArray()) : p.Value), tables = Array.Empty<object>(), removedTableIds = Array.Empty<Guid>() };
        (await owner.PutAsJsonAsync(RevisionUrl(b.Id, b.Draft), many)).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Liberada_simula_com_o_mesmo_hash_mas_nao_muda_cenario_e_revisar_preserva_os_ids()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);
        var definition = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(b.Saved.GetProperty("definition").GetRawText())!;
        definition["scenarios"] = JsonSerializer.SerializeToElement(new[] { new { id = (Guid?)null, name = "Portão de 1000", notes = (string?)null, answers = new[] { new { key = "largura_mm", value = "1000" } }, expected = Array.Empty<object>() } });
        var saved = await JsonAsync(await owner.PutAsJsonAsync(RevisionUrl(b.Id, b.Draft), new { version = Version(b.Saved), definition, tables = Array.Empty<object>(), removedTableIds = Array.Empty<Guid>() }));
        var scenarioId = saved.GetProperty("definition").GetProperty("scenarios")[0].GetProperty("id").GetGuid();

        var promotedVersion = await CaseSupport.PromoteFirstAsync(owner, RevisionUrl(b.Id, b.Draft), saved);
        var released = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/release", new { version = promotedVersion });
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        var done = await JsonAsync(released);

        var first = await JsonAsync(await SimulateAsync(owner, b, Answers(1500)));
        var second = await JsonAsync(await SimulateAsync(owner, b, Answers(1500)));
        first.GetProperty("resultHash").GetString().Should().NotBeNullOrEmpty().And.Be(second.GetProperty("resultHash").GetString());
        first.GetProperty("revisionStatus").GetString().Should().Be("Released");
        (await JsonAsync(await SimulateAsync(owner, b, new { scenarioId }))).GetProperty("comparison").GetProperty("status").GetString().Should().Be("NoExpected");

        // A liberada não muda (nem cenário): 409; "Revisar" copia os cenários com os mesmos ids.
        (await owner.PutAsJsonAsync(RevisionUrl(b.Id, b.Draft), new { version = Version(done), definition, tables = Array.Empty<object>(), removedTableIds = Array.Empty<Guid>() })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var revised = await JsonAsync(await owner.SendAsync(Post($"{RevisionUrl(b.Id, b.Draft)}/revise", new { version = Version(done) })));
        revised.GetProperty("definition").GetProperty("scenarios")[0].GetProperty("id").GetGuid().Should().Be(scenarioId);
    }

    [Fact]
    public async Task So_configure_recebe_403_e_outro_tenant_ou_id_alheio_recebe_404()
    {
        var (main, foreign) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);

        var configureOnly = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "configure"));
        var denied = await SimulateAsync(configureOnly, b, Answers(1000));
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(denied)).Should().Be("forbidden");

        var viewOnly = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "view"));
        (await SimulateAsync(viewOnly, b, Answers(1000))).StatusCode.Should().Be(HttpStatusCode.OK, "ver basta para simular");

        var stranger = await ActorAsync(foreign, Other);
        (await SimulateAsync(stranger, b, Answers(1000))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SimulateAsync(owner, b, Answers(1000), revision: Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var other = await BuildAsync(owner, main);
        (await SimulateAsync(owner, b, Answers(1000), revision: other.Draft)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a revisão é de outro configurador");
    }

    [Fact]
    public async Task Cota_de_simulacoes_por_usuario_responde_429_com_Retry_After()
    {
        var (main, _) = await TenantsAsync();
        await using var limited = tenancy.Factory.WithWebHostBuilder(b => b.UseSetting("Configurator:Simulate:PermitPerMinute", "2"));
        var owner = await ActorAsync(main, Host, factory: limited);
        var b = await BuildAsync(owner, main);
        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 4; i++)
        {
            last = await SimulateAsync(owner, b, Answers(1000));
            statuses.Add(last.StatusCode);
        }

        statuses.Take(2).Should().OnlyContain(s => s == HttpStatusCode.OK);
        last!.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        last.Headers.Contains("Retry-After").Should().BeTrue();
        Code(await JsonAsync(last)).Should().Be("configurator_simulate_rate_limited");
    }

    [Fact]
    public async Task Calculo_abortado_responde_422_e_semaforo_ocupado_429_com_Retry_After()
    {
        var (main, _) = await TenantsAsync();
        await using var aborted = tenancy.Factory.WithWebHostBuilder(b => b.UseSetting("Configurator:Calculation:CalculationTimeout", "00:00:00"));
        var owner = await ActorAsync(main, Host, factory: aborted);
        var heavy = Check(string.Join("+", Enumerable.Repeat("area", 140)) + " > 0", "Warn", "m");
        var built = await BuildAsync(owner, main, [heavy, heavy, heavy, heavy, heavy, heavy]);
        var abortedResponse = await SimulateAsync(owner, built, Answers(1000));
        abortedResponse.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var problem = await JsonAsync(abortedResponse);
        Code(problem).Should().Be("calculation_limit_exceeded");
        problem.GetProperty("detail").GetString().Should().Be("O cálculo ficou grande demais. Simplifique as regras ou as tabelas.");

        await using var busy = tenancy.Factory.WithWebHostBuilder(b => b.UseSetting("Configurator:Calculation:WaitTimeout", "00:00:00.200"));
        var client = await ActorAsync(main, Host, factory: busy);
        // Segura as duas vagas do tenant: a terceira chamada espera 200 ms e recebe 429.
        var gate = busy.Services.GetRequiredService<BemAqui.Configurator.Application.ConfiguratorCalculationGate>();
        using var first = (await gate.EnterAsync(main.Id)).Value;
        using var second = (await gate.EnterAsync(main.Id)).Value;
        var busyResponse = await SimulateAsync(client, built, Answers(1000));
        busyResponse.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        Code(await JsonAsync(busyResponse)).Should().Be("calculation_busy");
        busyResponse.Headers.Contains("Retry-After").Should().BeTrue();
    }
}
