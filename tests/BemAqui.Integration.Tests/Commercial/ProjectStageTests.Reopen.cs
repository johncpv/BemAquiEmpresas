using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// EXE-03c: reabrir em cascata tudo ou nada (uma etapa travada impede todas), com o aceite e a entrega desfeitos e os títulos de volta a previsto;
/// Entrega proibida com parcela ligada; <c>project_closed</c>; idempotência; linha do tempo; pauta (pronta, atrasada, aguardando aprovação) e o atraso.
/// </summary>
public partial class ProjectStageTests
{
    private static string Reopen(Guid projectId, Guid stageId) => $"{Stages(projectId)}/{stageId}/reopen";

    private static object ReopenBody(JsonElement view, string expectedStatus, string? reason = "Cliente pediu para refazer o treinamento") =>
        new { version = Version(view), expectedStatus, reason };

    [Fact]
    public async Task Reabrir_em_cascata_e_tudo_ou_nada_desfaz_aceite_e_entrega_e_devolve_as_parcelas()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, editor) = await GroupActorAsync("view", "edit");
        var (_, approver) = await GroupActorAsync("view", "edit", "approve");
        await ServicesAsync(true);
        try
        {
            var (contractId, projectId, view) = await AllDoneAsync(owner, StageMilestones);
            var k = StageId(view, "K");
            (await StageParcelsAsync(contractId)).Where(p => p.TriggerStageCode != null).Should().OnlyContain(p => p.Status == ReceivableStatus.Open);

            // CA 3: Idempotency-Key, projects.approve, motivo (até 200) e situação vista obrigatórios.
            (await owner.PostAsJsonAsync(Reopen(projectId, k), ReopenBody(view, "Delivered"))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await editor.SendAsync(Post(Reopen(projectId, k), ReopenBody(view, "Delivered")))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await owner.SendAsync(Post(Reopen(projectId, k), ReopenBody(view, "Delivered", " ")))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.SendAsync(Post(Reopen(projectId, k), ReopenBody(view, "Delivered", new string('x', 201))))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.SendAsync(Post(Reopen(projectId, k), new { version = Version(view), reason = "Refazer" }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

            // CA 3: com o aceite vigente (A concluída), reabrir exige também projects.register_acceptance.
            (await approver.SendAsync(Post(Reopen(projectId, k), ReopenBody(view, "Delivered")))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // CA 1: tudo ou nada; T com boleto trava a cascata inteira (K também volta nada), com a lista; a prévia mostra o mesmo bloqueio.
            var tParcel = (await StageParcelsAsync(contractId)).First(p => p.TriggerStageCode == "T").Id;
            await WithDbAsync(db => db.Receivables.Where(r => r.Id == tParcel).ExecuteUpdateAsync(u => u.SetProperty(r => r.BillingSlipId, Guid.NewGuid())));
            var locked = await owner.SendAsync(Post(Reopen(projectId, k), ReopenBody(view, "Delivered")));
            locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var problem = await JsonAsync(locked);
            Code(problem).Should().Be("stage_locked");
            problem.GetProperty("blocked").EnumerateArray().Select(b => b.GetString()).Should().Equal("A etapa T: a parcela já foi recebida ou cobrada.");
            var preview = await OkAsync(await owner.GetAsync($"{Stages(projectId)}/{k}/reopen-preview"));
            preview.GetProperty("blockedCode").GetString().Should().Be("stage_locked");
            (await OkAsync(await owner.GetAsync(Stages(projectId)))).GetProperty("stages").EnumerateArray().Should().OnlyContain(s => s.GetProperty("status").GetString() == "Done");
            (await OutboxCountAsync("ProjectStageReopened", projectId.ToString())).Should().Be(0);
            await WithDbAsync(db => db.Receivables.Where(r => r.Id == tParcel).ExecuteUpdateAsync(u => u.SetProperty(r => r.BillingSlipId, (Guid?)null)));

            // Prévia sem bloqueio: K, T, G e A voltam; desfaz aceite e entrega; as três parcelas liberadas voltam a aguardar.
            preview = await OkAsync(await owner.GetAsync($"{Stages(projectId)}/{k}/reopen-preview"));
            preview.GetProperty("stages").EnumerateArray().Select(s => s.GetString()).Should().Equal("K", "T", "G", "A");
            (preview.GetProperty("revertsAcceptance").GetBoolean(), preview.GetProperty("revertsDelivery").GetBoolean()).Should().Be((true, true));
            preview.GetProperty("lines").GetArrayLength().Should().Be(3);

            // CA 2 e 3: versão velha e situação vista errada, 409. Duplo clique com a mesma Idempotency-Key: uma gravação e a mesma resposta.
            (await owner.SendAsync(Post(Reopen(projectId, k), new { version = 1u, expectedStatus = "Delivered", reason = "Refazer" }))).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await owner.SendAsync(Post(Reopen(projectId, k), ReopenBody(view, "InProgress")))).StatusCode.Should().Be(HttpStatusCode.Conflict);
            var key = Guid.NewGuid().ToString();
            HttpRequestMessage Keyed()
            {
                var request = new HttpRequestMessage(HttpMethod.Post, Reopen(projectId, k)) { Content = JsonContent.Create(ReopenBody(view, "Delivered")) };
                request.Headers.Add("Idempotency-Key", key);
                return request;
            }

            var first = await owner.SendAsync(Keyed());
            var firstBody = await first.Content.ReadAsStringAsync();
            first.StatusCode.Should().Be(HttpStatusCode.OK, firstBody);
            var replay = await owner.SendAsync(Keyed());
            (await replay.Content.ReadAsStringAsync()).Should().Be(firstBody);
            view = JsonDocument.Parse(firstBody).RootElement.Clone();

            // CA 2: K em andamento, as seguintes aguardando (checklist de T mantido); entrega e aceite desfeitos.
            Stage(view, "K").GetProperty("status").GetString().Should().Be("InProgress");
            new[] { "T", "G", "A" }.Select(c => Stage(view, c).GetProperty("status").GetString()).Should().OnlyContain(s => s == "Waiting");
            Stage(view, "T").GetProperty("checklistDone").GetInt32().Should().Be(2);
            var project = await JsonAsync(await owner.GetAsync($"/api/v1/projects/{projectId}"));
            project.GetProperty("status").GetString().Should().Be("InProgress");
            (!project.TryGetProperty("deliveredOn", out var deliveredOn) || deliveredOn.ValueKind == JsonValueKind.Null).Should().BeTrue();
            (await WithDbAsync(db => db.ProjectAcceptances.AsNoTracking().CountAsync(a => a.ProjectId == projectId && a.RevertedAt == null))).Should().Be(0);
            (await OutboxCountAsync("TechnicalAcceptanceReverted", projectId.ToString())).Should().Be(1);
            (await OutboxCountAsync("ProjectDeliveryReverted", projectId.ToString())).Should().Be(1);
            (await OutboxCountAsync("ProjectStageReopened", projectId.ToString())).Should().Be(4);

            // Finance: as parcelas de K e T voltam a previsto; o gatilho Delivered sai do registro (CA 5).
            await DrainAsync();
            (await StageParcelsAsync(contractId)).Where(p => p.TriggerStageCode != null).Should().OnlyContain(p => p.Status == ReceivableStatus.Planned && p.DueDate == null);
            (await WithDbAsync(db => db.ProjectTriggerEvents.AsNoTracking().CountAsync(t => t.ProjectId == projectId && t.Event == TriggerEvent.Delivered))).Should().Be(0);

            // CA 8: a linha do tempo mostra iniciada, concluída e reaberta com o motivo.
            var timeline = (await JsonAsync(await owner.GetAsync($"/api/v1/projects/{projectId}/timeline"))).EnumerateArray().Select(e => e.GetProperty("title").GetString()).ToList();
            timeline.Should().Contain("Etapa K Kickoff iniciada").And.Contain("Etapa G Go-live concluída")
                .And.Contain("Etapa K Kickoff reaberta: Cliente pediu para refazer o treinamento");

            // Concluir de novo: versão 2 libera K outra vez.
            view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{k}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })));
            Stage(view, "K").GetProperty("completionVersion").GetInt32().Should().Be(2);
            await DrainAsync();
            (await StageParcelsAsync(contractId)).Single(p => p.TriggerStageCode == "K").Status.Should().Be(ReceivableStatus.Open);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Entrega_com_parcela_ligada_nao_reabre_aceite_reabre_sozinho_e_projeto_encerrado_e_409()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        await ServicesAsync(true);
        try
        {
            var (contractId, projectId, view) = await AllDoneAsync(owner, ServiceMilestones);

            // CA 4: contrato com parcela de entrega (e de aceite): reabrir G, ou K (a cascata passa por G), é proibido.
            foreach (var code in new[] { "G", "K" })
            {
                var refused = await owner.SendAsync(Post(Reopen(projectId, StageId(view, code)), ReopenBody(view, "Delivered")));
                refused.StatusCode.Should().Be(HttpStatusCode.Conflict, code);
                var body = await JsonAsync(refused);
                Code(body).Should().Be(ProjectStageService.DeliveryLockedCode);
                body.GetProperty("detail").GetString().Should().Be(ProjectStageService.DeliveryLockedMessage);
            }

            // Reabrir só o Aceite: desfaz o aceite (a parcela de aceite volta a previsto); o projeto segue entregue.
            await DrainAsync();
            view = await OkAsync(await owner.SendAsync(Post(Reopen(projectId, StageId(view, "A")), ReopenBody(view, "Delivered", "Termo assinado pela pessoa errada"))));
            Stage(view, "A").GetProperty("status").GetString().Should().Be("InProgress");
            Stage(view, "G").GetProperty("status").GetString().Should().Be("Done");
            (await JsonAsync(await owner.GetAsync($"/api/v1/projects/{projectId}"))).GetProperty("status").GetString().Should().Be("Delivered");
            await DrainAsync();
            (await StageParcelsAsync(contractId)).Single(p => p.TriggerEvent == TriggerEvent.TechnicalAcceptance).Status.Should().Be(ReceivableStatus.Planned);
            (await OutboxCountAsync("ProjectDeliveryReverted", projectId.ToString())).Should().Be(0);

            // CA 3: projeto encerrado (contrato concluído): 409 project_closed, nada muda.
            await WithDbAsync(db => db.Contracts.Where(c => c.Id == contractId).ExecuteUpdateAsync(u => u.SetProperty(c => c.Status, ContractStatus.Completed)));
            await WithDbAsync(db => db.Projects.Where(p => p.Id == projectId).ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, ProjectStatus.Closed)));
            view = await OkAsync(await owner.GetAsync(Stages(projectId)));
            var closed = await owner.SendAsync(Post(Reopen(projectId, StageId(view, "G")), ReopenBody(view, "Closed")));
            closed.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Code(await JsonAsync(closed)).Should().Be(ProjectStageService.ProjectClosedCode);
            Stage(await OkAsync(await owner.GetAsync(Stages(projectId))), "G").GetProperty("status").GetString().Should().Be("Done");
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Pauta_mostra_etapa_pronta_atrasada_e_aguardando_aprovacao_e_a_lista_marca_o_atraso()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (responsibleId, responsible) = await GroupActorAsync("view", "edit");
        var (_, approver) = await GroupActorAsync("view", "approve");
        await ServicesAsync(true);
        try
        {
            var item = await ServiceItemAsync();
            await TemplateAsync(item);
            var (quoteId, quote) = await QuoteAsync(owner, "Service", item, 1m);
            var (_, projectId) = await ApproveAsync(owner, quoteId, quote);
            var number = (await JsonAsync(await owner.GetAsync($"/api/v1/projects/{projectId}"))).GetProperty("number").GetString()!;
            var late = Today.AddDays(-2);
            await WithDbAsync(db => db.ProjectServiceStages.Where(s => s.ProjectId == projectId && (s.Code == "K" || s.Code == "T"))
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.ResponsibleUserId, responsibleId)));
            await WithDbAsync(db => db.ProjectServiceStages.Where(s => s.ProjectId == projectId && s.Code == "T").ExecuteUpdateAsync(u => u.SetProperty(s => s.PlannedEnd, late)));
            await WithDbAsync(db => db.ProjectServiceStages.Where(s => s.ProjectId == projectId && s.Code == "G")
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, ProjectStageStatus.AwaitingApproval).SetProperty(s => s.PlannedEnd, Today.AddDays(1))));

            // CA 7: o responsável vê K pronta e T atrasada; quem aprova vê G aguardando aprovação; o dono (não é o responsável) não vê K.
            var mine = await StageAgendaAsync(responsible);
            mine.Should().Contain($"Etapa K Kickoff de {number} pronta para começar");
            mine.Should().Contain($"Etapa T de {number} atrasada desde {late.ToString("dd/MM", System.Globalization.CultureInfo.InvariantCulture)}");
            (await StageAgendaAsync(approver)).Should().Contain($"Etapa G Go-live de {number} aguarda aprovação");
            (await StageAgendaAsync(owner)).Should().NotContain($"Etapa K Kickoff de {number} pronta para começar");

            // CA 6: T atrasada, G em risco (fim amanhã, padrão 2 dias); o projeto aparece "Atrasado" na lista.
            var view = await OkAsync(await owner.GetAsync(Stages(projectId)));
            (Stage(view, "T").GetProperty("delay").GetString(), Stage(view, "G").GetProperty("delay").GetString(), Stage(view, "K").GetProperty("delay").GetString())
                .Should().Be(("Late", "AtRisk", "None"));
            var list = await JsonAsync(await owner.GetAsync($"/api/v1/projects?q={number}"));
            list.GetProperty("items")[0].GetProperty("stageDelay").GetString().Should().Be("Late");

            // Parâmetro: 0 a 30 com settings.edit; 31, 422.
            var parameters = await JsonAsync(await owner.GetAsync("/api/v1/commercial/parameters"));
            parameters.GetProperty("stageRiskDays").GetInt32().Should().Be(2);
            var invalid = await owner.PutAsJsonAsync("/api/v1/commercial/parameters", new
            {
                defaultPct = parameters.GetProperty("defaultPct").ValueKind == JsonValueKind.Number ? parameters.GetProperty("defaultPct").GetDecimal() : (decimal?)null,
                validityDays = parameters.GetProperty("validityDays").GetInt32(),
                stageRiskDays = 31,
            });
            invalid.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await JsonAsync(invalid)).GetProperty("errors").TryGetProperty("stageRiskDays", out _).Should().BeTrue();
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    // ----- Apoio -----

    /// <summary>Projeto de serviço com K, T, G e A concluídas pela tela (o dono conclui tudo; o aceite com quem aceitou) e o outbox drenado.</summary>
    private async Task<(Guid Contract, Guid Project, JsonElement View)> AllDoneAsync(HttpClient owner, object[] milestones)
    {
        var item = await ServiceItemAsync();
        await TemplateAsync(item);
        var (quoteId, quote) = await QuoteAsync(owner, "Service", item, 1m, milestones);
        var (contractId, projectId) = await ApproveAsync(owner, quoteId, quote);
        var view = await OkAsync(await owner.GetAsync(Stages(projectId)));
        var k = StageId(view, "K");
        var t = StageId(view, "T");
        var g = StageId(view, "G");
        var a = StageId(view, "A");
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{k}/start", new { version = Version(view), expectedStatus = "Planned" })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{k}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{t}/start", new { version = Version(view) })));
        view = await OkAsync(await owner.SendAsync(Put($"{Stages(projectId)}/{t}/checklist/1", new { result = "Done", version = Version(view) })));
        view = await OkAsync(await owner.SendAsync(Put($"{Stages(projectId)}/{t}/checklist/2", new { result = "Done", version = Version(view) })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{t}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{g}/start", new { version = Version(view) })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{g}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{a}/start", new { version = Version(view) })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{a}/complete",
            new { date = Iso(Today), version = Version(view), expectedStatus = "Delivered", acceptedByName = "Joana Prado" })));
        await DrainAsync();
        return (contractId, projectId, await OkAsync(await owner.GetAsync(Stages(projectId))));
    }

    private static async Task<List<string>> StageAgendaAsync(HttpClient client)
    {
        var agenda = await JsonAsync(await client.GetAsync("/api/v1/me/agenda?categories=" + string.Join(',',
            CommercialAgendaSourcesCodes)));
        return [.. agenda.GetProperty("items").EnumerateArray().SelectMany(i => i.GetProperty("entries").EnumerateArray()).Select(e => e.GetProperty("title").GetString()!)];
    }

    private static readonly string[] CommercialAgendaSourcesCodes =
        [ProjectsAgendaSource.StagesReady, ProjectsAgendaSource.StagesLate, ProjectsAgendaSource.StagesAwaitingApproval];
}
