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
/// CFG-01b: cadastro do configurador pela API (criar, salvar, liberar com 2FA, revisar, descartar), com Testcontainers.
/// Cobre código repetido, concorrência (inclusive só de tabela), 422, IDOR, auditoria por resumo, limite de taxa e de corpo,
/// módulo não liberado e o grupo só com "configure".
/// </summary>
public class ConfiguratorDefinitionTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "cfg-def.localhost";
    private const string Other = "cfg-def-b.localhost";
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
                tenant = await tenancy.ProvisionAsync("cfg-def", "Fábrica Configurador Def Ltda", Host);
                otherTenant = await tenancy.ProvisionAsync("cfg-def-b", "Fábrica Configurador Def B Ltda", Other);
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

    private async Task<HttpClient> ActorAsync(Tenant t, string host, string seedKey = Group.OwnerSeedKey, bool recentTwoFactor = true, WebApplicationFactory<Program>? factory = null)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(t, "c" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == seedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = (factory ?? tenancy.Factory).CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(t.Id, host, userId: id, stamp: stamp, otpAt: recentTwoFactor ? DateTimeOffset.UtcNow : null));
        return client;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static string NewCode() => "PRT-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private static async Task<(Guid Id, Guid Draft)> CreateAsync(HttpClient client, string? code = null)
    {
        var response = await client.SendAsync(Post(Api, new { code = code ?? NewCode(), name = "Portão sob medida", description = "Família de portões", responsibilityNotice = (string?)null }));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var detail = await JsonAsync(response);
        return (detail.GetProperty("id").GetGuid(), detail.GetProperty("draftRevisionId").GetGuid());
    }

    private static object Question(string key = "largura_mm", string label = "Largura", string kind = "Decimal") => new
    {
        id = (Guid?)null, key, label, kind, unitLabel = "mm", isRequired = true, min = 500m, max = 6000m, options = (object?)null, defaultValue = (string?)null,
        groupName = (string?)null, answeredBy = "Sales", isCommercial = false, inSpecification = true, checkOnQuality = false, helpText = (string?)null,
    };

    private static object Constant(string key = "perda_pct", decimal? value = 5m) => new { id = (Guid?)null, key, label = "Perda", value, unitLabel = "%", notes = (string?)null };

    private static object RangeTable(string key = "perfis") => new
    {
        id = (Guid?)null, version = (uint?)null, key, name = "Perfis", kind = "Range", notes = (string?)null,
        columns = new object[]
        {
            new { id = (Guid?)null, key = "ate", label = "Até", kind = "Number", role = "Upto", unitLabel = "mm" },
            new { id = (Guid?)null, key = "peso", label = "Peso", kind = "Number", role = "Value", unitLabel = "kg" },
        },
        rows = new[] { new[] { "1000", "5" }, new[] { "2000", "9" } },
    };

    private static object Save(uint version, object[]? questions = null, object[]? constants = null, object[]? tables = null, Guid[]? removed = null, object? product = null, object[]? lines = null, object[]? scenarios = null) => new
    {
        version,
        definition = new { schemaVersion = 1, questions = questions ?? [], constants = constants ?? [], productRule = product, lines = lines ?? [], scenarios = scenarios ?? [] },
        tables = tables ?? [],
        removedTableIds = removed ?? [],
    };

    private static object FixedItemRule(Guid item) => new { ruleKind = "FixedItem", ruleKindVersion = 1, ruleParams = new { item = new { item } } };

    private Task<(Guid Finished, Guid Component)> SeedItemsAsync(Tenant t) => WithDbAsync(t, async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        BemAqui.Inventory.Domain.Item Make(BemAqui.Inventory.Contracts.ItemType type) => new()
        {
            Type = type, Code = "CFG2-" + Guid.NewGuid().ToString("N")[..10], Name = "Item CFG-02a", UnitId = unit, Ncm = "84313110", IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
        };
        var a = Make(BemAqui.Inventory.Contracts.ItemType.Finished);
        var b = Make(BemAqui.Inventory.Contracts.ItemType.Component);
        db.Items.AddRange(a, b);
        await db.SaveChangesAsync();
        return (a.Id, b.Id);
    });

    private static string RevisionUrl(Guid id, Guid revision) => $"{Api}/{id}/revisions/{revision}";

    private static uint Version(JsonElement e) => e.GetProperty("version").GetUInt32();

    private async Task<T> WithDbAsync<T>(Tenant t, Func<TenantDbContext, Task<T>> action)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(t.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    [Fact]
    public async Task Cria_lista_altera_e_recusa_codigo_repetido()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var code = NewCode();
        var (id, _) = await CreateAsync(owner, code);

        var again = await owner.SendAsync(Post(Api, new { code, name = "Outro", description = (string?)null, responsibilityNotice = (string?)null }));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(again)).Should().Be("configurator_code_exists");

        var invalid = await owner.SendAsync(Post(Api, new { code = "minusculo", name = "X", description = (string?)null, responsibilityNotice = (string?)null }));
        invalid.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var list = await JsonAsync(await owner.GetAsync($"{Api}?q={code}"));
        list.GetProperty("items").GetArrayLength().Should().Be(1);
        list.GetProperty("items")[0].GetProperty("draftRevision").GetInt32().Should().Be(0);

        var detail = await JsonAsync(await owner.GetAsync($"{Api}/{id}"));
        detail.GetProperty("responsibilityNotice").GetString().Should().NotBeNullOrWhiteSpace("o aviso padrão é sugerido");
        var put = await owner.PutAsJsonAsync($"{Api}/{id}", new { name = "Portão sob medida v2", description = "x", responsibilityNotice = detail.GetProperty("responsibilityNotice").GetString(), version = Version(detail) });
        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        var stale = await owner.PutAsJsonAsync($"{Api}/{id}", new { name = "Velho", description = "x", responsibilityNotice = "a", version = Version(detail) });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(stale)).Should().Be("concurrency_conflict");
    }

    [Fact]
    public async Task Salva_atribui_ids_estaveis_e_recusa_conflito_inclusive_so_de_tabela()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));

        var saved = await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(view), [Question()], [Constant()], [RangeTable()]));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var after = await JsonAsync(saved);
        var questionId = after.GetProperty("definition").GetProperty("questions")[0].GetProperty("id").GetGuid();
        questionId.Should().NotBeEmpty();
        var table = after.GetProperty("tables")[0];
        table.GetProperty("id").GetGuid().Should().NotBeEmpty();
        table.GetProperty("columns")[0].GetProperty("id").GetGuid().Should().NotBeEmpty();

        // Salvar com a versão antiga: 409.
        var stale = await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(view), [Question()]));
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(stale)).Should().Be("concurrency_conflict");

        // Mudança só na tabela, lida com a versão da tabela: passa; repetida com a versão velha da tabela: 409.
        var changed = new
        {
            id = table.GetProperty("id").GetGuid(), version = Version(table), key = "perfis", name = "Perfis", kind = "Range", notes = (string?)null,
            columns = table.GetProperty("columns").Deserialize<object>(),
            rows = new[] { new[] { "1000", "6" }, new[] { "2000", "9" } },
        };
        var def = after.GetProperty("definition").Deserialize<object>();
        var ok = await owner.PutAsJsonAsync(RevisionUrl(id, rev), new { version = Version(after), definition = def, tables = new[] { changed }, removedTableIds = Array.Empty<Guid>() });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        var again = await owner.PutAsJsonAsync(RevisionUrl(id, rev), new { version = Version(await JsonAsync(ok)), definition = def, tables = new[] { changed }, removedTableIds = Array.Empty<Guid>() });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict, "a versão da tabela já avançou");

        // Id desconhecido de pergunta: 422.
        var current = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var foreign = new { id = (Guid?)Guid.NewGuid(), key = "x", label = "X", kind = "Decimal", unitLabel = "mm", isRequired = false, min = (decimal?)null, max = (decimal?)null, options = (object?)null, defaultValue = (string?)null, groupName = (string?)null, answeredBy = "Sales", isCommercial = false, inSpecification = true, checkOnQuality = false, helpText = (string?)null };
        var unknown = await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(current), [foreign]));
        unknown.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Regras_do_documento_voltam_422_no_campo()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var v = Version(view);

        async Task<JsonElement> Refuse(object body)
        {
            var r = await owner.PutAsJsonAsync(RevisionUrl(id, rev), body);
            r.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await r.Content.ReadAsStringAsync());
            return await JsonAsync(r);
        }

        (await Refuse(Save(v, [Question(), Question()]))).ToString().Should().Contain("questions[1]");
        (await Refuse(Save(v, [Question(key: "a b")]))).ToString().Should().Contain("questions[0].key");
        (await Refuse(Save(v, [Question("tipo", "Tipo", "Option")]))).ToString().Should().Contain("questions[0]");
        (await Refuse(Save(v, [Question(label: "com \"aspas\"")]))).ToString().Should().Contain("questions[0].label");
        (await Refuse(Save(v, [Question()], [Constant(key: "largura_mm")]))).ToString().Should().Contain("constants[0].key");
        var badRange = RangeTable();
        var dup = new { id = (Guid?)null, version = (uint?)null, key = "perfis", name = "Perfis", kind = "Range", notes = (string?)null, columns = ((dynamic)badRange).columns, rows = new[] { new[] { "2000", "9" }, new[] { "1000", "5" } } };
        (await Refuse(Save(v, tables: [dup]))).ToString().Should().Contain("tables[0]");
    }

    [Fact]
    public async Task Libera_so_com_2FA_recente_grava_hash_e_evento_e_a_revisao_nova_preserva_ids()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var noProof = await ActorAsync(main, Host, recentTwoFactor: false);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var (finished, component) = await SeedItemsAsync(main);
        var saved = await JsonAsync(await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(view), [Question()], [Constant()], [RangeTable()],
            product: FixedItemRule(finished), lines: [new { id = (Guid?)null, item = FixedItemRule(component), quantity = new { ruleKind = "Fixed", ruleKindVersion = 1, ruleParams = new { quantity = 4 } } }],
            scenarios: [CaseSupport.Scenario(("largura_mm", "1000"))])));
        saved.TryGetProperty("definition", out _).Should().BeTrue(saved.ToString());
        var promotedVersion = await CaseSupport.PromoteFirstAsync(owner, RevisionUrl(id, rev), saved);

        var preview = await JsonAsync(await owner.GetAsync($"{RevisionUrl(id, rev)}/release-preview"));
        preview.GetProperty("canRelease").GetBoolean().Should().BeTrue(preview.ToString());
        preview.GetProperty("constantsToValidate").GetInt32().Should().Be(1);

        var refused = await noProof.PostAsJsonAsync($"{RevisionUrl(id, rev)}/release", new { version = Version(saved) });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(refused)).Should().Be("two_factor_required");
        (await WithDbAsync(main, db => db.ConfiguratorRevisions.Where(r => r.Id == rev).Select(r => r.Status).SingleAsync())).ToString().Should().Be("Draft");

        var released = await owner.PostAsJsonAsync($"{RevisionUrl(id, rev)}/release", new { version = promotedVersion });
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        var done = await JsonAsync(released);
        done.GetProperty("status").GetString().Should().Be("Released");
        done.GetProperty("definitionHash").GetString().Should().HaveLength(64);
        (await WithDbAsync(main, db => db.OutboxMessages.CountAsync(m => m.Type.Contains("ConfiguratorRevisionReleased")))).Should().BeGreaterThan(0);

        // Liberada não salva (409) e Revisar abre o rascunho com os mesmos ids.
        (await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(done), [Question()]))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var revised = await owner.SendAsync(Post($"{RevisionUrl(id, rev)}/revise", new { version = Version(done) }));
        revised.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        var draft = await JsonAsync(revised);
        draft.GetProperty("revision").GetInt32().Should().Be(1);
        draft.GetProperty("definition").GetProperty("questions")[0].GetProperty("id").GetGuid()
            .Should().Be(saved.GetProperty("definition").GetProperty("questions")[0].GetProperty("id").GetGuid());
        draft.GetProperty("tables")[0].GetProperty("id").GetGuid().Should().Be(saved.GetProperty("tables")[0].GetProperty("id").GetGuid());

        // Descartar o rascunho da rev. 1 mantém a liberada.
        var draftId = draft.GetProperty("id").GetGuid();
        var discarded = await owner.PostAsJsonAsync($"{RevisionUrl(id, draftId)}/discard", new { version = Version(draft) });
        discarded.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.NoContent);
        (await owner.GetAsync(RevisionUrl(id, rev))).StatusCode.Should().Be(HttpStatusCode.OK);
        var current = await JsonAsync(await owner.GetAsync($"{Api}/{id}"));
        (await owner.DeleteAsync($"{Api}/{id}?version={Version(current)}")).StatusCode.Should().Be(HttpStatusCode.Conflict, "com revisão liberada só inativa");

        // O aviso aceito fica copiado na revisão liberada e não muda quando o cabeçalho muda depois.
        var accepted = await WithDbAsync(main, db => db.ConfiguratorRevisions.Where(r => r.Id == rev).Select(r => r.ResponsibilityNoticeAccepted).SingleAsync());
        accepted.Should().Be(current.GetProperty("responsibilityNotice").GetString());
        (await owner.PutAsJsonAsync($"{Api}/{id}", new { name = "Portão", description = "x", responsibilityNotice = "Aviso novo", version = Version(current) })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await WithDbAsync(main, db => db.ConfiguratorRevisions.Where(r => r.Id == rev).Select(r => r.ResponsibilityNoticeAccepted).SingleAsync())).Should().Be(accepted);
    }

    [Fact]
    public async Task Marcar_como_validado_e_voltar_a_validar_quando_o_valor_muda()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var saved = await JsonAsync(await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(view), constants: [Constant()])));
        var constant = saved.GetProperty("definition").GetProperty("constants")[0];
        constant.GetProperty("validationStatus").GetString().Should().Be("ToValidate");

        var validated = await owner.PostAsJsonAsync($"{RevisionUrl(id, rev)}/constants/validate", new { version = Version(saved), constantIds = new[] { constant.GetProperty("id").GetGuid() } });
        validated.StatusCode.Should().Be(HttpStatusCode.OK, await validated.Content.ReadAsStringAsync());
        var after = await JsonAsync(validated);
        after.GetProperty("definition").GetProperty("constants")[0].GetProperty("validationStatus").GetString().Should().Be("Validated");

        var edited = new { id = (Guid?)constant.GetProperty("id").GetGuid(), key = "perda_pct", label = "Perda", value = (decimal?)6m, unitLabel = "%", notes = (string?)null };
        var back = await JsonAsync(await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(after), constants: [edited])));
        back.GetProperty("definition").GetProperty("constants")[0].GetProperty("validationStatus").GetString().Should().Be("ToValidate");
    }

    [Fact]
    public async Task Regra_quebrada_grava_Com_erro_e_excluir_calculo_em_uso_pede_confirmacao()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var (finished, component) = await SeedItemsAsync(main);
        var area = new { id = (Guid?)null, key = "area", label = "Área", ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula = "largura_mm * 2" }, inSpecification = false };
        var usesArea = new { id = (Guid?)null, item = FixedItemRule(component), quantity = new { ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula = "area" } } };
        var body = new
        {
            version = Version(view),
            definition = new { schemaVersion = 1, questions = new[] { Question() }, constants = Array.Empty<object>(), productRule = FixedItemRule(finished), variables = new[] { area }, lines = new[] { usesArea } },
            tables = Array.Empty<object>(), removedTableIds = Array.Empty<Guid>(),
        };
        var saved = await JsonAsync(await owner.PutAsJsonAsync(RevisionUrl(id, rev), body));
        var variable = saved.GetProperty("definition").GetProperty("variables")[0];
        variable.GetProperty("formula").GetString().Should().NotBeNullOrWhiteSpace();
        variable.GetProperty("phrase").GetString().Should().NotBeNull();
        saved.GetProperty("insights").GetProperty("usage").GetArrayLength().Should().BeGreaterThan(0);
        var variableId = variable.GetProperty("id").GetGuid();

        var refused = await owner.PostAsJsonAsync($"{RevisionUrl(id, rev)}/variables/{variableId}/delete", new { version = Version(saved), confirmUse = false });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Code(await JsonAsync(refused)).Should().Be("in_use");

        var deleted = await owner.PostAsJsonAsync($"{RevisionUrl(id, rev)}/variables/{variableId}/delete", new { version = Version(saved), confirmUse = true });
        deleted.StatusCode.Should().Be(HttpStatusCode.OK, await deleted.Content.ReadAsStringAsync());
        var after = await JsonAsync(deleted);
        after.GetProperty("definition").GetProperty("variables").GetArrayLength().Should().Be(0);
        after.GetProperty("definition").GetProperty("lines")[0].GetProperty("quantity").GetProperty("issues").GetArrayLength().Should().BeGreaterThan(0, "a regra que usava o cálculo fica Com erro");

        var preview = await JsonAsync(await owner.GetAsync($"{RevisionUrl(id, rev)}/release-preview"));
        preview.GetProperty("canRelease").GetBoolean().Should().BeFalse();
        preview.GetProperty("findings").GetArrayLength().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Outro_tenant_e_outro_configurador_dao_404_e_a_auditoria_e_por_resumo()
    {
        var (main, foreign) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var stranger = await ActorAsync(foreign, Other);
        var (id, rev) = await CreateAsync(owner);
        var (otherId, otherRev) = await CreateAsync(owner);

        (await stranger.GetAsync($"{Api}/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await stranger.GetAsync(RevisionUrl(id, rev))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync(RevisionUrl(id, otherRev))).StatusCode.Should().Be(HttpStatusCode.NotFound, "revisão de outro configurador");
        (await owner.GetAsync(RevisionUrl(otherId, rev))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        (await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(view), [Question()], [Constant()], [RangeTable()]))).StatusCode.Should().Be(HttpStatusCode.OK);

        var audit = await WithDbAsync(main, db => db.AuditEntries.Where(a => a.Entity == "ConfiguratorRevision" && a.EntityId == rev.ToString()).Select(a => a.Changes).ToListAsync());
        audit.Should().NotBeEmpty();
        audit.Should().OnlyContain(c => !c.Contains("largura_mm", StringComparison.Ordinal), "o documento inteiro nunca vai para a auditoria");
    }

    [Fact]
    public async Task Corpo_acima_de_2MB_da_413()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var big = new string('a', 2 * 1024 * 1024 + 10);
        var response = await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(view), [Question(label: big)]));
        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Limite_de_taxa_do_salvar_responde_429_com_Retry_After()
    {
        var (main, _) = await TenantsAsync();
        await using var limited = tenancy.Factory.WithWebHostBuilder(b => b.UseSetting("Configurator:Save:PermitPerMinute", "2"));
        var owner = await ActorAsync(main, Host, factory: limited);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var version = Version(view);
        var statuses = new List<HttpStatusCode>();
        HttpResponseMessage? last = null;
        for (var i = 0; i < 4; i++)
        {
            last = await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(version, [Question()]));
            statuses.Add(last.StatusCode);
            if (last.StatusCode == HttpStatusCode.OK)
            {
                version = Version(await JsonAsync(last));
            }
        }

        statuses.Should().Contain(HttpStatusCode.TooManyRequests);
        last!.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        last.Headers.Contains("Retry-After").Should().BeTrue();
    }

    [Fact]
    public async Task Excluir_calculo_tem_teto_de_corpo_de_4KB_e_divide_a_cota_de_taxa_com_o_salvar()
    {
        var (main, _) = await TenantsAsync();
        await using var limited = tenancy.Factory.WithWebHostBuilder(b => b.UseSetting("Configurator:Save:PermitPerMinute", "3"));
        var owner = await ActorAsync(main, Host, factory: limited);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var url = $"{RevisionUrl(id, rev)}/variables/{Guid.NewGuid()}/delete";

        var big = await owner.PostAsJsonAsync(url, new { version = Version(view), confirmUse = true, lixo = new string('a', 5 * 1024) });
        big.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge, "corpo acima de 4 KB");

        // A cota é uma só para salvar e excluir (3 por minuto aqui): o 413, o salvar e a primeira exclusão a gastam; a segunda exclusão já vem como 429.
        var saved = await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(view), [Question()]));
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        var first = await owner.PostAsJsonAsync(url, new { version = Version(await JsonAsync(saved)), confirmUse = true });
        first.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        var second = await owner.PostAsJsonAsync(url, new { version = Version(view), confirmUse = true });
        second.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Grupo_so_com_configure_nao_acessa_as_rotas_do_cadastro()
    {
        var (main, _) = await TenantsAsync();
        Guid groupId;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync((await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(main.Id))!))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var group = new Group { Name = "Só configurar " + Guid.NewGuid().ToString("N")[..6] };
            db.Groups.Add(group);
            db.GroupModules.Add(new GroupModule { GroupId = group.Id, ModuleCode = "configurator", Enabled = true });
            db.GroupPermissions.Add(new GroupGrant { GroupId = group.Id, ModuleCode = "configurator", Action = "configure" });
            await db.SaveChangesAsync();
            groupId = group.Id;
        }

        var (id, stamp) = await tenancy.SeedUserAsync(main, "q" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync((await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(main.Id))!))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(main.Id, Host, userId: id, stamp: stamp, otpAt: DateTimeOffset.UtcNow));
        var response = await client.GetAsync(Api);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(response)).Should().Be("forbidden");
    }

    [Fact]
    public async Task Modulo_nao_liberado_responde_403_module_not_released()
    {
        var plain = await tenancy.ProvisionAsync("cfg-def-off", "Fábrica Configurador Off Ltda", "cfg-def-off.localhost");
        var owner = await ActorAsync(plain, "cfg-def-off.localhost");
        var response = await owner.GetAsync(Api);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(response)).Should().Be("module_not_released");
    }

    [Fact]
    public async Task Limite_de_taxa_nao_se_contorna_variando_o_formato_do_guid_na_rota()
    {
        var (main, _) = await TenantsAsync();
        await using var limited = tenancy.Factory.WithWebHostBuilder(b => b.UseSetting("Configurator:Save:PermitPerMinute", "2"));
        var owner = await ActorAsync(main, Host, factory: limited);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var urls = new[] { RevisionUrl(id, rev), $"{Api}/{id:N}/revisions/{rev:N}", $"{Api}/{id.ToString().ToUpperInvariant()}/revisions/{rev}", $"{Api}/{id}/revisions/{rev:N}" };
        var statuses = new List<HttpStatusCode>();
        foreach (var url in urls)
        {
            statuses.Add((await owner.PutAsJsonAsync(url, Save(Version(view), [Question()]))).StatusCode);
        }

        statuses.Should().Contain(HttpStatusCode.TooManyRequests, "as quatro grafias da mesma rota dividem a mesma partição");
    }

    [Fact]
    public async Task Tabela_em_tabelas_e_em_removidas_ao_mesmo_tempo_da_422()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (id, rev) = await CreateAsync(owner);
        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, rev)));
        var saved = await JsonAsync(await owner.PutAsJsonAsync(RevisionUrl(id, rev), Save(Version(view), [Question()], tables: [RangeTable()])));
        var table = saved.GetProperty("tables")[0];
        var tableId = table.GetProperty("id").GetGuid();
        var body = new
        {
            version = Version(saved),
            definition = new { schemaVersion = 1, questions = new[] { Question() }, constants = Array.Empty<object>() },
            tables = new[] { table },
            removedTableIds = new[] { tableId },
        };
        var response = await owner.PutAsJsonAsync(RevisionUrl(id, rev), body);
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Inativar_ativar_e_excluir_conferem_a_versao_aberta_e_ativar_pede_delete()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (id, _) = await CreateAsync(owner);
        var detail = await JsonAsync(await owner.GetAsync($"{Api}/{id}"));
        var version = Version(detail);

        var stale = await owner.PostAsJsonAsync($"{Api}/{id}/inactivate", new { version = version + 5 });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(stale)).Should().Be("concurrency_conflict");
        (await owner.DeleteAsync($"{Api}/{id}?version={version + 5}")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var inactivated = await owner.PostAsJsonAsync($"{Api}/{id}/inactivate", new { version });
        inactivated.StatusCode.Should().Be(HttpStatusCode.OK, await inactivated.Content.ReadAsStringAsync());
        var after = await JsonAsync(inactivated);
        (await owner.PostAsJsonAsync($"{Api}/{id}/activate", new { version })).StatusCode.Should().Be(HttpStatusCode.Conflict, "a versão aberta ficou velha");
        (await owner.PostAsJsonAsync($"{Api}/{id}/activate", new { version = Version(after) })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Busca_exige_termo_minimo_e_resolve_codigos_em_lote_com_teto()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var code = "CFG-" + Guid.NewGuid().ToString("N")[..8];
        var inactive = "CFG-I" + Guid.NewGuid().ToString("N")[..8];
        await WithDbAsync(main, async db =>
        {
            var unit = await db.Units.Select(u => u.Id).FirstAsync();
            foreach (var (c, active) in new[] { (code, true), (inactive, false) })
            {
                db.Items.Add(new BemAqui.Inventory.Domain.Item { Type = BemAqui.Inventory.Contracts.ItemType.Merchandise, Code = c, Name = "Chapa " + c, UnitId = unit, IsActive = active, CreatedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
            return 0;
        });

        (await JsonAsync(await owner.GetAsync("/api/v1/configurator/items?q=C"))).GetArrayLength().Should().Be(0, "termo de 1 caractere não busca");
        (await JsonAsync(await owner.GetAsync("/api/v1/configurator/items?q=" + code))).GetArrayLength().Should().Be(1);

        var resolved = await owner.PostAsJsonAsync("/api/v1/configurator/items/resolve", new { codes = new[] { code, inactive, "NAO-EXISTE-1", code } });
        resolved.StatusCode.Should().Be(HttpStatusCode.OK, await resolved.Content.ReadAsStringAsync());
        var list = await JsonAsync(resolved);
        list.GetArrayLength().Should().Be(1, "só o item ativo que existe volta");
        list[0].GetProperty("code").GetString().Should().Be(code);

        var tooMany = await owner.PostAsJsonAsync("/api/v1/configurator/items/resolve", new { codes = Enumerable.Range(0, 101).Select(n => "X-" + n).ToArray() });
        tooMany.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }
}
