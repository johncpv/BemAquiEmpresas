using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace BemAqui.Configurator.Endpoints;

/// <summary>
/// Teto do corpo das rotas do configurador antes de qualquer leitura (CFG-02e, revisão M-1): <c>Content-Length</c> acima de 6 MB (o arquivo de 2 MB dentro do
/// JSON, com folga para o escape) recebe 413 sem ligar o binding, a chave de idempotência nem a desserialização. Envio sem <c>Content-Length</c> segue limitado
/// pelo <c>RequestSizeLimit</c> da rota e pela leitura com teto das rotas que leem o corpo à mão.
/// </summary>
public sealed class ConfiguratorBodyLimitStartupFilter : IStartupFilter
{
    public const string PathPrefix = "/api/v1/configurator";

    public const long MaxBytes = 6L * 1024 * 1024;

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        ArgumentNullException.ThrowIfNull(next);
        return app =>
        {
            app.Use(async (context, pipeline) =>
            {
                if (context.Request.ContentLength > MaxBytes && context.Request.Path.StartsWithSegments(PathPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    await Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "O conteúdo enviado é grande demais.",
                        detail: "O conteúdo enviado é grande demais. Um arquivo do configurador tem até 2 MB.",
                        extensions: new Dictionary<string, object?> { ["code"] = "payload_too_large" }).ExecuteAsync(context);
                    return;
                }

                await pipeline(context);
            });
            next(app);
        };
    }
}
