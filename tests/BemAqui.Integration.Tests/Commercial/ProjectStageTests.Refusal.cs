using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Application.Documents;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// EXE-06: recusa do cliente (volta à etapa escolhida pelo núcleo do reabrir, desfaz a entrega, grava a recusa; a parcela do aceite não trava, a da entrega
/// trava; aceite vigente, 409; permissões) e o termo de aceite (PDF como arquivo do sistema, envio pela fila só ao contato do cliente, IDOR).
/// </summary>
public partial class ProjectStageTests
{
    /// <summary>Sinal 50% e o resto no aceite do cliente: sem parcela de entrega.</summary>
    private static readonly object[] AcceptanceMilestones = [Milestone("Sinal", 50m), Milestone("Aceite", 50m, "TechnicalAcceptance", 10)];

    private static string Refusal(Guid projectId) => $"/api/v1/projects/{projectId}/refusal";

    private static object RefusalBody(JsonElement view, Guid returnStageId, string? reason = "O treinamento não cobriu o módulo fiscal", DateOnly? on = null) =>
        new { version = Version(view), expectedStatus = "Delivered", returnStageId, occurredOn = Iso(on ?? Today), reason };

    [Fact]
    public async Task Recusa_volta_a_etapa_escolhida_desfaz_a_entrega_e_a_parcela_do_aceite_nao_trava()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, approver) = await GroupActorAsync("view", "edit", "approve");
        var (_, acceptor) = await GroupActorAsync("view", "register_acceptance");
        await ServicesAsync(true);
        try
        {
            var (_, projectId, view) = await DeliveredAsync(owner, AcceptanceMilestones);
            var (t, g, a) = (StageId(view, "T"), StageId(view, "G"), StageId(view, "A"));

            // CA 6: etapas de retorno = concluídas de Execução ou Entrega; sugerida, a última de Execução (T).
            var options = await OkAsync(await owner.GetAsync($"/api/v1/projects/{projectId}/refusals"));
            options.GetProperty("allowed").GetBoolean().Should().BeTrue();
            options.GetProperty("returnOptions").EnumerateArray().Select(o => o.GetProperty("code").GetString()).Should().Equal("K", "T", "G");
            options.GetProperty("suggestedStageId").GetGuid().Should().Be(t);

            // CA 8: o reabrir da EXE-03c trava a entrega (parcela no aceite); a prévia da recusa não trava e desfaz a entrega.
            Code(await JsonAsync(await owner.SendAsync(Post(Reopen(projectId, g), ReopenBody(view, "Delivered"))))).Should().Be(ProjectStageService.DeliveryLockedCode);
            var preview = await OkAsync(await owner.GetAsync($"/api/v1/projects/{projectId}/refusal-preview?returnStageId={t}"));
            preview.GetProperty("stages").EnumerateArray().Select(s => s.GetString()).Should().Equal("T", "G", "A");
            (preview.GetProperty("revertsDelivery").GetBoolean(), preview.GetProperty("revertsAcceptance").GetBoolean()).Should().Be((true, false));
            preview.GetProperty("blocked").GetArrayLength().Should().Be(0);

            // CA 7: permissões (rota: register_acceptance; serviço: approve), motivo, etapa de retorno e data.
            (await approver.SendAsync(Post(Refusal(projectId), RefusalBody(view, t)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await acceptor.SendAsync(Post(Refusal(projectId), RefusalBody(view, t)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await owner.PostAsJsonAsync(Refusal(projectId), RefusalBody(view, t))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, t, " ")))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, t, new string('x', 501))))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, t, on: Today.AddDays(1))))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, t, on: Today.AddDays(-1))))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var invalid = await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, a)));
            invalid.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await JsonAsync(invalid)).GetProperty("errors").TryGetProperty("returnStageId", out _).Should().BeTrue();
            (await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, Guid.NewGuid())))).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await WithDbAsync(db => db.ProjectRefusals.CountAsync(r => r.ProjectId == projectId))).Should().Be(0);

            // CA 6: T volta a andamento, G e A a aguardar; o projeto volta a Em execução; a recusa fica gravada; eventos do reabrir.
            view = await OkAsync(await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, t))));
            Stage(view, "T").GetProperty("status").GetString().Should().Be("InProgress");
            new[] { "G", "A" }.Select(c => Stage(view, c).GetProperty("status").GetString()).Should().OnlyContain(s => s == "Waiting");
            Stage(view, "K").GetProperty("status").GetString().Should().Be("Done");
            var project = await JsonAsync(await owner.GetAsync($"/api/v1/projects/{projectId}"));
            project.GetProperty("status").GetString().Should().Be("InProgress");
            var refusal = await WithDbAsync(db => db.ProjectRefusals.AsNoTracking().SingleAsync(r => r.ProjectId == projectId));
            (refusal.Sequence, refusal.ReturnStageCode, refusal.ReturnStageName, refusal.DeliveredOn).Should().Be((1, "T", "Treinamento", (DateOnly?)Today));
            (await OutboxCountAsync("ProjectDeliveryReverted", projectId.ToString())).Should().Be(1);
            (await OutboxCountAsync("ProjectStageReopened", projectId.ToString())).Should().Be(2);
            (await OutboxCountAsync("TechnicalAcceptanceReverted", projectId.ToString())).Should().Be(0);
            await DrainAsync();
            (await WithDbAsync(db => db.ProjectTriggerEvents.AsNoTracking().CountAsync(e => e.ProjectId == projectId && e.Event == TriggerEvent.Delivered))).Should().Be(0);

            // CA 10: linha do tempo e a lista de recusas; recusar de novo (o projeto não está mais entregue): 409.
            var timeline = (await JsonAsync(await owner.GetAsync($"/api/v1/projects/{projectId}/timeline"))).EnumerateArray().Select(e => e.GetProperty("title").GetString()).ToList();
            timeline.Should().Contain("Recusa do cliente: O treinamento não cobriu o módulo fiscal. Volta para a etapa T Treinamento");
            options = await OkAsync(await owner.GetAsync($"/api/v1/projects/{projectId}/refusals"));
            options.GetProperty("allowed").GetBoolean().Should().BeFalse();
            options.GetProperty("refusals").GetArrayLength().Should().Be(1);
            (await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, StageId(view, "K"))))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Recusa_com_parcela_de_entrega_ou_etapa_cobrada_ou_aceite_vigente_e_recusada_sem_mudar_nada()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        await ServicesAsync(true);
        try
        {
            // CA 8: parcela ligada à entrega trava (delivery_locked), como no reabrir.
            var (_, projectId, view) = await DeliveredAsync(owner, ServiceMilestones);
            var locked = await owner.SendAsync(Post(Refusal(projectId), RefusalBody(view, StageId(view, "T"))));
            locked.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Code(await JsonAsync(locked)).Should().Be(ProjectStageService.DeliveryLockedCode);

            // CA 8: a parcela da etapa T com boleto trava a volta a K (stage_locked, com a lista); nada muda.
            var (contractId, stageProject, stageView) = await DeliveredAsync(owner, StageMilestones);
            var tParcel = (await StageParcelsAsync(contractId)).First(p => p.TriggerStageCode == "T").Id;
            await WithDbAsync(db => db.Receivables.Where(r => r.Id == tParcel).ExecuteUpdateAsync(u => u.SetProperty(r => r.BillingSlipId, Guid.NewGuid())));
            var stageLocked = await owner.SendAsync(Post(Refusal(stageProject), RefusalBody(stageView, StageId(stageView, "K"))));
            stageLocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Code(await JsonAsync(stageLocked)).Should().Be(ProjectExecutionService.StageLockedCode);
            (await WithDbAsync(db => db.ProjectRefusals.CountAsync(r => r.ProjectId == stageProject))).Should().Be(0);
            (await JsonAsync(await owner.GetAsync($"/api/v1/projects/{stageProject}"))).GetProperty("status").GetString().Should().Be("Delivered");

            // CA 7: com o aceite vigente, a recusa não existe (409 refusal_not_allowed).
            var (_, acceptedProject, acceptedView) = await AllDoneAsync(owner, AcceptanceMilestones);
            var accepted = await owner.SendAsync(Post(Refusal(acceptedProject), RefusalBody(acceptedView, StageId(acceptedView, "T"))));
            accepted.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Code(await JsonAsync(accepted)).Should().Be(RefusalRules.NotAllowedCode);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Termo_de_aceite_gera_o_pdf_e_envia_pela_fila_so_ao_contato_do_cliente()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, viewer) = await GroupActorAsync("view");
        await ServicesAsync(true);
        try
        {
            var (contractId, projectId, _) = await DeliveredAsync(owner, AcceptanceMilestones);
            var term = $"/api/v1/projects/{projectId}/acceptance-term";
            var partyId = await WithDbAsync(db => db.Contracts.Where(c => c.Id == contractId).Select(c => c.PartyId).SingleAsync());
            var detail = await JsonAsync(await owner.PostAsJsonAsync($"/api/v1/parties/{partyId}/contacts", new { name = "Joana Prado", email = "joana@cliente.com", receivesBilling = true }));
            var contactId = detail.GetProperty("contacts")[0].GetProperty("id").GetGuid();
            var other = await JsonAsync(await owner.PostAsJsonAsync("/api/v1/parties", new { kind = "PJ", document = (string?)null, legalName = "Outro " + Guid.NewGuid().ToString("N")[..6], roles = new[] { "Customer" } }));
            var otherContact = (await JsonAsync(await owner.PostAsJsonAsync($"/api/v1/parties/{other.GetProperty("id").GetGuid()}/contacts", new { name = "Fora", email = "fora@outro.com", receivesBilling = false })))
                .GetProperty("contacts")[0].GetProperty("id").GetGuid();

            // CA 1 e 5: disponível, sem termos; o PDF vira arquivo do sistema do projeto; observações acima de 2.000, 422.
            var state = await OkAsync(await owner.GetAsync(term));
            (state.GetProperty("available").GetBoolean(), state.GetProperty("terms").GetArrayLength()).Should().Be((true, 0));
            (await owner.PostAsJsonAsync(term, new { notes = new string('x', 2001) })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var file = await OkAsync(await viewer.PostAsJsonAsync(term, new { notes = "Treinamento extra combinado para dezembro." }));
            file.GetProperty("fileName").GetString().Should().StartWith("TERMO-").And.EndWith("-1.pdf");
            var attachmentId = file.GetProperty("attachmentId").GetGuid();
            var stored = await WithDbAsync(db => db.Attachments.AsNoTracking().SingleAsync(x => x.Id == attachmentId));
            (stored.OwnerType, stored.OwnerId, stored.ContentType).Should().Be((AcceptanceTermService.OwnerType, projectId, "application/pdf"));
            stored.Size.Should().BeGreaterThan(1000);

            // CA 3 e 5: só quem aprova vê os contatos e os envios e envia.
            (await viewer.GetAsync($"{term}/send-draft")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await viewer.PostAsJsonAsync($"{term}/send", new { contactId, message = "Olá" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await OkAsync(await viewer.GetAsync(term))).TryGetProperty("sends", out var hidden).Should().BeTrue();
            hidden.ValueKind.Should().Be(JsonValueKind.Null);
            var draft = await OkAsync(await owner.GetAsync($"{term}/send-draft"));
            draft.GetProperty("contacts").EnumerateArray().Select(c => c.GetProperty("email").GetString()).Should().Equal("joana@cliente.com");
            draft.GetProperty("defaultContactId").GetGuid().Should().Be(contactId);

            // CA 4: contato de outro cliente (IDOR) ou id solto: 422 e nada na fila.
            foreach (var wrong in new[] { otherContact, Guid.NewGuid() })
            {
                var refused = await owner.PostAsJsonAsync($"{term}/send", new { contactId = wrong, message = "Olá" });
                refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
                (await JsonAsync(refused)).GetProperty("errors").TryGetProperty("contactId", out _).Should().BeTrue();
            }

            (await WithDbAsync(db => db.EmailLogs.CountAsync(l => l.RelatedId == projectId))).Should().Be(0);

            // CA 3: enfileira com o template, o anexo do mesmo dono e o contato do cliente.
            state = await OkAsync(await owner.PostAsJsonAsync($"{term}/send", new { notes = "Conferir o go-live.", contactId, message = "Segue o termo." }));
            var log = await WithDbAsync(db => db.EmailLogs.AsNoTracking().SingleAsync(l => l.RelatedId == projectId));
            (log.Template, log.To, log.RelatedType, log.Cc).Should().Be((AcceptanceTermService.Template, "joana@cliente.com", AcceptanceTermService.OwnerType, (string?)null));
            log.AttachmentIds.Should().HaveCount(1);
            var sentFile = await WithDbAsync(db => db.Attachments.AsNoTracking().SingleAsync(x => x.Id == log.AttachmentIds[0]));
            (sentFile.OwnerType, sentFile.OwnerId).Should().Be((AcceptanceTermService.OwnerType, projectId));
            state.GetProperty("terms").GetArrayLength().Should().Be(2);
            state.GetProperty("sends").GetArrayLength().Should().Be(1);
            (await OutboxCountAsync("EmailQueued", log.Id.ToString())).Should().Be(1);

            // CA 2: projeto inexistente no tenant (ou de outro tenant), 404 e nada gerado.
            (await owner.PostAsJsonAsync($"/api/v1/projects/{Guid.NewGuid()}/acceptance-term", new { notes = (string?)null })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    /// <summary>Projeto de serviço com K, T e G concluídas (entregue, sem aceite) e o outbox drenado.</summary>
    private async Task<(Guid Contract, Guid Project, JsonElement View)> DeliveredAsync(HttpClient owner, object[] milestones)
    {
        var item = await ServiceItemAsync();
        await TemplateAsync(item);
        var (quoteId, quote) = await QuoteAsync(owner, "Service", item, 1m, milestones);
        var (contractId, projectId) = await ApproveAsync(owner, quoteId, quote);
        var view = await OkAsync(await owner.GetAsync(Stages(projectId)));
        var (k, t, g) = (StageId(view, "K"), StageId(view, "T"), StageId(view, "G"));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{k}/start", new { version = Version(view), expectedStatus = "Planned" })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{k}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{t}/start", new { version = Version(view) })));
        view = await OkAsync(await owner.SendAsync(Put($"{Stages(projectId)}/{t}/checklist/1", new { result = "Done", version = Version(view) })));
        view = await OkAsync(await owner.SendAsync(Put($"{Stages(projectId)}/{t}/checklist/2", new { result = "NotApplicable", version = Version(view) })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{t}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })));
        view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{g}/start", new { version = Version(view) })));
        await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{g}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })));
        await DrainAsync();
        return (contractId, projectId, await OkAsync(await owner.GetAsync(Stages(projectId))));
    }
}
