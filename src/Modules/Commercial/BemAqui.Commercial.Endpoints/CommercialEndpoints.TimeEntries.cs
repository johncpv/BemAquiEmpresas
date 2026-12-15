using BemAqui.BuildingBlocks.Export;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Commercial.Endpoints;

internal static partial class CommercialEndpoints
{
    /// <summary>
    /// Horas por etapa do projeto de serviço (EXE-04a): ler com <c>projects.view</c> (o serviço recorta por pessoa e valores pela permissão); lançar,
    /// corrigir e excluir com <c>projects.log_time</c> ou <c>projects.edit</c> (o serviço decide quem muda o quê), sempre com <c>Idempotency-Key</c> e,
    /// na correção e na exclusão, a versão do lançamento no corpo. Lançamento de outro projeto, 404. EXE-04b: Excel da aba (colunas pela permissão),
    /// histórico do custo do lançamento (<c>projects.view_cost</c>) e parar o cronômetro de outro funcionário (<c>projects.edit</c>).
    /// </summary>
    private static void MapTimeEntries(RouteGroupBuilder service)
    {
        service.MapGet("/{id:guid}/time-entries", async (Guid id, ProjectTimeService time, CancellationToken ct) => (await time.GetAsync(id, ct)).ToHttpResult())
            .RequirePermission("projects.view").WithName("GetProjectTimeEntries").Produces<ProjectTimeView>();
        service.MapPost("/{id:guid}/time-entries", async (Guid id, ProjectTimeEntryInput input, ProjectTimeService time, CancellationToken ct) =>
                (await time.LogAsync(id, input, ct)).ToHttpResult())
            .RequireAnyPermission("projects.log_time", "projects.edit").RequireIdempotencyKey().WithName("LogProjectTime").Produces<ProjectTimeView>();
        service.MapPut("/{id:guid}/time-entries/{entryId:guid}", async (Guid id, Guid entryId, ProjectTimeEntryUpdateInput input, ProjectTimeService time, CancellationToken ct) =>
                (await time.CorrectAsync(id, entryId, input, ct)).ToHttpResult())
            .RequireAnyPermission("projects.log_time", "projects.edit").RequireIdempotencyKey().WithName("CorrectProjectTime").Produces<ProjectTimeView>();
        service.MapDelete("/{id:guid}/time-entries/{entryId:guid}", async (Guid id, Guid entryId, [FromBody] ProjectTimeEntryDeleteInput input, ProjectTimeService time, CancellationToken ct) =>
                (await time.DeleteAsync(id, entryId, input, ct)).ToHttpResult())
            .RequireAnyPermission("projects.log_time", "projects.edit").RequireIdempotencyKey().WithName("DeleteProjectTime").Produces<ProjectTimeView>();
        service.MapGet("/{id:guid}/time-entries/export", (Guid id, string? format, HttpContext http, ProjectTimeService time, ListExportService export, CancellationToken ct) =>
                export.ExportAsync(http, format, (max, c) => time.ExportAsync(id, max, c), ct))
            .RequirePermission("projects.view").WithName("ExportProjectTimeEntries");
        service.MapGet("/{id:guid}/time-entries/{entryId:guid}/cost-history", async (Guid id, Guid entryId, ProjectTimeService time, CancellationToken ct) =>
                (await time.CostHistoryAsync(id, entryId, ct)).ToHttpResult())
            .RequirePermission("projects.view_cost").WithName("GetProjectTimeCostHistory").Produces<IReadOnlyList<TimeEntryCostHistoryView>>();
        service.MapPost("/{id:guid}/timers/{timerId:guid}/stop", async (Guid id, Guid timerId, ProjectTimeService time, CancellationToken ct) =>
                (await time.StopTimerAsync(id, timerId, ct)).ToHttpResult())
            .RequirePermission("projects.edit").RequireIdempotencyKey().WithName("StopProjectTimer").Produces<TimerStopView>();
    }

    /// <summary>
    /// Cronômetro e Minhas horas (EXE-04b CA 1 a 6): sempre do funcionário ligado ao usuário, com <c>projects.log_time</c> ou <c>projects.edit</c> e o
    /// recurso por perfil (403 <c>module_not_released</c> fora dele); iniciar e parar com <c>Idempotency-Key</c>.
    /// </summary>
    private static void MapMyTime(IEndpointRouteBuilder api)
    {
        var me = api.MapGroup("/me").WithTags("Contratos e projetos").RequireModule("projects");
        var mine = me.MapGroup(string.Empty).RequireProfileFeature("projects", BusinessProfileCatalog.ServiceExecutionFeature);
        mine.MapGet("/timer", async (ProjectTimeService time, CancellationToken ct) => (await time.MyTimerAsync(ct)).ToHttpResult())
            .RequireAnyPermission("projects.log_time", "projects.edit").WithName("GetMyTimer").Produces<MyTimerView>();
        mine.MapPost("/timer/start", async (TimerStartInput input, ProjectTimeService time, CancellationToken ct) => (await time.StartTimerAsync(input, ct)).ToHttpResult())
            .RequireAnyPermission("projects.log_time", "projects.edit").RequireIdempotencyKey().WithName("StartMyTimer").Produces<MyTimerView>();
        mine.MapPost("/timer/stop", async (ProjectTimeService time, CancellationToken ct) => (await time.StopMyTimerAsync(ct)).ToHttpResult())
            .RequireAnyPermission("projects.log_time", "projects.edit").RequireIdempotencyKey().WithName("StopMyTimer").Produces<TimerStopView>();
        mine.MapGet("/time-entries", async (DateOnly? week, ProjectTimeService time, CancellationToken ct) => (await time.MyWeekAsync(week, ct)).ToHttpResult())
            .RequireAnyPermission("projects.log_time", "projects.edit").WithName("GetMyTimeEntries").Produces<MyWeekView>();
    }
}
