using System.Reflection;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BemAqui.BuildingBlocks.Web;

/// <summary>
/// Conflito de concorrência (ADR 0019, FND-09e CA 13): <see cref="DbUpdateConcurrencyException"/> vira 409 ProblemDetails
/// <c>concurrency_conflict</c>, com o nome do documento da entidade em conflito. Deadlock (40P01) e falha de serialização (40001) do PostgreSQL entre duas
/// gravações do mesmo documento são o mesmo caso de corrida (uma transação perdeu): também viram 409 em vez de 500, e quem chamou pode tentar de novo.
/// </summary>
public sealed class ConcurrencyExceptionHandler(ILogger<ConcurrencyExceptionHandler> logger) : IExceptionHandler
{
    public const string Code = "concurrency_conflict";

    public static Error ToError(DbUpdateConcurrencyException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var type = exception.Entries.Count > 0 ? exception.Entries[0].Metadata.ClrType : null;
        var name = type?.GetCustomAttribute<DocumentNameAttribute>()?.Name ?? "O registro";
        return Error.Conflict(Code, name + " mudou desde que você abriu. Recarregue.");
    }

    private static readonly Action<ILogger, string?, string, string?, Exception?> LostRaceLogger = LoggerMessage.Define<string?, string, string?>(LogLevel.Warning,
        new EventId(1, "LostRace"), "Corrida perdida no banco (SqlState {SqlState}) em {Method} {Path}: respondendo 409 concurrency_conflict.");

    private static void LostRaceLog(ILogger logger, Exception exception, string? sqlState, string method, string? path) => LostRaceLogger(logger, sqlState, method, path, exception);

    private static string? SqlStateOf(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pg)
            {
                return pg.SqlState;
            }
        }

        return null;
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
            // O middleware do .NET 10 não loga quando o handler devolve true: sem este registro o deadlock viraria 409 sem rastro.
            var sqlState = SqlStateOf(exception);
            LostRaceLog(logger, exception, sqlState, httpContext.Request.Method, httpContext.Request.Path.Value);
            await Error.Conflict(Code, "Outra operação mexeu nos mesmos dados ao mesmo tempo. Tente de novo.").ToProblem().ExecuteAsync(httpContext);
            return true;
        }

        return false;
    }
}
