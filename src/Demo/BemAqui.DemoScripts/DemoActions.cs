using System.Linq.Expressions;
using BemAqui.Platform.Application.Demo;
using BemAqui.SharedKernel;
using Hangfire;

namespace BemAqui.DemoScripts;

/// <summary>Ações da Plataforma → Tenants nos ambientes de demonstração: conferem papel e chave digitada e enfileiram o job (com o tenantId).</summary>
public sealed class DemoActions(IDemoCatalog catalog, IBackgroundJobClient jobs) : IDemoActions
{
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

    private async Task<Result> EnqueueAsync(string key, string confirmation, DemoRole role, string requestedBy, Action<DemoJobArgs, IBackgroundJobClient> enqueue,
        CancellationToken cancellationToken)
    {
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

        if (await catalog.ModelAsync((await catalog.FindDemoAsync(DemoTenants.KeyFor(DemoRole.Model, tenant.DemoBranch!), cancellationToken))?.Id ?? Guid.Empty, cancellationToken)
            is not { LastDay: not null })
        {
            return Error.Conflict("demo_model_missing", "O modelo do ramo ainda não foi gerado.");
        }

        enqueue(new DemoJobArgs(tenant.Id, requestedBy, Confirmation: tenant.Key), jobs);
        return Result.Success();
    }
}
