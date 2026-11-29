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
    /// na correção e na exclusão, a versão do lançamento no corpo. Lançamento de outro projeto, 404.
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
    }
}
