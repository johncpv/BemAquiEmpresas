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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-02d pela API (Testcontainers): análise da fórmula com posição, comparação entre revisões (isolamento por configurador) e prévia do renomear.
/// Produto fictício "Portão sob medida".
/// </summary>
public class ConfiguratorEditorApiTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "cfg-editor.localhost";
    private const string Api = "/api/v1/configurator/configurators";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Tenant? tenant;

    private async Task<Tenant> TenantAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (tenant is null)
            {
                tenant = await tenancy.ProvisionAsync("cfg-editor", "Fábrica Editor Ltda", Host);
                await using var scope = tenancy.Factory.Services.CreateAsyncScope();
                (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenant.Id, [new ModuleReleaseChange("configurator", true)], null, null)).IsSuccess.Should().BeTrue();
                tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
            }

            return tenant;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<HttpClient> OwnerAsync(Tenant t)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(t, "e" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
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

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private static object Question(string key) => new
    {
        id = (Guid?)null, key, label = key, kind = "Decimal", unitLabel = "mm", isRequired = true, min = 500m, max = 6000m, options = (object?)null,
        defaultValue = "1000", groupName = (string?)null, answeredBy = "Sales", isCommercial = false, inSpecification = true, checkOnQuality = false, helpText = (string?)null,
    };

    private static object Body(uint version, string formula, string key = "largura_mm") => new
    {
        version,
        definition = new
        {
            schemaVersion = 1,
            questions = new[] { Question(key) },
            constants = Array.Empty<object>(),
            variables = new[] { new { id = (Guid?)null, key = "area", label = "Área", ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula }, inSpecification = true } },
            productRule = (object?)null,
            lines = Array.Empty<object>(),
            checks = Array.Empty<object>(),
            scenarios = Array.Empty<object>(),
        },
        tables = Array.Empty<object>(),
        removedTableIds = Array.Empty<Guid>(),
    };

    private static async Task<(Guid Id, Guid Draft)> CreateAsync(HttpClient owner)
    {
        var created = await owner.SendAsync(Post(Api, new { code = "CED-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Portão sob medida", description = (string?)null, responsibilityNotice = (string?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = await JsonAsync(created);
        return (detail.GetProperty("id").GetGuid(), detail.GetProperty("draftRevisionId").GetGuid());
    }

    private static async Task<JsonElement> SaveAsync(HttpClient owner, Guid id, Guid draft, string formula, string key = "largura_mm")
    {
        var view = await JsonAsync(await owner.GetAsync($"{Api}/{id}/revisions/{draft}"));
        var response = await owner.PutAsJsonAsync($"{Api}/{id}/revisions/{draft}", Body(view.GetProperty("version").GetUInt32(), formula, key));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    [Fact]
    public async Task Analisa_a_formula_com_a_posicao_do_erro_e_o_tipo_do_resultado()
    {
        var owner = await OwnerAsync(await TenantAsync());
        var (id, draft) = await CreateAsync(owner);
        await SaveAsync(owner, id, draft, "largura_mm * 2");

        var bad = await JsonAsync(await owner.SendAsync(Post($"{Api}/{id}/revisions/{draft}/analyze", new { formula = "largra_mm * 2" })));
        bad.GetProperty("isValid").GetBoolean().Should().BeFalse();
        var error = bad.GetProperty("errors")[0];
        error.GetProperty("start").GetInt32().Should().Be(0);
        error.GetProperty("end").GetInt32().Should().Be("largra_mm".Length);

        var good = await JsonAsync(await owner.SendAsync(Post($"{Api}/{id}/revisions/{draft}/analyze", new { formula = "largura_mm * 2" })));
        good.GetProperty("isValid").GetBoolean().Should().BeTrue();
        good.GetProperty("resultType").GetString().Should().Be("Number");
    }

    [Fact]
    public async Task Corpo_acima_de_16_KB_na_analise_e_recusado()
    {
        var owner = await OwnerAsync(await TenantAsync());
        var (id, draft) = await CreateAsync(owner);

        var response = await owner.SendAsync(Post($"{Api}/{id}/revisions/{draft}/analyze", new { formula = new string('1', 20_000) }));

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Compara_duas_revisoes_e_trata_revisao_de_outro_configurador_ou_inexistente_como_404()
    {
        var owner = await OwnerAsync(await TenantAsync());
        var (id, draft) = await CreateAsync(owner);
        await SaveAsync(owner, id, draft, "largura_mm * 2");
        var (otherId, otherDraft) = await CreateAsync(owner);

        var same = await owner.GetAsync($"{Api}/{id}/revisions/compare?from={draft}&to={draft}");
        same.StatusCode.Should().Be(HttpStatusCode.OK, await same.Content.ReadAsStringAsync());
        (await JsonAsync(same)).GetProperty("comparison").GetProperty("changed").GetInt32().Should().Be(0);

        var foreign = await owner.GetAsync($"{Api}/{id}/revisions/compare?from={draft}&to={otherDraft}");
        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await JsonAsync(foreign)).GetProperty("code").GetString().Should().Be("revision_not_found");

        var missing = await owner.GetAsync($"{Api}/{otherId}/revisions/compare?from={otherDraft}&to={Guid.NewGuid()}");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Renomear_a_chave_mostra_o_antes_e_o_depois_e_so_reescreve_ao_salvar_com_a_confirmacao()
    {
        var owner = await OwnerAsync(await TenantAsync());
        var (id, draft) = await CreateAsync(owner);
        var saved = await SaveAsync(owner, id, draft, "largura_mm * 2");
        var questionId = saved.GetProperty("definition").GetProperty("questions")[0].GetProperty("id").GetGuid();

        var preview = await JsonAsync(await owner.SendAsync(Post($"{Api}/{id}/revisions/{draft}/rename-preview", new { renames = new[] { new { id = questionId, newKey = "vao_mm" } } })));
        var formula = preview.GetProperty("formulas")[0];
        formula.GetProperty("before").GetString().Should().Be("largura_mm * 2");
        formula.GetProperty("after").GetString().Should().Be("vao_mm * 2");

        var view = await JsonAsync(await owner.GetAsync($"{Api}/{id}/revisions/{draft}"));
        var body = JsonSerializer.SerializeToElement(Body(view.GetProperty("version").GetUInt32(), "largura_mm * 2", "vao_mm"));
        var withFlag = new Dictionary<string, JsonElement>(body.EnumerateObject().Select(p => new KeyValuePair<string, JsonElement>(p.Name, p.Value)))
        {
            ["rewriteFormulas"] = JsonSerializer.SerializeToElement(true),
        };
        var definition = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(withFlag["definition"].GetRawText())!;
        definition["questions"] = JsonSerializer.SerializeToElement(new[] { new Dictionary<string, object?> { ["id"] = questionId, ["key"] = "vao_mm", ["label"] = "vao_mm", ["kind"] = "Decimal", ["unitLabel"] = "mm", ["isRequired"] = true, ["min"] = 500m, ["max"] = 6000m, ["defaultValue"] = "1000", ["answeredBy"] = "Sales", ["isCommercial"] = false, ["inSpecification"] = true, ["checkOnQuality"] = false } });
        withFlag["definition"] = JsonSerializer.SerializeToElement(definition);

        var response = await owner.PutAsJsonAsync($"{Api}/{id}/revisions/{draft}", withFlag);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var after = await JsonAsync(response);
        after.GetProperty("definition").GetProperty("variables")[0].GetProperty("ruleParams").GetProperty("formula").GetString().Should().Be("vao_mm * 2");
    }

    /// <summary>Corpo com duas perguntas (pelo id, quando já gravadas), o cálculo "area" em fórmula livre e um caso de teste que responde às duas.</summary>
    private static object TwoQuestionsBody(uint version, (Guid? Id, string Key) first, (Guid? Id, string Key) second, string formula, bool rewrite, (string First, string Second)? answeredKeys = null) => new
    {
        version,
        rewriteFormulas = rewrite,
        definition = new
        {
            schemaVersion = 1,
            questions = new[] { first, second }.Select(q => new Dictionary<string, object?>
            {
                ["id"] = q.Id, ["key"] = q.Key, ["label"] = q.Key, ["kind"] = "Decimal", ["unitLabel"] = "mm", ["isRequired"] = true, ["min"] = 500m, ["max"] = 6000m,
                ["defaultValue"] = "1000", ["answeredBy"] = "Sales", ["isCommercial"] = false, ["inSpecification"] = true, ["checkOnQuality"] = false,
            }).ToArray(),
            constants = Array.Empty<object>(),
            variables = new[] { new { id = (Guid?)null, key = "area", label = "Área", ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula }, inSpecification = true } },
            productRule = (object?)null,
            lines = Array.Empty<object>(),
            checks = Array.Empty<object>(),
            scenarios = new[] { new { id = (Guid?)null, name = "Portão largo", notes = (string?)null, answers = new[] { new { key = answeredKeys?.First ?? first.Key, value = "3000" }, new { key = answeredKeys?.Second ?? second.Key, value = "2000" } }, expected = Array.Empty<object>() } },
        },
        tables = Array.Empty<object>(),
        removedTableIds = Array.Empty<Guid>(),
    };

    [Fact]
    public async Task Troca_cruzada_de_chaves_e_recusada_na_previa_e_na_gravacao_e_renomear_leva_as_respostas_dos_casos_de_teste()
    {
        var owner = await OwnerAsync(await TenantAsync());
        var (id, draft) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync($"{Api}/{id}/revisions/{draft}"));
        var first = await owner.PutAsJsonAsync($"{Api}/{id}/revisions/{draft}", TwoQuestionsBody(view.GetProperty("version").GetUInt32(), (null, "largura_mm"), (null, "altura_mm"), "largura_mm * 2 + altura_mm", false));
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var saved = await JsonAsync(first);
        var questions = saved.GetProperty("definition").GetProperty("questions");
        var width = questions[0].GetProperty("id").GetGuid();
        var height = questions[1].GetProperty("id").GetGuid();
        var version = saved.GetProperty("version").GetUInt32();

        // a ↔ b: a prévia avisa e não lista fórmulas; a gravação recusa com 422 e a mesma mensagem.
        var preview = await JsonAsync(await owner.SendAsync(Post($"{Api}/{id}/revisions/{draft}/rename-preview",
            new { renames = new[] { new { id = width, newKey = "altura_mm" }, new { id = height, newKey = "largura_mm" } } })));
        preview.GetProperty("conflict").GetString().Should().StartWith("Troque uma chave por vez:");
        preview.GetProperty("formulas").GetArrayLength().Should().Be(0);

        var swapped = await owner.PutAsJsonAsync($"{Api}/{id}/revisions/{draft}", TwoQuestionsBody(version, (width, "altura_mm"), (height, "largura_mm"), "largura_mm * 2 + altura_mm", true));
        swapped.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(swapped)).GetProperty("detail").GetString().Should().StartWith("Troque uma chave por vez:");

        // Em cadeia (a → b e b → c) também.
        var chained = await owner.PutAsJsonAsync($"{Api}/{id}/revisions/{draft}", TwoQuestionsBody(version, (width, "altura_mm"), (height, "alt_mm"), "largura_mm * 2 + altura_mm", true));
        chained.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // Uma troca só: a fórmula e a resposta do caso de teste (enviada com a chave antiga, como a tela guarda) acompanham a chave nova.
        var single = await owner.PutAsJsonAsync($"{Api}/{id}/revisions/{draft}", TwoQuestionsBody(version, (width, "vao_mm"), (height, "altura_mm"), "largura_mm * 2 + altura_mm", true, ("largura_mm", "altura_mm")));
        single.StatusCode.Should().Be(HttpStatusCode.OK, await single.Content.ReadAsStringAsync());
        var definition = (await JsonAsync(single)).GetProperty("definition");
        definition.GetProperty("variables")[0].GetProperty("ruleParams").GetProperty("formula").GetString().Should().Be("vao_mm * 2 + altura_mm");
        definition.GetProperty("scenarios")[0].GetProperty("answers").EnumerateArray().Select(a => a.GetProperty("key").GetString()).Should().Equal("vao_mm", "altura_mm");
    }

    [Fact]
    public async Task Lista_das_funcoes_exige_so_ver_e_traz_as_16()
    {
        var owner = await OwnerAsync(await TenantAsync());

        var response = await owner.GetAsync("/api/v1/configurator/formula-reference");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(response)).GetProperty("functions").GetArrayLength().Should().Be(16);
    }
}
