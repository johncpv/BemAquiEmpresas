using BemAqui.BuildingBlocks.Tenancy;
using Hangfire;
using Hangfire.States;

namespace BemAqui.BuildingBlocks.Jobs;

/// <summary>
/// Um recorrente global por tipo de rotina (ADR 0006): ao disparar, enfileira um <typeparamref name="TJob"/>
/// por tenant ativo, na fila <see cref="Queue"/>. Não existe recorrente por tenant.
/// </summary>
public abstract class GlobalRecurringJob<TJob, TArgs>(ITenantDirectory directory, IBackgroundJobClient jobs)
    where TJob : TenantJob<TArgs>
{
    /// <summary>Fila das execuções por tenant (ex.: <see cref="JobQueues.Default"/>, <see cref="JobQueues.Email"/>).</summary>
    protected abstract string Queue { get; }

    /// <summary>Argumentos da execução de cada tenant.</summary>
    protected abstract TArgs ArgsFor(TenantInfo tenant);

    /// <summary>
    /// Filtro opcional antes de enfileirar (ex.: só tenants com o módulo liberado, PLN-01a CA 13). O job do tenant confere de novo no
    /// início, porque a liberação pode mudar entre o enfileiramento e a execução.
    /// </summary>
    protected virtual Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken) => Task.FromResult(true);

    public async Task<int> ExecuteAsync(CancellationToken cancellationToken)
    {
        var tenants = await directory.GetActiveAsync(cancellationToken);
        var enqueued = 0;
        foreach (var tenant in tenants.Where(t => t.Status == TenantStatus.Active))
        {
            if (!await ShouldEnqueueAsync(tenant, cancellationToken))
            {
                continue;
            }

            var args = ArgsFor(tenant);
            var tenantId = tenant.Id;
            jobs.Create<TJob>(j => j.ExecuteAsync(tenantId, args, CancellationToken.None), new EnqueuedState(Queue));
            enqueued++;
        }

        return enqueued;
    }
}

/// <summary>Filas separadas, com poucos workers (VPS compartilhada).</summary>
public static class JobQueues
{
    public const string Default = "default";
    public const string Outbox = "outbox";
    public const string Email = "email";
    public const string Fiscal = "fiscal";
    public const string Maintenance = "maintenance";

    /// <summary>Chamadas ao canal de venda (MKT-00d1). Premissa registrada na ADR 0060: um processo de jobs e dois trabalhadores para todas as filas; lote e tempo máximos mais rodízio impedem esta fila de ocupar <c>outbox</c> e <c>fiscal</c>.</summary>
    public const string Channels = "channels";

    public static readonly string[] All = [Default, Outbox, Email, Fiscal, Maintenance, Channels];
}
