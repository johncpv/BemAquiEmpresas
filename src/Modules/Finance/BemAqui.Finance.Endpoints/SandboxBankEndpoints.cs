using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.PartnerReceivables;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace BemAqui.Finance.Endpoints;

/// <summary>
/// Rotas de simulação do banco (INT-12b CA 9 a 11 e 13), no grupo <c>/integration/sandbox</c>: o middleware de tenant responde 404 em empresa real antes da
/// autenticação (INT-12a CA 3 e 15) e o <see cref="ISandboxBank"/> confere de novo (<c>SandboxGuard</c>). Escopo <c>finance.create</c>, <c>Idempotency-Key</c>
/// obrigatório e o limite de taxa da API de integração. Título de outro aplicativo ou inexistente: 404 igual. A nota fiscal não tem rota de simulação (CA 12):
/// o emissor simulado resolve na hora.
/// </summary>
internal static class SandboxBankEndpoints
{
    public const int MaxBodyBytes = 64 * 1024;

    public static IEndpointRouteBuilder MapSandboxBank(this IEndpointRouteBuilder api)
    {
        var group = api.MapIntegrationGroup(AppContracts.PartnerFinanceV1).MapGroup("/sandbox").WithTags("Sandbox");
        group.MapPost("/receivables/{externalId}/pay", async (string externalId, SandboxPayBody? body, ISandboxBank bank, CancellationToken ct) =>
                (await bank.PayAsync(externalId, body, ct)).ToHttpResult())
            .RequirePermission("finance.create").RequireIdempotencyKey().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
            .WithName("IntegrationSandboxPayReceivable").Produces<PartnerReceivableView>();
        group.MapPost("/receivables/{externalId}/overdue", async (string externalId, ISandboxBank bank, CancellationToken ct) =>
                (await bank.ExpireAsync(externalId, ct)).ToHttpResult())
            .RequirePermission("finance.create").RequireIdempotencyKey()
            .WithName("IntegrationSandboxOverdueReceivable").Produces<PartnerReceivableView>();
        group.MapPost("/statement-lines", async (SandboxStatementLinesBody body, ISandboxBank bank, CancellationToken ct) =>
                (await bank.AddStatementLinesAsync(body, ct)).ToHttpResult())
            .RequirePermission("finance.create").RequireIdempotencyKey().WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes))
            .WithName("IntegrationSandboxStatementLines").Produces<SandboxStatementLinesResult>();
        return api;
    }
}
