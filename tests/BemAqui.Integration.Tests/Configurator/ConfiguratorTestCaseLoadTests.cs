using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-E2 CA 6 (revisões M-6 e M-7): "Rodar todos" com 100 casos de teste (o máximo de cenários por revisão) num configurador fictício no teto do motor
/// (300 cálculos, cada um buscando numa tabela de 2.000 linhas, e 500 regras de material) e o job da conferência por tenant. Registra o tempo de cada cálculo,
/// do "Rodar todos" (runner com o orçamento de 30 s, rota da tela e liberação) e do job; cada cálculo fica dentro do teto de 500 ms. Só na rodada completa do CI.
/// </summary>
[Trait(LoadTest.Trait, LoadTest.Value)]
public class ConfiguratorTestCaseLoadTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "cfg-carga2.localhost";
    private const string Api = "/api/v1/configurator/configurators";
    private const int Cases = DefinitionValidator.MaxScenarios;
    private const int Components = 10;

    private static readonly TimeSpan Ceiling = TimeSpan.FromMilliseconds(500);

    private static void Log(string text) => TestContext.Current.TestOutputHelper?.WriteLine(text);

    private static string Ms(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    private async Task<Tenant> TenantAsync()
    {
        var created = await tenancy.ProvisionAsync("cfg-carga2", "Fábrica Carga Ltda", Host);
        await using (var scope = tenancy.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(created.Id, [new ModuleReleaseChange("configurator", true)], null, null)).IsSuccess.Should().BeTrue();
        }

        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        return created;
    }

    private async Task<HttpClient> OwnerAsync(Tenant t)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(t, "carga" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await TenantScopeAsync(t))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(t.Id, Host, userId: id, stamp: stamp, otpAt: DateTimeOffset.UtcNow));
        return client;
    }

    private async Task<AsyncServiceScope> TenantScopeAsync(Tenant t)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        return await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    /// <summary>Itens fictícios: o produto e 10 componentes (as 500 regras de material se espalham por eles).</summary>
    private async Task<(Guid Finished, List<Guid> Components)> SeedItemsAsync(Tenant t)
    {
        await using var scope = await TenantScopeAsync(t);
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        BemAqui.Inventory.Domain.Item Make(BemAqui.Inventory.Contracts.ItemType type, string name) => new()
        {
            Type = type, Code = "CRG-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), Name = name, UnitId = unit, Ncm = "84313110", IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
        };
        var finished = Make(BemAqui.Inventory.Contracts.ItemType.Finished, "Produto de carga");
        var components = Enumerable.Range(1, Components).Select(i => Make(BemAqui.Inventory.Contracts.ItemType.Component, "Componente de carga " + i)).ToList();
        db.Items.Add(finished);
        db.Items.AddRange(components);
        await db.SaveChangesAsync();
        return (finished.Id, components.Select(c => c.Id).ToList());
    }

    private static object Part(string kind, object parameters) => new { ruleKind = kind, ruleKindVersion = 1, ruleParams = parameters };

    private static object Free(string formula) => Part("Free", new { formula });

    private static object FixedItem(Guid item) => Part("FixedItem", new { item = new { item } });

    private static string Answer(int k) => (1 + (k % 90)).ToString(CultureInfo.InvariantCulture);

    /// <summary>O configurador no teto: 1 pergunta, 300 cálculos (BUSCAR na tabela de 2.000 linhas), 500 regras de material com condição e 100 cenários.</summary>
    private static object CeilingBody(uint version, Guid finished, List<Guid> components) => new
    {
        version,
        definition = new
        {
            schemaVersion = 1,
            questions = new[]
            {
                new
                {
                    id = (Guid?)null, key = "n", label = "Tamanho", kind = "Integer", unitLabel = "un", isRequired = true, min = 1m, max = 90m, options = (object?)null,
                    defaultValue = "1", groupName = (string?)null, answeredBy = "Sales", isCommercial = false, inSpecification = true, checkOnQuality = false, helpText = (string?)null,
                },
            },
            constants = Array.Empty<object>(),
            variables = Enumerable.Range(0, EngineLimits.MaxCalculations).Select(i => new
            {
                id = (Guid?)null, key = "c" + i.ToString(CultureInfo.InvariantCulture), label = "Cálculo " + i.ToString(CultureInfo.InvariantCulture), ruleKind = "Free", ruleKindVersion = 1,
                ruleParams = new { formula = $"BUSCAR(grande; v; n * 10 + {i % 10})" }, inSpecification = false,
            }).ToArray(),
            productRule = FixedItem(finished),
            lines = Enumerable.Range(0, EngineLimits.MaxMaterialRules)
                .Select(i => new { id = (Guid?)null, item = FixedItem(components[i % components.Count]), quantity = Free($"c{i % EngineLimits.MaxCalculations} / 100"), when = Free("n >= 0") })
                .ToArray(),
            checks = Array.Empty<object>(),
            scenarios = Enumerable.Range(0, Cases).Select(k => new
            {
                id = (Guid?)null, name = "Caso " + (k + 1).ToString("000", CultureInfo.InvariantCulture), notes = (string?)null, answers = new[] { new { key = "n", value = Answer(k) } }, expected = Array.Empty<object>(),
            }).ToArray(),
        },
        tables = new[]
        {
            new
            {
                id = (Guid?)null, version = (uint?)null, key = "grande", name = "Tabela grande", kind = "Exact", notes = (string?)null,
                columns = new object[]
                {
                    new { id = (Guid?)null, key = "k", label = "Chave", kind = "Number", role = "Lookup", unitLabel = (string?)null },
                    new { id = (Guid?)null, key = "v", label = "Valor", kind = "Number", role = "Value", unitLabel = (string?)null },
                },
                rows = Enumerable.Range(1, EngineLimits.MaxRowsPerTable).Select(i => new[] { i.ToString(CultureInfo.InvariantCulture), i.ToString(CultureInfo.InvariantCulture) }).ToArray(),
            },
        },
        removedTableIds = Array.Empty<Guid>(),
    };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static uint Version(JsonElement e) => e.GetProperty("version").GetUInt32();

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private static double Percentile(List<double> ordered, double p) => ordered[(int)Math.Ceiling(ordered.Count * p) - 1];

    [Fact]
    public async Task Rodar_todos_com_100_casos_no_teto_e_o_job_por_tenant_ficam_dentro_dos_tetos_de_tempo()
    {
        var main = await TenantAsync();
        var owner = await OwnerAsync(main);
        var (finished, components) = await SeedItemsAsync(main);

        var created = await owner.SendAsync(Post(Api, new { code = "CRG-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Produto de carga", description = (string?)null, responsibilityNotice = (string?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = await JsonAsync(created);
        var (id, draft) = (detail.GetProperty("id").GetGuid(), detail.GetProperty("draftRevisionId").GetGuid());
        var revisionUrl = $"{Api}/{id}/revisions/{draft}";
        var view = await JsonAsync(await owner.GetAsync(revisionUrl));
        var saved = await owner.PutAsJsonAsync(revisionUrl, CeilingBody(Version(view), finished, components));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());

        // Promove os 100 cenários no escopo do tenant (o mesmo cálculo do "Promover", sem passar 100 vezes pela cota por minuto da rota).
        await using (var scope = await TenantScopeAsync(main))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var runner = scope.ServiceProvider.GetRequiredService<ConfiguratorTestCaseRunner>();
            var revision = await db.ConfiguratorRevisions.SingleAsync(r => r.Id == draft);
            revision.Definition.Variables.Should().HaveCount(EngineLimits.MaxCalculations);
            revision.Definition.Lines.Should().HaveCount(EngineLimits.MaxMaterialRules);
            revision.Definition.Scenarios.Should().HaveCount(Cases);
            var promoted = new List<ScenarioDoc>(Cases);
            foreach (var scenario in revision.Definition.Scenarios)
            {
                var calculated = await runner.CalculateAsync(revision, scenario);
                calculated.IsSuccess.Should().BeTrue(calculated.Error?.Message);
                calculated.Value.Actual.Should().NotBeNull(calculated.Value.Message);
                promoted.Add(scenario with { IsTestCase = true, TestExpected = calculated.Value.Actual, CheckedAt = DateTimeOffset.UtcNow });
            }

            revision.Replace(revision.Definition with { Scenarios = promoted }, revision.DefinitionHash, 1, null, DateTimeOffset.UtcNow, null);
            await db.SaveChangesAsync();
        }

        // M-6: o tempo de cada cálculo (com a definição já compilada em cache), caso a caso pelo runner.
        await using (var scope = await TenantScopeAsync(main))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var runner = scope.ServiceProvider.GetRequiredService<ConfiguratorTestCaseRunner>();
            var revision = await db.ConfiguratorRevisions.AsNoTracking().SingleAsync(r => r.Id == draft);
            var cases = revision.Definition.Scenarios.Where(s => s.IsTestCase).ToList();
            cases.Should().HaveCount(Cases);
            (await runner.RunAsync(revision, cases[0])).IsSuccess.Should().BeTrue("aquecimento: compila a definição e guarda em cache");

            var timings = new List<double>(Cases);
            foreach (var scenario in cases)
            {
                var watch = Stopwatch.StartNew();
                var run = await runner.RunAsync(revision, scenario);
                watch.Stop();
                run.IsSuccess.Should().BeTrue(run.Error?.Message);
                run.Value.Passed.Should().BeTrue($"{scenario.Name}: {run.Value.Message} (cálculo abortado pelo teto de 500 ms falha o caso)");
                timings.Add(watch.Elapsed.TotalMilliseconds);
            }

            var ordered = timings.Order().ToList();
            Log($"Por cálculo ({Cases} casos): média {Ms(ordered.Average())} ms, p50 {Ms(Percentile(ordered, 0.50))} ms, p95 {Ms(Percentile(ordered, 0.95))} ms, máximo {Ms(ordered[^1])} ms.");
            Percentile(ordered, 0.95).Should().BeLessThan(Ceiling.TotalMilliseconds, "p95 por cálculo");
            ordered[^1].Should().BeLessThan(Ceiling.TotalMilliseconds * 2, "o máximo tolera a variação do CI, mas o motor já abortaria acima do teto");

            // "Rodar todos" pelo runner, com o orçamento total de 30 s: todos rodam, nada de calculation_busy.
            var all = Stopwatch.StartNew();
            var ran = await runner.RunAllAsync(revision, cases);
            all.Stop();
            Log($"Rodar todos (runner, orçamento de {ConfiguratorTestCaseRunner.TotalBudget.TotalSeconds} s): {Ms(all.Elapsed.TotalMilliseconds)} ms.");
            ran.IsSuccess.Should().BeTrue(ran.Error?.Code);
            ran.Value.Should().HaveCount(Cases).And.OnlyContain(v => v.Passed);
            all.Elapsed.Should().BeLessThan(ConfiguratorTestCaseRunner.TotalBudget);
        }

        // "Rodar todos" pela rota da tela (scenarioId nulo).
        var screen = Stopwatch.StartNew();
        var runAll = await owner.SendAsync(Post($"{revisionUrl}/test-cases/run", new { scenarioId = (Guid?)null }));
        screen.Stop();
        Log($"Rodar todos (rota da tela): {Ms(screen.Elapsed.TotalMilliseconds)} ms.");
        runAll.StatusCode.Should().Be(HttpStatusCode.OK, await runAll.Content.ReadAsStringAsync());
        var result = await JsonAsync(runAll);
        (result.GetProperty("total").GetInt32(), result.GetProperty("passed").GetInt32(), result.GetProperty("failed").GetInt32()).Should().Be((Cases, Cases, 0));

        // Liberar roda os 100 casos de novo com o orçamento de 30 s (sem 429).
        var current = await JsonAsync(await owner.GetAsync(revisionUrl));
        var release = Stopwatch.StartNew();
        var released = await owner.SendAsync(Post($"{revisionUrl}/release", new { version = Version(current) }));
        release.Stop();
        Log($"Liberar (100 casos): {Ms(release.Elapsed.TotalMilliseconds)} ms.");
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        (await JsonAsync(released)).GetProperty("testCasesPassed").GetInt32().Should().Be(Cases);

        // M-7: o job por tenant (sempre com tenantId) confere a revisão liberada e grava o relatório; calculation_busy faria o job lançar.
        await using (var root = tenancy.Factory.Services.CreateAsyncScope())
        {
            var job = ActivatorUtilities.CreateInstance<ConfiguratorEngineCheckJob>(root.ServiceProvider);
            var watch = Stopwatch.StartNew();
            await job.ExecuteAsync(main.Id, new ConfiguratorEngineCheckArgs(EngineLimits.EngineVersion, Force: true), CancellationToken.None);
            watch.Stop();
            Log($"Job da conferência por tenant (100 casos): {Ms(watch.Elapsed.TotalMilliseconds)} ms.");
            watch.Elapsed.Should().BeLessThan(ConfiguratorTestCaseRunner.TotalBudget * 2, "o orçamento do runner é de 30 s; o resto é leitura e gravação do relatório");
        }

        await using (var scope = await TenantScopeAsync(main))
        {
            var check = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().EngineChecks.AsNoTracking().SingleAsync(e => e.ConfiguratorId == id);
            (check.Passed, check.Failed, check.ToVersion).Should().Be((Cases, 0, EngineLimits.EngineVersion));
        }
    }
}
