using System.Net;
using System.Net.Http.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// EXE-05a: marco "ao concluir a etapa" de ponta a ponta (validação no orçamento e na aprovação, snapshot, guarda das etapas, liberação pela letra em
/// qualquer ordem, evento velho, reabertura tudo ou nada com notificação, registro antes do contrato e do aditivo, índice novo, dois tenants e a
/// fabricação sem mudança).
/// </summary>
public partial class ProjectStageTests
{
    private static object StageMilestone(string description, decimal percent, string? code, int days = 0) =>
        new { description, percent, trigger = "Event", triggerEvent = "StageCompleted", dueDate = (string?)null, daysAfterEvent = days, triggerStageCode = code };

    /// <summary>Sinal 20%, K (+5 dias) 30%, T em duas parcelas de 25% e aceite fora (o modelo tem Aceite, mas o marco não é exigido).</summary>
    private static readonly object[] StageMilestones =
        [Milestone("Sinal", 20m), StageMilestone("Kickoff", 30m, "K", 5), StageMilestone("Treinamento 1", 25m, "T"), StageMilestone("Treinamento 2", 25m, "T")];

    [Fact]
    public async Task Marco_por_etapa_valida_libera_pela_letra_em_qualquer_ordem_e_desfaz_tudo_ou_nada()
    {
        var (ownerId, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (_, editor) = await GroupActorAsync("view", "edit");
        await ServicesAsync(true);
        try
        {
            var item = await ServiceItemAsync();
            await TemplateAsync(item);
            var (quoteId, quote) = await QuoteAsync(owner, "Service", item, 1m);

            // CA 2: só etapa de Execução do modelo; G é Entrega (gatilho próprio), Z não existe, sem letra pede a etapa. 422 no campo da linha.
            foreach (var (code, field) in new[] { ("G", "milestones[1].triggerStageCode"), ("Z", "milestones[1].triggerStageCode"), ((string?)null, "milestones[1].triggerStageCode") })
            {
                var refused = await owner.PutAsJsonAsync($"{Quotes}/{quoteId}/conditions", new { milestones = new[] { Milestone("Sinal", 50m), StageMilestone("Etapa", 50m, code) }, version = Version(quote) });
                refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, code);
                (await JsonAsync(refused)).GetProperty("errors").TryGetProperty(field, out _).Should().BeTrue(code);
            }

            var saved = await owner.PutAsJsonAsync($"{Quotes}/{quoteId}/conditions", new { milestones = StageMilestones, version = Version(quote) });
            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
            var conditions = await JsonAsync(saved);
            conditions.GetProperty("milestones")[1].GetProperty("triggerStageName").GetString().Should().Be("Kickoff");
            conditions.GetProperty("stages").EnumerateArray().Select(s => s.GetProperty("code").GetString()).Should().Equal("K", "T", "G", "A");
            quote = await JsonAsync(await owner.GetAsync($"{Quotes}/{quoteId}"));
            var (contractId, projectId) = await ApproveAsync(owner, quoteId, quote);

            // CA 1 e 4: letra no contrato, no snapshot e nos títulos previstos; o projeto tem as mesmas letras.
            var contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
            contract.GetProperty("snapshot").GetProperty("milestones").EnumerateArray()
                .Select(m => m.TryGetProperty("stageCode", out var c) ? c.GetString() : null).Should().Equal(null, "K", "T", "T");
            contract.GetProperty("milestones")[1].GetProperty("triggerStageName").GetString().Should().Be("Kickoff");
            var parcels = await StageParcelsAsync(contractId);
            parcels.Where(p => p.TriggerStageCode != null).Should().OnlyContain(p => p.Status == ReceivableStatus.Planned && p.TriggerEvent == TriggerEvent.StageCompleted);

            // CA 11 (EXE-03b ligada): K e T têm marco; quem não tem projects.approve não conclui K.
            var view = await OkAsync(await owner.GetAsync(Stages(projectId)));
            Stage(view, "K").GetProperty("hasMilestone").GetBoolean().Should().BeTrue();
            Stage(view, "G").GetProperty("hasMilestone").GetBoolean().Should().BeFalse();
            var k = StageId(view, "K");
            view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{k}/start", new { version = Version(view), expectedStatus = "Planned" })));
            (await editor.SendAsync(Post($"{Stages(projectId)}/{k}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // CA 8 (ordem T antes de K): a etapa T libera só as duas parcelas de T.
            await ReachedAsync(new ProjectStageCompleted(projectId, contractId, "T", 1, Today.AddDays(-2)));
            parcels = await StageParcelsAsync(contractId);
            parcels.Where(p => p.TriggerStageCode == "T").Should().OnlyContain(p => p.Status == ReceivableStatus.Open && p.DueDate == Today.AddDays(-2));
            parcels.Single(p => p.TriggerStageCode == "K").Status.Should().Be(ReceivableStatus.Planned, "outra letra não libera nada");

            // Ponta a ponta: concluir K na tela publica o evento, o Finance libera K (vencimento = conclusão + 5).
            view = await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{k}/complete", new { date = Iso(Today), version = Version(view), expectedStatus = "InProgress" })));
            await DrainAsync();
            var kParcel = (await StageParcelsAsync(contractId)).Single(p => p.TriggerStageCode == "K");
            (kParcel.Status, kParcel.DueDate).Should().Be((ReceivableStatus.Open, Today.AddDays(5)));

            // CA 7: evento repetido (mesma versão) não regrava o gatilho.
            await ReachedAsync(new ProjectStageCompleted(projectId, contractId, "T", 1, Today));
            (await TriggerAsync(projectId, "T")).OccurredOn.Should().Be(Today.AddDays(-2));

            // CA 9: reabrir T com as duas abertas e sem baixa: as duas voltam a previsto; o gatilho fica desfeito na versão.
            await StageReopenedAsync(new ProjectStageReopened(projectId, contractId, "T", 1, Today));
            (await StageParcelsAsync(contractId)).Where(p => p.TriggerStageCode == "T").Should().OnlyContain(p => p.Status == ReceivableStatus.Planned && p.DueDate == null);
            (await TriggerAsync(projectId, "T")).Should().BeEquivalentTo(new { Reverted = true, Version = 1 }, o => o.ExcludingMissingMembers());

            // Conclusão da mesma versão depois do desfazer: velha, descartada. A versão 2 libera de novo.
            await ReachedAsync(new ProjectStageCompleted(projectId, contractId, "T", 1, Today));
            (await StageParcelsAsync(contractId)).Where(p => p.TriggerStageCode == "T").Should().OnlyContain(p => p.Status == ReceivableStatus.Planned);
            await ReachedAsync(new ProjectStageCompleted(projectId, contractId, "T", 2, Today));
            (await StageParcelsAsync(contractId)).Where(p => p.TriggerStageCode == "T").Should().OnlyContain(p => p.Status == ReceivableStatus.Open && p.DueDate == Today);

            // Tudo ou nada: uma das parcelas de T com pagamento parcial; reabrir T (versão 2) não volta nenhuma, grava o motivo e notifica.
            var tIds = (await StageParcelsAsync(contractId)).Where(p => p.TriggerStageCode == "T").Select(p => p.Id).ToList();
            await WithDbAsync(db => db.Receivables.Where(r => r.Id == tIds[0]).ExecuteUpdateAsync(u => u.SetProperty(r => r.PaidAmount, 1m).SetProperty(r => r.Status, ReceivableStatus.PartiallyPaid)));
            await StageReopenedAsync(new ProjectStageReopened(projectId, contractId, "T", 2, Today));
            (await StageParcelsAsync(contractId)).Single(p => p.Id == tIds[1]).Status.Should().Be(ReceivableStatus.Open, "nenhuma volta quando uma está em cobrança");
            (await TriggerAsync(projectId, "T")).Should().BeEquivalentTo(new { Reverted = false, RevertNote = MilestoneRevertedConsumer.StageBlockedNote }, o => o.ExcludingMissingMembers());
            (await WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == ownerId && n.Type == MilestoneRevertedConsumer.StageNotificationType).Select(n => n.Title).ToListAsync()))
                .Should().Contain(t => t.StartsWith("A etapa T do projeto ", StringComparison.Ordinal) && t.Contains("já está em cobrança"));

            // Boleto: K com boleto não volta; o Commercial trava a reabertura (CA 10, 409 stage_locked).
            await WithDbAsync(db => db.Receivables.Where(r => r.Id == kParcel.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.BillingSlipId, Guid.NewGuid())));
            await StageReopenedAsync(new ProjectStageReopened(projectId, contractId, "K", 1, Today));
            (await StageParcelsAsync(contractId)).Single(p => p.Id == kParcel.Id).Status.Should().Be(ReceivableStatus.Open);
            (await TriggerAsync(projectId, "K")).Reverted.Should().BeFalse();
            await using (var scope = await TenantScopeAsync())
            {
                var project = await scope.ServiceProvider.GetRequiredService<TenantDbContext>().Projects.AsNoTracking().SingleAsync(p => p.Id == projectId);
                var execution = scope.ServiceProvider.GetRequiredService<ProjectExecutionService>();
                (await execution.StageLockedAsync(project, "K", Today))!.Code.Should().Be(ProjectExecutionService.StageLockedCode);
                (await execution.StageLockedAsync(project, "G", Today)).Should().BeNull("etapa sem marco não trava");
            }

            // Edição das etapas: K e T estão em marcos (guarda real, 409 stage_has_milestones vem da EXE-03a).
            (await GuardAsync(projectId, ["K", "T", "G"])).Should().HaveCount(3);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Etapa_antes_do_contrato_e_do_aditivo_nasce_aberta_e_o_registro_e_por_letra_e_por_tenant()
    {
        var (_, author) = await ActorAsync(Group.OwnerSeedKey);
        var (_, approver) = await ActorAsync(Group.OwnerSeedKey);
        await ServicesAsync(true);
        try
        {
            var item = await ServiceItemAsync();
            await TemplateAsync(item);
            var (quoteId, quote) = await QuoteAsync(author, "Service", item, 1m);
            var saved = await author.PutAsJsonAsync($"{Quotes}/{quoteId}/conditions", new { milestones = StageMilestones, version = Version(quote) });
            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
            quote = await JsonAsync(await author.GetAsync($"{Quotes}/{quoteId}"));
            var (contractId, projectId) = await ApproveAsync(author, quoteId, quote);

            // CA 7: a etapa K chega antes do ContractSigned (simulado: os títulos ainda não existem); o título nasce Open pelo registro.
            var signed = await StageParcelsAsync(contractId);
            await WithDbAsync(db => db.Receivables.Where(r => r.ContractId == contractId).ExecuteDeleteAsync());
            await ReachedAsync(new ProjectStageCompleted(projectId, contractId, "K", 1, Today.AddDays(-1)));
            await using (var scope = await TenantScopeAsync())
            {
                var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
                var milestones = await db.ContractMilestones.AsNoTracking().Where(m => m.ContractId == contractId).OrderBy(m => m.Sequence).ToListAsync();
                var info = milestones.Select(m => new ContractMilestoneInfo(m.Id, m.Sequence, m.Description, m.Amount, m.Trigger, m.TriggerEvent, m.DueDate, m.DaysAfterEvent, m.Percent,
                    StageCode: m.TriggerStageCode)).ToList();
                await scope.ServiceProvider.GetRequiredService<ContractSignedConsumer>().CreateParcelsAsync(contractId, projectId, signed[0].PartyId, signed[0].AccountId, Today, info, CancellationToken.None);
            }

            var parcels = await StageParcelsAsync(contractId);
            parcels.Single(p => p.TriggerStageCode == "K").Should().BeEquivalentTo(new { Status = ReceivableStatus.Open, DueDate = (DateOnly?)Today.AddDays(4) }, o => o.ExcludingMissingMembers());
            parcels.Where(p => p.TriggerStageCode == "T").Should().OnlyContain(p => p.Status == ReceivableStatus.Planned, "o gatilho de K não serve a T");

            // CA 6: índice novo (projeto, evento, letra) com NULLS NOT DISTINCT; o antigo saiu.
            var indexes = await WithDbAsync(db => db.Database.SqlQuery<string>($"SELECT indexdef AS \"Value\" FROM pg_indexes WHERE schemaname = 'finance' AND tablename = 'project_trigger_events'").ToListAsync());
            indexes.Should().Contain(i => i.Contains(ReceivableService.TriggerEventIndex, StringComparison.Ordinal) && i.Contains("NULLS NOT DISTINCT", StringComparison.Ordinal));
            indexes.Should().NotContain(i => i.Contains("ux_project_trigger_events_project_event ", StringComparison.Ordinal));

            // CA 12: aditivo com marco na etapa K, já concluída: a tela recebe a data da conclusão (aviso) e o título nasce Open na aprovação.
            var path = $"/api/v1/contracts/{contractId}/amendments";
            await WithDbAsync(db => db.ProjectServiceStages.Where(s => s.ProjectId == projectId && s.Code == "K")
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, BemAqui.Commercial.Domain.ProjectStageStatus.Done).SetProperty(s => s.CompletedOn, Today.AddDays(-1))));
            var context = await JsonAsync(await author.GetAsync($"{path}/context"));
            context.GetProperty("stages")[0].GetProperty("completedOn").GetString().Should().Be(Iso(Today.AddDays(-1)));
            object Body(params object[] milestones) => new { description = "Kickoff extra", valueDelta = 1_000m, daysDelta = 0, milestones, reductions = (object[]?)null, budgetDeltas = (object?)null, version = (uint?)null };
            var wrong = await author.SendAsync(Post(path, Body(StageMilestone("Go-live", 100m, "G"))));
            wrong.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            Code(await JsonAsync(wrong)).Should().Be("milestone_trigger_not_allowed");
            var created = await author.SendAsync(Post(path, Body(StageMilestone("Kickoff extra", 100m, "K", 3))));
            created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            var amendment = await JsonAsync(created);
            amendment.GetProperty("milestones")[0].GetProperty("triggerStageName").GetString().Should().Be("Kickoff");
            var amendmentId = amendment.GetProperty("id").GetGuid();
            amendment = await JsonAsync(await author.PostAsJsonAsync($"{path}/{amendmentId}/submit", new { version = Version(amendment) }));
            var approved = await approver.PostAsJsonAsync($"{path}/{amendmentId}/approve", new { version = Version(amendment) });
            approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
            await DrainAsync();
            (await StageParcelsAsync(contractId)).Single(p => p.Description.Contains("Kickoff extra")).Should()
                .BeEquivalentTo(new { Status = ReceivableStatus.Open, DueDate = (DateOnly?)Today.AddDays(2), TriggerStageCode = "K" }, o => o.ExcludingMissingMembers());

            // Dois tenants: o mesmo evento no tenant B (contrato desconhecido) não grava gatilho lá, e o A não muda.
            var beforeA = await WithDbAsync(db => db.ProjectTriggerEvents.CountAsync(t => t.ProjectId == projectId));
            var infoB = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantB.Id))!;
            await using (var scopeB = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(infoB))
            {
                var dbB = scopeB.ServiceProvider.GetRequiredService<TenantDbContext>();
                await ActivatorUtilities.CreateInstance<MilestoneReachedConsumer>(scopeB.ServiceProvider).HandleAsync(new ProjectStageCompleted(projectId, contractId, "T", 9, Today), CancellationToken.None);
                (await dbB.ProjectTriggerEvents.CountAsync(t => t.ProjectId == projectId)).Should().Be(0);
            }

            (await WithDbAsync(db => db.ProjectTriggerEvents.CountAsync(t => t.ProjectId == projectId))).Should().Be(beforeA);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Fabricacao_recusa_marco_por_etapa_e_os_gatilhos_de_hoje_nao_mudam()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (quoteId, quote) = await QuoteAsync(owner, "Product", null, 1m);

        // CA 2: na fabricação (Konebras), "ao concluir a etapa" é recusado também na API direta.
        var refused = await owner.PutAsJsonAsync($"{Quotes}/{quoteId}/conditions", new { milestones = new[] { Milestone("Sinal", 50m), StageMilestone("Etapa", 50m, "K") }, version = Version(quote) });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Code(await JsonAsync(refused)).Should().Be("milestone_trigger_not_allowed");

        // Regressão: os marcos de hoje (assinatura, entrega, aceite) seguem iguais: sem letra no snapshot, títulos e gatilho como antes.
        var (contractId, projectId) = await ApproveAsync(owner, quoteId, quote);
        var contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
        contract.GetProperty("snapshot").GetProperty("milestones").EnumerateArray().All(m => !m.TryGetProperty("stageCode", out _)).Should().BeTrue();
        var parcels = await StageParcelsAsync(contractId);
        parcels.Should().OnlyContain(p => p.TriggerStageCode == null);
        await ReachedAsync(new ProjectDelivered(projectId, contractId, Today));
        parcels = await StageParcelsAsync(contractId);
        parcels.Where(p => p.TriggerEvent == TriggerEvent.Delivered).Should().OnlyContain(p => p.Status == ReceivableStatus.Open && p.DueDate == Today.AddDays(5));
        parcels.Where(p => p.TriggerEvent == TriggerEvent.TechnicalAcceptance).Should().OnlyContain(p => p.Status == ReceivableStatus.Planned);
        (await TriggerAsync(projectId, null, TriggerEvent.Delivered)).StageCode.Should().BeNull();
    }

    // ----- Apoio -----

    private Task<List<Receivable>> StageParcelsAsync(Guid contractId) =>
        WithDbAsync(db => db.Receivables.AsNoTracking().Where(r => r.ContractId == contractId).OrderBy(r => r.Number).ToListAsync());

    private Task<ProjectTriggerEvent> TriggerAsync(Guid projectId, string? code, TriggerEvent trigger = TriggerEvent.StageCompleted) =>
        WithDbAsync(db => db.ProjectTriggerEvents.AsNoTracking().SingleAsync(t => t.ProjectId == projectId && t.Event == trigger && t.StageCode == code));

    private async Task<IReadOnlyList<string>> GuardAsync(Guid projectId, IReadOnlyCollection<string> codes)
    {
        await using var scope = await TenantScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<IStageMilestoneGuard>().MilestonesForAsync(projectId, codes);
    }

    /// <summary>Entrega o fato ao consumidor do Finance como o OutboxProcessor (numa transação).</summary>
    private async Task ReachedAsync<T>(T reached)
        where T : IProjectMilestoneReached
    {
        await using var scope = await TenantScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await ((IIntegrationEventConsumer<T>)(object)ActivatorUtilities.CreateInstance<MilestoneReachedConsumer>(scope.ServiceProvider)).HandleAsync(reached, CancellationToken.None);
        await transaction.CommitAsync();
    }

    private async Task StageReopenedAsync(ProjectStageReopened reopened)
    {
        await using var scope = await TenantScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await ActivatorUtilities.CreateInstance<MilestoneRevertedConsumer>(scope.ServiceProvider).HandleAsync(reopened, CancellationToken.None);
        await transaction.CommitAsync();
    }
}
