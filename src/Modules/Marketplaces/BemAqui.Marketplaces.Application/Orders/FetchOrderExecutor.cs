using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Executor do pedido <c>orders.fetch</c> (MKT-00j1 CA 5 e 6): relê <b>um</b> pedido no canal com a credencial da conta dona (a chave é o id do pedido) e entrega à
/// importação. Nada do corpo do aviso é usado. Com "Importar pedidos" desligada, nada é relido (CA 3). Pedido de outro vendedor vale como "não existe": nada é
/// gravado e o recurso fica lembrado como negado. A resposta do canal é entrada não confiável: o saneamento recusa o pedido inteiro com registro (CA 19).
/// </summary>
public sealed class FetchOrderExecutor(
    ChannelOrderImporter importer, ChannelOrderCancellation cancellation, ChannelIncidentRecorder incidents, IMarketplacesDb db, IChannelHealth health, IServiceProvider services,
    TimeProvider clock)
    : ISyncExecutor
{
    public string Kind => OrderSyncKinds.Fetch;

    public SyncPriority Priority => SyncPriority.ChannelOrder;

    public IReadOnlyCollection<string> PayloadKeys => [];

    /// <summary>Acima do teto de avisos pendentes, a varredura de pedidos confere tudo de uma vez (S-2).</summary>
    public (string Kind, string Key)? Overflow => (OrderSyncKinds.Sweep, OrderSyncKinds.SweepKey);

    /// <summary>MKT-01e CA 14 (revisão M6): faturamento ausente faz a releitura voltar até este número de vezes, com este intervalo.</summary>
    public const int BillingRetries = 3;

    public static readonly TimeSpan BillingRetryDelay = TimeSpan.FromHours(1);

    /// <summary>
    /// MKT-01e: a releitura de um pedido custa o que o conector declara (pedido, carrinho, envio e faturamento), de 1 em diante. Os membros do carrinho, que só se
    /// conhecem depois de ler, são cobrados à parte pelo que foi lido (<see cref="SyncExecution.CallsExtra"/>, revisão M4).
    /// </summary>
    public int CallCost(IMarketplaceConnector connector) => Math.Max(1, connector?.GetOrderCalls ?? 1);

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ChannelValues.IsExternalId(context.Key))
        {
            return SyncExecution.NoCall;
        }

        var account = await ChannelOrderAccounts.LoadAsync(db, context.Call.Account.AccountId, cancellationToken);
        if (account is null || !account.ImportOrdersEnabled)
        {
            return SyncExecution.NoCall;
        }

        var extra = 0;
        SyncExecution Charged(SyncExecution execution) => extra == 0 ? execution : execution with { CallsExtra = extra };
        var result = await context.Connector.GetOrderAsync(context.Call, context.Key, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            return SyncExecution.Fail(result.Error!);
        }

        var data = result.Value!;
        if (!string.Equals(data.SellerId, context.Call.Account.SellerId, StringComparison.Ordinal))
        {
            // CA 6 e 17: pedido de outro vendedor nunca entra (nem o espelho).
            return SyncExecution.Fail(ConnectorError.NotFound());
        }

        var raw = ToRaw(data);
        var (snapshot, rejection) = ChannelOrderInput.Sanitize(raw, context.Key);
        if (rejection is not null)
        {
            // Revisão M5: o pedido não some; fica o espelho mínimo com "Recusado: {motivo}".
            await importer.RejectInputAsync(account, context.Key, raw, rejection, cancellationToken);
            await health.RecordAsync(account.Id, HealthKinds.OrderRejected, context.Key, HealthSeverity.Warning, rejection.Message, cancellationToken);
            return SyncExecution.Ok;
        }

        // MKT-00k1: as ocorrências de cada pedido lido (no carrinho, de todos os membros) e o que um membro cancelado valia.
        var incidentData = new List<ChannelIncidentData>(data.Incidents ?? []);
        var notes = new List<ChannelOrderNote>(data.Notes ?? []);
        if (snapshot!.CartId is { } cartId)
        {
            // MKT-00j2 CA 14 (A-10): o carrinho inteiro é lido e vira um espelho só, com a chave do carrinho. Cada membro é lido pela leitura leve do conector (só o
            // pedido, MKT-01e revisão M4). Membro que falha faz a execução tentar de novo; membro que não existe, de outro vendedor ou de outro carrinho fica de fora
            // (revisão M7); membro recusado no saneamento recusa o carrinho (nada pela metade).
            var members = new List<ChannelOrderSnapshot> { snapshot };
            foreach (var memberId in snapshot.CartMembers.Where(m => m != snapshot.ExternalId).Order(StringComparer.Ordinal))
            {
                var member = await context.Connector.GetCartMemberAsync(context.Call, memberId, cancellationToken);
                extra += Math.Max(1, context.Connector.CartMemberCalls);
                if (member is null || (member.IsSuccess && member.Value is null))
                {
                    return Charged(SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)));
                }

                if (!member.IsSuccess)
                {
                    if (member.Error is ConnectorError.NotFoundError)
                    {
                        continue;
                    }

                    return Charged(SyncExecution.Fail(member.Error!));
                }

                if (!string.Equals(member.Value!.SellerId, context.Call.Account.SellerId, StringComparison.Ordinal))
                {
                    continue;
                }

                var memberRaw = ToRaw(member.Value);
                var (clean, refused) = ChannelOrderInput.Sanitize(memberRaw, memberId);
                if (refused is not null)
                {
                    await importer.RejectInputAsync(account, cartId, memberRaw, refused, cancellationToken);
                    await health.RecordAsync(account.Id, HealthKinds.OrderRejected, cartId, HealthSeverity.Warning, refused.Message, cancellationToken);
                    return Charged(SyncExecution.Ok);
                }

                if (clean!.CartId == cartId)
                {
                    members.Add(clean);
                    incidentData.AddRange(member.Value.Incidents ?? []);
                    notes.AddRange(member.Value.Notes ?? []);
                }
            }

            // Revisão B1: mais de 200 linhas no carrinho recusa como o pedido avulso (fica o espelho mínimo com o motivo).
            if (ChannelOrderCart.Check(members) is { } tooBig)
            {
                await importer.RejectInputAsync(account, cartId, raw, tooBig, cancellationToken);
                await health.RecordAsync(account.Id, HealthKinds.OrderRejected, cartId, HealthSeverity.Warning, tooBig.Message, cancellationToken);
                return Charged(SyncExecution.Ok);
            }

            snapshot = ChannelOrderCart.Merge(cartId, members);
        }

        // MKT-00l: as tarifas são lidas de novo quando o espelho muda (a chave do espelho: no carrinho, a do carrinho).
        var mirrorKey = snapshot.ExternalId;
        var before = await FeesTriggerAsync(account.Id, mirrorKey, cancellationToken);
        await importer.ImportAsync(account, snapshot, cancellationToken);
        var display = context.Connector.DisplayOrderNumber(mirrorKey);
        var number = ChannelValues.IsExternalId(display) ? display : mirrorKey;
        await ReportNotesAsync(account.Id, mirrorKey, number, notes, cancellationToken);
        await BillingAsync(account.Id, mirrorKey, number, context.Key, notes, cancellationToken);

        // MKT-00k1: o cancelamento só vale depois desta reconsulta, com a credencial da conta dona (nunca pelo corpo do aviso, CA 20); as ocorrências entram depois.
        await cancellation.ApplyAsync(account, mirrorKey, cancellationToken);
        await incidents.RecordAsync(account, mirrorKey, incidentData, cancellationToken);
        await InvoiceStateAsync(account.Id, mirrorKey, number, data.InvoiceState, cancellationToken);
        var after = await FeesTriggerAsync(account.Id, mirrorKey, cancellationToken);
        if (after is { ImportState: ChannelOrderImportState.Imported } && after != before)
        {
            // MKT-00l (fluxo 03 §14): depois da importação e a cada mudança relevante (pago, envio, cancelado), as tarifas são lidas de novo. Só o id vai na fila.
            await services.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Fees, mirrorKey, SyncRequestOrigin.System), cancellationToken);
        }

        await health.ResolveAsync(account.Id, HealthKinds.OrderImportFailed, context.Key, cancellationToken);
        await health.ResolveAsync(account.Id, HealthKinds.OrderRejected, context.Key, cancellationToken);
        return Charged(SyncExecution.Ok);
    }

    /// <summary>
    /// Esgotadas as tentativas (CA 16): o espelho fica "Não foi possível importar" e a saúde da conta ganha o alerta crítico com "Tentar de novo". A referência e a
    /// mensagem levam só o número do pedido no canal (formato de id conferido).
    /// </summary>
    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (!ChannelValues.IsExternalId(key))
        {
            return;
        }

        // MKT-00j2: no carrinho, a chave da fila é um dos pedidos e o espelho é o do carrinho.
        var order = await db.ChannelOrders.FirstOrDefaultAsync(o => o.AccountId == accountId && (o.ExternalId == key || o.Members.Any(m => m.ExternalId == key)), cancellationToken);
        // Revisão B4: o pedido que já é pedido de venda e falhou ao marcar pago tem outro texto (ele foi importado).
        var message = order?.ImportState == ChannelOrderImportState.Imported ? ChannelOrderMessages.MarkPaidFailed(key) : ChannelOrderMessages.ImportFailed(key);
        if (order is not null)
        {
            // Revisão M4: a falha definitiva libera a reserva do espelho na mesma transação.
            await importer.FailAsync(order, cancellationToken);
        }

        await health.RecordAsync(accountId, HealthKinds.OrderImportFailed, key, HealthSeverity.Critical, message, cancellationToken);
    }

    /// <summary>
    /// MKT-01e: as observações do conector viram eventos da saúde. Situação desconhecida (CA 3): uma linha por código (forma de id; senão "desconhecido"), o pedido
    /// já entrou como não pago. Cupom de quem financia desconhecido (revisão M2), pagamento em outra moeda (B2), cancelamento pedido e devolução sem valor (M3): uma
    /// linha por pedido. Nunca leva dado do comprador.
    /// </summary>
    private async Task ReportNotesAsync(Guid accountId, string mirrorKey, string number, IReadOnlyList<ChannelOrderNote> notes, CancellationToken cancellationToken)
    {
        var codes = notes.Where(n => n is { Kind: ChannelOrderNoteKinds.UnknownStatus })
            .Select(n => ChannelValues.IsExternalId(n.Code) ? n.Code! : "desconhecido").Distinct(StringComparer.Ordinal).Take(5);
        foreach (var code in codes)
        {
            await health.RecordAsync(accountId, HealthKinds.OrderUnknownStatus, code, HealthSeverity.Info,
                "O canal informou uma situação de pedido que o sistema não conhece (código " + code + "): o pedido ficou como não pago até a situação ser conhecida.",
                cancellationToken);
        }

        foreach (var kind in notes.Select(n => n?.Kind).Distinct(StringComparer.Ordinal))
        {
            var (healthKind, severity, text) = kind switch
            {
                ChannelOrderNoteKinds.CouponUnconfirmed => (HealthKinds.OrderCouponUnconfirmed, HealthSeverity.Info,
                    ": o pedido tem cupom e ainda não se sabe quem paga por ele. O cupom entrou como desconto do pedido; se for do canal, o repasse corrige."),
                ChannelOrderNoteKinds.PaymentOtherCurrency => (HealthKinds.OrderPaymentCurrency, HealthSeverity.Warning,
                    ": um pagamento veio em outra moeda e não foi considerado. Confira o pedido no canal."),
                ChannelOrderNoteKinds.PendingCancel => (HealthKinds.OrderPendingCancel, HealthSeverity.Info,
                    ": o cancelamento foi pedido no canal e ainda não foi decidido. O pedido segue pago até o canal decidir."),
                ChannelOrderNoteKinds.RefundWithoutAmount => (HealthKinds.OrderRefundWithoutAmount, HealthSeverity.Warning,
                    ": o canal informou uma devolução parcial sem o valor devolvido. Confira o pedido no canal."),
                _ => ((string?)null, HealthSeverity.Info, (string?)null),
            };
            if (healthKind is not null)
            {
                await health.RecordAsync(accountId, healthKind, mirrorKey, severity, "Pedido " + number + text, cancellationToken);
            }
        }
    }

    /// <summary>
    /// MKT-01e CA 14 (revisão M6): sem o faturamento do comprador, o pedido já entrou (com a pendência "Comprador sem documento" da base); fica o alerta na saúde e
    /// a releitura volta depois, até <see cref="BillingRetries"/> vezes (a contagem é a do próprio alerta). Com o faturamento lido, o alerta fecha.
    /// </summary>
    private async Task BillingAsync(Guid accountId, string mirrorKey, string number, string fetchKey, IReadOnlyList<ChannelOrderNote> notes, CancellationToken cancellationToken)
    {
        if (!notes.Any(n => n is { Kind: ChannelOrderNoteKinds.BuyerBillingMissing }))
        {
            await health.ResolveAsync(accountId, HealthKinds.OrderBillingMissing, mirrorKey, cancellationToken);
            return;
        }

        await health.RecordAsync(accountId, HealthKinds.OrderBillingMissing, mirrorKey, HealthSeverity.Warning,
            "Pedido " + number + ": o canal não entregou os dados de faturamento do comprador. O pedido entrou sem eles e o sistema tenta ler de novo.", cancellationToken);
        var tries = await db.HealthEvents.AsNoTracking()
            .Where(e => e.AccountId == accountId && e.Kind == HealthKinds.OrderBillingMissing && e.Reference == mirrorKey && e.ResolvedAt == null)
            .Select(e => e.Occurrences).FirstOrDefaultAsync(cancellationToken);
        if (tries is > 0 and <= BillingRetries)
        {
            await services.GetRequiredService<ISyncQueue>().EnqueueAsync(
                new SyncEnqueueRequest(accountId, OrderSyncKinds.Fetch, fetchKey, SyncRequestOrigin.System, NotBefore: clock.GetUtcNow() + BillingRetryDelay), cancellationToken);
        }
    }

    /// <summary>
    /// MKT-01f CA 3: a releitura traz a situação da nota no envio. Só a nota entregue e aguardando o canal muda (aceita, ou recusada com "Reenviar nota"); nada
    /// mudou, nada é gravado. O alerta "O canal ainda não aceitou a nota" fecha quando o canal decide. Nunca reenvia.
    /// </summary>
    private async Task InvoiceStateAsync(Guid accountId, string mirrorKey, string number, ChannelInvoiceState? state, CancellationToken cancellationToken)
    {
        if (state is null or ChannelInvoiceState.Awaiting)
        {
            return;
        }

        var order = await db.ChannelOrders.Include(o => o.Pendings)
            .FirstOrDefaultAsync(o => o.AccountId == accountId && o.ExternalId == mirrorKey && o.InvoiceSendStatus == ChannelInvoiceSendStatus.Sent, cancellationToken);
        if (order is null || !order.ApplyChannelInvoiceState(state, clock.GetUtcNow()))
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken);
        await health.ResolveAsync(accountId, HealthKinds.OrderInvoiceNotAccepted, mirrorKey, cancellationToken);
        if (state == ChannelInvoiceState.Refused)
        {
            await health.RecordAsync(accountId, HealthKinds.OrderInvoiceRefused, "refused_after_send", HealthSeverity.Warning,
                "Pedido " + number + ": " + ChannelOrder.RefusedAfterSend, cancellationToken);
        }
    }

    /// <summary>O que, no espelho, faz as tarifas serem lidas de novo (MKT-00l): importação, situação no canal, pagamento e envio.</summary>
    private Task<FeesTrigger?> FeesTriggerAsync(Guid accountId, string externalId, CancellationToken cancellationToken) =>
        db.ChannelOrders.AsNoTracking().Where(o => o.AccountId == accountId && o.ExternalId == externalId)
            .Select(o => new FeesTrigger(o.ImportState, o.Status, o.SalesOrderPaid, o.Shipment == null ? null : o.Shipment.Status)).FirstOrDefaultAsync(cancellationToken);

    private sealed record FeesTrigger(ChannelOrderImportState ImportState, ChannelOrderStatus Status, bool SalesOrderPaid, string? ShipmentStatus);

    /// <summary>
    /// Tradução para o tipo do domínio: do comprador seguem o id, o apelido e o dado fiscal (o saneamento confere o documento); telefone e e-mail ficam aqui e são
    /// descartados (MKT-00j2 CA 6, D-11).
    /// </summary>
    private static ChannelOrderRaw ToRaw(ChannelOrderData data) => new(
        data.ExternalId,
        data.Status,
        data.Fulfillment,
        data.Currency,
        data.Buyer?.ExternalId,
        data.Buyer?.Nickname,
        data.Lines?.Select(l => l is null ? null! : new ChannelOrderRawLine(l.ListingId, l.VariationId, l.Title, l.Quantity, l.UnitPrice, l.LineTotal)).ToList(),
        data.ShippingAmount,
        data.Total,
        data.OrderedAt,
        data.PaidAt,
        data.ShipBy,
        data.CartId,
        data.CartMembers,
        data.ShipmentMode,
        data.ShipmentStatus,
        data.Buyer is null ? null : new ChannelBuyerSnapshot(data.Buyer.Name, data.Buyer.Document, data.Buyer.Address?.Zip, data.Buyer.Address?.Street, data.Buyer.Address?.Number,
            data.Buyer.Address?.Complement, data.Buyer.Address?.District, data.Buyer.Address?.City, data.Buyer.Address?.State, data.Buyer.Address?.IbgeCode),
        data.CancelOrigin,
        data.CancelledAt);
}

/// <summary>Textos da importação de pedidos (os mesmos da tela e do alerta).</summary>
public static class ChannelOrderMessages
{
    public static string ImportFailed(string number) => "Não foi possível importar o pedido " + number;

    public static string MarkPaidFailed(string number) => "Não foi possível marcar como pago o pedido de venda do pedido " + number;

    public static string SalesRejected(string number, string reason) => "Pedido " + number + " recusado pelo pedido de venda: " + reason;

    public static string CancelledInChannel(string number) => "Pedido " + number + " cancelado no canal: cancele o pedido de venda";
}

internal static class ChannelOrderAccounts
{
    /// <summary>A conta conectada, como a importação a lê; outra situação devolve <c>null</c> (nada é relido).</summary>
    public static Task<ChannelOrderAccount?> LoadAsync(IMarketplacesDb db, Guid accountId, CancellationToken cancellationToken) =>
        db.ChannelAccounts.AsNoTracking()
            .Where(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected)
            .Select(a => new ChannelOrderAccount(a.Id, a.Channel, a.SellerId, a.ImportOrdersEnabled, a.ImportOrdersEnabledAt, a.StoreId, a.StockLocationId, a.PriceListId))
            .FirstOrDefaultAsync(cancellationToken);
}
