using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.HR.Contracts;
using BemAqui.Identity.Domain;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// EXE-04b: cronômetro (duração pelo servidor, um aberto por funcionário, teto de 24 h, aviso de 12 h, parar o de outro só com editar), parada
/// automática (contrato cancelado e desligamento), Minhas horas, recomposição idempotente só dos lançamentos sem custo de projetos abertos,
/// histórico de custo, Minha pauta e o Excel da aba Horas pela permissão.
/// </summary>
public partial class ProjectStageTests
{
    private const string MyTimer = "/api/v1/me/timer";

    private Task<int> ShiftTimerAsync(Guid employeeId, TimeSpan back) => WithDbAsync(db =>
        db.Database.ExecuteSqlAsync($"UPDATE commercial.project_timers SET started_at = started_at - {back} WHERE employee_id = {employeeId}"));

    private async Task<int> HandleAsync(Func<ProjectTimeConsumers, Task> handle)
    {
        await using var scope = await TenantScopeAsync();
        await handle(scope.ServiceProvider.GetRequiredService<ProjectTimeConsumers>());
        return 0;
    }

    [Fact]
    public async Task Cronometro_dura_pelo_servidor_um_aberto_por_funcionario_e_descarta_acima_de_24_h()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (consultantId, consultant) = await GroupActorAsync("view", "log_time");
        var (otherId, other) = await GroupActorAsync("view", "log_time");
        await ServicesAsync(true);
        try
        {
            var (projectId, _, stages) = await StartedServiceProjectAsync(owner);
            var k = StageId(stages, "K");
            var employeeId = await EmployeeAsync(consultantId, 60m);
            await EmployeeAsync(otherId, 60m);

            // CA 4: sem cronômetro, a barra recebe nada; parar sem cronômetro, 404.
            (await OkAsync(await consultant.GetAsync(MyTimer))).GetProperty("timer").ValueKind.Should().Be(JsonValueKind.Null);
            (await consultant.SendAsync(Post($"{MyTimer}/stop", new { }))).StatusCode.Should().Be(HttpStatusCode.NotFound);

            // CA 5: sem Idempotency-Key, 422. CA 1: inicia pelo relógio do servidor; um aberto por funcionário (409).
            (await consultant.PostAsJsonAsync($"{MyTimer}/start", new { projectId, stageId = k })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var started = await OkAsync(await consultant.SendAsync(Post($"{MyTimer}/start", new { projectId, stageId = k })));
            started.GetProperty("timer").GetProperty("stageCode").GetString().Should().Be("K");
            var again = await consultant.SendAsync(Post($"{MyTimer}/start", new { projectId, stageId = k }));
            again.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Code(await JsonAsync(again)).Should().Be("timer_already_running");

            // CA 1: a duração vem do servidor (início 2 h atrás no banco); work_date é o dia do início; razão seq 1 com 120 × 60 / 60.
            await ShiftTimerAsync(employeeId, TimeSpan.FromHours(2));
            var stopped = await OkAsync(await consultant.SendAsync(Post($"{MyTimer}/stop", new { })));
            stopped.GetProperty("outcome").GetString().Should().Be("Recorded");
            var entry = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.ProjectId == projectId && e.EmployeeId == employeeId));
            (entry.Origin, entry.Minutes, entry.Amount, entry.WorkDate).Should().Be((TimeEntryOrigin.Timer, 120, 120m, Today));
            entry.StartedAt.Should().NotBeNull();
            entry.EndedAt.Should().NotBeNull();
            (await LedgerAsync(entry.Id)).Should().Equal((ProjectCostSource.TimeEntry, 1, 120m));
            (await WithDbAsync(db => db.ProjectTimers.CountAsync(t => t.EmployeeId == employeeId))).Should().Be(0);

            // CA 4: aberto há mais de 12 h, a barra avisa.
            await OkAsync(await consultant.SendAsync(Post($"{MyTimer}/start", new { projectId, stageId = k })));
            await ShiftTimerAsync(employeeId, TimeSpan.FromHours(13));
            var stale = (await OkAsync(await consultant.GetAsync(MyTimer))).GetProperty("timer");
            stale.GetProperty("stale").GetBoolean().Should().BeTrue();
            stale.GetProperty("warning").GetString().Should().Be("Cronômetro aberto há 13 h. Pare ou corrija.");

            // CA 2: passou de 24 h, não grava e o aberto é descartado.
            await ShiftTimerAsync(employeeId, TimeSpan.FromHours(12));
            var tooLong = await OkAsync(await consultant.SendAsync(Post($"{MyTimer}/stop", new { })));
            (tooLong.GetProperty("outcome").GetString(), tooLong.GetProperty("message").GetString()).Should().Be(("TooLong", ProjectTimerRules.TooLongMessage));
            (await WithDbAsync(db => db.ProjectTimeEntries.CountAsync(e => e.EmployeeId == employeeId))).Should().Be(1);
            (await WithDbAsync(db => db.ProjectTimers.CountAsync(t => t.EmployeeId == employeeId))).Should().Be(0);

            // CA 5: parar o de outro funcionário só com projects.edit (403 sem); com editar, para e grava; de outro projeto, 404.
            await OkAsync(await consultant.SendAsync(Post($"{MyTimer}/start", new { projectId, stageId = k })));
            await ShiftTimerAsync(employeeId, TimeSpan.FromMinutes(30));
            var timerId = (await WithDbAsync(db => db.ProjectTimers.AsNoTracking().SingleAsync(t => t.EmployeeId == employeeId))).Id;
            (await other.SendAsync(Post($"/api/v1/projects/{projectId}/timers/{timerId}/stop", new { }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await owner.SendAsync(Post($"/api/v1/projects/{Guid.NewGuid()}/timers/{timerId}/stop", new { }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
            var tab = await OkAsync(await owner.GetAsync(Hours(projectId)));
            tab.GetProperty("openTimers")[0].GetProperty("id").GetGuid().Should().Be(timerId);
            var byEditor = await OkAsync(await owner.SendAsync(Post($"/api/v1/projects/{projectId}/timers/{timerId}/stop", new { })));
            (byEditor.GetProperty("outcome").GetString(), byEditor.GetProperty("minutes").GetInt32()).Should().Be(("Recorded", 30));

            // CA 6: Minhas horas da semana, com o total e a sugestão da etapa usada; sem valores para quem não vê custo.
            var week = await OkAsync(await consultant.GetAsync("/api/v1/me/time-entries"));
            week.GetProperty("totalMinutes").GetInt32().Should().Be(150);
            week.TryGetProperty("amount", out _).Should().BeFalse();
            week.GetProperty("suggestions")[0].GetProperty("stageId").GetGuid().Should().Be(k);
            week.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("date").GetString() == Iso(Today)).GetProperty("minutes").GetInt32().Should().Be(150);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Cronometro_para_sozinho_no_desligamento_e_no_contrato_cancelado_com_custo_e_aviso()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (firstId, first) = await GroupActorAsync("view", "log_time");
        var (secondId, second) = await GroupActorAsync("view", "log_time");
        await ServicesAsync(true);
        try
        {
            var (projectId, contractId, stages) = await StartedServiceProjectAsync(owner);
            var k = StageId(stages, "K");
            var firstEmployee = await EmployeeAsync(firstId, 60m);
            var secondEmployee = await EmployeeAsync(secondId, 60m);
            await OkAsync(await first.SendAsync(Post($"{MyTimer}/start", new { projectId, stageId = k })));
            await OkAsync(await second.SendAsync(Post($"{MyTimer}/start", new { projectId, stageId = k })));
            await ShiftTimerAsync(firstEmployee, TimeSpan.FromHours(1));
            await ShiftTimerAsync(secondEmployee, TimeSpan.FromHours(1));

            // Desligamento: o consumidor para o cronômetro até agora, com custo, e avisa o funcionário.
            await HandleAsync(c => c.HandleAsync(new EmployeeTerminated(firstEmployee, Today), CancellationToken.None));
            var firstEntry = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.EmployeeId == firstEmployee));
            (firstEntry.Origin, firstEntry.Minutes, firstEntry.Amount).Should().Be((TimeEntryOrigin.Timer, 60, 60m));
            (await WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == firstId && n.Type == ProjectTimeTimers.StoppedNotification).Select(n => n.Title).ToListAsync()))
                .Should().ContainSingle().Which.Should().EndWith(": funcionário desligado.");

            // Contrato cancelado: para na mesma gravação, antes de o projeto congelar.
            var contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
            (await owner.PostAsJsonAsync($"/api/v1/contracts/{contractId}/cancel", new { reason = "Cliente desistiu", version = Version(contract) })).StatusCode.Should().Be(HttpStatusCode.OK);
            var secondEntry = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.EmployeeId == secondEmployee));
            (secondEntry.Minutes, secondEntry.Amount).Should().Be((60, 60m));
            (await LedgerAsync(secondEntry.Id)).Should().Equal((ProjectCostSource.TimeEntry, 1, 60m));
            (await WithDbAsync(db => db.ProjectTimers.CountAsync(t => t.ProjectId == projectId))).Should().Be(0);
            (await WithDbAsync(db => db.Notifications.AsNoTracking().Where(n => n.UserId == secondId && n.Type == ProjectTimeTimers.StoppedNotification).Select(n => n.Title).ToListAsync()))
                .Should().ContainSingle().Which.Should().EndWith(": contrato cancelado.");

            // Projeto cancelado: iniciar recusa.
            (await second.SendAsync(Post($"{MyTimer}/start", new { projectId, stageId = k }))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    [Fact]
    public async Task Custo_hora_novo_recompoe_so_os_sem_custo_de_projeto_aberto_uma_vez_com_historico_pauta_e_excel()
    {
        var (ownerId, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (consultantId, consultant) = await GroupActorAsync("view", "log_time");
        await ServicesAsync(true);
        try
        {
            var (projectId, _, stages) = await StartedServiceProjectAsync(owner);
            var k = StageId(stages, "K");
            var employeeId = await EmployeeAsync(consultantId, 0m);
            var positionId = await WithDbAsync(db => db.Employees.AsNoTracking().Where(e => e.Id == employeeId).Select(e => e.PositionId).SingleAsync());
            var withRate = await EmployeeAsync(null, 40m);
            await OkAsync(await consultant.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 90, description = "Levantamento" })));
            await OkAsync(await owner.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 60, employeeId = withRate })));
            var missing = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.EmployeeId == employeeId));
            missing.CostMissing.Should().BeTrue();

            // CA 8: a pauta avisa quem tem hr.edit do cargo sem custo-hora e o responsável da etapa que passou do previsto.
            await WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE commercial.projects SET manager_user_id = {ownerId} WHERE id = {projectId}"));
            await WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE commercial.project_service_stages SET planned_hours = 2 WHERE id = {k}"));
            var agenda = await (await owner.GetAsync("/api/v1/me/agenda")).Content.ReadAsStringAsync();
            agenda.Should().Contain("sem custo-hora: 1 lançamento sem custo.");
            agenda.Should().Contain("passou do previsto (2,5 de 2 h).");
            agenda.Should().Contain($"/app/projetos/{projectId}?aba=horas");
            (await (await consultant.GetAsync("/api/v1/me/agenda")).Content.ReadAsStringAsync()).Should().NotContain("sem custo-hora:");

            // CA 7: o custo-hora novo recompõe só o sem custo (seq 2 com a diferença), uma vez; o com snapshot não muda.
            await WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE hr.job_positions SET hourly_cost = 50 WHERE id = {positionId}"));
            await HandleAsync(c => c.HandleAsync(new HourlyCostChanged(positionId), CancellationToken.None));
            await HandleAsync(c => c.HandleAsync(new HourlyCostChanged(positionId), CancellationToken.None));
            var recomposed = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.Id == missing.Id));
            (recomposed.CostMissing, recomposed.Amount, recomposed.HourlyCostSnapshot, recomposed.CostSeq).Should().Be((false, 75m, 50m, 2));
            (await LedgerAsync(missing.Id)).Should().Equal((ProjectCostSource.TimeEntry, 1, 0m), (ProjectCostSource.TimeEntryCorrection, 2, 75m));
            var snapshot = await WithDbAsync(db => db.ProjectTimeEntries.AsNoTracking().SingleAsync(e => e.EmployeeId == withRate));
            (snapshot.Amount, snapshot.CostSeq).Should().Be((40m, 1));

            // Histórico de custo: só com view_cost.
            (await consultant.GetAsync($"{Hours(projectId)}/{missing.Id}/cost-history")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var history = await OkAsync(await owner.GetAsync($"{Hours(projectId)}/{missing.Id}/cost-history"));
            history.GetArrayLength().Should().Be(1);
            (history[0].GetProperty("previousAmount").GetDecimal(), history[0].GetProperty("amount").GetDecimal(), history[0].GetProperty("seq").GetInt32()).Should().Be((0m, 75m, 2));

            // Projeto encerrado: nada recompõe.
            await WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE hr.job_positions SET hourly_cost = 0 WHERE id = {positionId}"));
            await OkAsync(await consultant.SendAsync(Post(Hours(projectId), new { stageId = k, workDate = Iso(Today), minutes = 30 })));
            await WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE commercial.projects SET status = 'Closed' WHERE id = {projectId}"));
            await WithDbAsync(db => db.Database.ExecuteSqlAsync($"UPDATE hr.job_positions SET hourly_cost = 50 WHERE id = {positionId}"));
            await HandleAsync(c => c.HandleAsync(new HourlyCostChanged(positionId), CancellationToken.None));
            (await WithDbAsync(db => db.ProjectTimeEntries.CountAsync(e => e.EmployeeId == employeeId && e.CostMissing))).Should().Be(1);

            // CA 9: Excel da aba Horas; por pessoa e valor só com a permissão; a descrição nunca sai.
            var full = await SheetTextAsync(owner, projectId);
            full.Should().Contain(["Funcionário", "Valor", "Manual"]).And.NotContain("Levantamento");
            var own = await SheetTextAsync(consultant, projectId);
            own.Should().Contain("Horas").And.NotContain("Funcionário").And.NotContain("Valor").And.NotContain("Levantamento");
        }
        finally
        {
            await ServicesAsync(false);
        }
    }

    private static async Task<List<string>> SheetTextAsync(HttpClient client, Guid projectId)
    {
        var response = await client.GetAsync($"{Hours(projectId)}/export?format=xlsx");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var workbook = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        return workbook.Worksheets.First().CellsUsed().Select(c => c.GetString()).ToList();
    }
}
