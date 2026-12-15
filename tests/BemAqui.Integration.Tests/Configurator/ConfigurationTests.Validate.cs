using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Configurator.Domain.Memorials;
using FluentAssertions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-03a: recalcular, ajustar, definir produto, validar (2FA, pendências, bloqueio, concorrência), revisar e cancelar.</summary>
public partial class ConfigurationTests
{
    private static async Task<JsonElement> OkAsync(HttpResponseMessage r)
    {
        r.StatusCode.Should().Be(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return await JsonAsync(r);
    }

    private static Task<HttpResponseMessage> AdjustAsync(HttpClient c, JsonElement m, object body) => c.PostAsJsonAsync($"{Memorials}/{Id(m)}/lines", body);

    [Fact]
    public async Task Ajuste_guarda_o_calculado_exige_motivo_e_recalcular_pede_confirmacao_para_descartar()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);
        var memorial = await SaveAsync(owner, Answers(b, 1000));
        var profile = LineOf(memorial, b.Component);

        // CA 16: motivo obrigatório; quantidade > 0 e até 4 casas; item de serviço, inativo ou repetido é recusado no campo.
        async Task Refused(object body, string field)
        {
            var r = await AdjustAsync(owner, memorial, body);
            r.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await r.Content.ReadAsStringAsync());
            (await JsonAsync(r)).GetProperty("errors").TryGetProperty(field, out _).Should().BeTrue(field);
        }

        var lineId = profile.GetProperty("id").GetGuid();
        await Refused(new { version = Version(memorial), kind = "Change", lineId, itemId = b.Component.Id, quantity = 2100m, reason = " " }, "reason");
        await Refused(new { version = Version(memorial), kind = "Change", lineId, itemId = b.Component.Id, quantity = 0m, reason = "Perda maior" }, "quantity");
        await Refused(new { version = Version(memorial), kind = "Change", lineId, itemId = b.Component.Id, quantity = 1.00001m, reason = "Perda maior" }, "quantity");
        await Refused(new { version = Version(memorial), kind = "Change", lineId, itemId = b.Service.Id, quantity = 1m, reason = "Perda maior" }, "itemId");
        await Refused(new { version = Version(memorial), kind = "Change", lineId, itemId = b.Inactive.Id, quantity = 1m, reason = "Perda maior" }, "itemId");
        await Refused(new { version = Version(memorial), kind = "Add", itemId = b.Hinge.Id, quantity = 1m, reason = "Mais uma" }, "itemId");
        await Refused(new { version = Version(memorial), kind = "Remove", lineId = Guid.NewGuid(), reason = "x" }, "lineId");

        var changed = await OkAsync(await AdjustAsync(owner, memorial, new { version = Version(memorial), kind = "Change", lineId, itemId = b.Component.Id, quantity = 2100m, reason = "Perda maior no corte" }));
        var line = LineOf(changed, b.Component);
        line.GetProperty("isAdjusted").GetBoolean().Should().BeTrue();
        line.GetProperty("quantity").GetDecimal().Should().Be(2100m);
        line.GetProperty("originalQuantity").GetDecimal().Should().Be(2000m, "o calculado fica guardado (\"Calculado 2000 → Ajustado 2100\")");
        line.GetProperty("overrideReason").GetString().Should().Be("Perda maior no corte");

        // Ajustar de novo mantém o calculado original.
        var again = await OkAsync(await AdjustAsync(owner, changed, new { version = Version(changed), kind = "Change", lineId, itemId = b.Component.Id, quantity = 2200m, reason = "Perda ainda maior" }));
        LineOf(again, b.Component).GetProperty("originalQuantity").GetDecimal().Should().Be(2000m);

        // Versão velha: 409 concurrency_conflict, sem gravar (S-3).
        var stale = await AdjustAsync(owner, changed, new { version = Version(changed), kind = "Remove", lineId, reason = "Não usa" });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(stale)).Should().Be("concurrency_conflict");

        var added = await OkAsync(await AdjustAsync(owner, again, new { version = Version(again), kind = "Add", itemId = b.Spare.Id, quantity = 2m, reason = "Reserva para o cliente", group = "Ferragens" }));
        var spare = LineOf(added, b.Spare);
        spare.GetProperty("source").GetString().Should().Be("Manual");
        var hingeId = LineOf(added, b.Hinge).GetProperty("id").GetGuid();
        var removed = await OkAsync(await AdjustAsync(owner, added, new { version = Version(added), kind = "Remove", lineId = hingeId, reason = "Cliente tem as dobradiças" }));
        LineOf(removed, b.Hinge).GetProperty("isRemoved").GetBoolean().Should().BeTrue();
        removed.GetProperty("adjustmentCount").GetInt32().Should().Be(3);

        // A-5: linha não é auditada por entidade; cada ajuste é uma entrada "LineAdjusted" com antes e depois.
        var audits = await WithDbAsync(main, db => db.AuditEntries.Where(a => a.EntityId == Id(memorial).ToString()).Select(a => a.Action).ToListAsync());
        audits.Count(a => a == "LineAdjusted").Should().Be(4);
        (await WithDbAsync(main, db => db.AuditEntries.CountAsync(a => a.Entity == "ConfigurationLine"))).Should().Be(0);

        // CA 9/10: recalcular com ajustes pede confirmação (409 com a contagem); confirmado, descarta e conta na auditoria.
        var recalc = await owner.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/recalculate", new { version = Version(removed), answers = new Dictionary<string, object> { ["largura_mm"] = 1100 }, discardAdjustments = false });
        recalc.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var confirm = await JsonAsync(recalc);
        Code(confirm).Should().Be("adjustments_will_be_discarded");
        confirm.GetProperty("adjustments").GetInt32().Should().Be(3);
        var recalculated = await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/recalculate",
            new { version = Version(removed), answers = new Dictionary<string, object> { ["largura_mm"] = 1100 }, discardAdjustments = true }));
        recalculated.GetProperty("adjustmentCount").GetInt32().Should().Be(0);
        recalculated.GetProperty("number").GetString().Should().Be(memorial.GetProperty("number").GetString(), "recalcular não muda o número");
        LineOf(recalculated, b.Component).GetProperty("quantity").GetDecimal().Should().Be(2200m);
        recalculated.GetProperty("lines").EnumerateArray().Should().NotContain(l => l.GetProperty("item").GetProperty("id").GetGuid() == b.Spare.Id);
        (await WithDbAsync(main, db => db.AuditEntries.CountAsync(a => a.EntityId == Id(memorial).ToString() && a.Action == "AdjustmentsDiscarded"))).Should().Be(1);
    }

    [Fact]
    public async Task Validar_pede_2FA_recente_e_resolve_pendencias_antes()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);

        // CA 23: a rota exige 2FA recente (metadado), e a liberação de revisão também.
        var endpoints = tenancy.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        foreach (var name in new[] { "ValidateConfiguration", "ReleaseConfiguratorRevision" })
        {
            endpoints.Single(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == name).Metadata.GetMetadata<RequiresRecentTwoFactorMetadata>().Should().NotBeNull(name);
        }

        // 4.800 mm: produto definido, montante "Fora das regras" (Medir no local) e alerta acima de 3.000.
        var memorial = await SaveAsync(owner, Answers(b, 4800));
        memorial.GetProperty("hasPending").GetBoolean().Should().BeTrue();

        // CA 23: sem 2FA cadastrado e com prova vencida, 403 two_factor_required sem gravar nada.
        var approver = await GroupWithAsync(main, "view", "approve", "configure");
        var noTwoFactor = await ActorAsync(main, Host, groupId: approver, noOtp: true);
        var old = await ActorAsync(main, Host, groupId: approver, otpAt: DateTimeOffset.UtcNow.AddMinutes(-20));
        var fresh = await ActorAsync(main, Host, groupId: approver);
        foreach (var (client, enrolled) in new[] { (noTwoFactor, false), (old, true) })
        {
            var refused = await client.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(memorial) });
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var problem = await JsonAsync(refused);
            Code(problem).Should().Be("two_factor_required");
            problem.GetProperty("enrolled").GetBoolean().Should().Be(enrolled);
        }

        // CA 26: com pendência, 409 configuration_has_pending com a lista (para levar ao primeiro problema).
        var pending = await fresh.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(memorial) });
        pending.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var pendingProblem = await JsonAsync(pending);
        Code(pendingProblem).Should().Be("configuration_has_pending");
        var post = LineOf(memorial, b.Post);
        pendingProblem.GetProperty("issues").EnumerateArray().Should().Contain(i => i.GetProperty("kind").GetString() == "line" && i.GetProperty("lineId").GetGuid() == post.GetProperty("id").GetGuid());
        (await WithDbAsync(main, db => db.Configurations.Where(c => c.Id == Id(memorial)).Select(c => c.Status).SingleAsync())).Should().Be(ConfigurationStatus.Suggested);

        // A Engenharia resolve a linha "Fora das regras" com item e quantidade.
        var resolved = await OkAsync(await AdjustAsync(fresh, memorial, new { version = Version(memorial), kind = "Change", lineId = post.GetProperty("id").GetGuid(), itemId = b.Post.Id, quantity = 2150m, reason = "Medido no local" }));
        LineOf(resolved, b.Post).GetProperty("pending").GetString().Should().Be("None");
        LineOf(resolved, b.Post).GetProperty("originalPending").GetString().Should().NotBe("None");

        // CA 30: a prévia traz ajustes, estimativas, alertas, registro e a declaração.
        var preview = await OkAsync(await fresh.GetAsync($"{Memorials}/{Id(memorial)}/validation-preview"));
        preview.GetProperty("canValidate").GetBoolean().Should().BeTrue();
        preview.GetProperty("adjustments").EnumerateArray().Should().ContainSingle().Which.GetString().Should().Contain("Medido no local");
        preview.GetProperty("estimatedLabels").EnumerateArray().Select(e => e.GetString()).Should().Equal("Altura");
        preview.GetProperty("alerts").EnumerateArray().Select(e => e.GetString()).Should().Equal("Acima de 3000 pede reforço.");
        preview.GetProperty("declaration").GetString().Should().Be("Declaro que conferi este memorial. Ele não substitui o projeto nem a ART.");
        preview.GetProperty("bomMaxLines").GetInt32().Should().Be(200);

        // CA 24/25: valida com a observação; grava hash, quem e quando; sai o evento; ajustar depois é 409.
        var validated = await OkAsync(await fresh.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(resolved), notes = "Conferido com o desenho." }));
        validated.GetProperty("status").GetString().Should().Be("Validated");
        validated.GetProperty("validatedHash").GetString().Should().HaveLength(64);
        validated.GetProperty("validatedByName").GetString().Should().NotBeNullOrEmpty();
        validated.GetProperty("validationNotes").GetString().Should().Be("Conferido com o desenho.");
        (await WithDbAsync(main, db => db.OutboxMessages.Where(o => o.Type.Contains("ConfigurationValidated")).Select(o => o.Payload).ToListAsync())).Count(p => p.Contains(Id(memorial).ToString(), StringComparison.Ordinal)).Should().Be(1);
        var audit = await WithDbAsync(main, db => db.AuditEntries.Where(a => a.EntityId == Id(memorial).ToString() && a.Action == "Validated").ToListAsync());
        audit.Should().ContainSingle();

        var locked = await AdjustAsync(fresh, validated, new { version = Version(validated), kind = "Remove", lineId = post.GetProperty("id").GetGuid(), reason = "x" });
        locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(locked)).Should().Be("configuration_validated");
        Code(await JsonAsync(await fresh.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/cancel", new { version = Version(validated), reason = "x" }))).Should().Be("configuration_validated");
        Code(await JsonAsync(await fresh.PostAsJsonAsync($"{Memorials}/{Id(memorial)}/validate", new { version = Version(validated) }))).Should().Be("configuration_validated");

        // CA 27/28: revisar cria a revisão 1 em sugestão com as mesmas respostas; validada, a anterior vira substituída.
        var revised = await fresh.SendAsync(Post($"{Memorials}/{Id(memorial)}/revise", new { version = Version(validated) }));
        revised.StatusCode.Should().Be(HttpStatusCode.Created, await revised.Content.ReadAsStringAsync());
        var rev1 = await JsonAsync(revised);
        rev1.GetProperty("revision").GetInt32().Should().Be(1);
        rev1.GetProperty("number").GetString().Should().Be(validated.GetProperty("number").GetString());
        rev1.GetProperty("status").GetString().Should().Be("Suggested");
        Code(await JsonAsync(await fresh.SendAsync(Post($"{Memorials}/{Id(memorial)}/revise", new { version = Version(validated) })))).Should().Be("revision_in_progress");
        (await OkAsync(await fresh.GetAsync($"{Memorials}/{Id(memorial)}"))).GetProperty("isCurrent").GetBoolean().Should().BeTrue("o validado segue vigente enquanto a revisão é sugestão");

        var rev1Post = LineOf(rev1, b.Post);
        var rev1Fixed = await OkAsync(await AdjustAsync(fresh, rev1, new { version = Version(rev1), kind = "Change", lineId = rev1Post.GetProperty("id").GetGuid(), itemId = b.Post.Id, quantity = 2160m, reason = "Medido de novo" }));
        var rev1Validated = await OkAsync(await fresh.PostAsJsonAsync($"{Memorials}/{Id(rev1)}/validate", new { version = Version(rev1Fixed) }));
        rev1Validated.GetProperty("isCurrent").GetBoolean().Should().BeTrue();
        var first = await OkAsync(await fresh.GetAsync($"{Memorials}/{Id(memorial)}"));
        first.GetProperty("status").GetString().Should().Be("Superseded");
        first.GetProperty("isCurrent").GetBoolean().Should().BeFalse();
        first.GetProperty("validatedHash").GetString().Should().Be(validated.GetProperty("validatedHash").GetString(), "o validado não muda (imutável)");
    }

    [Fact]
    public async Task Bloqueio_produto_pendente_regras_desatualizadas_e_registro_profissional()
    {
        var (main, _) = await TenantsAsync();
        var owner = await ActorAsync(main, Host);
        var b = await BuildReleasedAsync(owner, main);

        // CA 22 (S-8): verificação de bloqueio impede validar, mesmo com ajuste.
        var blocked = await SaveAsync(owner, Answers(b, 5600));
        blocked.GetProperty("blocked").GetBoolean().Should().BeTrue();
        Code(await JsonAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(blocked)}/validate", new { version = Version(blocked) }))).Should().Be("configuration_blocked");

        // CA 19: produto "Fora das regras" acima de 5.000; a Engenharia define com motivo, só produto acabado ativo; uma vez definido, 409.
        var noProduct = await SaveAsync(owner, Answers(b, 5200));
        noProduct.GetProperty("product").GetProperty("item").ValueKind.Should().Be(JsonValueKind.Null);
        var wrongType = await owner.PostAsJsonAsync($"{Memorials}/{Id(noProduct)}/product", new { version = Version(noProduct), itemId = b.Spare.Id, reason = "Especial" });
        wrongType.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var noReason = await owner.PostAsJsonAsync($"{Memorials}/{Id(noProduct)}/product", new { version = Version(noProduct), itemId = b.AltFinished.Id, reason = "" });
        noReason.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var defined = await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(noProduct)}/product", new { version = Version(noProduct), itemId = b.AltFinished.Id, reason = "Portão especial aprovado" }));
        defined.GetProperty("product").GetProperty("item").GetProperty("id").GetGuid().Should().Be(b.AltFinished.Id);
        defined.GetProperty("product").GetProperty("definedByEngineering").GetBoolean().Should().BeTrue();
        Code(await JsonAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(noProduct)}/product", new { version = Version(defined), itemId = b.Finished.Id, reason = "Outro" }))).Should().Be("product_already_defined");

        // CA 29 (S-6): o registro profissional vem do cadastro do usuário e fica gravado na validação.
        var me = UserIds[owner];
        var register = await owner.PutAsJsonAsync($"/api/v1/identity/users/{me}/professional-register", new { professionalRegister = "CREA-SC 123456/D" });
        register.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.NoContent);
        (await owner.PutAsJsonAsync($"/api/v1/identity/users/{me}/professional-register", new { professionalRegister = new string('x', 41) })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var simple = await SaveAsync(owner, Answers(b, 1000, 2000));
        (await OkAsync(await owner.GetAsync($"{Memorials}/{Id(simple)}/validation-preview"))).GetProperty("responsibleRegister").GetString().Should().Be("CREA-SC 123456/D");

        // CA 31 (S-4): nova revisão do configurador liberada depois do cálculo: 409 configuration_rules_outdated, e o memorial aparece "Regras desatualizadas".
        var current = await OkAsync(await owner.GetAsync(RevisionUrl(b.Id, b.Revision)));
        var revise = await owner.SendAsync(Post($"{RevisionUrl(b.Id, b.Revision)}/revise", new { version = Version(current) }));
        revise.StatusCode.Should().Be(HttpStatusCode.Created, await revise.Content.ReadAsStringAsync());
        var draft = await JsonAsync(revise);
        var released = await owner.PostAsJsonAsync($"{RevisionUrl(b.Id, Id(draft))}/release", new { version = Version(draft) });
        released.StatusCode.Should().Be(HttpStatusCode.OK, await released.Content.ReadAsStringAsync());
        var outdated = await OkAsync(await owner.GetAsync($"{Memorials}/{Id(simple)}"));
        outdated.GetProperty("rulesOutdated").GetBoolean().Should().BeTrue();
        Code(await JsonAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(simple)}/validate", new { version = Version(outdated) }))).Should().Be("configuration_rules_outdated");

        // Recalcular leva para a revisão vigente e libera a validação, com o registro gravado.
        var refreshed = await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(simple)}/recalculate", new { version = Version(outdated), answers = (object?)null, discardAdjustments = false }));
        refreshed.GetProperty("rulesOutdated").GetBoolean().Should().BeFalse();
        var done = await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(simple)}/validate", new { version = Version(refreshed) }));
        done.GetProperty("responsibleRegister").GetString().Should().Be("CREA-SC 123456/D");

        // M6 (LGPD): a exportação do titular leva a cópia do registro gravada nos memoriais que ele validou (número e data); a anonimização a mantém.
        var (section, plan) = await WithScopeAsync(main, async sp =>
        {
            var provider = sp.GetServices<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider>().Single(p => p.Module == "configurator");
            var subject = new BemAqui.BuildingBlocks.Privacy.PersonalDataSubject(BemAqui.SharedKernel.PersonalDataSubjectKind.User, me, "Titular", [], UserId: me);
            var exported = await provider.ExportAsync(new BemAqui.BuildingBlocks.Privacy.PersonalDataExportContext(subject, "LGPD-TESTE", new HashSet<string>()));
            var planned = await provider.PlanAnonymizationAsync(new BemAqui.BuildingBlocks.Privacy.PersonalDataAnonymizationContext(subject, "LGPD-TESTE",
                DateOnly.FromDateTime(DateTime.UtcNow), BemAqui.BuildingBlocks.Privacy.PersonalDataRetention.Defaults, new Dictionary<string, DateOnly>()));
            return (exported, planned);
        });
        var record = section!.Blocks.Single().Records.Single(r => r.Fields.Any(f => f.Name == "Memorial" && f.Value == done.GetProperty("number").GetString()));
        record.Fields.Single(f => f.Name == "Registro profissional").Value.Should().Be("CREA-SC 123456/D");
        record.Fields.Single(f => f.Name == "Validado em").Value.Should().NotBeNullOrEmpty();
        plan!.Items.Should().OnlyContain(i => i.Action == BemAqui.BuildingBlocks.Privacy.AnonymizationAction.Keep);

        // CA 32: cancelar sugestão exige motivo; cancelado não muda mais.
        var toCancel = await SaveAsync(owner, Answers(b, 1000));
        (await owner.PostAsJsonAsync($"{Memorials}/{Id(toCancel)}/cancel", new { version = Version(toCancel), reason = "" })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var cancelled = await OkAsync(await owner.PostAsJsonAsync($"{Memorials}/{Id(toCancel)}/cancel", new { version = Version(toCancel), reason = "Cliente desistiu" }));
        cancelled.GetProperty("status").GetString().Should().Be("Cancelled");
        Code(await JsonAsync(await owner.PostAsync($"{Memorials}/{Id(toCancel)}/request-validation", null))).Should().Be("configuration_closed");
    }
}
