using System.Reflection;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BemAqui.BuildingBlocks.Web;

/// <summary>
/// Conflito de concorrência (ADR 0019, FND-09e CA 13): <see cref="DbUpdateConcurrencyException"/> vira 409 ProblemDetails
/// <c>concurrency_conflict</c>, com o nome do documento da entidade em conflito. Deadlock (40P01) e falha de serialização (40001) do PostgreSQL entre duas
/// gravações do mesmo documento são o mesmo caso de corrida (uma transação perdeu): também viram 409 em vez de 500, e quem chamou pode tentar de novo.
/// </summary>
public sealed class ConcurrencyExceptionHandler : IExceptionHandler
{
    public const string Code = "concurrency_conflict";

    public static Error ToError(DbUpdateConcurrencyException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var type = exception.Entries.Count > 0 ? exception.Entries[0].Metadata.ClrType : null;
        var name = type?.GetCustomAttribute<DocumentNameAttribute>()?.Name ?? "O registro";
        return Error.Conflict(Code, name + " mudou desde que você abriu. Recarregue.");
    }

    public static bool IsLostRace(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure })
            {
                return true;
            }
        }

        return false;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (exception is DbUpdateConcurrencyException concurrency)
        {
            await ToError(concurrency).ToProblem().ExecuteAsync(httpContext);
            return true;
        }

        if (IsLostRace(exception))
        {
            await Error.Conflict(Code, "Outra operação mexeu nos mesmos dados ao mesmo tempo. Tente de novo.").ToProblem().ExecuteAsync(httpContext);
            return true;
        }

        return false;
    }
}
