using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Início da assinatura por evento (REC-01a CA 8 e 9): a entrega, o aceite ou a conclusão da etapa do projeto do contrato ativam a assinatura agendada com
/// esse gatilho, com <c>started_on</c> = data do evento. Idempotente por (assinatura, gatilho): só a agendada muda, então evento repetido ou fora de ordem não
/// mexe no início. Roda no tenant do evento (outbox) e lê só as tabelas do Commercial. Revisão da REC-01b (M4): o início efetivo é
/// <c>max(data do evento, hoje)</c>, para um evento registrado com data passada não gerar mensalidades retroativas; a escolha vai ao log (e a auditoria guarda o
/// <c>started_on</c>).
/// </summary>
public sealed partial class SubscriptionActivationConsumer(ICommercialDb db, IEventPublisher events, TimeProvider clock, ILogger<SubscriptionActivationConsumer> logger)
    : IIntegrationEventConsumer<ProjectDelivered>, IIntegrationEventConsumer<TechnicalAcceptance>, IIntegrationEventConsumer<ProjectStageCompleted>
{
    public Task HandleAsync(ProjectDelivered integrationEvent, CancellationToken cancellationToken) => ActivateAsync(integrationEvent, cancellationToken);

    public Task HandleAsync(TechnicalAcceptance integrationEvent, CancellationToken cancellationToken) => ActivateAsync(integrationEvent, cancellationToken);

    public Task HandleAsync(ProjectStageCompleted integrationEvent, CancellationToken cancellationToken) => ActivateAsync(integrationEvent, cancellationToken);

    private async Task ActivateAsync(IProjectMilestoneReached reached, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reached);
        // O projeto tem de ser do contrato do evento (evento forjado ou de outro contrato não ativa nada).
        if (!await db.Projects.AnyAsync(p => p.Id == reached.ProjectId && p.ContractId == reached.ContractId, ct))
        {
            return;
        }

        var trigger = reached.Event;
        var scheduled = await db.ContractSubscriptions
            .Where(s => s.ContractId == reached.ContractId && s.Status == SubscriptionStatus.Scheduled && s.StartMode == SubscriptionStartMode.Event && s.TriggerEvent == trigger)
            .ToListAsync(ct);
        var changed = false;
        var startedOn = EffectiveStart(reached.OccurredOn, BusinessTime.Today(clock));
        foreach (var subscription in scheduled.Where(s => s.StartsOn(trigger, reached.StageCode)))
        {
            if (subscription.Activate(startedOn))
            {
                if (startedOn != reached.OccurredOn)
                {
                    LogStartMoved(logger, subscription.Id, reached.OccurredOn, startedOn);
                }

                events.Publish(new SubscriptionActivated(subscription.Id, subscription.ContractId, subscription.PartyId, startedOn));
                changed = true;
            }
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Início efetivo: a data do evento, mas nunca antes de hoje (sem retroativo).</summary>
    public static DateOnly EffectiveStart(DateOnly occurredOn, DateOnly today) => occurredOn > today ? occurredOn : today;

    [LoggerMessage(Level = LogLevel.Information, Message = "Assinatura {Subscription}: evento do projeto em {OccurredOn}, início efetivo em {StartedOn} (o início nunca fica no passado).")]
    private static partial void LogStartMoved(ILogger logger, Guid subscription, DateOnly occurredOn, DateOnly startedOn);
}
