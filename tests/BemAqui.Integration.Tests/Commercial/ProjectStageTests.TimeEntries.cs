using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Privacy;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.HR.Domain;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Identity.Infrastructure;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// EXE-04a: horas por etapa (lançar, corrigir, excluir) com a razão <c>project_costs</c> na mesma transação, idempotência, corrida de duas correções,
/// 24 h, prazo, visibilidade por permissão (JSON), IDOR, projeto encerrado, afastado e desligado, seed patch, auditoria mascarada e LGPD.
/// </summary>
public partial class ProjectStageTests
{
    private static string Hours(Guid projectId) => $"/api/v1/projects/{projectId}/time-entries";

    private static HttpRequestMessage Delete(string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return request;
    }

    /// <summary>Funcionário com cargo de custo-hora <paramref name="rate"/> (0 = sem custo-hora), ligado ao usuário se informado.</summary>
    private Task<Guid> EmployeeAsync(Guid? userId, decimal rate, bool onLeave = false, bool terminated = false) => WithDbAsync(async db =>
    {
        var position = new JobPosition { Name = "Consultor " + Guid.NewGuid().ToString("N")[..6], MonthlyHours = 220m, HourlyCost = rate, HourlyCostManual = true, CreatedAt = DateTimeOffset.UtcNow };
        db.JobPositions.Add(position);
        var employee = new Employee
        {
            Name = "Carla Souza " + Guid.NewGuid().ToString("N")[..4], PositionId = position.Id, AdmissionDate = Today.AddYears(-1),
            Cpf = Random.Shared.NextInt64(10_000_000_000, 99_999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture), BirthDate = new DateOnly(1990, 1, 1),
            BaseSalary = 3000m, CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Employees.Add(employee);
        if (onLeave)
        {
            db.EmployeeHistory.Add(new EmployeeHistoryEntry
            {
                EmployeeId = employee.Id, Kind = EmployeeHistoryKind.Leave, EffectiveDate = Today.AddDays(-1), LeaveEndDate = Today.AddDays(5), LeaveType = AbsenceReason.MedicalCertificate,
                NewValue = "Afastado", Reason = "Atestado", CreatedAt = DateTimeOffset.UtcNow,
            });
        }

        await db.SaveChangesAsync();
        if (terminated)
        {
            await db.Database.ExecuteSqlAsync($"UPDATE hr.employees SET status = 'Terminated', termination_date = {Today.AddDays(-1)} WHERE id = {employee.Id}");
        }

        if (userId is { } u)
        {
            await LinkAsync(db, u, employee.Id);
        }

        return employee.Id;
    });

    private static async Task<int> LinkAsync(BemAqui.Host.Persistence.TenantDbContext db, Guid userId, Guid employeeId)
    {
        var user = await db.Users.SingleAsync(x => x.Id == userId);
        user.EmployeeId = employeeId;
        return await db.SaveChangesAsync();
    }

    /// <summary>Projeto de serviço com as etapas do modelo e a primeira (K) iniciada: o projeto fica Em execução.</summary>
    private async Task<(Guid ProjectId, Guid Contract, JsonElement View)> StartedServiceProjectAsync(HttpClient owner)
    {
        var item = await ServiceItemAsync();
        await TemplateAsync(item);
        var (quoteId, quote) = await QuoteAsync(owner, "Service", item, 1m);
        var (contractId, projectId) = await ApproveAsync(owner, quoteId, quote);
        var view = await OkAsync(await owner.GetAsync(Stages(projectId)));
        await OkAsync(await owner.SendAsync(Post($"{Stages(projectId)}/{StageId(view, "K")}/start", new { version = Version(view), expectedStatus = "Planned", date = Iso(Today) })));
        return (projectId, contractId, await OkAsync(await owner.GetAsync(Stages(projectId))));
    }

    private Task<List<(ProjectCostSource Source, int Seq, decimal Amount)>> LedgerAsync(Guid entryId) => WithDbAsync(async db =>
        (await db.ProjectCosts.AsNoTracking().Where(c => c.SourceId == entryId).OrderBy(c => c.Seq).Select(c => new { c.Source, c.Seq, c.Amount }).ToListAsync())
            .Select(c => (c.Source, c.Seq, c.Amount)).ToList());

    private static Guid EntryId(JsonElement view, int index = 0) => view.GetProperty("entries")[index].GetProperty("id").GetGuid();

    [Fact]
    public async Task Horas_lancadas_corrigidas_e_excluidas_gravam_a_razao_na_mesma_transacao()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (consultantId, consultant) = await GroupActorAsync("view", "log_time");
        var (_, viewer) = await GroupActorAsync("view");
        await ServicesAsync(true);
        try
        {
            var (projectId, _, stages) = await StartedServiceProjectAsync(owner);
            var k = StageId(stages, "K");
            var t = StageId(stages, "T");

            // CA 2: sem funcionário vinculado, 422 com a mensagem; a aba avisa.
            var unlinked = await consultant.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 60 }));
            unlinked.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await unlinked.Content.ReadAsStringAsync()).Should().Contain(ProjectTimeRules.NoEmployee);
            (await OkAsync(await consultant.GetAsync(Hours(projectId)))).GetProperty("linkWarning").GetString().Should().Be(ProjectTimeRules.NoEmployee);
            var employeeId = await EmployeeAsync(consultantId, 60m);

            // CA 5 e 6: sem Idempotency-Key, 422; etapa aguardando, 409; data futura e fora do prazo, 422.
            (await consultant.PostAsJsonAsync(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 60 })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var waiting = await consultant.SendAsync(Post(Hours(projectId), new { stageId = t, workDate = Iso(Today), minutes = 60 }));
            waiting.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Code(await JsonAsync(waiting)).Should().Be("stage_not_accepting_time");
            (await consultant.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today.AddDays(1)), minutes = 60 }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await consultant.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today.AddDays(-8)), minutes = 60 }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

            // CA 1 e 6: lançar com a mesma chave duas vezes = um lançamento; cargo e custo-hora em snapshot; razão seq 1 com 90 min × 60 = 90,00.
            var key = Guid.NewGuid().ToString();
            HttpRequestMessage Log()
            {
                var r = new HttpRequestMessage(HttpMethod.Post, Hours(projectId)) { Content = JsonContent.Create(new { stageId = k, workDate = Iso(Today), minutes = 90, description = "Reunião de kickoff com o cliente" }) };
                r.Headers.Add("Idempotency-Key", key);
                return r;
            }

            var logged = await OkAsync(await consultant.SendAsync(Log()));
            (await consultant.SendAsync(Log())).StatusCode.Should().Be(HttpStatusCode.OK);
            var entry = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.ProjectId == projectId));
            (entry.EmployeeId, entry.Minutes, entry.Amount, entry.HourlyCostSnapshot, entry.CostMissing).Should().Be((employeeId, 90, 90m, 60m, false));
            entry.PositionId.Should().NotBeNull();
            (await LedgerAsync(entry.Id)).Should().Equal((ProjectCostSource.TimeEntry, 1, 90m));

            // CA 9: o consultor (sem editar nem ver custo) vê o total por etapa e os próprios lançamentos, sem valores nem "por pessoa" no JSON.
            logged.TryGetProperty("amount", out _).Should().BeFalse();
            logged.TryGetProperty("people", out _).Should().BeFalse();
            logged.GetProperty("entries")[0].TryGetProperty("amount", out _).Should().BeFalse();
            logged.GetProperty("entries")[0].GetProperty("description").GetString().Should().Be("Reunião de kickoff com o cliente");
            logged.GetProperty("stages")[0].GetProperty("loggedHours").GetDecimal().Should().Be(1.5m);
            logged.GetProperty("stages")[0].TryGetProperty("amount", out _).Should().BeFalse();
            var other = await OkAsync(await viewer.GetAsync(Hours(projectId)));
            other.GetProperty("entries").GetArrayLength().Should().Be(0);
            other.GetProperty("loggedHours").GetDecimal().Should().Be(1.5m);
            var full = await OkAsync(await owner.GetAsync(Hours(projectId)));
            full.GetProperty("amount").GetDecimal().Should().Be(90m);
            full.GetProperty("people")[0].GetProperty("hours").GetDecimal().Should().Be(1.5m);
            full.GetProperty("entries")[0].GetProperty("amount").GetDecimal().Should().Be(90m);

            // CA 4: a soma do dia neste módulo passa de 24 h, 422.
            var day = await consultant.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 1400 }));
            day.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await day.Content.ReadAsStringAsync()).Should().Contain("passam de 24 h");

            // CA 5 e 6: o autor corrige no prazo (120 min): seq 2 com a diferença (+30); a auditoria mascara a descrição.
            var version = logged.GetProperty("entries")[0].GetProperty("version").GetUInt32();
            var corrected = await OkAsync(await consultant.SendAsync(Put($"{Hours(projectId)}/{entry.Id}", new { workDate = Iso(Today), minutes = 120, version, description = "Kickoff e alinhamento" })));
            (await LedgerAsync(entry.Id)).Should().Equal((ProjectCostSource.TimeEntry, 1, 90m), (ProjectCostSource.TimeEntryCorrection, 2, 30m));
            var audit = await WithDbAsync(db => db.AuditEntries.AsNoTracking().Where(a => a.Entity == nameof(ProjectTimeEntry) && a.EntityId == entry.Id.ToString()).Select(a => a.Changes).ToListAsync());
            audit.Should().NotBeEmpty();
            string.Join("|", audit).Should().NotContain("Kickoff e alinhamento").And.NotContain("Reunião de kickoff").And.NotContain("60.000000");

            // CA 5: duas correções em paralelo com a mesma versão = uma gravada e um 409 concurrency_conflict.
            version = corrected.GetProperty("entries")[0].GetProperty("version").GetUInt32();
            var both = await Task.WhenAll(
                consultant.SendAsync(Put($"{Hours(projectId)}/{entry.Id}", new { workDate = Iso(Today), minutes = 60, version })),
                owner.SendAsync(Put($"{Hours(projectId)}/{entry.Id}", new { workDate = Iso(Today), minutes = 30, version, reason = "Ajuste do gestor" })));
            both.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
            var ledger = await LedgerAsync(entry.Id);
            ledger.Should().HaveCount(3);
            var current = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.Id == entry.Id));
            ledger.Sum(l => l.Amount).Should().Be(current.Amount);

            // CA 11: o lançamento pela rota de outro projeto, 404 (IDOR).
            var otherProject = await ServiceProjectAsync(owner);
            (await owner.SendAsync(Put($"{Hours(otherProject)}/{entry.Id}", new { workDate = Iso(Today), minutes = 30, version = current.Version, reason = "x" }))).StatusCode
                .Should().Be(HttpStatusCode.NotFound);

            // CA 5: quem edita corrige sem ser o autor só com motivo; CA 6: exclusão grava o valor negativo do vigente (soma 0).
            (await owner.SendAsync(Delete($"{Hours(projectId)}/{entry.Id}", new { version = current.Version }))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            await OkAsync(await owner.SendAsync(Delete($"{Hours(projectId)}/{entry.Id}", new { version = current.Version, reason = "Lançado em duplicidade" })));
            ledger = await LedgerAsync(entry.Id);
            ledger[^1].Should().Be((ProjectCostSource.TimeEntryCorrection, 4, -current.Amount));
            ledger.Sum(l => l.Amount).Should().Be(0m);

            // CA 3 e 8: quem edita lança por outro funcionário ("Lançado por"); cargo sem custo-hora grava 0 com o selo.
            var noRate = await EmployeeAsync(null, 0m);
            var forOther = await OkAsync(await owner.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 30, employeeId = noRate })));
            var row = forOther.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("employeeId").GetGuid() == noRate);
            (row.GetProperty("recordedByOther").GetBoolean(), row.GetProperty("costMissing").GetBoolean(), row.GetProperty("amount").GetDecimal()).Should().Be((true, true, 0m));
            // O consultor não lança por outro (403).
            (await consultant.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 30, employeeId = noRate }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // CA 7: projeto encerrado, 409 e "custos congelados".
            await WithDbAsync(db => db.Projects.Where(p => p.Id == projectId).ExecuteUpdateAsync(u => u.SetProperty(p => p.Status, ProjectStatus.Closed)));
            var closed = await consultant.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 30 }));
            closed.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await closed.Content.ReadAsStringAsync()).Should().Contain(ProjectTimeRules.ClosedRefusal);
            (await OkAsync(await owner.GetAsync(Hours(projectId)))).GetProperty("frozen").GetBoolean().Should().BeTrue();
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Horas_recusam_afastado_e_desligado_e_403_sem_o_recurso()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (leaveId, onLeave) = await GroupActorAsync("view", "log_time");
        var (goneId, gone) = await GroupActorAsync("view", "log_time");
        await ServicesAsync(true);
        try
        {
            var (projectId, _, stages) = await StartedServiceProjectAsync(owner);
            var k = StageId(stages, "K");
            await EmployeeAsync(leaveId, 50m, onLeave: true);
            await EmployeeAsync(goneId, 50m, terminated: true);
            var leave = await onLeave.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 60 }));
            leave.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await leave.Content.ReadAsStringAsync()).Should().Contain("Funcionário afastado nessa data.");
            var terminated = await gone.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 60 }));
            terminated.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await terminated.Content.ReadAsStringAsync()).Should().Contain("Funcionário desligado nessa data.");

            await ServicesAsync(false);
            var released = await owner.GetAsync(Hours(projectId));
            released.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            Code(await JsonAsync(released)).Should().Be("module_not_released");
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Seed_patch_concede_log_time_a_engenharia_do_seed_e_a_lgpd_esvazia_a_descricao()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (consultantId, consultant) = await GroupActorAsync("view", "log_time");
        await ServicesAsync(true);
        try
        {
            // CA 12 (ADR 0016): o patch concede projects.log_time à Engenharia do seed, uma vez; grupo criado pelo tenant, mesmo com
            // projects.edit, não recebe (quem edita já lança pela decisão 4).
            Guid editors;
            await using (var scope = await TenantScopeAsync())
            {
                var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
                var engineering = await db.Groups.SingleAsync(g => g.SeedKey == "engineering");
                var a = new Group { Name = "Editores " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(a);
                db.GroupPermissions.Add(new GroupGrant { GroupId = a.Id, ModuleCode = "projects", Action = "edit" });
                await db.GroupPermissions.Where(p => p.GroupId == engineering.Id && p.ModuleCode == "projects" && p.Action == "log_time").ExecuteDeleteAsync();
                await db.SeedPatches.Where(p => p.Key == "projects-log-time").ExecuteDeleteAsync();
                await db.SaveChangesAsync();
                editors = a.Id;
                await new SeedPatchSeeder().SeedAsync(scope.ServiceProvider, CancellationToken.None);
                (await db.GroupPermissions.AnyAsync(p => p.GroupId == engineering.Id && p.ModuleCode == "projects" && p.Action == "log_time")).Should().BeTrue();
                (await db.GroupPermissions.AnyAsync(p => p.GroupId == editors && p.Action == "log_time")).Should().BeFalse();
                (await db.SeedPatches.CountAsync(p => p.Key == "projects-log-time")).Should().Be(1);
            }

            // CA 10: a descrição sai na exportação do titular e fica vazia na anonimização; horas e custo ficam.
            var (projectId, _, stages) = await StartedServiceProjectAsync(owner);
            var employeeId = await EmployeeAsync(consultantId, 40m);
            await OkAsync(await consultant.SendAsync(Post(Hours(projectId), new { stageId = StageId(stages, "K"), workDate = Iso(Today), minutes = 60, description = "Visita técnica" })));
            await using (var scope = await TenantScopeAsync())
            {
                var provider = scope.ServiceProvider.GetServices<IPersonalDataProvider>().OfType<CommercialPersonalDataProvider>().Single();
                var subject = new PersonalDataSubject(PersonalDataSubjectKind.Employee, employeeId, "Carla Souza", [], EmployeeId: employeeId);
                var export = await provider.ExportAsync(new PersonalDataExportContext(subject, "LGPD-1", new HashSet<string>()));
                export!.Blocks.Single(b => b.Source == "commercial.project_time_entries").Records.Should().ContainSingle()
                    .Which.Fields.Should().Contain(f => f.Name == "Descrição" && f.Value == "Visita técnica");
                var retention = new PersonalDataRetention([new PersonalDataRetentionRule(PersonalDataSubjectKind.Employee, RetentionGroups.Labor, RetentionRuleKind.Anytime, 0, RetentionBase.None)]);
                var plan = await provider.AnonymizeAsync(new PersonalDataAnonymizationContext(subject, "LGPD-1", Today, retention, new Dictionary<string, DateOnly>()));
                plan!.Items.Should().Contain(i => i.Source == "commercial.project_time_entries" && i.Count == 1);
            }

            var anonymized = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.ProjectId == projectId));
            (anonymized.Description, anonymized.Minutes, anonymized.Amount).Should().Be(((string?)null, 60, 40m));
        }
        finally
        {
            await ServicesAsync(false);
        }
    }
}
