using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Finance.Contracts;

namespace BemAqui.Finance.Application.PartnerReceivables;

/// <summary>
/// INT-08a CA 3: quando o banco confirma o cancelamento do boleto antigo de um título do aplicativo que mudou de valor ou vencimento, sai o boleto novo (na transação
/// do consumidor, outbox + inbox: no máximo uma vez por aviso). Boleto expirado, ou título sem reemissão pendente, não faz nada.
/// </summary>
public sealed class PartnerReceivableSlipConsumer(PartnerReceivableService service) : IIntegrationEventConsumer<BillingSlipCancelled>
{
    public Task HandleAsync(BillingSlipCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return integrationEvent.Expired ? Task.CompletedTask : service.ReissueAsync(integrationEvent.ReceivableId, cancellationToken);
    }
}
