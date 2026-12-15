using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-02e: exportar e importar o arquivo do configurador, e o exemplo embutido, pela API (Testcontainers). Cobre: 2FA e permissão do export, auditoria com o hash,
/// arquivo sem id nem custo, ida e volta com o mesmo resultado, prévia com itens sem par, importação com regra "Com erro", recusas sem gravar nada, revisão nova,
/// cota de taxa, IDOR e o exemplo.
/// </summary>
public class ConfiguratorExchangeTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "cfg-exc.localhost";
    private const string Other = "cfg-exc-b.localhost";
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
                tenant = await tenancy.ProvisionAsync("cfg-exc", "Fábrica Troca Ltda", Host);
                otherTenant = await tenancy.ProvisionAsync("cfg-exc-b", "Fábrica Troca B Ltda", Other);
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

    private async Task<HttpClient> ActorAsync(Tenant t, string host, bool recentTwoFactor = true, WebApplicationFactory<Program>? factory = null, Guid? groupId = null)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(t, "x" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId ?? await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = (factory ?? tenancy.Factory).CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(t.Id, host, userId: id, stamp: stamp, otpAt: recentTwoFactor ? DateTimeOffset.UtcNow : null));
        return client;
    }

    private async Task<Guid> GroupWithAsync(Tenant t, params string[] actions)
    {
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync((await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!);
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var group = new Group { Name = "Troca " + Guid.NewGuid().ToString("N")[..6] };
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

    private static string NewCode() => "TRC-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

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

    private static object FixedItem(Guid item) => Part("FixedItem", new { item = new { item } });

    private sealed record Item(Guid Id, string Code);

    private Task<(Item Finished, Item Component, Item Other)> SeedItemsAsync(Tenant t) => WithDbAsync(t, async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        BemAqui.Inventory.Domain.Item Make(BemAqui.Inventory.Contracts.ItemType type, string name) => new()
        {
            Type = type, Code = "TRC-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), Name = name, UnitId = unit, Ncm = "84313110", IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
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

    private sealed record Built(Guid Id, Guid Draft, Item Finished, Item Component, Item Other, string RevisionUrl);

    private async Task<Built> BuildAsync(HttpClient owner, Tenant main, bool release = false)
    {
        var created = await owner.SendAsync(Post(Api, new { code = NewCode(), name = "Portão sob medida", description = "Descrição do portão", responsibilityNotice = (string?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = await JsonAsync(created);
        var (id, draft) = (detail.GetProperty("id").GetGuid(), detail.GetProperty("draftRevisionId").GetGuid());
        var (finished, component, other) = await SeedItemsAsync(main);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, draft)));
        var save = new
        {
            version = Version(view),
            definition = new
            {
                schemaVersion = 1,
                questions = new[] { Question() },
                constants = Array.Empty<object>(),
                variables = new[] { new { id = (Guid?)null, key = "area", label = "Área", ruleKind = "Free", ruleKindVersion = 1, ruleParams = (object)new { formula = "largura_mm * 2" }, inSpecification = true } },
                productRule = FixedItem(finished.Id),
                lines = new object[]
                {
                    new { id = (Guid?)null, item = FixedItem(component.Id), quantity = Part("Free", new { formula = "area" }), when = (object?)null },
                    new { id = (Guid?)null, item = FixedItem(other.Id), quantity = Part("Fixed", new { quantity = 4 }), when = (object?)null },
                },
                checks = Array.Empty<object>(),
                scenarios = new[] { new { id = (Guid?)null, name = "Padrão", notes = (string?)null, answers = new[] { new { key = "largura_mm", value = "1000" } }, expected = Array.Empty<object>() } },
            },
            tables = Array.Empty<object>(),
            removedTableIds = Array.Empty<Guid>(),
        };
        var saved = await owner.PutAsJsonAsync(RevisionUrl(id, draft), save);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var current = await JsonAsync(saved);
        if (release)
        {
            var promotedVersion = await CaseSupport.PromoteFirstAsync(owner, RevisionUrl(id, draft), current);
            var released = await owner.PostAsJsonAsync($"{RevisionUrl(id, draft)}/release", new { version = promotedVersion });
            released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        }

        return new Built(id, draft, finished, component, other, RevisionUrl(id, draft));
    }

    private static async Task<string> ExportAsync(HttpClient client, Built b)
    {
        var response = await client.GetAsync($"{b.RevisionUrl}/export");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadAsStringAsync();
    }

    private static Task<HttpResponseMessage> Preview(HttpClient client, object body, Guid? configurator = null) =>
        client.PostAsJsonAsync(configurator is null ? $"{Api}/import/preview" : $"{Api}/{configurator}/import/preview", body);

    private static Task<HttpResponseMessage> Import(HttpClient client, object body, Guid? configurator = null) =>
        client.SendAsync(Post(configurator is null ? $"{Api}/import" : $"{Api}/{configurator}/import", body));

    private Task<int> CountConfiguratorsAsync(Tenant t) => WithDbAsync(t, db => db.Configurators.CountAsync());

    [Fact]
    public async Task Exportar_pede_2FA_recente_e_permissao_e_sai_como_anexo_sem_ids_de_item_nem_custo()
    {
        var (main, foreign) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);

        var noProof = await ActorAsync(main, Host, recentTwoFactor: false);
        var denied = await noProof.GetAsync($"{b.RevisionUrl}/export");
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(denied)).Should().Be("two_factor_required");

        var viewer = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "view", "create", "edit"));
        (await viewer.GetAsync($"{b.RevisionUrl}/export")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "exportar exige configurator.approve");

        var response = await owner.GetAsync($"{b.RevisionUrl}/export");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-Content-Type-Options").Should().Contain("nosniff");
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        var raw = await response.Content.ReadAsStringAsync();

        raw.Should().Contain(b.Component.Code, "o item sai pelo código");
        raw.Should().NotContain(b.Component.Id.ToString(), "nenhum id de item sai no arquivo");
        raw.Should().NotContain(main.Id.ToString());
        foreach (var forbidden in new[] { "cost", "price", "balance", "custo", "preco", "saldo", "userId", "tenantId" })
        {
            raw.Should().NotContainEquivalentOf("\"" + forbidden);
        }

        var audited = await WithDbAsync(main, db => db.AuditEntries.AsNoTracking().Where(a => a.Action == "Exported").ToListAsync());
        audited.Should().NotBeEmpty("a exportação fica na auditoria");
        audited.Should().Contain(a => a.Changes != null && a.Changes.Contains("hash", StringComparison.OrdinalIgnoreCase));

        var other = await ActorAsync(foreign, Other);
        (await other.GetAsync($"{b.RevisionUrl}/export")).StatusCode.Should().Be(HttpStatusCode.NotFound, "outro tenant não enxerga");
    }

    [Fact]
    public async Task Ida_e_volta_importa_como_configurador_novo_e_simula_com_o_mesmo_resultado()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);
        var file = await ExportAsync(owner, b);

        var code = NewCode();
        var preview = await Preview(owner, new { file, code, name = "Cópia do portão" });
        preview.StatusCode.Should().Be(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        var p = await JsonAsync(preview);
        p.GetProperty("canImport").GetBoolean().Should().BeTrue();
        p.GetProperty("rulesWithErrors").GetInt32().Should().Be(0);
        p.GetProperty("counts").GetProperty("questions").GetInt32().Should().Be(1);
        p.GetProperty("items").EnumerateArray().Should().OnlyContain(i => i.GetProperty("situation").GetString() == "Matched");

        var before = await CountConfiguratorsAsync(main);
        var imported = await Import(owner, new { file, code, name = "Cópia do portão" });
        imported.StatusCode.Should().Be(HttpStatusCode.Created, await imported.Content.ReadAsStringAsync());
        (await CountConfiguratorsAsync(main)).Should().Be(before + 1);
        var result = await JsonAsync(imported);
        var (newId, newRevision) = (result.GetProperty("configuratorId").GetGuid(), result.GetProperty("revisionId").GetGuid());
        newId.Should().NotBe(b.Id);

        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(newId, newRevision)));
        view.GetProperty("importOrigin").GetString().Should().Be("file");

        var body = new { answers = new Dictionary<string, object> { ["largura_mm"] = 1500m } };
        var original = await JsonAsync(await owner.PostAsJsonAsync($"{b.RevisionUrl}/simulate", body));
        var copy = await JsonAsync(await owner.PostAsJsonAsync($"{RevisionUrl(newId, newRevision)}/simulate", body));
        // Configurador novo: ids novos (o hash do motor inclui os ids das regras), então a prova é o mesmo cálculo; o hash idêntico é da reimportação no mesmo configurador.
        string Shape(JsonElement e) => string.Join("|", e.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("item").GetProperty("code").GetString() + "=" + l.GetProperty("quantity").GetDecimal()));
        Shape(copy).Should().Be(Shape(original)).And.NotBeEmpty();

        var used = await Import(owner, new { file, code, name = "Outra" });
        used.StatusCode.Should().Be(HttpStatusCode.Conflict, "o código já está em uso");

        var audit = await WithDbAsync(main, db => db.AuditEntries.AsNoTracking().CountAsync(a => a.Action == "Imported"));
        audit.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Item_sem_par_vai_para_o_relatorio_a_regra_fica_com_erro_e_a_liberacao_e_recusada()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main);
        var file = await ExportAsync(owner, b);

        // Item que existe no arquivo, mas não no Estoque: troca o código por um que ninguém cadastrou.
        var missing = "NAO-EXISTE-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var edited = file.Replace(b.Other.Code, missing, StringComparison.Ordinal);
        var preview = await JsonAsync(await Preview(owner, new { file = edited, code = NewCode() }));
        preview.GetProperty("canImport").GetBoolean().Should().BeTrue("a importação segue com o relatório");
        preview.GetProperty("rulesWithErrors").GetInt32().Should().BeGreaterThan(0);
        var notFound = preview.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("code").GetString() == missing);
        notFound.GetProperty("situation").GetString().Should().Be("NotFound");
        notFound.GetProperty("uses").GetArrayLength().Should().BeGreaterThan(0);

        var code = NewCode();
        var imported = await Import(owner, new { file = edited, code });
        imported.StatusCode.Should().Be(HttpStatusCode.Created, await imported.Content.ReadAsStringAsync());
        var result = await JsonAsync(imported);
        result.GetProperty("itemsNotFound").GetInt32().Should().BeGreaterThan(0);
        var draft = result.GetProperty("revisionId").GetGuid();
        var url = RevisionUrl(result.GetProperty("configuratorId").GetGuid(), draft);
        var view = await JsonAsync(await owner.GetAsync(url));
        var released = await owner.PostAsJsonAsync($"{url}/release", new { version = Version(view) });
        released.StatusCode.Should().NotBe(HttpStatusCode.OK, "regra com erro bloqueia a liberação");

        // "Usar itens meus": o código sem par aponta para um item do Estoque.
        var mapped = await JsonAsync(await Preview(owner, new { file = edited, code = NewCode(), mappings = new[] { new { code = missing, itemId = b.Other.Id } } }));
        mapped.GetProperty("rulesWithErrors").GetInt32().Should().Be(0);
        mapped.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("code").GetString() == missing).GetProperty("situation").GetString().Should().Be("Mapped");
    }

    [Fact]
    public async Task Recusas_do_arquivo_nao_gravam_nada()
    {
        var (main, _) = await TenantsAsync();
        await using var roomy = tenancy.Factory.WithWebHostBuilder(host => host.UseSetting("Configurator:Import:PermitPerMinute", "1000"));
        var owner = await ActorAsync(main, Host, factory: roomy);
        var b = await BuildAsync(owner, main);
        var file = await ExportAsync(owner, b);
        var before = await CountConfiguratorsAsync(main);

        var big = "{\"formatVersion\":1,\"engineVersion\":1,\"x\":\"" + new string('a', 2 * 1024 * 1024) + "\"}";
        var cases = new Dictionary<string, string>
        {
            ["zip"] = "PK\u0003\u0004conteúdo",
            ["xml"] = "<?xml version=\"1.0\"?><a/>",
            ["array"] = "[1,2]",
            ["grande"] = big,
            ["profundo"] = "{\"formatVersion\":1,\"engineVersion\":1,\"x\":" + string.Concat(Enumerable.Repeat("[", 50)) + string.Concat(Enumerable.Repeat("]", 50)) + "}",
            ["repetida"] = "{\"formatVersion\":1,\"engineVersion\":1,\"questions\":[],\"questions\":[]}",
            ["formato mais novo"] = file.Replace("\"formatVersion\": 1", "\"formatVersion\": 99", StringComparison.Ordinal),
            ["motor mais novo"] = file.Replace("\"engineVersion\": 1", "\"engineVersion\": 99", StringComparison.Ordinal),
            ["tipo errado"] = file.Replace("\"questions\": [", "\"questions\": \"x\", \"outras\": [", StringComparison.Ordinal),
        };
        foreach (var (name, content) in cases)
        {
            var r = await Preview(owner, new { file = content });
            r.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, $"{name}: {await r.Content.ReadAsStringAsync()}");
            var i = await Import(owner, new { file = content });
            i.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, name);
        }

        // Campo desconhecido no envelope e corpo acima de 6 MB.
        (await Preview(owner, new { file, desconhecido = 1 })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var huge = new StringContent("{\"file\":\"" + new string('a', 7 * 1024 * 1024) + "\"}", Encoding.UTF8, "application/json");
        (await owner.PostAsync($"{Api}/import/preview", huge)).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        var hugeImport = new HttpRequestMessage(HttpMethod.Post, $"{Api}/import") { Content = new StringContent("{\"file\":\"" + new string('a', 7 * 1024 * 1024) + "\"}", Encoding.UTF8, "application/json") };
        hugeImport.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await owner.SendAsync(hugeImport)).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge, "o Content-Length passa de 6 MB: 413 antes do binding e da chave de idempotência");
        var hugeRevision = new HttpRequestMessage(HttpMethod.Post, $"{Api}/{Guid.NewGuid()}/import") { Content = new StringContent("{\"file\":\"" + new string('a', 7 * 1024 * 1024) + "\"}", Encoding.UTF8, "application/json") };
        hugeRevision.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        (await owner.SendAsync(hugeRevision)).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        // Arquivo de 3 MB dentro do envelope (abaixo de 6 MB): 422 do teto de 2 MB, antes da chave de idempotência (a chave não fica gravada).
        var key = Guid.NewGuid().ToString();
        var threeMb = new HttpRequestMessage(HttpMethod.Post, $"{Api}/import") { Content = JsonContent.Create(new { file = new string('a', 3 * 1024 * 1024) }) };
        threeMb.Headers.Add("Idempotency-Key", key);
        var refused = await owner.SendAsync(threeMb);
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("2 MB");

        // Nem arquivo nem exemplo, ou os dois.
        (await Preview(owner, new { })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await Preview(owner, new { file, sampleKey = "portao-sob-medida" })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        (await CountConfiguratorsAsync(main)).Should().Be(before);
    }

    [Fact]
    public async Task Importar_como_revisao_nova_recusa_com_rascunho_aberto_e_aceita_depois_de_liberar()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildAsync(owner, main, release: true);
        var file = await ExportAsync(owner, b);

        var first = await Import(owner, new { file }, b.Id);
        first.StatusCode.Should().Be(HttpStatusCode.Created, await first.Content.ReadAsStringAsync());
        var draft = (await JsonAsync(first)).GetProperty("revisionId").GetGuid();
        draft.Should().NotBe(b.Draft);

        // Mesmo configurador: os ids que casam são preservados, então o cálculo dá o mesmo result_hash do original liberado.
        var body = new { answers = new Dictionary<string, object> { ["largura_mm"] = 1500m } };
        var original = await JsonAsync(await owner.PostAsJsonAsync($"{b.RevisionUrl}/simulate", body));
        var again = await JsonAsync(await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, draft)}/simulate", body));
        again.GetProperty("resultHash").GetString().Should().Be(original.GetProperty("resultHash").GetString());

        var second = await Import(owner, new { file }, b.Id);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(second)).Should().Be("draft_exists");

        (await Import(owner, new { file }, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Exemplo_lista_previa_importa_e_marca_a_origem_sem_criar_item_no_estoque()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);

        var list = await owner.GetAsync("/api/v1/configurator/samples");
        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        var samples = (await JsonAsync(list)).EnumerateArray().ToList();
        samples.Should().ContainSingle(s => s.GetProperty("key").GetString() == "portao-sob-medida");

        var items = await WithDbAsync(main, db => db.Items.CountAsync());
        var preview = await JsonAsync(await owner.PostAsJsonAsync("/api/v1/configurator/samples/portao-sob-medida/preview", new { code = NewCode() }));
        preview.GetProperty("sampleKey").GetString().Should().Be("portao-sob-medida");
        preview.GetProperty("items").EnumerateArray().Should().Contain(i => i.GetProperty("situation").GetString() == "NotFound");

        var imported = await Import(owner, new { sampleKey = "portao-sob-medida", code = NewCode() });
        imported.StatusCode.Should().Be(HttpStatusCode.Created, await imported.Content.ReadAsStringAsync());
        var result = await JsonAsync(imported);
        result.GetProperty("isSample").GetBoolean().Should().BeTrue();
        (await WithDbAsync(main, db => db.Items.CountAsync())).Should().Be(items, "importar o exemplo não cria item no Estoque");
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(result.GetProperty("configuratorId").GetGuid(), result.GetProperty("revisionId").GetGuid())));
        view.GetProperty("importOrigin").GetString().Should().Be("sample");

        (await owner.PostAsJsonAsync("/api/v1/configurator/samples/inexistente/preview", new { })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Prévia_e_importação_dividem_a_cota_de_taxa_e_respondem_429()
    {
        var (main, _) = await TenantsAsync();
        await using var limited = tenancy.Factory.WithWebHostBuilder(b => b.UseSetting("Configurator:Import:PermitPerMinute", "2"));
        var owner = await ActorAsync(main, Host, factory: limited);
        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 4; i++)
        {
            last = await Preview(owner, new { sampleKey = "portao-sob-medida" });
            statuses.Add(last.StatusCode);
        }

        statuses.Take(2).Should().OnlyContain(s => s == HttpStatusCode.OK);
        last!.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        last.Headers.Contains("Retry-After").Should().BeTrue();
    }

    [Fact]
    public async Task Previa_importacao_e_exemplo_exigem_criar_e_editar_e_nao_servem_de_oraculo_do_estoque_a_quem_so_cria()
    {
        var (main, _) = await TenantsAsync();
        var createOnly = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "view", "create"));
        var file = ConfiguratorSamples.Read("portao-sob-medida")!;
        var text = Encoding.UTF8.GetString(file);

        (await Preview(createOnly, new { file = text })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Import(createOnly, new { file = text })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await createOnly.PostAsJsonAsync("/api/v1/configurator/samples/portao-sob-medida/preview", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var both = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "view", "create", "edit"));
        (await both.PostAsJsonAsync("/api/v1/configurator/samples/portao-sob-medida/preview", new { code = NewCode() })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Importar_confere_o_nome_entre_chaves_da_mensagem_de_verificacao_como_conteudo_novo()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var text = Encoding.UTF8.GetString(ConfiguratorSamples.Read("portao-sob-medida")!)
            .Replace("A largura de {largura} m é pequena", "Peso {inexistente} é pequeno", StringComparison.Ordinal);
        text.Should().Contain("{inexistente}");

        var preview = await JsonAsync(await Preview(owner, new { file = text, code = NewCode() }));
        preview.GetProperty("canImport").GetBoolean().Should().BeFalse();
        preview.GetProperty("problems").EnumerateArray().Should().Contain(p => p.GetProperty("path").GetString()!.EndsWith(".message", StringComparison.Ordinal));
        preview.GetProperty("items").GetArrayLength().Should().Be(0, "com erro estrutural a prévia não devolve a lista de itens");
        (await Import(owner, new { file = text, code = NewCode() })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Contagem_acima_do_limite_do_motor_e_recusada_antes_de_traduzir_e_o_codigo_de_item_ruim_e_recusado_com_caminho()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var root = JsonNode.Parse(ConfiguratorSamples.Read("portao-sob-medida")!)!.AsObject();
        var variables = root["variables"]!.AsArray();
        var first = variables[0]!.ToJsonString();
        while (variables.Count <= EngineLimits.MaxCalculations)
        {
            variables.Add(JsonNode.Parse(first));
        }

        var refused = await Preview(owner, new { file = root.ToJsonString() });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("cálculos demais");

        var bad = Encoding.UTF8.GetString(ConfiguratorSamples.Read("portao-sob-medida")!).Replace("\"item\": \"PORTAO-PAD\"", "\"item\": \"PORTAO\u202ePAD\"", StringComparison.Ordinal);
        var preview = await JsonAsync(await Preview(owner, new { file = bad, code = NewCode() }));
        preview.GetProperty("canImport").GetBoolean().Should().BeFalse();
        preview.GetProperty("problems").EnumerateArray().Should().Contain(p => p.GetProperty("path").GetString() == "itemCodes");
        preview.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Exportar_tem_cota_por_hora_e_responde_429()
    {
        var (main, _) = await TenantsAsync();
        var builder = await ActorAsync(main, Host);
        var b = await BuildAsync(builder, main);
        await using var limited = tenancy.Factory.WithWebHostBuilder(h => h.UseSetting("Configurator:Export:PermitPerHour", "2"));
        var owner = await ActorAsync(main, Host, factory: limited);
        (await owner.GetAsync($"{b.RevisionUrl}/export")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.GetAsync($"{b.RevisionUrl}/export")).StatusCode.Should().Be(HttpStatusCode.OK);
        var third = await owner.GetAsync($"{b.RevisionUrl}/export");
        third.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        third.Headers.Contains("Retry-After").Should().BeTrue();
    }
}
