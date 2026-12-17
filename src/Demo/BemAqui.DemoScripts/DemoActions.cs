using System.Linq.Expressions;
using BemAqui.BuildingBlocks.Demo;
using BemAqui.Platform.Application.Demo;
using BemAqui.SharedKernel;
using Hangfire;
using Microsoft.Extensions.Options;

namespace BemAqui.DemoScripts;

/// <summary>
/// Ações da Plataforma → Tenants nos ambientes de demonstração: conferem a demonstração ligada (B8), o papel, a chave digitada e o ramo livre (M1, 409) e
/// enfileiram o job (com o tenantId). A auditoria do pedido e da recusa fica no endpoint, antes de chamar aqui (B6).
/// </summary>
public sealed class DemoActions(IDemoCatalog catalog, IDemoDatabaseAdmin databases, IBackgroundJobClient jobs, IOptions<DemoOptions> options, TimeProvider clock)
    : IDemoActions
{
    public const string BusyCode = "demo_busy";
    public const string BusyMessage = "Já há uma operação em andamento neste ramo (geração, avanço, restauração ou recarga). Tente de novo quando ela terminar.";

    /// <summary>
    /// Execução "em andamento" sem sinal de vida (etapa) há mais que isso não segura o ramo: o processo morreu sem fechar o registro (a trava do banco já caiu
    /// com a conexão). Antes contava pelo início (6 h), e a geração de um ramo grande leva ~2,5 h; agora conta pelo último dia gravado.
    /// </summary>
    public static readonly TimeSpan BusyWindow = BemAqui.Platform.Domain.DemoRun.StaleAfter;

    public Task<Result> RestoreShowcaseAsync(string key, string confirmation, string requestedBy, CancellationToken cancellationToken) =>
        EnqueueAsync(key, confirmation, DemoRole.Showcase, requestedBy, (args, client) =>
        {
            Expression<Func<DemoShowcaseRestoreJob, Task>> call = j => j.ExecuteAsync(args, CancellationToken.None);
            client.Enqueue(call);
        }, cancellationToken);

    public Task<Result> ReloadLabAsync(string key, string confirmation, string requestedBy, CancellationToken cancellationToken) =>
        EnqueueAsync(key, confirmation, DemoRole.Lab, requestedBy, (args, client) =>
        {
            Expression<Func<DemoLabReloadJob, Task>> call = j => j.ExecuteAsync(args, CancellationToken.None);
            client.Enqueue(call);
        }, cancellationToken);

    /// <summary>Demonstração desligada ou sem o role próprio de banco (B1): nada roda.</summary>
    internal static Error? Unavailable(DemoOptions options, IDemoDatabaseAdmin databases) =>
        !options.Enabled
            ? Error.Conflict(DemoErrors.DisabledCode, "Os ambientes de demonstração não estão ligados neste servidor.")
            : !databases.IsConfigured
                ? Error.Conflict(DemoErrors.DisabledCode, "Falta a connection string do bemaqui_demo_admin (ConnectionStrings:DemoAdmin): a demonstração não roda sem ela.")
                : null;

    internal static Error Busy() => Error.Conflict(BusyCode, BusyMessage);

    private async Task<Result> EnqueueAsync(string key, string confirmation, DemoRole role, string requestedBy, Action<DemoJobArgs, IBackgroundJobClient> enqueue,
        CancellationToken cancellationToken)
    {
        if (Unavailable(options.Value, databases) is { } unavailable)
        {
            return unavailable;
        }

        var tenant = await catalog.FindDemoAsync(key, cancellationToken);
        if (tenant is null || tenant.DemoRole != role)
        {
            return Error.NotFound(Error.Codes.NotFound, role == DemoRole.Lab ? "Laboratório de demonstração não encontrado." : "Vitrine de demonstração não encontrada.");
        }

        if (!string.Equals(confirmation?.Trim(), tenant.Key, StringComparison.Ordinal))
        {
            const string message = "Digite a chave da empresa para confirmar.";
            return Error.Validation("demo_confirmation", message, new Dictionary<string, string[]> { ["confirmation"] = [message] });
        }

        if (await catalog.BranchBusyAsync(tenant.DemoBranch!, clock.GetUtcNow() - BusyWindow, cancellationToken))
        {
            return Busy();
        }

        if (await catalog.ModelAsync((await catalog.FindDemoAsync(DemoTenants.KeyFor(DemoRole.Model, tenant.DemoBranch!), cancellationToken))?.Id ?? Guid.Empty, cancellationToken)
            is not { LastDay: not null })
        {
            return Error.Conflict("demo_model_missing", "O modelo do ramo ainda não foi gerado.");
        }

        enqueue(new DemoJobArgs(tenant.Id, requestedBy, Confirmation: tenant.Key), jobs);
        return Result.Success();
    }
}
