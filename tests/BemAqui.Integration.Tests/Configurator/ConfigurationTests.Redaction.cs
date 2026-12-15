using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// Achados da revisão de segurança da CFG-03a: S-1 (B-1, I-2, M1) com verificação de regra pronta que usa cálculo e constante com rótulos próprios, e o
/// ciclo validar → revisar → cancelar → revisar (I-1).
/// </summary>
public partial class ConfigurationTests
{
    private const string CalcLabel = "Vão útil interno";
    private const string ConstLabel = "Folga mínima oculta";
    private const string EmptyLabel = "Constante sem cadastro";

    /// <summary>
    /// Configurador com duas verificações por regra pronta ("A é pelo menos N vezes B"): o cálculo <c>vao_util</c> contra a constante <c>folga_minima</c> (falha,
    /// alerta com a marca <c>{folga_minima}</c> na mensagem) e contra a constante <c>sem_valor</c> (não pode ser avaliada).
    /// </summary>
    private async Task<(Built Built, Guid CheckFails, Guid CheckPending)> BuildWithReadyCheckAsync(HttpClient owner, BemAqui.Platform.Domain.Tenant main)
    {
        var created = await JsonAsync(await owner.SendAsync(Post(Api, new { code = "RED-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), name = "Portão com folga", description = (string?)null, responsibilityNotice = (string?)null })));
        var (id, draft) = (created.GetProperty("id").GetGuid(), created.GetProperty("draftRevisionId").GetGuid());
        var items = await SeedItemsAsync(main, (BemAqui.Inventory.Contracts.ItemType.Finished, "Portão com folga", true), (BemAqui.Inventory.Contracts.ItemType.Component, "Perfil com folga", true));

        object Definition(Guid? q, Guid? c1, Guid? c2, Guid? v, object[] checks) => new
        {
            schemaVersion = 1,
            questions = new[]
            {
                new
                {
                    id = q, key = "largura_mm", label = "Largura", kind = "Decimal", unitLabel = "mm", isRequired = true, min = 500m, max = 6000m, options = (object?)null,
                    defaultValue = "1000", groupName = (string?)null, answeredBy = "Sales", isCommercial = false, inSpecification = true, checkOnQuality = false, helpText = (string?)null,
                },
            },
            constants = new[]
            {
                new { id = c1, key = "folga_minima", label = ConstLabel, value = (decimal?)10m, unitLabel = "mm", notes = (string?)null },
                new { id = c2, key = "sem_valor", label = EmptyLabel, value = (decimal?)null, unitLabel = "mm", notes = (string?)null },
            },
            variables = new[] { new { id = v, key = "vao_util", label = CalcLabel, ruleKind = "Free", ruleKindVersion = 1, ruleParams = new { formula = "largura_mm * 0.001" }, inSpecification = false } },
            productRule = Free($"ITEM(\"{items[0].Code}\")"),
            lines = new[] { Line(FixedItem(items[1].Id), Part("Fixed", new { quantity = 1 })) },
            checks,
            scenarios = new[] { CaseSupport.Scenario(("largura_mm", "1000")) },
        };

        var view = await JsonAsync(await owner.GetAsync(RevisionUrl(id, draft)));
        var first = await owner.PutAsJsonAsync(RevisionUrl(id, draft), new { version = Version(view), definition = Definition(null, null, null, null, []), tables = Array.Empty<object>(), removedTableIds = Array.Empty<Guid>() });
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var saved = await JsonAsync(first);
        var definition = saved.GetProperty("definition");
        Guid IdOf(string list, string key) => definition.GetProperty(list).EnumerateArray().Single(e => e.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();
        var (question, folga, empty, calc) = (IdOf("questions", "largura_mm"), IdOf("constants", "folga_minima"), IdOf("constants", "sem_valor"), IdOf("variables", "vao_util"));

        object Ready(Guid b, string severity, string message) => new
        {
            id = (Guid?)null, ruleKind = "AtLeastTimes", ruleKindVersion = 1,
            ruleParams = new { a = new { @ref = calc }, times = new { number = 1 }, b = new { @ref = b } }, severity, message,
        };

        var second = await owner.PutAsJsonAsync(RevisionUrl(id, draft), new
        {
            version = Version(saved),
            definition = Definition(question, folga, empty, calc, [Ready(folga, "Warn", "Confira a folga {folga_minima} no vão."), Ready(empty, "Warn", "Confira a folga cadastrada.")]),
            tables = Array.Empty<object>(),
            removedTableIds = Array.Empty<Guid>(),
        });
        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
        var withChecks = await JsonAsync(second);
        var checkIds = withChecks.GetProperty("definition").GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToList();
        var promotedVersion = await CaseSupport.PromoteFirstAsync(owner, RevisionUrl(id, draft), withChecks);
        var released = await owner.PostAsJsonAsync($"{RevisionUrl(id, draft)}/release", new { version = promotedVersion });
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        var b = new Built(id, draft, items[0], items[1], items[1], items[1], items[0], items[1], items[1], items[1]);
        return (b, checkIds[0], checkIds[1]);
    }

    [Fact]
    public async Task Quem_so_configura_nao_recebe_frase_rotulos_chaves_nem_ids_das_verificacoes()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var (b, failsId, pendingId) = await BuildWithReadyCheckAsync(owner, main);
        var configureOnly = await ActorAsync(main, Host, groupId: await GroupWithAsync(main, "configure"));
        var body = Answers(b, 1000);

        var calc = await CalculateAsync(configureOnly, body);
        calc.StatusCode.Should().Be(HttpStatusCode.OK, await calc.Content.ReadAsStringAsync());
        var saveResponse = await configureOnly.SendAsync(Post(Memorials, body));
        saveResponse.StatusCode.Should().Be(HttpStatusCode.Created, await saveResponse.Content.ReadAsStringAsync());
        var saveRaw = await saveResponse.Content.ReadAsStringAsync();
        var mine = JsonDocument.Parse(saveRaw).RootElement;
        var detail = await configureOnly.GetAsync($"{Memorials}/{Id(mine)}");
        var list = await configureOnly.GetAsync($"{Memorials}?tab=all");
        var raws = new Dictionary<string, string>
        {
            ["calculate"] = await calc.Content.ReadAsStringAsync(),
            ["save"] = saveRaw,
            ["detail"] = await detail.Content.ReadAsStringAsync(),
            ["list"] = await list.Content.ReadAsStringAsync(),
        };

        // B-1, I-2, M1: nem a frase da regra, nem os rótulos do cálculo e das constantes, nem as chaves, nem os ids das verificações.
        foreach (var (where, raw) in raws)
        {
            foreach (var forbidden in new[] { CalcLabel, ConstLabel, EmptyLabel, "vao_util", "folga_minima", "sem_valor", "pelo menos", failsId.ToString(), pendingId.ToString(), "A constante técnica" })
            {
                raw.Should().NotContainEquivalentOf(forbidden, $"{where} não pode levar '{forbidden}' para quem só tem configurator.configure");
            }
        }

        foreach (var where in new[] { "calculate", "save", "detail" })
        {
            var e = JsonDocument.Parse(raws[where]).RootElement;
            var checks = e.GetProperty("checks").EnumerateArray().ToList();
            checks.Should().HaveCount(2, where);
            checks.Should().OnlyContain(k => k.GetProperty("id").ValueKind == JsonValueKind.Null, "I-2: o id da verificação não sai");
            var failed = checks.Single(k => k.GetProperty("state").GetString() == "Failed");
            failed.GetProperty("label").GetString().Should().Be("Confira a folga … no vão.", "o rótulo é a mensagem do autor, sem as marcas");
            failed.GetProperty("message").GetString().Should().Be("Confira a folga 10 no vão.", "a mensagem com o valor trocado é a que o autor escreveu para a tela");
            var pending = checks.Single(k => k.GetProperty("state").GetString() == "Pending");
            pending.GetProperty("label").GetString().Should().Be("Confira a folga cadastrada.");
            pending.GetProperty("message").GetString().Should().Be("Não foi possível verificar: avise a Engenharia.");
            e.GetProperty("notes").EnumerateArray().Should().Contain(n => n.GetProperty("source").GetString() == "check" && n.GetProperty("title").GetString() == "Verificação");
            e.GetProperty("lines").EnumerateArray().Should().OnlyContain(l => l.GetProperty("scrapPct").ValueKind == JsonValueKind.Null, "M1: a perda pode revelar uma constante");
        }

        // Quem tem configurator.view vê a frase montada na leitura, os ids e o motivo do motor.
        var full = await JsonAsync(await owner.GetAsync($"{Memorials}/{Id(mine)}"));
        var fullChecks = full.GetProperty("checks").EnumerateArray().ToList();
        fullChecks.Select(k => k.GetProperty("id").GetGuid()).Should().BeEquivalentTo([failsId, pendingId]);
        fullChecks.Single(k => k.GetProperty("id").GetGuid() == failsId).GetProperty("label").GetString().Should().Contain(CalcLabel).And.Contain(ConstLabel);
        fullChecks.Single(k => k.GetProperty("id").GetGuid() == pendingId).GetProperty("message").GetString().Should().Contain("sem_valor");
        full.GetProperty("lines").EnumerateArray().Should().OnlyContain(l => l.GetProperty("scrapPct").ValueKind == JsonValueKind.Number);

        // O que fica gravado no memorial é a mensagem do autor, nunca a frase (S-1).
        (await WithDbAsync(main, db => db.ConfigurationChecks.Where(k => k.ConfigurationId == Id(mine)).Select(k => k.Label).ToListAsync()))
            .Should().BeEquivalentTo(["Confira a folga {folga_minima} no vão.", "Confira a folga cadastrada."]);

        // O contrato (outro módulo) também não leva frase, rótulo, chave nem motivo do motor, mesmo com o usuário dono.
        var itemId = Guid.CreateVersion7();
        var answers = new Dictionary<string, JsonElement> { ["largura_mm"] = JsonSerializer.SerializeToElement(1000) };
        var contractRaw = await WithScopeAsync(main, async sp =>
        {
            var contract = sp.GetRequiredService<BemAqui.Configurator.Contracts.IProductConfigurations>();
            var saved = await contract.SaveAsync(b.Id, answers, BemAqui.Configurator.Contracts.ConfigurationSource.Quote, itemId);
            saved.IsSuccess.Should().BeTrue(saved.Error?.Message);
            var read = await contract.GetAsync(saved.Value.RootId!.Value, itemId);
            var calculated = await contract.CalculateAsync(b.Id, answers);
            return JsonSerializer.Serialize(saved.Value) + JsonSerializer.Serialize(read) + JsonSerializer.Serialize(calculated.Value);
        });
        foreach (var forbidden in new[] { CalcLabel, ConstLabel, EmptyLabel, "vao_util", "folga_minima", "sem_valor", "pelo menos", "A constante técnica" })
        {
            contractRaw.Should().NotContainEquivalentOf(forbidden);
        }
    }

    [Fact]
    public async Task Revisao_cancelada_nao_trava_a_seguinte()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);

        // 1.000 mm sem pendência; a Engenharia informa a altura e valida.
        var memorial = await SaveAsync(owner, Answers(b, 1000, 2000));
        var validated = await JsonAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(memorial) }));
        validated.GetProperty("status").GetString().Should().Be("Validated", validated.ToString());

        async Task<JsonElement> ReviseAsync()
        {
            var r = await owner.SendAsync(Post($"{Memorials}/{Id(memorial)}/revise", new { version = Version(validated) }));
            r.StatusCode.Should().Be(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            return await JsonAsync(r);
        }

        // I-1: validar → revisar → cancelar → revisar dá a revisão 2 (a 1 cancelada continua no histórico), sem 409 eterno.
        var rev1 = await ReviseAsync();
        rev1.GetProperty("revision").GetInt32().Should().Be(1);
        var cancelled = await owner.PostAsJsonAsync($"{Memorials}/{Id(rev1)}/cancel", new { version = Version(rev1), reason = "Revisão aberta por engano" });
        cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        var rev2 = await ReviseAsync();
        rev2.GetProperty("revision").GetInt32().Should().Be(2);
        rev2.GetProperty("number").GetString().Should().Be(validated.GetProperty("number").GetString());
        rev2.GetProperty("status").GetString().Should().Be("Suggested");
    }
}
