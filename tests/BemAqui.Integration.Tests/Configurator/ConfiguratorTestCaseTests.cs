using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure;
using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>Cliente de jobs que só anota o que foi criado (a conferência do motor é executada à mão no teste).</summary>
internal sealed class EngineJobRecorder : IBackgroundJobClient
{
    public List<(Guid TenantId, ConfiguratorEngineCheckArgs Args)> Created { get; } = [];

    public string Create(Job job, IState state)
    {
        if (job.Type == typeof(ConfiguratorEngineCheckJob) && job.Args[0] is Guid tenant && job.Args[1] is ConfiguratorEngineCheckArgs args)
        {
            Created.Add((tenant, args));
        }

        return Created.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public bool ChangeState(string jobId, IState state, string expectedState) => true;
}

/// <summary>
/// CFG-02c: caso de teste e trava na liberação pela API (Testcontainers), e a conferência por tenant na troca de versão do motor. Produto fictício
/// "Portão sob medida": produto fixo, perfil igual à área (largura x 2) e dobradiça fixa de 4.
/// </summary>
public class ConfiguratorTestCaseTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "cfg-case.localhost";
    private const string Other = "cfg-case-b.localhost";
    private const string Api = "/api/v1/configurator/configurators";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Tenant? tenant;
    private static Tenant? otherTenant;
    private static Tenant? withoutModule;

    private async Task<(Tenant Main, Tenant Foreign, Tenant NoModule)> TenantsAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (tenant is null)
            {
                tenant = await tenancy.ProvisionAsync("cfg-case", "Fábrica Casos Ltda", Host);
                otherTenant = await tenancy.ProvisionAsync("cfg-case-b", "Fábrica Casos B Ltda", Other);
                withoutModule = await tenancy.ProvisionAsync("cfg-case-c", "Fábrica Casos C Ltda", "cfg-case-c.localhost");
                foreach (var t in new[] { tenant, otherTenant })
                {
                    await using var scope = tenancy.Factory.Services.CreateAsyncScope();
                    (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(t.Id, [new ModuleReleaseChange("configurator", true)], null, null)).IsSuccess.Should().BeTrue();
                }

                tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            }

            return (tenant, otherTenant!, withoutModule!);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<HttpClient> ActorAsync(Tenant t, string host)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(t, "s" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(t.Id, host, userId: id, stamp: stamp, otpAt: DateTimeOffset.UtcNow));
        return client;
    }

    private async Task<T> WithDbAsync<T>(Tenant t, Func<TenantDbContext, Task<T>> action)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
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

    private static object Part(string kind, object parameters) => new { ruleKind = kind, ruleKindVersion = 1, ruleParams = parameters };

    private static object Free(string formula) => Part("Free", new { formula });

    private static object FixedItem(Guid item) => Part("FixedItem", new { item = new { item } });

    private sealed record Item(Guid Id, string Code);

    private Task<(Item Finished, Item Component, Item Other)> SeedItemsAsync(Tenant t) => WithDbAsync(t, async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        BemAqui.Inventory.Domain.Item Make(BemAqui.Inventory.Contracts.ItemType type, string name) => new()
        {
            Type = type, Code = "CSE-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), Name = name, UnitId = unit, Ncm = "84313110", IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
        };
        var a = Make(BemAqui.Inventory.Contracts.ItemType.Finished, "Portão sob medida");
        var b = Make(BemAqui.Inventory.Contracts.ItemType.Component, "Perfil do portão");
        var c = Make(BemAqui.Inventory.Contracts.ItemType.Component, "Dobradiça do portão");
        db.Items.AddRange(a, b, c);
        await db.SaveChangesAsync();
        return (new Item(a.Id, a.Code), new Item(b.Id, b.Code), new Item(c.Id, c.Code));
    });

    private static object Question(string key = "largura_mm", bool required = true) => new
    {
        id = (Guid?)null, key, label = key, kind = "Decimal", unitLabel = "mm", isRequired = required, min = 500m, max = 6000m, options = (object?)null,
        defaultValue = required ? "1000" : (string?)null, groupName = (string?)null, answeredBy = "Sales", isCommercial = false, inSpecification = true, checkOnQuality = false, helpText = (string?)null,
    };

    private static object Scenario(string name, decimal width, object[]? expected = null, Guid? id = null) => new
    {
        id, name, notes = (string?)null, answers = new[] { new { key = "largura_mm", value = width.ToString(System.Globalization.CultureInfo.InvariantCulture) } }, expected = expected ?? [],
    };

    private sealed record Built(Guid Id, Guid Draft, Item Finished, Item Component, Item Other, JsonElement Saved);

    private async Task<Built> BuildAsync(HttpClient owner, Tenant main, object[]? scenarios = null, decimal profileFactor = 2m)
    {
        var created = await owner.SendAsync(Post(Api, new { code = "CSE-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Portão sob medida", description = (string?)null, responsibilityNotice = (string?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = await JsonAsync(created);
        var (id, draft) = (detail.GetProperty("id").GetGuid(), detail.GetProperty("draftRevisionId").GetGuid());
        var (finished, component, other) = await SeedItemsAsync(main);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, draft)));
        var saved = await owner.PutAsJsonAsync(RevisionUrl(id, draft), SaveBody(Version(view), finished, component, other, scenarios, profileFactor));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        return new Built(id, draft, finished, component, other, await JsonAsync(saved));
    }

    private static object SaveBody(uint version, Item finished, Item component, Item other, object[]? scenarios, decimal profileFactor, object[]? questions = null, object[]? tables = null) => new
    {
        version,
        definition = new
        {
            schemaVersion = 1,
            questions = questions ?? [Question()],
            constants = Array.Empty<object>(),
            variables = new[] { new { id = (Guid?)null, key = "area", label = "Área", ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula = $"largura_mm * {profileFactor.ToString(System.Globalization.CultureInfo.InvariantCulture)}" }, inSpecification = true } },
            productRule = FixedItem(finished.Id),
            lines = new object[]
            {
                new { id = (Guid?)null, item = FixedItem(component.Id), quantity = Free("area"), when = (object?)null },
                new { id = (Guid?)null, item = FixedItem(other.Id), quantity = Part("Fixed", new { quantity = 4 }), when = (object?)null },
            },
            checks = Array.Empty<object>(),
            scenarios = scenarios ?? [],
        },
        tables = tables ?? [],
        removedTableIds = Array.Empty<Guid>(),
    };

    private static Task<HttpResponseMessage> RunAsync(HttpClient client, Built b, Guid? scenarioId, Guid? revision = null) =>
        client.PostAsJsonAsync($"{RevisionUrl(b.Id, revision ?? b.Draft)}/test-cases/run", new { scenarioId });

    private static async Task<JsonElement> SavedAsync(HttpClient owner, Built b, JsonElement view, object[] scenarios, decimal profileFactor = 2m, object[]? questions = null)
    {
        var response = await owner.PutAsJsonAsync(RevisionUrl(b.Id, b.Draft), SaveBody(Version(view), b.Finished, b.Component, b.Other, scenarios, profileFactor, questions));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    /// <summary>Roda a prévia, pega a assinatura do calculado e promove (fonte calculada ou colada).</summary>
    private static async Task<JsonElement> PromoteAsync(HttpClient owner, Built b, JsonElement view, Guid scenarioId, string? source = null)
    {
        var preview = await JsonAsync(await RunAsync(owner, b, scenarioId));
        var response = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/scenarios/{scenarioId}/promote", new { version = Version(view), source, signature = preview.GetProperty("results")[0].GetProperty("signature").GetString() });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    private static Guid ScenarioId(JsonElement view, int index = 0) => view.GetProperty("definition").GetProperty("scenarios")[index].GetProperty("id").GetGuid();

    [Fact]
    public async Task Promove_o_cenario_com_o_calculado_grava_o_esperado_completo_e_nao_muda_o_hash()
    {
        var (main, _, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main, [Scenario("Portão de 1000", 1000)]);
        var scenario = ScenarioId(b.Saved);

        var preview = await JsonAsync(await RunAsync(owner, b, scenario));
        var result = preview.GetProperty("results")[0];
        result.GetProperty("preview").GetBoolean().Should().BeTrue();
        result.GetProperty("calculatedProduct").GetProperty("item").GetProperty("code").GetString().Should().Be(b.Finished.Code);
        result.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("calculatedQuantity").GetDecimal()).Should().BeEquivalentTo([2000m, 4m]);
        preview.GetProperty("total").GetInt32().Should().Be(0, "o cenário ainda não é caso");

        var stale = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/scenarios/{scenario}/promote", new { version = Version(b.Saved), source = "calculated", signature = new string('0', 64) });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(stale)).Should().Be("test_case_result_changed");

        var promoted = await PromoteAsync(owner, b, b.Saved, scenario);
        var promotedScenario = promoted.GetProperty("definition").GetProperty("scenarios")[0];
        promotedScenario.GetProperty("isTestCase").GetBoolean().Should().BeTrue();
        promotedScenario.GetProperty("checkedAt").ValueKind.Should().Be(JsonValueKind.String);
        promotedScenario.GetProperty("testExpected").GetProperty("lines").GetArrayLength().Should().Be(2);
        promotedScenario.GetProperty("testExpected").GetProperty("productItemId").GetGuid().Should().Be(b.Finished.Id);
        promoted.GetProperty("definitionHash").GetString().Should().Be(b.Saved.GetProperty("definitionHash").GetString(), "cenário e caso ficam fora do hash");
        promoted.GetProperty("health").GetProperty("testCases").GetInt32().Should().Be(1);

        var run = await JsonAsync(await RunAsync(owner, b, null));
        (run.GetProperty("total").GetInt32(), run.GetProperty("passed").GetInt32(), run.GetProperty("failed").GetInt32()).Should().Be((1, 1, 0));
        var raw = run.ToString();
        foreach (var forbidden in new[] { "\"cost", "\"price", "\"balance", "\"custo", "\"preco", "\"saldo" })
        {
            raw.Should().NotContainEquivalentOf(forbidden, "casos e resultados não levam custo");
        }

        // Salvar de novo com o que a tela devolve (sem os campos de caso) não tira a marca: o servidor é o dono deles.
        var again = await SavedAsync(owner, b, promoted, [Scenario("Portão de 1000 (renomeado)", 1000, null, scenario)]);
        again.GetProperty("definition").GetProperty("scenarios")[0].GetProperty("isTestCase").GetBoolean().Should().BeTrue();
        again.GetProperty("definition").GetProperty("scenarios")[0].GetProperty("testExpected").GetProperty("lines").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Lista_colada_diferente_do_calculado_exige_escolher_qual_vale()
    {
        var (main, _, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var seeded = await SeedItemsAsync(main);
        _ = seeded;
        var b = await BuildAsync(owner, main);
        var withPasted = await SavedAsync(owner, b, b.Saved, [Scenario("Com lista", 1000, [new { itemId = b.Component.Id, quantity = 1999m }, new { itemId = b.Other.Id, quantity = 4m }])]);
        var scenario = ScenarioId(withPasted);

        var preview = (await JsonAsync(await RunAsync(owner, b, scenario))).GetProperty("results")[0];
        preview.GetProperty("hasPasted").GetBoolean().Should().BeTrue();
        preview.GetProperty("differentRows").GetInt32().Should().Be(1);
        var signature = preview.GetProperty("signature").GetString();

        var silent = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/scenarios/{scenario}/promote", new { version = Version(withPasted), source = (string?)null, signature });
        silent.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "não há promoção silenciosa");

        var pasted = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/scenarios/{scenario}/promote", new { version = Version(withPasted), source = "pasted", signature });
        pasted.StatusCode.Should().Be(HttpStatusCode.OK, await pasted.Content.ReadAsStringAsync());
        var done = await JsonAsync(pasted);
        var run = await JsonAsync(await RunAsync(owner, b, null));
        run.GetProperty("failed").GetInt32().Should().Be(1, "a lista colada (1999) vale como esperado e o motor calcula 2000");
        run.GetProperty("results")[0].GetProperty("rows").EnumerateArray().Should().Contain(r => r.GetProperty("situation").GetString() == "QuantityDifferent");

        // "Gravar o resultado atual como esperado": a pessoa viu a diferença (assinatura) e confirma; a troca fica na auditoria.
        var live = (await JsonAsync(await RunAsync(owner, b, scenario))).GetProperty("results")[0].GetProperty("signature").GetString();
        var accepted = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/test-cases/{scenario}/accept-current", new { version = Version(done), signature = live });
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        (await JsonAsync(await RunAsync(owner, b, null))).GetProperty("failed").GetInt32().Should().Be(0);
        var summary = await WithDbAsync(main, db => db.ConfiguratorRevisions.AsNoTracking().Where(r => r.Id == b.Draft).Select(r => r.LastChangeSummary).SingleAsync());
        summary.Should().Contain("test_case_accepted").And.Contain("linesChanged").And.Contain("previousHash").And.Contain("newHash");
    }

    [Fact]
    public async Task Liberar_exige_caso_e_nenhum_falhando_e_guarda_quantos_passaram()
    {
        var (main, _, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main, [Scenario("Portão de 1000", 1000)]);
        var scenario = ScenarioId(b.Saved);

        var missing = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/release", new { version = Version(b.Saved) });
        missing.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Code(await JsonAsync(missing)).Should().Be("test_cases_missing");
        (await JsonAsync(await owner.GetAsync($"{RevisionUrl(b.Id, b.Draft)}/release-preview"))).GetProperty("canRelease").GetBoolean().Should().BeFalse();

        var promoted = await PromoteAsync(owner, b, b.Saved, scenario);

        // A regra muda (perfil = largura x 3) e o caso passa a falhar: a liberação recusa, com a lista, e nada muda.
        var changed = await SavedAsync(owner, b, promoted, [Scenario("Portão de 1000", 1000, null, scenario)], profileFactor: 3m);
        var failing = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/release", new { version = Version(changed) });
        failing.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var problem = await JsonAsync(failing);
        Code(problem).Should().Be("test_cases_failing");
        problem.ToString().Should().Contain("Portão de 1000");
        (await WithDbAsync(main, db => db.ConfiguratorRevisions.Where(r => r.Id == b.Draft).Select(r => r.Status).SingleAsync())).ToString().Should().Be("Draft");

        var live = (await JsonAsync(await RunAsync(owner, b, scenario))).GetProperty("results")[0].GetProperty("signature").GetString();
        var accepted = await JsonAsync(await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/test-cases/{scenario}/accept-current", new { version = Version(changed), signature = live }));

        // A tela não decide: um caso alterado entre a tela e a liberação é conferido de novo AQUI (o esperado do servidor vale).
        var released = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/release", new { version = Version(accepted) });
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        var done = await JsonAsync(released);
        done.GetProperty("status").GetString().Should().Be("Released");
        done.GetProperty("testCasesPassed").GetInt32().Should().Be(1);

        // "Revisar" copia cenários e casos com os mesmos ids (CA 11).
        var revised = await JsonAsync(await owner.SendAsync(Post($"{RevisionUrl(b.Id, b.Draft)}/revise", new { version = Version(done) })));
        var copy = revised.GetProperty("definition").GetProperty("scenarios")[0];
        copy.GetProperty("id").GetGuid().Should().Be(scenario);
        copy.GetProperty("isTestCase").GetBoolean().Should().BeTrue();
        revised.GetProperty("testCasesPassed").ValueKind.Should().Be(JsonValueKind.Null);

        // Regressão (CA 12): a revisão liberada antes da trava segue valendo, sem casos, e a tela avisa pela contagem nula.
        await WithDbAsync(main, db => db.Database.ExecuteSqlRawAsync("UPDATE configurator.configurator_revisions SET test_cases_passed = NULL WHERE id = {0}", b.Draft));
        var old = await JsonAsync(await owner.GetAsync(RevisionUrl(b.Id, b.Draft)));
        old.GetProperty("status").GetString().Should().Be("Released");
        old.GetProperty("testCasesPassed").ValueKind.Should().Be(JsonValueKind.Null);
        (await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/simulate", new { answers = new Dictionary<string, object> { ["largura_mm"] = 1000 } })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Voltar_a_cenario_destrava_e_mantem_respostas_e_lista_e_caso_inexistente_e_404()
    {
        var (main, foreign, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main, [Scenario("Portão de 1000", 1000)]);
        var scenario = ScenarioId(b.Saved);
        var promoted = await PromoteAsync(owner, b, b.Saved, scenario);

        var demoted = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/test-cases/{scenario}/demote", new { version = Version(promoted) });
        demoted.StatusCode.Should().Be(HttpStatusCode.OK, await demoted.Content.ReadAsStringAsync());
        var view = await JsonAsync(demoted);
        var back = view.GetProperty("definition").GetProperty("scenarios")[0];
        back.GetProperty("isTestCase").GetBoolean().Should().BeFalse();
        back.GetProperty("answers").GetArrayLength().Should().Be(1);
        (await WithDbAsync(main, db => db.ConfiguratorRevisions.AsNoTracking().Where(r => r.Id == b.Draft).Select(r => r.LastChangeSummary).SingleAsync())).Should().Contain("test_case_demoted");

        var unknown = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/test-cases/{Guid.NewGuid()}/demote", new { version = Version(view) });
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Code(await JsonAsync(unknown)).Should().Be("test_case_not_found");
        (await RunAsync(owner, b, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/test-cases/{scenario}/demote", new { version = Version(view) })).StatusCode.Should().Be(HttpStatusCode.NotFound, "o cenário já não é caso");

        // Outro tenant não alcança a revisão (IDOR).
        var stranger = await ActorAsync(foreign, Other);
        (await RunAsync(stranger, b, null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Pergunta_removida_depois_do_caso_faz_o_caso_falhar_com_mensagem_propria()
    {
        var (main, _, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);
        var extra = Question("folga_mm", required: false);
        var scenarioWithBoth = new
        {
            id = (Guid?)null, name = "Com folga", notes = (string?)null,
            answers = new[] { new { key = "largura_mm", value = "1000" }, new { key = "folga_mm", value = "600" } }, expected = Array.Empty<object>(),
        };
        var two = await SavedAsync(owner, b, b.Saved, [scenarioWithBoth], questions: [Question(), extra]);
        var promoted = await PromoteAsync(owner, b, two, ScenarioId(two));

        var removed = await SavedAsync(owner, b, promoted, [new { id = (Guid?)ScenarioId(promoted), name = "Com folga", notes = (string?)null, answers = new[] { new { key = "largura_mm", value = "1000" }, new { key = "folga_mm", value = "600" } }, expected = Array.Empty<object>() }]);
        removed.GetProperty("definition").GetProperty("scenarios")[0].GetProperty("isTestCase").GetBoolean().Should().BeTrue();

        var run = await JsonAsync(await RunAsync(owner, b, null));
        var result = run.GetProperty("results")[0];
        result.GetProperty("passed").GetBoolean().Should().BeFalse();
        result.GetProperty("message").GetString().Should().Contain("As respostas deste caso não servem mais para as perguntas atuais");
        result.GetProperty("questionKey").GetString().Should().Be("folga_mm");
    }

    [Fact]
    public async Task Conferencia_do_motor_enfileira_so_tenant_com_o_modulo_e_versao_nova_e_grava_o_relatorio()
    {
        var (main, foreign, noModule) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main, [Scenario("Portão de 1000", 1000)]);
        var promoted = await PromoteAsync(owner, b, b.Saved, ScenarioId(b.Saved));
        (await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/release", new { version = Version(promoted) })).StatusCode.Should().Be(HttpStatusCode.OK);

        var recorder = new EngineJobRecorder();
        await using var scope = tenancy.Factory.Services.CreateAsyncScope();
        var recurring = ActivatorUtilities.CreateInstance<ConfiguratorEngineCheckRecurringJob>(scope.ServiceProvider, (IBackgroundJobClient)recorder);
        await recurring.ExecuteAsync(CancellationToken.None);
        var tenants = recorder.Created.Select(c => c.TenantId).ToList();
        tenants.Should().Contain([main.Id, foreign.Id]).And.NotContain(noModule.Id, "sem o módulo liberado não há job");
        recorder.Created.Should().OnlyContain(c => c.Args.ToVersion == EngineLimits.EngineVersion && !c.Args.Force);

        // O job do tenant (sempre com tenantId) roda os casos, grava o relatório e a marca; sem mudança de versão, o recorrente não enfileira mais.
        var job = ActivatorUtilities.CreateInstance<ConfiguratorEngineCheckJob>(scope.ServiceProvider);
        await job.ExecuteAsync(main.Id, new ConfiguratorEngineCheckArgs(EngineLimits.EngineVersion), CancellationToken.None);
        var check = await WithDbAsync(main, db => db.EngineChecks.AsNoTracking().SingleAsync(e => e.ConfiguratorId == b.Id));
        (check.Passed, check.Failed, check.ToVersion).Should().Be((1, 0, EngineLimits.EngineVersion));
        var before = await WithDbAsync(main, db => db.ConfiguratorRevisions.AsNoTracking().Where(r => r.Id == b.Draft).Select(r => new { r.Version, r.DefinitionHash }).SingleAsync());

        var second = new EngineJobRecorder();
        await ActivatorUtilities.CreateInstance<ConfiguratorEngineCheckRecurringJob>(scope.ServiceProvider, (IBackgroundJobClient)second).ExecuteAsync(CancellationToken.None);
        second.Created.Select(c => c.TenantId).Should().NotContain(main.Id, "a versão já foi conferida");

        // Um caso muda de resultado com a atualização do sistema (esperado alterado no banco): "Rodar de novo" acusa a falha, avisa quem aprova e não mexe na revisão.
        await WithDbAsync(main, db => db.Database.ExecuteSqlRawAsync(
            "UPDATE configurator.configurator_revisions SET definition = jsonb_set(definition, '{{scenarios,0,testExpected,lines,0,quantity}}', '1') WHERE id = {0}", b.Draft));
        var rerun = await owner.PostAsJsonAsync($"{Api}/{b.Id}/engine-checks/rerun", new { });
        rerun.StatusCode.Should().Be(HttpStatusCode.OK, await rerun.Content.ReadAsStringAsync());
        (await JsonAsync(rerun)).GetProperty("failed").GetInt32().Should().Be(1);
        var report = await JsonAsync(await owner.GetAsync($"{Api}/{b.Id}/engine-checks"));
        report.GetArrayLength().Should().Be(1);
        report[0].GetProperty("failures")[0].GetProperty("name").GetString().Should().Be("Portão de 1000");
        (await WithDbAsync(main, db => db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM shared.notifications WHERE type = 'configurator.engine_check'").SingleAsync())).Should().BeGreaterThan(0);
        var after = await WithDbAsync(main, db => db.ConfiguratorRevisions.AsNoTracking().Where(r => r.Id == b.Draft).Select(r => new { r.Version, r.DefinitionHash }).SingleAsync());
        after.DefinitionHash.Should().Be(before.DefinitionHash);
    }

    [Fact]
    public async Task Editar_a_tabela_depois_de_rodar_os_casos_nao_libera_resultado_nao_testado()
    {
        var (main, _, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main, [Scenario("Portão de 1000", 1000)]);
        var promoted = await PromoteAsync(owner, b, b.Saved, ScenarioId(b.Saved));
        var staleVersion = Version(promoted);

        // Gravar uma tabela depois dos casos sobe a versão da revisão: a liberação com a versão que a tela tinha é recusada.
        var table = new
        {
            id = (Guid?)null, version = (uint?)null, key = "perfis", name = "Perfis", kind = "Range", notes = (string?)null,
            columns = new object[]
            {
                new { id = (Guid?)null, key = "ate", label = "Até", kind = "Number", role = "Upto", unitLabel = "mm" },
                new { id = (Guid?)null, key = "peso", label = "Peso", kind = "Number", role = "Value", unitLabel = "kg" },
            },
            rows = new[] { new[] { "1000", "5" }, new[] { "2000", "9" } },
        };
        var saved = await owner.PutAsJsonAsync(RevisionUrl(b.Id, b.Draft), SaveBody(staleVersion, b.Finished, b.Component, b.Other, [Scenario("Portão de 1000", 1000, null, ScenarioId(promoted))], 2m, null, [table]));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var after = await JsonAsync(saved);
        Version(after).Should().BeGreaterThan(staleVersion);

        var stale = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/release", new { version = staleVersion });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await WithDbAsync(main, db => db.ConfiguratorRevisions.Where(r => r.Id == b.Draft).Select(r => r.Status).SingleAsync())).ToString().Should().Be("Draft");
    }

    [Fact]
    public async Task Conferencia_com_um_modelo_que_nao_calcula_registra_a_falha_e_confere_os_outros()
    {
        var (main, _, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var bad = await BuildAsync(owner, main, [Scenario("Portão de 1000", 1000)]);
        var good = await BuildAsync(owner, main, [Scenario("Portão de 1000", 1000)]);
        foreach (var b in new[] { bad, good })
        {
            var promoted = await PromoteAsync(owner, b, b.Saved, ScenarioId(b.Saved));
            (await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, b.Draft)}/release", new { version = Version(promoted) })).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await WithDbAsync(main, db => db.Database.ExecuteSqlRawAsync("UPDATE inventory.items SET is_active = false WHERE id = {0}", bad.Component.Id));
        await using var scope = tenancy.Factory.Services.CreateAsyncScope();
        var job = ActivatorUtilities.CreateInstance<ConfiguratorEngineCheckJob>(scope.ServiceProvider);
        await job.ExecuteAsync(main.Id, new ConfiguratorEngineCheckArgs(EngineLimits.EngineVersion, true), CancellationToken.None);

        var checks = await WithDbAsync(main, db => db.EngineChecks.AsNoTracking().Where(e => e.ConfiguratorId == bad.Id || e.ConfiguratorId == good.Id).ToListAsync());
        checks.Should().Contain(e => e.ConfiguratorId == good.Id && e.Passed == 1 && e.Failed == 0, "um modelo com item desativado não impede conferir o outro");
        checks.Should().Contain(e => e.ConfiguratorId == bad.Id);
        (await WithDbAsync(main, db => db.EngineCheckStates.CountAsync())).Should().Be(1);
        (await WithDbAsync(main, db => db.EngineCheckStates.Select(s => s.LastCheckedVersion).SingleAsync())).Should().BeGreaterThanOrEqualTo(EngineLimits.EngineVersion);
    }

    [Fact]
    public async Task Rodar_de_novo_sem_revisao_liberada_e_404()
    {
        var (main, _, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);
        var response = await owner.PostAsJsonAsync($"{Api}/{b.Id}/engine-checks/rerun", new { });
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
