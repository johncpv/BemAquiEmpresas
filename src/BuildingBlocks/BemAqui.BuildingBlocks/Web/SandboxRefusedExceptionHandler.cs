using BemAqui.BuildingBlocks.Sandbox;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace BemAqui.BuildingBlocks.Web;

/// <summary>
/// Segunda barreira do ambiente de teste que chegou à rota (revisão de segurança da INT-12a, M8): a <see cref="SandboxRefusedException"/> de um adaptador vira
/// 409 <c>live_only</c> ("Indisponível no ambiente de teste.") em vez de 500. A primeira barreira (o serviço) continua respondendo a recusa própria.
/// </summary>
public sealed class SandboxRefusedExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SandboxRefusedException)
            {
                await SandboxErrors.LiveOnly(SandboxErrors.UnavailableMessage).ToProblem().ExecuteAsync(httpContext);
                return true;
            }
        }

        return false;
    }
}
