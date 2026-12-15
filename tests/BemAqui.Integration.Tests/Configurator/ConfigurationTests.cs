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
/// CFG-03a: memorial de cálculo pela API (Testcontainers), com o configurador fictício "Portão sob medida": calcular sem gravar, salvar e numerar,
/// recalcular, ajustar, definir produto, pedir validação, validar com 2FA recente, revisar, cancelar, lista, IDOR, leitura sem explicação para quem só
/// configura, contratos com o módulo desligado e volume de auditoria. Sem teste de padrão de acesso (as três camadas já são varridas).
/// </summary>
public partial class ConfigurationTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "cfg-mem.localhost";
    private const string Other = "cfg-mem-b.localhost";
    private const string Off = "cfg-mem-off.localhost";
    private const string Api = "/api/v1/configurator/configurators";
    private const string Memorials = "/api/v1/configurator/configurations";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Tenant? tenant;
    private static Tenant? otherTenant;
    private static Tenant? offTenant;
    private static readonly Dictionary<HttpClient, Guid> UserIds = [];

    private async Task<(Tenant Main, Tenant Foreign)> TenantsAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (tenant is null)
            {
                tenant = await tenancy.ProvisionAsync("cfg-mem", "Fábrica Memorial Ltda", Host);
                otherTenant = await tenancy.ProvisionAsync("cfg-mem-b", "Fábrica Memorial B Ltda", Other);
                offTenant = await tenancy.ProvisionAsync("cfg-mem-off", "Fábrica Sem Configurador Ltda", Off);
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

    /// <summary>Usuário com o grupo pedido. <paramref name="otpAt"/>: a prova do 2FA no token (nulo = usuário sem 2FA).</summary>
    private async Task<HttpClient> ActorAsync(Tenant t, string host, Guid? groupId = null, WebApplicationFactory<Program>? factory = null, DateTimeOffset? otpAt = null, bool noOtp = false)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(t, "m" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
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
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            TestTokens.Create(t.Id, host, userId: id, stamp: stamp, otpAt: noOtp ? null : otpAt ?? DateTimeOffset.UtcNow));
        lock (UserIds)
        {
            UserIds[client] = id;
        }

        return client;
    }

    private async Task<Guid> GroupWithAsync(Tenant t, params string[] actions)
    {
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync((await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!);
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var group = new Group { Name = "Memorial " + Guid.NewGuid().ToString("N")[..6] };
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

    private static HttpRequestMessage Post(string url, object body, Guid? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        return request;
    }

    private async Task<T> WithDbAsync<T>(Tenant t, Func<TenantDbContext, Task<T>> action)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private async Task<T> WithScopeAsync<T>(Tenant t, Func<IServiceProvider, Task<T>> action)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await action(scope.ServiceProvider);
    }

    private static object Part(string kind, object parameters) => new { ruleKind = kind, ruleKindVersion = 1, ruleParams = parameters };

    private static object Free(string formula) => Part("Free", new { formula });

    private static object FixedItem(Guid item) => Part("FixedItem", new { item = new { item } });

    private static object Line(object item, object quantity, object? when = null, decimal? scrapPct = null) => new { id = (Guid?)null, item, quantity, when, scrapPct };

    private static object Check(string formula, string severity, string message) => new { id = (Guid?)null, ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula }, severity, message };

    private sealed record Item(Guid Id, string Code);

    private Task<List<Item>> SeedItemsAsync(Tenant t, params (BemAqui.Inventory.Contracts.ItemType Type, string Name, bool Active)[] specs) => WithDbAsync(t, async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        var list = specs.Select(s => new BemAqui.Inventory.Domain.Item
        {
            Type = s.Type, Code = "MEM-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), Name = s.Name, UnitId = unit, Ncm = "84313110", IsActive = s.Active, CreatedAt = DateTimeOffset.UtcNow,
        }).ToList();
        db.Items.AddRange(list);
        await db.SaveChangesAsync();
        return list.Select(i => new Item(i.Id, i.Code)).ToList();
    });

    private sealed record Built(Guid Id, Guid Revision, Item Finished, Item Component, Item Hinge, Item Post, Item AltFinished, Item Spare, Item Service, Item Inactive);

    private static object Question(string key, string label, string answeredBy, string? defaultValue, bool required, decimal min, decimal max, bool commercial = false) => new
    {
        id = (Guid?)null, key, label, kind = "Decimal", unitLabel = "mm", isRequired = required, min, max, options = (object?)null, defaultValue, groupName = (string?)null,
        answeredBy, isCommercial = commercial, inSpecification = true, checkOnQuality = false, helpText = (string?)null,
    };

    /// <summary>
    /// "Portão sob medida", liberado: largura (Comercial, obrigatória) e altura (Engenharia, valor inicial 2100); constante "Folga" a validar; produto que fica
    /// "Fora das regras" acima de 5.000 mm; perfil = área; dobradiça 4 (+1 acima de 5.000, somando na mesma linha); montante = altura + folga, "Fora das regras"
    /// acima de 4.500; bloqueio acima de 5.500 e alerta acima de 3.000.
    /// </summary>
    private async Task<Built> BuildReleasedAsync(HttpClient owner, Tenant main, decimal? profileScrapPct = null, bool commercialWidth = false)
    {
        var created = await owner.SendAsync(Post(Api, new { code = "MEM-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Portão sob medida", description = (string?)null, responsibilityNotice = (string?)null }));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var detail = await JsonAsync(created);
        var (id, draft) = (detail.GetProperty("id").GetGuid(), detail.GetProperty("draftRevisionId").GetGuid());
        var items = await SeedItemsAsync(main,
            (BemAqui.Inventory.Contracts.ItemType.Finished, "Portão sob medida", true),
            (BemAqui.Inventory.Contracts.ItemType.Component, "Perfil do portão", true),
            (BemAqui.Inventory.Contracts.ItemType.Component, "Dobradiça do portão", true),
            (BemAqui.Inventory.Contracts.ItemType.Component, "Montante do portão", true),
            (BemAqui.Inventory.Contracts.ItemType.Finished, "Portão especial", true),
            (BemAqui.Inventory.Contracts.ItemType.Component, "Trinco reserva", true),
            (BemAqui.Inventory.Contracts.ItemType.Service, "Montagem", true),
            (BemAqui.Inventory.Contracts.ItemType.Component, "Peça fora de linha", false));
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, draft)));
        var body = new
        {
            version = Version(view),
            definition = new
            {
                schemaVersion = 1,
                questions = new[] { Question("largura_mm", "Largura", "Sales", "1000", true, 500, 6000, commercialWidth), Question("altura_mm", "Altura", "Engineering", "2100", false, 1000, 4000) },
                constants = new[] { new { id = (Guid?)null, key = "folga", label = "Folga", value = 10m, unitLabel = "mm", notes = (string?)null } },
                variables = new object[]
                {
                    new { id = (Guid?)null, key = "area", label = "Área", ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula = "largura_mm * 2" }, inSpecification = true },
                    new { id = (Guid?)null, key = "total_h", label = "Altura total", ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula = "altura_mm + folga" }, inSpecification = false },
                },
                productRule = Free($"SE(largura_mm > 5000; CONSULTAR(\"Largura acima de 5000\"); ITEM(\"{items[0].Code}\"))"),
                lines = new[]
                {
                    Line(FixedItem(items[1].Id), Free("area"), scrapPct: profileScrapPct),
                    Line(FixedItem(items[2].Id), Part("Fixed", new { quantity = 4 })),
                    Line(FixedItem(items[2].Id), Part("Fixed", new { quantity = 1 }), Free("largura_mm > 5000")),
                    Line(FixedItem(items[3].Id), Free("SE(largura_mm > 4500; CONSULTAR(\"Medir no local\"); total_h)")),
                },
                checks = new[] { Check("largura_mm <= 5500", "Block", "A largura {largura_mm} passa de 5500."), Check("largura_mm <= 3000", "Warn", "Acima de 3000 pede reforço.") },
                scenarios = new[] { CaseSupport.Scenario(("largura_mm", "1000")) },
            },
            tables = Array.Empty<object>(),
            removedTableIds = Array.Empty<Guid>(),
        };
        var saved = await owner.PutAsJsonAsync(RevisionUrl(id, draft), body);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var promotedVersion = await CaseSupport.PromoteFirstAsync(owner, RevisionUrl(id, draft), await JsonAsync(saved));
        var released = await owner.PostAsJsonAsync($"{RevisionUrl(id, draft)}/release", new { version = promotedVersion });
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        return new Built(id, draft, items[0], items[1], items[2], items[3], items[4], items[5], items[6], items[7]);
    }

    private static object Answers(Built b, decimal width, decimal? height = null) => height is { } h
        ? new { configuratorId = b.Id, answers = new Dictionary<string, object> { ["largura_mm"] = width, ["altura_mm"] = h } }
        : new { configuratorId = b.Id, answers = new Dictionary<string, object> { ["largura_mm"] = width } };

    private static Task<HttpResponseMessage> CalculateAsync(HttpClient client, object body) => client.PostAsJsonAsync($"{Memorials}/calculate", body);

    private static async Task<JsonElement> SaveAsync(HttpClient client, object body)
    {
        var r = await client.SendAsync(Post(Memorials, body));
        r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        return await JsonAsync(r);
    }

    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();

    private static JsonElement LineOf(JsonElement memorial, Item item) =>
        memorial.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("item").ValueKind == JsonValueKind.Object && l.GetProperty("item").GetProperty("id").GetGuid() == item.Id);

    [Fact]
    public async Task Calcula_sem_gravar_nada_e_o_hash_se_repete()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);

        async Task<(int Memorials, int Audit, int Outbox, long Numbers)> Snapshot() => await WithDbAsync(main, async db =>
            // Auditoria só das entidades do configurador: o banco do tenant é compartilhado com o resto da suíte, e um consumidor de outro módulo grava auditoria a qualquer momento.
            (await db.Configurations.CountAsync(), await db.AuditEntries.CountAsync(a => a.Entity.StartsWith("Configur")), await db.OutboxMessages.CountAsync(),
                await db.NumberSequences.Where(n => n.DocType == "CFG").SumAsync(n => (long?)n.LastValue) ?? 0));

        var before = await Snapshot();
        var first = await CalculateAsync(owner, Answers(b, 1000));
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var result = await JsonAsync(first);
        var second = await JsonAsync(await CalculateAsync(owner, Answers(b, 1000)));
        (await Snapshot()).Should().Be(before, "calcular não grava memorial, número, evento nem auditoria (A-5)");

        result.GetProperty("id").ValueKind.Should().Be(JsonValueKind.Null);
        result.GetProperty("number").ValueKind.Should().Be(JsonValueKind.Null);
        result.GetProperty("resultHash").GetString().Should().HaveLength(64).And.Be(second.GetProperty("resultHash").GetString());
        result.GetProperty("product").GetProperty("item").GetProperty("code").GetString().Should().Be(b.Finished.Code);
        result.GetProperty("status").GetString().Should().Be("Suggested");
        LineOf(result, b.Component).GetProperty("quantity").GetDecimal().Should().Be(2000m);
        LineOf(result, b.Post).GetProperty("quantity").GetDecimal().Should().Be(2110m, "altura estimada 2100 + folga 10");

        // S-7: a altura (Engenharia) ficou no valor inicial e vem marcada "Estimado" na resposta e na especificação.
        result.GetProperty("estimatedKeys").EnumerateArray().Select(k => k.GetString()).Should().Equal("altura_mm");
        result.GetProperty("answers").EnumerateArray().Single(a => a.GetProperty("key").GetString() == "altura_mm").GetProperty("estimated").GetBoolean().Should().BeTrue();
        result.GetProperty("specification").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "altura_mm").GetProperty("estimated").GetBoolean().Should().BeTrue();
        result.GetProperty("specification").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "largura_mm").GetProperty("estimated").GetBoolean().Should().BeFalse();

        // CA 13: usou a constante "Folga", ainda a validar.
        result.GetProperty("usesUnvalidated").GetBoolean().Should().BeTrue();
        result.GetProperty("unvalidatedConstants").EnumerateArray().Select(k => k.GetString()).Should().Equal("Folga");

        // Informar a medida tira a marca.
        var informed = await JsonAsync(await CalculateAsync(owner, Answers(b, 1000, 2000)));
        informed.GetProperty("estimatedKeys").GetArrayLength().Should().Be(0);
        LineOf(informed, b.Post).GetProperty("quantity").GetDecimal().Should().Be(2010m);
    }

    [Fact]
    public async Task Respostas_invalidas_dao_422_no_campo_e_configurador_sem_liberada_da_409()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);

        async Task<JsonElement> Refused(object body)
        {
            var r = await CalculateAsync(owner, body);
            r.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await r.Content.ReadAsStringAsync());
            return (await JsonAsync(r)).GetProperty("errors");
        }

        (await Refused(new { configuratorId = b.Id, answers = new Dictionary<string, object> { ["largura_mm"] = 1000, ["nao_existe"] = 1 } })).TryGetProperty("inputs.nao_existe", out _).Should().BeTrue();
        (await Refused(new { configuratorId = b.Id, answers = new Dictionary<string, object> { ["largura_mm"] = "mil" } })).TryGetProperty("inputs.largura_mm", out _).Should().BeTrue();
        (await Refused(Answers(b, 100))).GetProperty("inputs.largura_mm")[0].GetString().Should().Contain("mínimo");
        (await Refused(Answers(b, 9000))).GetProperty("inputs.largura_mm")[0].GetString().Should().Contain("máximo");
        (await Refused(new { configuratorId = b.Id, answers = new Dictionary<string, object>() })).GetProperty("inputs.largura_mm")[0].GetString().Should().Contain("obrigatória");

        // Sem revisão liberada (só rascunho): 409; o rascunho nunca é usado fora do Simular.
        var draftOnly = await JsonAsync(await owner.SendAsync(Post(Api, new { code = "MEM-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Só rascunho", description = (string?)null, responsibilityNotice = (string?)null })));
        var notReleased = await CalculateAsync(owner, new { configuratorId = Id(draftOnly), answers = new Dictionary<string, object>() });
        notReleased.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(notReleased)).Should().Be("configurator_not_released");
        (await CalculateAsync(owner, new { configuratorId = Guid.NewGuid(), answers = new Dictionary<string, object>() })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Inativo: 409.
        var configurator = await JsonAsync(await owner.GetAsync($"{Api}/{b.Id}"));
        (await owner.PostAsJsonAsync($"{Api}/{b.Id}/inactivate", new { version = Version(configurator) })).StatusCode.Should().Be(HttpStatusCode.OK);
        Code(await JsonAsync(await CalculateAsync(owner, Answers(b, 1000)))).Should().Be("configurator_not_released");
    }

    [Fact]
    public async Task Salvar_recalcula_no_servidor_numera_e_a_mesma_chave_grava_um_so()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);

        // Linhas, valores e hash no corpo são ignorados: o servidor recalcula (CA 6).
        var tampered = new
        {
            configuratorId = b.Id,
            answers = new Dictionary<string, object> { ["largura_mm"] = 1000 },
            lines = new[] { new { itemId = b.Spare.Id, quantity = 999 } },
            resultHash = new string('0', 64),
            values = new { area = 1 },
        };
        var saved = await SaveAsync(owner, tampered);
        saved.GetProperty("number").GetString().Should().MatchRegex(@"^CFG-\d{4}-\d{4}$");
        saved.GetProperty("revision").GetInt32().Should().Be(0);
        saved.GetProperty("status").GetString().Should().Be("Suggested");
        saved.GetProperty("rootId").GetGuid().Should().NotBe(Guid.Empty);
        saved.GetProperty("resultHash").GetString().Should().NotBe(new string('0', 64));
        saved.GetProperty("lines").EnumerateArray().Should().NotContain(l => l.GetProperty("item").GetProperty("id").GetGuid() == b.Spare.Id);
        LineOf(saved, b.Component).GetProperty("quantity").GetDecimal().Should().Be(2000m);
        (await WithDbAsync(main, db => db.Configurations.Where(c => c.Id == Id(saved)).Select(c => c.Origin).SingleAsync())).ToString().Should().Be("Standalone");

        // CA 7: duas gravações com a mesma chave ao mesmo tempo dão um memorial só.
        var key = Guid.NewGuid();
        var body = Answers(b, 1200);
        var responses = await Task.WhenAll(owner.SendAsync(Post(Memorials, body, key)), owner.SendAsync(Post(Memorials, body, key)));
        responses.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.Created || s == HttpStatusCode.Conflict);
        var again = await owner.SendAsync(Post(Memorials, body, key));
        again.StatusCode.Should().Be(HttpStatusCode.Created);
        var replayed = await JsonAsync(again);
        (await WithDbAsync(main, db => db.Configurations.CountAsync(c => c.ConfiguratorId == b.Id))).Should().Be(2, "o primeiro memorial e um só para a chave repetida");
        foreach (var r in responses.Where(r => r.StatusCode == HttpStatusCode.Created))
        {
            Id(await JsonAsync(r)).Should().Be(Id(replayed));
        }
    }

    [Fact]
    public async Task Leitura_de_quem_so_configura_nao_leva_explicacao_e_nenhuma_leva_custo()
    {
        var (main, foreign) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var configureOnly = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "configure"));

        var ownerRaw = await (await CalculateAsync(owner, Answers(b, 5200))).Content.ReadAsStringAsync();
        var sellerCalc = await CalculateAsync(configureOnly, Answers(b, 5200));
        sellerCalc.StatusCode.Should().Be(HttpStatusCode.OK, await sellerCalc.Content.ReadAsStringAsync());
        var sellerRaw = await sellerCalc.Content.ReadAsStringAsync();
        var mine = await SaveAsync(configureOnly, Answers(b, 1000));
        var sellerRead = await configureOnly.GetAsync($"{Memorials}/{Id(mine)}");
        sellerRead.StatusCode.Should().Be(HttpStatusCode.OK);
        var sellerReadRaw = await sellerRead.Content.ReadAsStringAsync();

        // CA 11 (S-1): o "Por quê?", os cálculos e as constantes não saem do servidor para quem só configura.
        JsonDocument.Parse(ownerRaw).RootElement.GetProperty("why").ValueKind.Should().Be(JsonValueKind.Object);
        foreach (var raw in new[] { sellerRaw, sellerReadRaw })
        {
            var e = JsonDocument.Parse(raw).RootElement;
            e.GetProperty("why").ValueKind.Should().Be(JsonValueKind.Null);
            e.GetProperty("values").ValueKind.Should().Be(JsonValueKind.Null);
            e.GetProperty("unvalidatedConstants").ValueKind.Should().Be(JsonValueKind.Null);
            e.GetProperty("canSeeExplanation").GetBoolean().Should().BeFalse();
            e.GetProperty("lines").EnumerateArray().Should().OnlyContain(l => l.GetProperty("whyIds").ValueKind == JsonValueKind.Null);
            raw.Should().NotContain("\"formula\"").And.NotContain("calc:").And.NotContain("rule:").And.NotContain("total_h").And.NotContain("Folga");
            e.GetProperty("product").ValueKind.Should().Be(JsonValueKind.Object);
            e.GetProperty("specification").GetArrayLength().Should().BeGreaterThan(0);
        }

        // CA 12: nenhuma leitura leva custo, preço ou saldo.
        foreach (var raw in new[] { ownerRaw, sellerRaw, sellerReadRaw })
        {
            foreach (var forbidden in new[] { "cost", "price", "balance", "custo", "preco", "preço", "saldo", "email" })
            {
                raw.Should().NotContainEquivalentOf("\"" + forbidden, "o memorial não leva custo, preço nem dado pessoal além do nome");
            }
        }

        // "Novo memorial": quem só configura acha o configurador liberado e as perguntas, sem regra nenhuma.
        var forms = await JsonAsync(await configureOnly.GetAsync($"{Memorials}/configurators?q=MEM-"));
        forms.EnumerateArray().Select(Id).Should().Contain(b.Id);
        var formRaw = await (await configureOnly.GetAsync($"{Memorials}/configurators/{b.Id}")).Content.ReadAsStringAsync();
        JsonDocument.Parse(formRaw).RootElement.GetProperty("questions").GetArrayLength().Should().Be(2);
        formRaw.Should().NotContain("formula").And.NotContain("folga");

        // CA 36: quem só configura lê só o que salvou; o memorial de outra pessoa é 404.
        var ownersMemorial = await SaveAsync(owner, Answers(b, 1000));
        (await configureOnly.GetAsync($"{Memorials}/{Id(ownersMemorial)}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var list = await JsonAsync(await configureOnly.GetAsync($"{Memorials}?tab=all"));
        list.GetProperty("items").EnumerateArray().Select(Id).Should().Contain(Id(mine)).And.NotContain(Id(ownersMemorial));

        // CA 36: ajustar, definir produto, revisar e validar pedem configurator.approve (403 forbidden).
        foreach (var (url, payload) in new (string, object)[]
        {
            ($"{Memorials}/{Id(mine)}/lines", new { version = Version(mine), kind = "Remove", lineId = mine.GetProperty("lines")[0].GetProperty("id").GetGuid(), reason = "x" }),
            ($"{Memorials}/{Id(mine)}/product", new { version = Version(mine), itemId = b.AltFinished.Id, reason = "x" }),
            ($"{Memorials}/{Id(mine)}/validate", new { version = Version(mine) }),
        })
        {
            var denied = await configureOnly.PostAsJsonAsync(url, payload);
            denied.StatusCode.Should().Be(HttpStatusCode.Forbidden, url);
            Code(await JsonAsync(denied)).Should().Be("forbidden");
        }

        var revise = await configureOnly.SendAsync(Post($"{Memorials}/{Id(mine)}/revise", new { version = Version(mine) }));
        revise.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // CA 35: id inexistente ou de outro tenant é 404 configuration_not_found.
        var stranger = await ActorAsync(foreign, Other);
        var foreignRead = await stranger.GetAsync($"{Memorials}/{Id(ownersMemorial)}");
        foreignRead.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Code(await JsonAsync(foreignRead)).Should().Be("configuration_not_found");
        (await stranger.PostAsJsonAsync($"{Memorials}/{Id(ownersMemorial)}/cancel", new { version = Version(ownersMemorial), reason = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"{Memorials}/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Cota_de_calculo_e_semaforo_respondem_429_sem_derrubar_os_outros()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);

        await using var limited = tenancy.Factory.WithWebHostBuilder(w => w.UseSetting("Configurator:Calculate:PermitPerMinute", "2"));
        var client = await ActorAsync(main, Host, factory: limited);
        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 3; i++)
        {
            last = await CalculateAsync(client, Answers(b, 1000));
            statuses.Add(last.StatusCode);
        }

        statuses.Take(2).Should().OnlyContain(s => s == HttpStatusCode.OK);
        last!.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        Code(await JsonAsync(last)).Should().Be("configurator_calculate_rate_limited");
        (await CalculateAsync(owner, Answers(b, 1000))).StatusCode.Should().Be(HttpStatusCode.OK, "a cota é por usuário");

        await using var busy = tenancy.Factory.WithWebHostBuilder(w => w.UseSetting("Configurator:Calculation:WaitTimeout", "00:00:00.200"));
        var waiting = await ActorAsync(main, Host, factory: busy);
        var gate = busy.Services.GetRequiredService<BemAqui.Configurator.Application.ConfiguratorCalculationGate>();
        using (var first = (await gate.EnterAsync(main.Id)).Value)
        using (var second = (await gate.EnterAsync(main.Id)).Value)
        {
            var refused = await CalculateAsync(waiting, Answers(b, 1000));
            refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
            Code(await JsonAsync(refused)).Should().Be("calculation_busy");
            refused.Headers.Contains("Retry-After").Should().BeTrue();
            var save = await waiting.SendAsync(Post(Memorials, Answers(b, 1000)));
            save.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "salvar também passa pela porta");
        }

        (await CalculateAsync(waiting, Answers(b, 1000))).StatusCode.Should().Be(HttpStatusCode.OK, "liberadas as vagas, o cálculo volta");
    }

    [Fact]
    public async Task Lista_A_validar_com_pedidas_busca_por_numero_e_chips()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var plain = await SaveAsync(owner, Answers(b, 1000));
        var pending = await SaveAsync(owner, Answers(b, 4800));
        var requested = await owner.PostAsync($"{Memorials}/{Id(pending)}/request-validation", null);
        requested.StatusCode.Should().Be(HttpStatusCode.OK, await requested.Content.ReadAsStringAsync());
        var marked = await JsonAsync(requested);
        marked.GetProperty("validationRequestedAt").ValueKind.Should().Be(JsonValueKind.String);
        marked.GetProperty("validationRequestedByName").GetString().Should().NotBeNullOrEmpty();
        marked.GetProperty("status").GetString().Should().Be("Suggested", "pedir validação não muda a situação (E-5)");

        var toValidate = await JsonAsync(await owner.GetAsync($"{Memorials}?pageSize=100"));
        var rows = toValidate.GetProperty("items").EnumerateArray().ToList();
        rows.Select(Id).Should().Contain([Id(plain), Id(pending)]);
        var pendingRow = rows.Single(r => Id(r) == Id(pending));
        pendingRow.GetProperty("hasPending").GetBoolean().Should().BeTrue();
        pendingRow.GetProperty("usesUnvalidated").GetBoolean().Should().BeTrue();
        pendingRow.GetProperty("productCode").GetString().Should().Be(b.Finished.Code);
        pendingRow.GetProperty("calculatedByName").GetString().Should().NotBeNullOrEmpty();

        var onlyRequested = await JsonAsync(await owner.GetAsync($"{Memorials}?requested=true&pageSize=100"));
        onlyRequested.GetProperty("items").EnumerateArray().Select(Id).Should().Contain(Id(pending)).And.NotContain(Id(plain));
        var byNumber = await JsonAsync(await owner.GetAsync($"{Memorials}?tab=all&q={plain.GetProperty("number").GetString()}"));
        byNumber.GetProperty("items").EnumerateArray().Select(Id).Should().Equal(Id(plain));
        var validated = await JsonAsync(await owner.GetAsync($"{Memorials}?tab=validated&pageSize=100"));
        validated.GetProperty("items").EnumerateArray().Should().OnlyContain(r => r.GetProperty("status").GetString() == "Validated");
    }

    [Fact]
    public async Task Contratos_conferem_a_origem_e_com_o_modulo_desligado_leitura_vazia_e_escrita_recusada()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var answers = new Dictionary<string, JsonElement> { ["largura_mm"] = JsonSerializer.SerializeToElement(1000) };
        var (itemA, itemB) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        var (rootA, rootB) = await WithScopeAsync(main, async sp =>
        {
            var contract = sp.GetRequiredService<BemAqui.Configurator.Contracts.IProductConfigurations>();
            var a = await contract.SaveAsync(b.Id, answers, BemAqui.Configurator.Contracts.ConfigurationSource.Quote, itemA);
            var bb = await contract.SaveAsync(b.Id, answers, BemAqui.Configurator.Contracts.ConfigurationSource.Quote, itemB);
            a.IsSuccess.Should().BeTrue(a.Error?.Message);
            return (a.Value.RootId!.Value, bb.Value.RootId!.Value);
        });

        await WithScopeAsync(main, async sp =>
        {
            var contract = sp.GetRequiredService<BemAqui.Configurator.Contracts.IProductConfigurations>();
            (await contract.GetAsync(rootA, itemA)).Should().NotBeNull();
            (await contract.GetAsync(rootA, itemB)).Should().BeNull("CA 39: a origem gravada manda, não o id que o chamador passa");
            var gates = await contract.ForQuoteItemsAsync([itemA, itemB, Guid.NewGuid()]);
            gates.Keys.Should().BeEquivalentTo([itemA, itemB]);
            gates[itemA].RootId.Should().Be(rootA);
            gates[itemA].IsValidated.Should().BeFalse();
            (await contract.CancelAsync(rootA, itemB, "orçamento perdido")).Error!.Code.Should().Be("configuration_not_found");
            (await contract.CancelAsync(rootA, itemA, "orçamento perdido")).IsSuccess.Should().BeTrue();
            var calculated = await contract.CalculateAsync(b.Id, answers);
            calculated.IsSuccess.Should().BeTrue();
            JsonSerializer.Serialize(calculated.Value).Should().NotContain("why").And.NotContain("formula");

            // M5: a origem projeto não aceita o item do orçamento nem projeto solto (CFG-03d: precisa do projeto e do item do projeto); item vazio também.
            var project = await contract.SaveAsync(b.Id, answers, BemAqui.Configurator.Contracts.ConfigurationSource.Project, itemA);
            project.Error!.Code.Should().Be("validation");
            project.Error.Fields!.Keys.Should().Contain("quoteItemId");
            (await contract.SaveAsync(b.Id, answers, BemAqui.Configurator.Contracts.ConfigurationSource.Quote, Guid.Empty)).Error!.Code.Should().Be("validation");
            return true;
        });
        (await WithDbAsync(main, db => db.Configurations.CountAsync(c => c.ConfiguratorId == b.Id))).Should().Be(2, "as recusas não gravam memorial");

        // M4 (A-8): memorial salvo no módulo (sem item do orçamento) não sai pelo contrato, com qualquer item.
        var standalone = await SaveAsync(owner, Answers(b, 1000));
        (await WithScopeAsync(main, sp => sp.GetRequiredService<BemAqui.Configurator.Contracts.IProductConfigurations>().GetAsync(standalone.GetProperty("rootId").GetGuid(), itemA)))
            .Should().BeNull();
        (await WithDbAsync(main, db => db.Configurations.Where(c => c.RootId == rootA).Select(c => c.Status).SingleAsync())).ToString().Should().Be("Cancelled");

        // CA 38 (A-8): tenant sem o módulo liberado.
        await TenantsAsync();
        await WithScopeAsync(offTenant!, async sp =>
        {
            var contract = sp.GetRequiredService<BemAqui.Configurator.Contracts.IProductConfigurations>();
            (await contract.GetAsync(rootB, itemB)).Should().BeNull();
            (await contract.ForQuoteItemsAsync([itemB])).Should().BeEmpty();
            (await contract.SaveAsync(b.Id, answers, BemAqui.Configurator.Contracts.ConfigurationSource.Quote, itemB)).Error!.Code.Should().Be("module_not_released");
            (await contract.CancelAsync(rootB, itemB, "x")).Error!.Code.Should().Be("module_not_released");
            (await contract.CalculateAsync(b.Id, answers)).Error!.Code.Should().Be("module_not_released");
            return true;
        });
    }
}
