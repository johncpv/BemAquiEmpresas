using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.BuildingBlocks.Web;

/// <summary>
/// Comando sem documento-pai protegido contra clique duplo e reenvio (ADR 0019, FND-09e CA 15): exige o cabeçalho
/// <c>Idempotency-Key</c>; a mesma chave com o mesmo corpo devolve a resposta original sem gravar de novo; com outro corpo,
/// 422 <c>idempotency_key_reused</c>; enquanto o primeiro envio está em andamento, 409 <c>idempotency_in_progress</c>.
/// </summary>
public static partial class IdempotencyFilter
{
    public const string Header = "Idempotency-Key";

    public static RouteHandlerBuilder RequireIdempotencyKey(this RouteHandlerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (!Guid.TryParse(http.Request.Headers[Header].ToString(), out var sent) || sent == Guid.Empty)
            {
                // Aplicativo conectado (INT-03 CA 12): 400, erro do cliente da API; pessoa segue com o 422 do formulário.
                return ConnectionOf(http) is not null
                    ? Results.Problem(detail: "Envie o cabeçalho Idempotency-Key (um UUID por envio).", statusCode: StatusCodes.Status400BadRequest, title: "Requisição inválida",
                        extensions: new Dictionary<string, object?> { ["code"] = "idempotency_key_required" })
                    : Error.Validation("idempotency_key_required", "Envie o cabeçalho Idempotency-Key.").ToProblem();
            }

            var key = StoredKey(http, sent);
            var db = http.RequestServices.GetRequiredService<BemAquiDbContext>();
            var json = http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
            var scope = Scope(http);
            var hash = BodyHash(context, json);
            var clock = http.RequestServices.GetRequiredService<TimeProvider>();
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO shared.idempotency_records (key, scope, body_hash, created_at) VALUES ({key}, {scope}, {hash}, {clock.GetUtcNow()}) ON CONFLICT (key) DO NOTHING",
                http.RequestAborted);
            if (inserted == 0)
            {
                return await ReplayAsync(http, db, key, scope, hash, clock, http.RequestAborted);
            }

            object? result;
            try
            {
                result = await next(context);
            }
            catch
            {
                await ForgetAsync(db, key);
                throw;
            }

            if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 } success)
            {
                var body = result is IValueHttpResult value ? JsonSerializer.Serialize(value.Value, json) : null;
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE shared.idempotency_records SET status_code = {success.StatusCode}, response = {body} WHERE key = {key}",
                    CancellationToken.None);
            }
            else
            {
                // Recusa (422, 409...) não fica guardada: o usuário corrige e reenvia com a mesma chave.
                await ForgetAsync(db, key);
            }

            return result;
        });
    }

    private static async Task<object?> ReplayAsync(HttpContext http, BemAquiDbContext db, Guid key, string scope, string hash, TimeProvider clock, CancellationToken ct)
    {
        var record = await db.IdempotencyRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Key == key, ct);
        if (record is null)
        {
            return Error.Conflict("idempotency_in_progress", "O mesmo envio ainda está em andamento. Aguarde e atualize a tela.").ToProblem();
        }

        if (record.Scope != scope || record.BodyHash != hash)
        {
            return Reused(scope.Contains(" app:", StringComparison.Ordinal)).ToProblem();
        }

        if (record.StatusCode is not { } status)
        {
            return Error.Conflict("idempotency_in_progress", "O mesmo envio ainda está em andamento. Aguarde e atualize a tela.").ToProblem();
        }

        if (scope.Contains(" app:", StringComparison.Ordinal)
            && http.RequestServices.GetService<Tenancy.TenantContextHolder>()?.Resolved?.IsSandbox == true)
        {
            // INT-17 (checklist de homologação, item 3): o reenvio do aplicativo fica marcado, só em empresa de teste (como o 429); só a hora, nada do corpo.
            // B1 da revisão: a marca nunca troca a resposta guardada por um 500; falha só vai para o log, com o tipo.
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE shared.idempotency_records SET replayed_at = {clock.GetUtcNow()} WHERE key = {key}",
                    CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogReplayMarkFailed(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(IdempotencyFilter)), ex.GetType().Name);
            }
        }

        return record.Response is null ? Results.StatusCode(status) : Results.Content(record.Response, "application/json", Encoding.UTF8, status);
    }

    /// <summary>
    /// Método, rota e usuário ("POST /api/v1/finance/transfers 0192…"; "-" sem usuário): a chave de outra pessoa nunca
    /// devolve a resposta guardada para quem não a enviou (D19).
    /// </summary>
    /// <remarks>
    /// VND-02a CA 3, ADR 0053 §13 e INT-04 CA 6: para principal de aplicativo (claim <see cref="ConnectionClaim"/>), o escopo é o <b>aplicativo</b>
    /// (claim <c>app</c>), não a conexão nem o autorizador: "POST /api/v1/… app:{client_id}". Reconectar não perde a idempotência; o tenant já separa o banco.
    /// </remarks>
    public static string Scope(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? http.Request.Path.Value;
        if (ConnectionOf(http) is not null)
        {
            var app = http.User.FindFirst(Security.AppClaims.App)?.Value ?? "-";
            return http.Request.Method + " " + route + " app:" + app;
        }

        var user = http.RequestServices.GetService<Identity.ICurrentUser>()?.UserId;
        return http.Request.Method + " " + route + " " + (user?.ToString() ?? "-");
    }

    /// <summary>
    /// Chave gravada (INT-06a-2 CA 19, sem migration): a do Conecta e a de pessoa ficam como vieram; a de aplicativo parceiro é prefixada pelo
    /// <c>client_id</c>, derivada como os 16 primeiros bytes do SHA-256 de "{client_id}:{chave}". Assim a chave de um aplicativo nunca colide com a de outro
    /// (B nunca recebe 409 nem a resposta de A).
    /// </summary>
    public static Guid StoredKey(HttpContext http, Guid sent)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (ConnectionOf(http) is null || http.RequestServices.GetService<Security.ConnectedAppContext>()?.Current is not { IsFirstParty: false } grant)
        {
            return sent;
        }

        return PartnerKey(grant.ClientId, sent);
    }

    public static Guid PartnerKey(string clientId, Guid sent)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(clientId + ":" + sent.ToString("D")));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>Claim da conexão do aplicativo conectado no token (ADR 0053 §4).</summary>
    public const string ConnectionClaim = "conn";

    private static string? ConnectionOf(HttpContext http) => http.User?.FindFirst(ConnectionClaim)?.Value is { Length: > 0 } c ? c : null;

    /// <summary>A mesma chave com outro corpo: 422 para pessoa (formulário reaberto); 409 para aplicativo (ADR 0053 §13).</summary>
    internal static Error Reused(bool app) => app
        ? Error.Conflict("idempotency_key_reused", "Esta chave já foi usada em outro envio deste aplicativo.")
        : Error.Validation("idempotency_key_reused", "Esta chave já foi usada em outro envio. Abra o formulário de novo.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível marcar o reenvio do aplicativo na idempotência ({ExceptionType}).")]
    private static partial void LogReplayMarkFailed(ILogger logger, string exceptionType);

    private static Task<int> ForgetAsync(BemAquiDbContext db, Guid key) =>
        db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM shared.idempotency_records WHERE key = {key}", CancellationToken.None);

    /// <summary>Hash dos argumentos vindos da requisição (corpo e rota), sem os serviços injetados.</summary>
    private static string BodyHash(EndpointFilterInvocationContext context, JsonSerializerOptions json)
    {
        var services = context.HttpContext.RequestServices.GetService<IServiceProviderIsService>();
        var values = context.Arguments.Where(a => a is not null && a is not CancellationToken && a is not HttpContext && services?.IsService(a.GetType()) != true);
        var text = JsonSerializer.Serialize(values.Select(v => JsonSerializer.SerializeToElement(v, v!.GetType(), json)), json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
