using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// EXE-05b: orçamento que sugere a execução. Sugestão do modelo (<c>IStageTemplates.SuggestAsync</c>), bloco "Como será executado", troca do modelo com
/// escolha explícita por marco afetado e auditoria, aprovação com revisão nova do modelo (422 <c>milestone_stage_missing</c>), mão de obra pelas etapas
/// (horas por unidade × custo-hora de hoje), cópia e revisão, e a fabricação (Konebras) sem mudança. Banco desta classe.
/// </summary>
public class QuoteExecutionTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "a.localhost";
    private const string Quotes = "/api/v1/quotes";

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static uint Version(JsonElement e) => e.GetProperty("version").GetUInt32();

    private static object Milestone(string description, decimal percent, string? triggerEvent = "Signature", string? stage = null) =>
        new { description, percent, trigger = "Event", triggerEvent, dueDate = (string?)null, daysAfterEvent = 0, triggerStageCode = stage };

    private static readonly object[] StageMilestones = [Milestone("Sinal", 20m), Milestone("Kickoff", 30m, "StageCompleted", "K"), Milestone("Treinamento", 50m, "StageCompleted", "T")];

    [Fact]
    public async Task SuggestAsync_segue_item_depois_segmento_depois_padrao_e_ignora_inativo()
    {
        var segment = StageTemplateRules.Segments[0].Code;
        var item = await ServiceItemAsync();
        var created = new List<Guid>();
        try
        {
            var tenantDefault = await TemplateAsync(null, isDefault: true);
            var segmentDefault = await TemplateAsync(null, isDefault: true, segment: segment);
            var inactive = await TemplateAsync(item, active: false);
            created.AddRange([tenantDefault, segmentDefault, inactive]);
            await using var scope = await TenantScopeAsync();
            var templates = scope.ServiceProvider.GetRequiredService<IStageTemplates>();

            (await templates.SuggestAsync([item], segment))!.Id.Should().Be(segmentDefault, "o modelo inativo do item não vale; vem o padrão do segmento");
            (await templates.SuggestAsync([item], null))!.Id.Should().Be(tenantDefault, "sem segmento, o padrão do tenant");
            // O item tem um só modelo ligado: reativado, ele vem antes do segmento.
            await WithDbAsync(db => db.StageTemplates.Where(t => t.Id == inactive).ExecuteUpdateAsync(u => u.SetProperty(t => t.IsActive, true)));
            var info = await templates.SuggestAsync([Guid.NewGuid(), item], segment);
            info!.Id.Should().Be(inactive, "o modelo ligado a um dos itens vem antes do segmento");
            info.Steps.Select(s => s.Code).Should().Equal("K", "T", "G", "A");
            info.SuggestedMilestones.Sum(m => m.Percent).Should().Be(100m);
        }
        finally
        {
            await WithDbAsync(async db =>
            {
                await db.StageTemplateItems.Where(l => created.Contains(l.TemplateId)).ExecuteDeleteAsync();
                await db.StageTemplateSteps.Where(s => created.Contains(s.TemplateId)).ExecuteDeleteAsync();
                return await db.StageTemplates.Where(t => created.Contains(t.Id)).ExecuteDeleteAsync();
            });
        }

        await using (var scope = await TenantScopeAsync())
        {
            (await scope.ServiceProvider.GetRequiredService<IStageTemplates>().SuggestAsync([item], segment)).Should().BeNull("sem nenhum modelo ativo, nulo");
        }
    }

    [Fact]
    public async Task Bloco_mostra_o_modelo_e_a_troca_exige_escolha_por_marco_afetado_com_auditoria()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        await ServicesAsync(true);
        try
        {
            var item = await ServiceItemAsync();
            var first = await TemplateAsync(item);
            var (quoteId, quote) = await QuoteAsync(owner, item, 2m, StageMilestones);

            // CA 1: tipo calculado, modelo do item, gravado ao amarrar marcos às letras; marcos sugeridos prontos para o editor.
            var view = await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}/execution"));
            view.GetProperty("kind").GetString().Should().Be("Service");
            view.GetProperty("kindReason").GetString().Should().Be("todos os itens são serviço");
            view.GetProperty("template").GetProperty("id").GetGuid().Should().Be(first);
            view.GetProperty("chosen").GetBoolean().Should().BeTrue();
            view.GetProperty("template").GetProperty("suggestedMilestones").EnumerateArray().Select(m => m.GetProperty("description").GetString())
                .Should().Equal("Na assinatura", "Ao concluir Kickoff", "Na entrega");
            (await QuoteRowAsync(quoteId)).StageTemplateId.Should().Be(first);

            // CA 3: modelo novo sem T. A prévia lista o marco afetado; trocar sem escolha (ou com etapa que não é de Execução) é recusado.
            var second = await TemplateAsync(null, codes: ["K", "X"]);
            var preview = await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}/execution/template-change/{second}"));
            var affected = preview.GetProperty("affected").EnumerateArray().ToList();
            affected.Select(a => a.GetProperty("stageCode").GetString()).Should().Equal("T");
            affected[0].GetProperty("stageName").GetString().Should().Be("Treinamento");
            var tId = affected[0].GetProperty("id").GetGuid();
            var path = $"{Quotes}/{quoteId}/execution/template";
            var refused = await owner.PutAsJsonAsync(path, new { templateId = second, choices = Array.Empty<object>(), version = Version(quote) });
            refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var problem = await JsonAsync(refused);
            Code(problem).Should().Be("milestone_remap_required");
            problem.GetProperty("affected").EnumerateArray().Select(a => a.GetString()).Should().Equal("Treinamento (etapa T)");
            var wrong = await owner.PutAsJsonAsync(path, new { templateId = second, choices = new[] { new { milestoneId = tId, action = "Stage", stageCode = "G", dueDate = (string?)null } }, version = Version(quote) });
            wrong.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await JsonAsync(wrong)).GetProperty("errors").TryGetProperty("choices[0].stageCode", out _).Should().BeTrue();
            (await QuoteRowAsync(quoteId)).StageTemplateId.Should().Be(first, "nada muda sem a escolha");

            // Com a escolha (etapa X do modelo novo), troca, grava o modelo e a revisão, e a escolha vai para a auditoria do orçamento.
            var changed = await owner.PutAsJsonAsync(path, new { templateId = second, choices = new[] { new { milestoneId = tId, action = "Stage", stageCode = "x", dueDate = (string?)null } }, version = Version(quote) });
            changed.StatusCode.Should().Be(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync());
            view = await JsonAsync(changed);
            view.GetProperty("template").GetProperty("id").GetGuid().Should().Be(second);
            var milestones = await MilestonesAsync(quoteId);
            milestones.Select(m => m.TriggerStageCode).Should().Equal(null, "K", "X");
            var row = await QuoteRowAsync(quoteId);
            (row.StageTemplateId, row.StageTemplateRevision).Should().Be((second, 1));
            var audit = await WithDbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.EntityId == tId.ToString()).OrderByDescending(a => a.At).FirstAsync());
            audit.Origin.Should().Contain("Modelo de etapas").And.Contain("Treinamento: etapa X");

            // Voltar ao primeiro modelo, removendo o marco de X: a soma cai e a aba avisa; a numeração fica contínua.
            var back = await owner.PutAsJsonAsync(path, new { templateId = first, choices = new[] { new { milestoneId = tId, action = "Remove", stageCode = (string?)null, dueDate = (string?)null } }, version = Version(view) });
            back.StatusCode.Should().Be(HttpStatusCode.OK, await back.Content.ReadAsStringAsync());
            milestones = await MilestonesAsync(quoteId);
            milestones.Select(m => (m.Sequence, m.TriggerStageCode)).Should().Equal((1, null), (2, "K"));
            (await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}/conditions"))).GetProperty("warning").GetString().Should().Contain("50%");

            // Cópia leva a escolha (CA 1).
            var copied = await owner.SendAsync(Post($"{Quotes}/{quoteId}/copy", new { partyId = (Guid?)null, contactId = (Guid?)null, siteAddressId = (Guid?)null }));
            copied.StatusCode.Should().Be(HttpStatusCode.Created, await copied.Content.ReadAsStringAsync());
            (await QuoteRowAsync((await JsonAsync(copied)).GetProperty("id").GetGuid())).StageTemplateId.Should().Be(first);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Aprovacao_com_revisao_nova_do_modelo_recusa_letra_que_sumiu_e_aprova_com_o_modelo_escolhido()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        await ServicesAsync(true);
        try
        {
            var item = await ServiceItemAsync();
            var template = await TemplateAsync(item);
            var (quoteId, quote) = await QuoteAsync(owner, item, 1m, StageMilestones);
            quote = await SendAsync(owner, quoteId);

            // Revisão nova da proposta copia a escolha (CA 1).
            var revised = await owner.SendAsync(Post($"{Quotes}/{quoteId}/revisions", new { version = Version(quote) }));
            revised.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
            var revisionId = (await JsonAsync(revised)).GetProperty("id").GetGuid();
            (await QuoteRowAsync(revisionId)).StageTemplateId.Should().Be(template);
            quote = await SendAsync(owner, revisionId);
            quoteId = revisionId;

            // CA 4: o modelo ganhou revisão sem a etapa T; a aprovação recusa com a lista e a aba.
            await WithDbAsync(async db =>
            {
                await db.StageTemplateSteps.Where(s => s.TemplateId == template && s.Code == "T").ExecuteDeleteAsync();
                return await db.StageTemplates.Where(t => t.Id == template).ExecuteUpdateAsync(u => u.SetProperty(t => t.Revision, t => t.Revision + 1));
            });
            var account = (await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}/approval"))).GetProperty("suggestedRevenueAccountId").GetGuid();
            var refused = await owner.SendAsync(Post($"{Quotes}/{quoteId}/approve", new { signedAt = Iso(Today), revenueAccountId = account, version = Version(quote) }));
            refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var problem = await JsonAsync(refused);
            Code(problem).Should().Be("milestone_stage_missing");
            problem.GetProperty("tab").GetString().Should().Be("condicoes");
            problem.GetProperty("milestoneIndex").GetInt32().Should().Be(2);
            problem.GetProperty("affected").EnumerateArray().Select(a => a.GetString()).Should().Equal("Treinamento (etapa T)");
            (await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}/execution"))).GetProperty("revisionChanged").GetBoolean().Should().BeTrue();

            // Outra revisão do modelo, com T de volta: as letras existem, aprova e o projeto copia o modelo escolhido.
            await WithDbAsync(async db =>
            {
                db.StageTemplateSteps.Add(new StageTemplateStep { TemplateId = template, Sequence = 9, Code = "T", Name = "Treinamento", Role = StageRole.Execution, StandardHoursPerUnit = 1m });
                await db.SaveChangesAsync();
                return await db.StageTemplates.Where(t => t.Id == template).ExecuteUpdateAsync(u => u.SetProperty(t => t.Revision, t => t.Revision + 1));
            });
            var approved = await owner.SendAsync(Post($"{Quotes}/{quoteId}/approve", new { signedAt = Iso(Today), revenueAccountId = account, version = Version(quote) }));
            approved.StatusCode.Should().Be(HttpStatusCode.Created, await approved.Content.ReadAsStringAsync());
            var projectId = (await JsonAsync(approved)).GetProperty("projectId").GetGuid();
            (await WithDbAsync(db => db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.StageTemplateId).SingleAsync())).Should().Be(template);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Mao_de_obra_pelas_etapas_por_unidade_com_custo_de_hoje_trava_sem_custo_e_confirma_a_troca()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        await ServicesAsync(true);
        try
        {
            var analyst = await PositionAsync(80m);
            var noCost = await PositionAsync(0m);
            var item = await ServiceItemAsync();
            var template = await TemplateAsync(item, positions: [analyst, noCost]);
            var (quoteId, quote) = await QuoteAsync(owner, item, 3m, [Milestone("Sinal", 100m)]);
            var itemId = (await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}"))).GetProperty("items")[0].GetProperty("id").GetGuid();
            var path = $"{Quotes}/{quoteId}/items/{itemId}/labor-from-stages";

            // CA 6: o cargo de T não tem custo-hora: o bloco traz o motivo e a rota recusa.
            var view = await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}/execution"));
            var blockers = view.GetProperty("laborBlockers").EnumerateArray().ToList();
            blockers.Should().ContainSingle();
            blockers[0].GetProperty("message").GetString().Should().StartWith("O cargo ").And.EndWith(" não tem custo-hora.");
            blockers[0].GetProperty("positionId").GetGuid().Should().Be(noCost);
            var blocked = await owner.SendAsync(Post(path, new { replace = false, version = Version(quote) }));
            blocked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            Code(await JsonAsync(blocked)).Should().Be("labor_blocked");

            // CA 5: com custo-hora, uma linha Labor por etapa com horas, horas por unidade × custo-hora de hoje; a quantidade do item multiplica.
            await WithDbAsync(db => db.JobPositions.Where(p => p.Id == noCost).ExecuteUpdateAsync(u => u.SetProperty(p => p.HourlyCost, 50m)));
            var filled = await owner.SendAsync(Post(path, new { replace = false, version = Version(quote) }));
            filled.StatusCode.Should().Be(HttpStatusCode.OK, await filled.Content.ReadAsStringAsync());
            var lines = await LaborAsync(itemId);
            lines.Select(l => (l.Description, l.PositionId, l.Quantity, l.UnitCost)).Should().Equal(
                ("Etapa G — Go-live", (Guid?)analyst, 0.5m, 80m), ("Etapa K — Kickoff", (Guid?)analyst, 2m, 80m), ("Etapa T — Treinamento", (Guid?)noCost, 1.5m, 50m));
            var quoteItem = await WithDbAsync(db => db.QuoteItems.AsNoTracking().SingleAsync(i => i.Id == itemId));
            quoteItem.UnitCost.Should().Be(2m * 80m + 1.5m * 50m + 0.5m * 80m);
            (await QuoteRowAsync(quoteId)).TotalCost.Should().Be(3m * quoteItem.UnitCost);

            // Já tem mão de obra: só substitui com a confirmação; as outras linhas ficam.
            quote = await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}"));
            var again = await owner.SendAsync(Post(path, new { replace = false, version = Version(quote) }));
            again.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Code(await JsonAsync(again)).Should().Be("labor_exists");
            (await owner.SendAsync(Post(path, new { replace = true, version = Version(quote) }))).StatusCode.Should().Be(HttpStatusCode.OK);
            (await LaborAsync(itemId)).Should().HaveCount(3);
            (await QuoteRowAsync(quoteId)).StageTemplateId.Should().Be(template, "a mão de obra amarra o item ao modelo");
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Fabricacao_Konebras_nao_muda_sem_bloco_sem_modelo_gravado_e_aprova_como_antes()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var item = await ServiceItemAsync();
        await TemplateAsync(item);
        var (quoteId, quote) = await QuoteAsync(owner, item, 1m, [Milestone("Sinal", 50m), Milestone("Entrega", 50m, "Delivered")]);

        // Sem o perfil Serviços (como a Konebras): o bloco não aparece, nada é gravado e as rotas novas não valem.
        var view = await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}/execution"));
        view.GetProperty("released").GetBoolean().Should().BeFalse();
        view.GetProperty("kind").GetString().Should().Be("Fabrication");
        view.GetProperty("template").ValueKind.Should().Be(JsonValueKind.Null);
        (await QuoteRowAsync(quoteId)).StageTemplateId.Should().BeNull();
        var itemId = (await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        (await owner.SendAsync(Post($"{Quotes}/{quoteId}/items/{itemId}/labor-from-stages", new { replace = false, version = Version(quote) }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await owner.PutAsJsonAsync($"{Quotes}/{quoteId}/execution/template", new { templateId = Guid.NewGuid(), choices = (object[]?)null, version = Version(quote) }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // A aprovação segue igual: projeto de fabricação, sem etapas do modelo e sem letra nos marcos.
        quote = await SendAsync(owner, quoteId);
        var account = (await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}/approval"))).GetProperty("suggestedRevenueAccountId").GetGuid();
        var approved = await owner.SendAsync(Post($"{Quotes}/{quoteId}/approve", new { signedAt = Iso(Today), revenueAccountId = account, version = Version(quote) }));
        approved.StatusCode.Should().Be(HttpStatusCode.Created, await approved.Content.ReadAsStringAsync());
        var projectId = (await JsonAsync(approved)).GetProperty("projectId").GetGuid();
        var project = await WithDbAsync(db => db.Projects.AsNoTracking().SingleAsync(p => p.Id == projectId));
        (project.ExecutionKind, project.StageTemplateId).Should().Be((ExecutionKind.Fabrication, (Guid?)null));
        (await WithDbAsync(db => db.ProjectServiceStages.CountAsync(s => s.ProjectId == projectId))).Should().Be(0);
    }

    // ----- Apoio -----

    /// <summary>Modelo direto no banco: por padrão K e T de Execução, G Entrega, A Aceite, com marcos sugeridos 30/50/20 e ligado ao item, se houver.</summary>
    private Task<Guid> TemplateAsync(Guid? itemId, bool isDefault = false, bool active = true, string? segment = null, string[]? codes = null, Guid[]? positions = null) => WithDbAsync(async db =>
    {
        var template = new StageTemplate
        {
            Name = "Implantação " + Guid.NewGuid().ToString("N")[..6], CreatedAt = DateTimeOffset.UtcNow, IsDefault = isDefault, IsActive = active, Segment = segment,
            SuggestedMilestones = [new SuggestedMilestone(30m, SuggestedMilestoneTrigger.Signature, null, 0), new SuggestedMilestone(50m, SuggestedMilestoneTrigger.StageCompleted, "K", 5),
                new SuggestedMilestone(20m, SuggestedMilestoneTrigger.Delivered, null, 0)],
        };
        db.StageTemplates.Add(template);
        if (codes is null)
        {
            db.StageTemplateSteps.AddRange(
                new StageTemplateStep { TemplateId = template.Id, Sequence = 1, Code = "K", Name = "Kickoff", Role = StageRole.Execution, StandardHoursPerUnit = 2m, PositionId = positions?[0] },
                new StageTemplateStep { TemplateId = template.Id, Sequence = 2, Code = "T", Name = "Treinamento", Role = StageRole.Execution, StandardHoursPerUnit = 1.5m, PositionId = positions?[1] },
                new StageTemplateStep { TemplateId = template.Id, Sequence = 3, Code = "G", Name = "Go-live", Role = StageRole.Delivery, StandardHoursPerUnit = 0.5m, PositionId = positions?[0] },
                new StageTemplateStep { TemplateId = template.Id, Sequence = 4, Code = "A", Name = "Aceite", Role = StageRole.Acceptance, StandardHoursPerUnit = 0m });
        }
        else
        {
            db.StageTemplateSteps.AddRange(codes.Select((c, i) => new StageTemplateStep { TemplateId = template.Id, Sequence = i + 1, Code = c, Name = "Etapa " + c, Role = StageRole.Execution, StandardHoursPerUnit = 1m }));
        }

        if (itemId is { } item)
        {
            db.StageTemplateItems.Add(new StageTemplateItem { TemplateId = template.Id, ItemId = item, CreatedAt = DateTimeOffset.UtcNow });
        }

        await db.SaveChangesAsync();
        return template.Id;
    });

    private Task<Guid> ServiceItemAsync() => WithDbAsync(async db =>
    {
        var unit = await db.Units.Select(u => u.Id).FirstAsync();
        var item = new BemAqui.Inventory.Domain.Item
        {
            Type = BemAqui.Inventory.Contracts.ItemType.Service, Code = "SRV-" + Guid.NewGuid().ToString("N")[..10], Name = "Implantação", UnitId = unit, IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Items.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    });

    private Task<Guid> PositionAsync(decimal hourlyCost) => WithDbAsync(async db =>
    {
        var position = new BemAqui.HR.Domain.JobPosition { Name = "Consultor " + Guid.NewGuid().ToString("N")[..4], MonthlyHours = 220, HourlyCost = hourlyCost, HourlyCostManual = true, IsActive = true };
        db.JobPositions.Add(position);
        await db.SaveChangesAsync();
        return position.Id;
    });

    /// <summary>Orçamento em rascunho com um item de serviço (com preço) e os marcos salvos.</summary>
    private static async Task<(Guid Id, JsonElement Quote)> QuoteAsync(HttpClient owner, Guid itemId, decimal quantity, object[] milestones)
    {
        var customer = await owner.PostAsJsonAsync("/api/v1/parties", new { kind = "PJ", document = (string?)null, legalName = "Cliente " + Guid.NewGuid().ToString("N")[..6], roles = new[] { "Customer" } });
        customer.StatusCode.Should().Be(HttpStatusCode.Created, await customer.Content.ReadAsStringAsync());
        var partyId = (await JsonAsync(customer)).GetProperty("id").GetGuid();
        var quote = await JsonAsync(await owner.SendAsync(Post(Quotes, new { partyId, contactId = (Guid?)null, siteAddressId = (Guid?)null })));
        var id = quote.GetProperty("id").GetGuid();
        var added = await owner.PostAsJsonAsync($"{Quotes}/{id}/items",
            new { kind = "Service", itemId, description = "Implantação do sistema", quantity, unitPrice = (decimal?)10_000m, resetPrice = false, version = Version(quote) });
        added.StatusCode.Should().Be(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
        quote = await JsonAsync(await owner.GetAsync($"{Quotes}/{id}"));
        var conditions = await owner.PutAsJsonAsync($"{Quotes}/{id}/conditions", new { milestones, validUntil = Iso(Today.AddDays(15)), version = Version(quote) });
        conditions.StatusCode.Should().Be(HttpStatusCode.OK, await conditions.Content.ReadAsStringAsync());
        return (id, await JsonAsync(await owner.GetAsync($"{Quotes}/{id}")));
    }

    private static async Task<JsonElement> SendAsync(HttpClient owner, Guid id)
    {
        var quote = await JsonAsync(await owner.GetAsync($"{Quotes}/{id}"));
        var sent = await owner.PostAsJsonAsync($"{Quotes}/{id}/send", new { version = Version(quote) });
        sent.StatusCode.Should().Be(HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
        return await JsonAsync(sent);
    }

    private Task<Quote> QuoteRowAsync(Guid id) => WithDbAsync(db => db.Quotes.AsNoTracking().SingleAsync(q => q.Id == id));

    private Task<List<QuoteMilestone>> MilestonesAsync(Guid quoteId) => WithDbAsync(db => db.QuoteMilestones.AsNoTracking().Where(m => m.QuoteId == quoteId).OrderBy(m => m.Sequence).ToListAsync());

    private Task<List<QuoteItemCost>> LaborAsync(Guid itemId) =>
        WithDbAsync(db => db.QuoteItemCosts.AsNoTracking().Where(c => c.QuoteItemId == itemId && c.CostType == CostType.Labor).OrderBy(c => c.Description).ToListAsync());

    private static HttpRequestMessage Post(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    private async Task<T> WithDbAsync<T>(Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await TenantScopeAsync();
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private async Task<AsyncServiceScope> TenantScopeAsync()
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<(Guid Id, HttpClient Client)> ActorAsync(string seedKey)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "x" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await TenantScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == seedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<BemAqui.BuildingBlocks.Identity.IPermissionService>().BumpAsync([id]);
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, Host, userId: id, stamp: stamp));
        return (id, client);
    }

    private async Task ServicesAsync(bool on)
    {
        await using var scope = tenancy.Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>();
        var result = on
            ? await service.ApplyProfileAsync(tenancy.TenantA.Id, BusinessProfileCatalog.Services, null, null)
            : await service.RemoveProfileAsync(tenancy.TenantA.Id, BusinessProfileCatalog.Services, null, null);
        result.IsSuccess.Should().BeTrue();
        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }
}
