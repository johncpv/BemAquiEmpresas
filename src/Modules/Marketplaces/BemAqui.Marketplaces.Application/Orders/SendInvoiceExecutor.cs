using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Executor do <c>orders.invoice</c> (MKT-00p CA 13 a 15): entrega ao canal o XML da nota do pedido. Confere de novo, na hora: o pedido é da conta, a entrega está
/// pendente e a nota é a autorizada de produção do pedido, lida pelo contrato do Fiscal com o hash conferido. O XML só existe em memória: não vai no
/// <c>payload</c>, em log, em <c>health_events</c> nem em mensagem. Credencial, limite e falha passageira ficam com a fila (tenta de novo); recusa do canal e
/// tentativas esgotadas abrem a pendência "Nota não entregue ao canal".
/// </summary>
public sealed class SendInvoiceExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    public string Kind => OrderSyncKinds.Invoice;

    public SyncPriority Priority => SyncPriority.ChannelOrder;

    /// <summary>MKT-01f CA 4: quantas vezes a entrega já esperou o envio ficar pronto no canal (número, conferido como id pela fila).</summary>
    public const string WaitsKey = "waits";

    public IReadOnlyCollection<string> PayloadKeys => [WaitsKey];

    /// <summary>MKT-01f: a entrega custa o que o conector declara (releitura do pedido e do envio, conferência e o envio do XML); o que não foi usado volta.</summary>
    public int CallCost(IMarketplaceConnector connector) => Math.Max(1, connector?.SendInvoiceCalls ?? 1);

    public const string NotReadyGaveUp = "O envio ainda não aceita a nota no canal depois de várias esperas: confira o pedido no canal e reenvie a nota.";

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cost = CallCost(context.Connector);
        var meter = new ChannelCallMeter();
        SyncExecution Charged(SyncExecution execution) => meter.Made > cost
            ? execution with { CallsExtra = meter.Made - cost }
            : execution with { CallsUnused = cost - meter.Made };
        var execution = await RunAsync(context, meter, cancellationToken);
        return Charged(execution);
    }

    private async Task<SyncExecution> RunAsync(SyncContext context, ChannelCallMeter meter, CancellationToken cancellationToken)
    {
        var order = ChannelValues.IsExternalId(context.Key) ? await LoadAsync(context.Call.Account.AccountId, context.Key, cancellationToken) : null;
        if (order is null || order.InvoiceSendStatus != ChannelInvoiceSendStatus.Pending || order.SalesOrderId is not { } salesOrderId
            || (order.InvoiceId is null && !order.HasExternalInvoice))
        {
            return SyncExecution.NoCall;
        }

        // Revisão B3: o pedido cancelado ou devolvido no canal, ou o pedido de venda cancelado depois do envio do XML, não leva nota ao canal.
        if (!context.Connector.Capabilities.HasFlag(ConnectorCapabilities.InvoiceUpload) || order.CancelledInChannel
            || await services.GetRequiredService<ISalesOrderLookup>().FindAsync(salesOrderId, cancellationToken) is null or { Status: SalesOrderStatus.Cancelled })
        {
            order.MarkInvoiceNotRequired();
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        // MKT-00p3: o XML de fora vem do anexo do pedido (leitura auditada), conferido pelo hash gravado; a nota do sistema, do contrato do Fiscal.
        var xml = order.HasExternalInvoice ? await ExternalXmlAsync(order, cancellationToken)
            : await services.GetRequiredService<ISalesOrderInvoicing>().AuthorizedXmlAsync(salesOrderId, order.InvoiceId!.Value, cancellationToken);
        if (xml is null || !string.Equals(xml.AccessKey, order.InvoiceAccessKey, StringComparison.Ordinal))
        {
            await FailAsync(order, "A nota não está autorizada em produção para este pedido, ou o arquivo dela não confere.", cancellationToken);
            return SyncExecution.NoCall;
        }

        // MKT-01f: só a chave do espelho da conta dona vai ao conector (nunca um id da requisição ou do aviso); ele relê o pedido e o envio com o acesso da conta.
        var result = await context.Connector.SendInvoiceAsync(context.Call, order.ExternalId, xml.Content, xml.AccessKey, meter, cancellationToken);
        if (result is not null && result.IsSuccess && result.Value is not null)
        {
            await DeliveredAsync(order, result.Value.Accepted, cancellationToken);
            return SyncExecution.Ok;
        }

        var error = result?.Error ?? ConnectorError.Transient();
        switch (error)
        {
            case ConnectorError.ConflictError { Code: ChannelInvoiceCodes.AlreadySent }:
                await DeliveredAsync(order, true, cancellationToken);
                return SyncExecution.Ok;
            case ConnectorError.ConflictError { Code: ChannelInvoiceCodes.NotRequired }:
                // MKT-01f CA 5 e 8: o envio já saiu, foi entregue ou cancelado, ou é do centro do canal: nada vai.
                await SaveReappliedAsync(order, o =>
                {
                    if (o.InvoiceSendStatus == ChannelInvoiceSendStatus.Pending)
                    {
                        o.MarkInvoiceNotRequired();
                    }
                }, cancellationToken);
                return SyncExecution.Ok;
            case ConnectorError.ConflictError { Code: ChannelInvoiceCodes.NotReady }:
                await NotReadyAsync(context, order, cancellationToken);
                return SyncExecution.Ok;
            case ConnectorError.ConflictError { Code: ChannelInvoiceCodes.StateUnknown }:
                // Revisão de segurança B3: situação fora das conhecidas não libera a nota em silêncio; avisa na Saúde (agrupado) e espera, com o mesmo teto.
                await services.GetRequiredService<IChannelHealth>().RecordAsync(context.Call.Account.AccountId, HealthKinds.OrderInvoiceStateUnknown,
                    ChannelInvoiceCodes.StateUnknown, HealthSeverity.Warning, StateUnknownHealth, cancellationToken);
                await NotReadyAsync(context, order, cancellationToken);
                return SyncExecution.Ok;
            case ConnectorError.UnauthorizedError or ConnectorError.AppUnauthorizedError or ConnectorError.RateLimitedError or ConnectorError.TransientError:
                // Credencial, limite e falha passageira (inclui a resposta ambígua do envio): a fila tenta de novo, e o conector confere no canal antes de reenviar.
                return SyncExecution.Fail(error);
            case ConnectorError.RejectedError { Code: ChannelInvoiceCodes.SendInChannel } inChannel:
                await SaveReappliedAsync(order, o =>
                {
                    if (o.InvoiceSendStatus == ChannelInvoiceSendStatus.Pending)
                    {
                        o.MarkInvoiceInChannel(inChannel.SafeMessage);
                        o.OpenPending(ChannelOrderPendingKinds.InvoiceInChannel, o.InvoiceSendError, null, clock.GetUtcNow());
                    }
                }, cancellationToken);
                return SyncExecution.Ok;
            case ConnectorError.RejectedError rejected:
                await FailAsync(order, rejected.SafeMessage, cancellationToken);
                await RefusedHealthAsync(context.Call.Account.AccountId, rejected.Code, cancellationToken);
                return SyncExecution.Ok;
            default:
                await FailAsync(order, "O canal não aceitou a nota.", cancellationToken);
                return SyncExecution.Ok;
        }
    }

    /// <summary>
    /// MKT-01f CA 4: o envio ainda não aceita a nota. Não é falha: a entrega volta para a fila com a espera do conector, contando as esperas no próprio pedido da
    /// fila; esgotadas (<see cref="ConnectorLimits.InvoiceNotReadyMaxWaits"/>), a nota fica "Nota não entregue ao canal" com "Reenviar nota". Nunca em laço.
    /// </summary>
    private async Task NotReadyAsync(SyncContext context, ChannelOrder order, CancellationToken ct)
    {
        var limits = context.Call.Limits;
        var waits = context.Payload.TryGetValue(WaitsKey, out var text) && int.TryParse(text, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        if (waits >= Math.Max(0, limits.InvoiceNotReadyMaxWaits))
        {
            await FailAsync(order, NotReadyGaveUp, ct);
            return;
        }

        var wait = limits.InvoiceNotReadyWait > TimeSpan.Zero ? limits.InvoiceNotReadyWait : TimeSpan.FromHours(1);
        var queued = await services.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(context.Call.Account.AccountId, Kind, order.ExternalId, SyncRequestOrigin.System,
            new Dictionary<string, string> { [WaitsKey] = (waits + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) }, NotBefore: clock.GetUtcNow() + wait), ct);
        if (queued.IsFailure)
        {
            // Revisão de segurança B2: a fila não aceitou a nova tentativa; a nota nunca fica pendente sem item na fila: vai a "não entregue" com "Reenviar nota".
            await FailAsync(order, NotReadyGaveUp, ct);
        }
    }

    public const string StateUnknownHealth = "O canal não informou uma situação conhecida do envio ou da nota de um pedido. O sistema espera e tenta de novo; sem resposta, a nota fica para reenviar.";

    /// <summary>
    /// MKT-01f CA 6 e 14: a recusa do canal vai à Saúde agrupada pelo código (um evento por causa, <c>occurrences</c> conta os pedidos). Código fora da forma de id
    /// vira "desconhecido". Nunca o XML nem dado do comprador: só o código e o texto fixo.
    /// </summary>
    private async Task RefusedHealthAsync(Guid accountId, string? code, CancellationToken ct)
    {
        var reference = ChannelValues.IsExternalId(code) ? code! : "desconhecido";
        await services.GetRequiredService<IChannelHealth>().RecordAsync(accountId, HealthKinds.OrderInvoiceRefused, reference, HealthSeverity.Warning,
            "O canal recusou a nota de um pedido (código " + reference + "). Veja o motivo no pedido e reenvie a nota depois de corrigir.", ct);
    }

    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (await LoadAsync(accountId, key, cancellationToken) is { InvoiceSendStatus: ChannelInvoiceSendStatus.Pending } order)
        {
            await FailAsync(order, "O canal ficou fora do ar até esgotar as tentativas. Reenvie a nota.", cancellationToken);
        }
    }

    /// <summary>
    /// O XML de fora (MKT-00p3): o anexo do próprio pedido, limpo no antivírus, com o hash igual ao gravado no espelho. Só em memória; qualquer diferença: null (a
    /// entrega falha com a mensagem fixa, sem o conteúdo).
    /// </summary>
    private async Task<AuthorizedInvoiceXml?> ExternalXmlAsync(ChannelOrder order, CancellationToken ct)
    {
        if (order.ExternalInvoiceAttachmentId is not { } attachmentId || order.InvoiceAccessKey is not { } key)
        {
            return null;
        }

        var file = await services.GetRequiredService<BemAqui.BuildingBlocks.Attachments.AttachmentService>()
            .DownloadCheckedAsync(ChannelExternalInvoiceService.AttachmentOwner, order.Id, attachmentId, ct);
        if (file.IsFailure)
        {
            return null;
        }

        byte[] content;
        await using (var stream = file.Value.Content)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct);
            content = buffer.ToArray();
        }

        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
        return string.Equals(hash, order.ExternalInvoiceSha256, StringComparison.Ordinal) ? new AuthorizedInvoiceXml(attachmentId, key, content) : null;
    }

    private Task<ChannelOrder?> LoadAsync(Guid accountId, string key, CancellationToken ct) =>
        db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.AccountId == accountId && o.ExternalId == key, ct);

    /// <summary>
    /// A entrega já saiu: grava o desfecho. Se o espelho mudou no meio (a nota foi cancelada enquanto ia ao canal), recarrega e reaplica; cancelada nesse meio
    /// tempo, a nota chegou ao canal e o alerta "A nota foi cancelada: confira o pedido no canal" abre.
    /// </summary>
    private async Task DeliveredAsync(ChannelOrder order, bool accepted, CancellationToken ct)
    {
        await SaveReappliedAsync(order, o =>
        {
            var now = clock.GetUtcNow();
            if (o.InvoiceSendStatus == ChannelInvoiceSendStatus.Cancelled)
            {
                o.OpenPending(ChannelOrderPendingKinds.InvoiceCancelled, CancelledAfterSend, null, now);
                return;
            }

            o.MarkInvoiceDelivered(accepted, now);
            o.ResolvePendings(kind => kind != ChannelOrderPendingKinds.InvoiceNotSent, now);
        }, ct);
        await NotAcceptedResolvedAsync(order, ct);
    }

    private async Task FailAsync(ChannelOrder order, string message, CancellationToken ct)
    {
        await SaveReappliedAsync(order, o =>
        {
            if (o.InvoiceSendStatus != ChannelInvoiceSendStatus.Pending)
            {
                return; // cancelada ou já resolvida por outro caminho: nada a marcar.
            }

            o.MarkInvoiceFailed(message);
            o.OpenPending(ChannelOrderPendingKinds.InvoiceNotSent, o.InvoiceSendError, null, clock.GetUtcNow());
        }, ct);
        await NotAcceptedResolvedAsync(order, ct);
    }

    /// <summary>
    /// MKT-01f (revisão de segurança B5): entregue de novo ou "não entregue", o alerta "o canal ainda não aceitou a nota" deste pedido fecha (a referência é o
    /// número do pedido no canal; nada aberto, nada muda).
    /// </summary>
    private Task NotAcceptedResolvedAsync(ChannelOrder order, CancellationToken ct) =>
        services.GetRequiredService<IChannelHealth>().ResolveAsync(order.AccountId, HealthKinds.OrderInvoiceNotAccepted, order.ExternalId, ct);

    public const string CancelledAfterSend = "A nota foi cancelada enquanto ia ao canal: confira o pedido no canal (abre em outra aba).";

    private async Task SaveReappliedAsync(ChannelOrder order, Action<ChannelOrder> apply, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            apply(order);
            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                // Só este espelho sai do rastreamento (a fila tem as linhas dela no mesmo contexto).
                foreach (var pending in order.Pendings.ToList())
                {
                    db.Entry(pending).State = EntityState.Detached;
                }

                db.Entry(order).State = EntityState.Detached;
                order = await db.ChannelOrders.Include(o => o.Pendings).FirstAsync(o => o.Id == order.Id, ct);
            }
        }
    }
}
