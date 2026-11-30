using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Rodada diária do ciclo de vida (REC-01e): encerra a assinatura com prazo final vencido (CA 10), sugere a suspensão por atraso a quem tem
/// <c>subscriptions.edit</c> (CA 4, nunca suspende sozinha) e conclui o contrato cujas assinaturas acabaram (CA 11). Idempotente.
/// </summary>
public sealed class SubscriptionLifecycleDailyService(
    ICommercialDb db, IOverdueReader overdue, IReceivables receivables, ContractCompletionConsumer completion, IUserDirectory users, INotificationService notifications,
    IEventPublisher events, TimeProvider clock)
{
    public const string OverdueType = "subscriptions.overdue_suggestion";

    public async Task<int> RunDailyAsync(CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var ended = await EndTermsAsync(today, cancellationToken);
        await SuggestSuspensionsAsync(today, cancellationToken);
        await CompleteContractsAsync(today, cancellationToken);
        return ended;
    }

    private async Task<int> EndTermsAsync(DateOnly today, CancellationToken ct)
    {
        var due = await db.ContractSubscriptions.Where(s => s.Status == SubscriptionStatus.Active && !s.AutoRenew && s.EndsOn != null && s.EndsOn < today).ToListAsync(ct);
        foreach (var s in due)
        {
            db.SubscriptionChanges.Add(SubscriptionChange.Applied(s, SubscriptionChangeKind.End, today, null, null, clock.GetUtcNow(), s.EndsOn));
            s.End(today);
            events.Publish(new SubscriptionEnded(s.Id, s.ContractId, s.EndsOn!.Value));
        }

        if (due.Count > 0)
        {
            // xmin: a ação do usuário na mesma assinatura ao mesmo tempo faz esta rodada falhar; o Hangfire repete.
            await db.SaveChangesAsync(ct);
        }

        return due.Count;
    }

    private async Task SuggestSuspensionsAsync(DateOnly today, CancellationToken ct)
    {
        var watched = await db.ContractSubscriptions.AsNoTracking().Where(s => s.Status == SubscriptionStatus.Active && s.SuspendOnOverdue)
            .Select(s => new { s.Id, s.ContractId, s.PlanName, s.SuspendAfterDays }).ToListAsync(ct);
        if (watched.Count == 0)
        {
            return;
        }

        var editors = await users.UsersWithPermissionAsync("subscriptions.edit", ct);
        foreach (var group in watched.GroupBy(s => s.SuspendAfterDays))
        {
            foreach (var late in await overdue.OverdueAsync(group.Select(s => s.Id).ToList(), today.AddDays(-group.Key), ct))
            {
                var s = group.First(x => x.Id == late.SubscriptionId);
                var plan = s.PlanName.Length > 80 ? s.PlanName[..80] : s.PlanName;
                foreach (var user in editors)
                {
                    await notifications.NotifyOnceAsync(user, OverdueType, $"Assinatura {plan} com mensalidade há mais de {group.Key} dias em atraso: avalie suspender",
                        SubscriptionAdjustmentService.Link(s.ContractId), $"subscription-overdue:{s.Id:N}:{late.OldestDueDate:yyyyMMdd}", ct);
                }
            }
        }
    }

    /// <summary>
    /// CA 11: contrato ativo cujas assinaturas acabaram (encerradas ou canceladas com o fim passado). Sem projeto: conclui se as parcelas próprias estão pagas
    /// ou canceladas; com projeto, a regra do projeto (COM-04b) decide.
    /// </summary>
    private async Task CompleteContractsAsync(DateOnly today, CancellationToken ct)
    {
        var candidates = await db.ContractSubscriptions.AsNoTracking()
            .Where(s => s.Status == SubscriptionStatus.Ended || (s.Status == SubscriptionStatus.Cancelled && (s.EndsOn == null || s.EndsOn < today)))
            .Join(db.Contracts.AsNoTracking().Where(c => c.Status == ContractStatus.Active), s => s.ContractId, c => c.Id, (s, c) => c.Id).Distinct().ToListAsync(ct);
        foreach (var contractId in candidates)
        {
            var subscriptions = await db.ContractSubscriptions.AsNoTracking().Where(s => s.ContractId == contractId).ToListAsync(ct);
            if (!subscriptions.All(s => s.IsOver(today)))
            {
                continue;
            }

            if (await db.Projects.AsNoTracking().AnyAsync(p => p.ContractId == contractId, ct))
            {
                await completion.TryCompleteContractAsync(contractId, ct);
                continue;
            }

            if ((await receivables.ForContractAsync(contractId, ct)).Any(p => p.Status is not (ReceivableStatus.Paid or ReceivableStatus.Cancelled)))
            {
                continue;
            }

            var contract = await db.Contracts.FirstAsync(c => c.Id == contractId, ct);
            if (contract.Status == ContractStatus.Active)
            {
                contract.Status = ContractStatus.Completed;
                contract.CompletedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
            }
        }
    }
}

public sealed record SubscriptionLifecycleArgs;

/// <summary>Ciclo de vida das assinaturas de um tenant (REC-01e), com <c>tenantId</c>; só com o módulo liberado.</summary>
public sealed class SubscriptionLifecycleJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<SubscriptionLifecycleJob> logger)
    : TenantJob<SubscriptionLifecycleArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, SubscriptionLifecycleArgs args, CancellationToken cancellationToken) =>
        services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(SubscriptionAdjustmentJob.Module) != true
            ? Task.CompletedTask
            : services.GetRequiredService<SubscriptionLifecycleDailyService>().RunDailyAsync(cancellationToken);
}

/// <summary>Recorrente diário (05:30 de São Paulo, antes da ativação e da cobrança) que enfileira o ciclo de vida por tenant com o módulo liberado.</summary>
public sealed class SubscriptionLifecycleRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<SubscriptionLifecycleJob, SubscriptionLifecycleArgs>(directory, jobs)
{
    public const string Id = "commercial-subscription-lifecycle";
    public const string Cron = "30 5 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override SubscriptionLifecycleArgs ArgsFor(TenantInfo tenant) => new();

    protected override Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken) =>
        SubscriptionAdjustmentJob.ReleasedAsync(resolver, tenant, cancellationToken);
}
