using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Contracts;
using BemAqui.Identity.Contracts;

namespace BemAqui.Finance.Application.PartnerLimits;

/// <summary>
/// INT-18 CA 6 (B1): o teto nasce na primeira conexão do aplicativo parceiro, ligado com os padrões do tenant, e os Proprietários são avisados. Reconectar mantém
/// os limites e o consumo do dia (a linha já existe: nada muda). O Conecta (primeira parte) não tem teto: não informa recebimento.
/// </summary>
public sealed class PartnerLimitConnectionConsumer(IAppDefinitions apps, PartnerLimitGate gate, INotificationService notifications, IUserDirectory users)
    : IIntegrationEventConsumer<AppConnected>
{
    public async Task HandleAsync(AppConnected integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (apps.Find(integrationEvent.ClientId) is not { IsFirstParty: false } definition)
        {
            return;
        }

        var state = await gate.StateAsync(definition.ClientId, cancellationToken);
        if (state.Born)
        {
            await PartnerReceivableService.NotifyBornAsync(notifications, users, definition.ClientId, definition.Name, state.Values, cancellationToken);
        }
    }
}

/// <summary>
/// INT-18 CA 9 e 29 (D12): a operação recusada ou não executada vira o aviso <c>receivable.operation_rejected</c> / <c>receivable.operation_not_executed</c> só
/// para o aplicativo dono, com o id da operação, o <c>externalId</c>, o resultado e o código do motivo (sem nome de pessoa nem texto interno). A aprovada usa os
/// avisos de sempre (<c>receivable.settled</c>, <c>receivable.cancelled</c>).
/// </summary>
public sealed class PartnerOperationWebhooks(IOutboundWebhookPublisher publisher) : IIntegrationEventConsumer<PartnerOperationDecided>
{
    public Task HandleAsync(PartnerOperationDecided integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var data = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["pending_operation_id"] = integrationEvent.OperationId, ["external_id"] = integrationEvent.ExternalId, ["result"] = integrationEvent.Result,
            ["reason"] = integrationEvent.Reason,
        };
        return publisher.PublishAsync(new OutboundWebhookMessage(integrationEvent.Type, integrationEvent.OperationId, integrationEvent.OccurredAt, data,
            integrationEvent.AppId), cancellationToken);
    }
}
