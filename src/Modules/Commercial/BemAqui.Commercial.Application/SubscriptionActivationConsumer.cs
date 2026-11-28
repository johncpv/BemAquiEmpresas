using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Início da assinatura por evento (REC-01a CA 8 e 9): a entrega, o aceite ou a conclusão da etapa do projeto do contrato ativam a assinatura agendada com
/// esse gatilho, com <c>started_on</c> = data do evento. Idempotente por (assinatura, gatilho): só a agendada muda, então evento repetido ou fora de ordem não
/// mexe no início. Roda no tenant do evento (outbox) e lê só as tabelas do Commercial.
/// </summary>
public sealed class SubscriptionActivationConsumer(ICommercialDb db, IEventPublisher events)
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
        foreach (var subscription in scheduled.Where(s => s.StartsOn(trigger, reached.StageCode)))
        {
            if (subscription.Activate(reached.OccurredOn))
            {
                events.Publish(new SubscriptionActivated(subscription.Id, subscription.ContractId, subscription.PartyId, reached.OccurredOn));
                changed = true;
            }
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct);
        }
    }
}
