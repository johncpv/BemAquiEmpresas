using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Finance.Contracts;

namespace BemAqui.Finance.Application.PartnerReceivables;

/// <summary>
/// INT-08a CA 3: quando o banco confirma o cancelamento do boleto antigo de um título do aplicativo que mudou de valor ou vencimento, sai o boleto novo (na transação
/// do consumidor, outbox + inbox: no máximo uma vez por aviso). Revisão de segurança (M1): se o cancelamento for recusado ou o boleto antigo expirar, o título sai da
/// reemissão pendente e a cobrança fica "Pendente de configuração" (<c>billing_refused</c>), para a equipe financeira resolver no ERP.
/// </summary>
public sealed class PartnerReceivableSlipConsumer(PartnerReceivableService service)
    : IIntegrationEventConsumer<BillingSlipCancelled>, IIntegrationEventConsumer<BillingSlipCancelRefused>
{
    public Task HandleAsync(BillingSlipCancelled integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return integrationEvent.Expired
            ? service.ReissueStoppedAsync(integrationEvent.ReceivableId, cancellationToken)
            : service.ReissueAsync(integrationEvent.ReceivableId, cancellationToken);
    }

    public Task HandleAsync(BillingSlipCancelRefused integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return service.ReissueStoppedAsync(integrationEvent.ReceivableId, cancellationToken);
    }
}
