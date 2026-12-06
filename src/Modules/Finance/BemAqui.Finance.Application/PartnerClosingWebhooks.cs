using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Finance.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Tradutor do aceite e da recusa do fechamento para os avisos <c>period_closing.accepted</c> e <c>period_closing.rejected</c> (INT-09b, plano §4.4). Vai só para a
/// inscrição do aplicativo que enviou o fechamento (<see cref="OutboundWebhookMessage.OwnerAppId"/>); o <c>data</c> leva o <c>externalId</c> do aplicativo, a
/// competência, a situação e o resultado ou o motivo. Nunca id, conta, centro de custo ou nome do ERP. O motivo da recusa é texto livre: não viaja no evento (ADR 0037
/// §2), é lido do fechamento aqui. Roda na transação do consumidor (outbox + inbox).
/// </summary>
public sealed class PartnerClosingWebhooks(IOutboundWebhookPublisher publisher, IFinanceDb db, TimeProvider clock)
    : IIntegrationEventConsumer<PartnerPeriodClosingAccepted>, IIntegrationEventConsumer<PartnerPeriodClosingRejected>
{
    public Task HandleAsync(PartnerPeriodClosingAccepted integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return publisher.PublishAsync(new OutboundWebhookMessage("period_closing.accepted", integrationEvent.ClosingId, clock.GetUtcNow(), new Dictionary<string, object?>
        {
            ["external_id"] = integrationEvent.ExternalId, ["competence"] = integrationEvent.Competence, ["status"] = "accepted", ["result"] = integrationEvent.Result,
            ["automatic"] = integrationEvent.Automatically,
        }, integrationEvent.AppId), cancellationToken);
    }

    public async Task HandleAsync(PartnerPeriodClosingRejected integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var reason = await db.PartnerPeriodClosings.AsNoTracking().Where(c => c.Id == integrationEvent.ClosingId).Select(c => c.RejectionReason).FirstOrDefaultAsync(cancellationToken);
        await publisher.PublishAsync(new OutboundWebhookMessage("period_closing.rejected", integrationEvent.ClosingId, clock.GetUtcNow(), new Dictionary<string, object?>
        {
            ["external_id"] = integrationEvent.ExternalId, ["competence"] = integrationEvent.Competence, ["status"] = "rejected", ["reason"] = reason ?? string.Empty,
        }, integrationEvent.AppId), cancellationToken);
    }
}
