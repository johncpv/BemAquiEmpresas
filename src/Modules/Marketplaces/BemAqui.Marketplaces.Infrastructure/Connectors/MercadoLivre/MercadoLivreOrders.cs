using System.Globalization;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Leitura dos pedidos do Mercado Livre (MKT-01e): o pedido (<c>/orders/{id}</c>), o carrinho (<c>/packs/{id}</c>), o envio (<c>/shipments/{id}</c>), o faturamento do
/// comprador (<c>/orders/{id}/billing_info</c>) e a busca da varredura (<c>/orders/search</c>), traduzidos para os tipos neutros. Os nomes de campo, as situações e os
/// caminhos vêm da documentação pública (F15, F18, F13; 07-achados §5) e do benchmark §4, <b>a confirmar</b> na MKT-000b com usuário de teste
/// (<see cref="MercadoLivreLimits.Table"/>). Funções puras: não chamam o canal, não gravam, não logam. Entrada não confiável: campo ausente ou de tipo errado recusa a
/// resposta inteira; os valores (moeda, casas, negativos, documento, CEP, UF, HTML) a base confere de novo antes de gravar.
/// Telefone e e-mail do comprador <b>nunca são lidos</b> (D-11): nenhum campo desses sai daqui, em nenhum recurso.
/// </summary>
public static class MercadoLivreOrders
{
    /// <summary>
    /// Prefixo da chave do carrinho (CA 10): o id do carrinho e o de um pedido são números do canal que podem coincidir; a chave do espelho do carrinho leva o tipo
    /// (<c>pack-{id}</c>) e a do pedido avulso é o próprio número. A chave do pedido de venda fica <c>mercadolivre:{vendedor}:pack-{id}</c> ou
    /// <c>mercadolivre:{vendedor}:{pedido}</c>. Hífen, não dois-pontos: a chave do espelho segue a forma de id da base.
    /// </summary>
    public const string PackPrefix = "pack-";

    /// <summary>Moeda aceita (a base recusa as outras com o espelho e o motivo).</summary>
    public const string Currency = "BRL";

    /// <summary>Tipo de logística do centro do canal (F13: <c>fulfillment</c>, o Full; D-15).</summary>
    public const string ChannelLogistic = "fulfillment";

    /// <summary>Teto de membros do carrinho lidos (o mesmo da base).</summary>
    public const int MaxPackOrders = ChannelOrderInput.MaxCartMembers;

    /// <summary>Teto de linhas lidas num pedido; acima disso a resposta é recusada (a base também recusa acima de 200).</summary>
    public const int MaxOrderItems = ChannelOrderInput.MaxLines;

    /// <summary>Teto de pagamentos lidos num pedido; acima disso a resposta é recusada (regra do ERP).</summary>
    public const int MaxPayments = 50;

    /// <summary>Chave do espelho do carrinho.</summary>
    public static string CartKey(string packId) => PackPrefix + packId;

    /// <summary>O número que o lojista vê: no carrinho, sem o tipo.</summary>
    public static string DisplayNumber(string externalId) =>
        externalId.StartsWith(PackPrefix, StringComparison.Ordinal) && IsNumericId(externalId[PackPrefix.Length..]) ? externalId[PackPrefix.Length..] : externalId;

    /// <summary>Id do canal: só dígitos, até 20.</summary>
    public static bool IsNumericId(string? value) => value is { Length: > 0 and <= 20 } && value.All(char.IsAsciiDigit) && value.Any(c => c != '0');

    /// <summary>
    /// Situações do pedido (F18, a confirmar) → situação neutra. As "pagas" (<c>paid</c>, <c>partially_refunded</c>, <c>pending_cancel</c>) só viram pago quando os
    /// pagamentos aprovados cobrem o total (CA 4); o envio refina para pronto, despachado ou entregue. O que não está aqui é desconhecido: não pago, com observação
    /// (CA 3). Nunca "pago" por omissão.
    /// </summary>
    public static IReadOnlyDictionary<string, ChannelOrderStatus> Statuses { get; } = new Dictionary<string, ChannelOrderStatus>(StringComparer.Ordinal)
    {
        ["confirmed"] = ChannelOrderStatus.PendingPayment,
        ["payment_required"] = ChannelOrderStatus.PendingPayment,
        ["payment_in_process"] = ChannelOrderStatus.PendingPayment,
        ["partially_paid"] = ChannelOrderStatus.PendingPayment,
        ["paid"] = ChannelOrderStatus.Paid,
        ["partially_refunded"] = ChannelOrderStatus.Paid,
        ["pending_cancel"] = ChannelOrderStatus.Paid,
        ["cancelled"] = ChannelOrderStatus.Cancelled,
        ["invalid"] = ChannelOrderStatus.Cancelled,
    };

    /// <summary>Situações do envio (F13, a confirmar) que refinam o pedido pago. As outras (<c>pending</c>, <c>handling</c>) deixam o pedido como pago.</summary>
    public static IReadOnlyDictionary<string, ChannelOrderStatus> ShipmentStatuses { get; } = new Dictionary<string, ChannelOrderStatus>(StringComparer.Ordinal)
    {
        ["ready_to_ship"] = ChannelOrderStatus.ReadyToShip,
        ["shipped"] = ChannelOrderStatus.Shipped,
        ["not_delivered"] = ChannelOrderStatus.Shipped,
        ["delivered"] = ChannelOrderStatus.Delivered,
    };

    /// <summary>Pagamento que conta como aprovado (CA 4). Os demais não pagam nada.</summary>
    public const string ApprovedPayment = "approved";

    /// <summary>Pagamento devolvido: no pedido com devolução parcial, ele foi pago e conta como coberto (a devolução vira a ocorrência).</summary>
    public const string RefundedPayment = "refunded";

    /// <summary>Pagamento estornado pelo comprador no meio de pagamento: vira a ocorrência "Estorno" (revisão M3).</summary>
    public const string ChargedBackPayment = "charged_back";

    /// <summary>Pedido com devolução parcial (F18): pago, com a parte devolvida como "Cancelamento parcial no canal" (revisão M3).</summary>
    public const string PartiallyRefunded = "partially_refunded";

    /// <summary>Pedido com cancelamento pedido e ainda não decidido no canal: segue pago, com observação na saúde (revisão M3).</summary>
    public const string PendingCancel = "pending_cancel";

    /// <summary>Prefixo do id da ocorrência de devolução parcial (uma por pedido; o id do canal é o do pedido).</summary>
    public const string RefundIncidentPrefix = "refund-";

    /// <summary>
    /// Modos de envio (F13; tipo de logística, ou o modo quando não há logística) → nome em português para a tela (CA 23) e tipo neutro (CA 6): etiqueta do canal,
    /// transportadora do vendedor, centro do canal ou retirada.
    /// </summary>
    public static IReadOnlyDictionary<string, (string Name, string Kind)> ShipmentModes { get; } = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["drop_off"] = ("Mercado Envios (agência)", ShipmentKinds.ChannelLabel),
        ["xd_drop_off"] = ("Mercado Envios (ponto de coleta)", ShipmentKinds.ChannelLabel),
        ["cross_docking"] = ("Mercado Envios Coleta", ShipmentKinds.ChannelLabel),
        ["xd_same_day"] = ("Mercado Envios Coleta no mesmo dia", ShipmentKinds.ChannelLabel),
        ["self_service"] = ("Mercado Envios Flex", ShipmentKinds.ChannelLabel),
        ["fulfillment"] = ("Mercado Envios Full", ShipmentKinds.ChannelCenter),
        ["me1"] = ("Envio pelo vendedor", ShipmentKinds.SellerCarrier),
        ["custom"] = ("Envio pelo vendedor", ShipmentKinds.SellerCarrier),
        ["not_specified"] = ("A combinar com o comprador", ShipmentKinds.Pickup),
    };

    /// <summary>Tipos neutros do envio (CA 6).</summary>
    public static class ShipmentKinds
    {
        public const string ChannelLabel = "channel_label";
        public const string SellerCarrier = "seller_carrier";
        public const string ChannelCenter = "channel_center";
        public const string Pickup = "pickup";
    }

    /// <summary>
    /// O pedido do canal lido do corpo, antes de juntar carrinho, envio e faturamento. <see cref="ApprovedShipping"/> é o maior frete entre os pagamentos aprovados
    /// (nulo sem pagamento aprovado; nunca a soma, revisão M1); <see cref="Coupon"/> é o cupom dos pagamentos aprovados, de quem financia ainda desconhecido
    /// (revisão M2); <see cref="Covered"/> é o que os pagamentos aprovados cobrem.
    /// </summary>
    public sealed record OrderBody(
        string Id, string SellerId, string StatusCode, string? Currency, IReadOnlyList<ChannelOrderLineData> Lines, decimal LinesAtSalePrice, decimal ChannelItemsTotal,
        decimal? ApprovedShipping, decimal Coupon, decimal Covered, decimal PaidAmount, DateTimeOffset? PaidAt, DateTimeOffset OrderedAt, DateTimeOffset? ClosedAt,
        string? PackId, string? ShipmentId, string? BuyerId, string? BuyerNickname, ChannelCancelOrigin? CancelOrigin, DateTimeOffset? CancelledAt,
        IReadOnlyList<ChannelIncidentData> Incidents, IReadOnlyList<ChannelOrderNote> Notes)
    {
        /// <summary>Sem o comprador.</summary>
        public override string ToString() => "OrderBody { Id = " + Id + ", Status = " + StatusCode + " }";
    }

    /// <summary>O envio lido: situação, tipo de logística (ou modo), prazo de despacho e o frete cobrado do comprador (<c>shipping_option.cost</c>, a confirmar).</summary>
    public sealed record ShipmentBody(string? Status, string? Mode, DateTimeOffset? ShipBy, decimal? Cost = null, string? Substatus = null);

    // ---- pedido

    /// <summary>
    /// Lê <c>/orders/{id}</c> (CA 2, 4, 5 e 7). Linha: anúncio (<c>item.id</c>), variação (<c>item.variation_id</c>), título, quantidade inteira, preço cheio
    /// (<c>full_unit_price</c>, na falta o <c>unit_price</c>); a diferença para o <c>unit_price</c> é desconto do vendedor e vira desconto do pedido (CA 5).
    /// Pagamentos: só os aprovados pagam e só na moeda do pedido (outra moeda é ignorada, com observação, revisão B2); o frete é o maior entre os aprovados (revisão
    /// M1); o cupom (<c>coupon_amount</c>) é guardado à parte (revisão M2). Devolução parcial e estorno viram ocorrências neutras (revisão M3). Valor fora da faixa
    /// ou conta que estoura: nulo, a resposta é recusada sem envenenar a fila (revisão B1). Nulo: resposta fora da forma.
    /// </summary>
    public static OrderBody? ReadOrder(JsonElement root)
    {
        try
        {
            return Read(root);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static OrderBody? Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Id(root, "id") is not { } id || Child(root, "seller") is not { } seller || Id(seller, "id") is not { } sellerId
            || Text(root, "status") is not { Length: > 0 and <= 40 } status || Date(root, "date_created") is not { } created
            || !root.TryGetProperty("order_items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() is 0 or > MaxOrderItems
            || Money(root, "total_amount") is not { } total || !InRange(total, ChannelOrderInput.MaxAmount))
        {
            return null;
        }

        var lines = new List<ChannelOrderLineData>();
        var atSale = 0m;
        foreach (var entry in items.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || Child(entry, "item") is not { } item || Text(item, "id") is not { } listing || !MercadoLivreListings.IsListingId(listing)
                || !entry.TryGetProperty("quantity", out var q) || q.ValueKind != JsonValueKind.Number || !q.TryGetDecimal(out var quantity)
                || quantity <= 0 || quantity > ChannelOrderInput.MaxQuantity || decimal.Truncate(quantity) != quantity
                || Money(entry, "unit_price") is not { } unit || !InRange(unit, ChannelOrderInput.MaxUnitPrice))
            {
                return null;
            }

            string? variation = null;
            if (item.TryGetProperty("variation_id", out var v) && v.ValueKind != JsonValueKind.Null)
            {
                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var variationId) || variationId <= 0)
                {
                    return null;
                }

                variation = variationId.ToString(CultureInfo.InvariantCulture);
            }

            // Preço cheio só quando é maior que o de venda (desconto do vendedor) e está na faixa; outro valor vale o de venda.
            var full = Money(entry, "full_unit_price") is { } f && f > unit && f <= ChannelOrderInput.MaxUnitPrice ? f : unit;
            lines.Add(new ChannelOrderLineData(listing, variation, Text(item, "title"), quantity, full, full * quantity));
            atSale += unit * quantity;
        }

        var updated = Date(root, "last_updated") ?? created;
        var partiallyRefunded = status == PartiallyRefunded;
        decimal covered = 0m, paid = 0m, coupon = 0m, refunded = 0m;
        decimal? shipping = null;
        DateTimeOffset? paidAt = null;
        var incidents = new List<ChannelIncidentData>();
        var notes = new List<ChannelOrderNote>();
        if (root.TryGetProperty("payments", out var payments) && payments.ValueKind != JsonValueKind.Null)
        {
            if (payments.ValueKind != JsonValueKind.Array || payments.GetArrayLength() > MaxPayments)
            {
                return null;
            }

            foreach (var payment in payments.EnumerateArray())
            {
                if (payment.ValueKind != JsonValueKind.Object || Text(payment, "status") is not { } paymentStatus)
                {
                    return null;
                }

                var transaction = Money(payment, "transaction_amount") ?? 0m;
                var freight = Money(payment, "shipping_cost") ?? 0m;
                var paymentCoupon = Money(payment, "coupon_amount") ?? 0m;
                var refund = Money(payment, "transaction_amount_refunded") ?? 0m;
                if (!InRange(transaction, ChannelOrderInput.MaxAmount) || !InRange(freight, ChannelOrderInput.MaxAmount) || !InRange(paymentCoupon, ChannelOrderInput.MaxAmount)
                    || !InRange(refund, ChannelOrderInput.MaxAmount))
                {
                    return null;
                }

                var totalPaid = Money(payment, "total_paid_amount") ?? transaction + freight;
                if (!InRange(totalPaid, ChannelOrderInput.MaxAmount))
                {
                    return null;
                }

                // Revisão B2: pagamento em outra moeda não paga nada aqui (nem frete, nem cupom); fica a observação com o código da moeda.
                if (Text(payment, "currency_id") is { } paymentCurrency && paymentCurrency != Currency)
                {
                    notes.Add(new ChannelOrderNote(ChannelOrderNoteKinds.PaymentOtherCurrency, paymentCurrency));
                    continue;
                }

                if (paymentStatus == ChargedBackPayment && Id(payment, "id") is { } paymentId)
                {
                    // Revisão M3: o estorno do meio de pagamento é a ocorrência "Estorno" (nenhum lançamento nasce dela; o efeito aparece no repasse).
                    incidents.Add(new ChannelIncidentData(ChannelIncidentKinds.Chargeback, paymentId, "Open", null, transaction, Date(payment, "date_last_modified") ?? updated));
                }

                // Na devolução parcial, o pagamento devolvido foi pago: conta como coberto, e o devolvido vira a ocorrência.
                if (paymentStatus == ApprovedPayment || (partiallyRefunded && paymentStatus == RefundedPayment))
                {
                    paid += totalPaid;
                    covered += totalPaid;
                    coupon += paymentCoupon;
                    refunded += refund;
                    shipping = shipping is { } max && max >= freight ? max : freight;
                    if (Date(payment, "date_approved") is { } approvedAt && (paidAt is null || approvedAt > paidAt))
                    {
                        paidAt = approvedAt;
                    }
                }
            }
        }

        if (partiallyRefunded && refunded > 0)
        {
            // Revisão M3: a parte devolvida abre "Cancelamento parcial no canal" na base (o pedido de venda não é editado).
            incidents.Add(new ChannelIncidentData(ChannelIncidentKinds.PartialCancellation, RefundIncidentPrefix + id, "Closed", null, refunded, updated, updated));
        }
        else if (partiallyRefunded)
        {
            notes.Add(new ChannelOrderNote(ChannelOrderNoteKinds.RefundWithoutAmount));
        }

        if (status == PendingCancel)
        {
            notes.Add(new ChannelOrderNote(ChannelOrderNoteKinds.PendingCancel));
        }

        ChannelCancelOrigin? origin = null;
        DateTimeOffset? cancelledAt = null;
        if (Child(root, "cancel_detail") is { } cancel)
        {
            origin = (Text(cancel, "requested_by") ?? Text(cancel, "group")) switch
            {
                "buyer" => ChannelCancelOrigin.Buyer,
                "seller" => ChannelCancelOrigin.Seller,
                null => null,
                _ => ChannelCancelOrigin.Channel,
            };
            cancelledAt = Date(cancel, "date");
        }

        var buyer = Child(root, "buyer");
        return new OrderBody(
            id, sellerId, status, Text(root, "currency_id"), lines, atSale, total, shipping, coupon, covered, paid, paidAt, created, Date(root, "date_closed"),
            Id(root, "pack_id"), Child(root, "shipping") is { } ship ? Id(ship, "id") : null,
            buyer is { } b ? Id(b, "id") : null, buyer is { } n ? Text(n, "nickname") : null, origin, cancelledAt, incidents, notes);
    }

    /// <summary>Faixa aceita de um valor do canal (revisão B1): de zero ao teto, antes de qualquer conta.</summary>
    private static bool InRange(decimal value, decimal max) => value >= 0 && value <= max;

    // ---- carrinho

    /// <summary>
    /// Lê <c>/packs/{id}</c> (F15): os pedidos do carrinho (1 a N), só ids numéricos, até <see cref="MaxPackOrders"/>. O id do carrinho precisa ser o pedido.
    /// Nulo: fora da forma.
    /// </summary>
    public static IReadOnlyList<string>? ReadPack(JsonElement root, string packId)
    {
        if (root.ValueKind != JsonValueKind.Object || Id(root, "id") != packId || !root.TryGetProperty("orders", out var orders) || orders.ValueKind != JsonValueKind.Array
            || orders.GetArrayLength() is 0 or > MaxPackOrders)
        {
            return null;
        }

        var ids = new List<string>();
        foreach (var order in orders.EnumerateArray())
        {
            if (order.ValueKind != JsonValueKind.Object || Id(order, "id") is not { } orderId)
            {
                return null;
            }

            ids.Add(orderId);
        }

        return ids.Distinct(StringComparer.Ordinal).ToList();
    }

    // ---- envio

    /// <summary>
    /// Lê <c>/shipments/{id}</c> (F13): a situação, o tipo de logística (formato antigo <c>logistic_type</c> e novo <c>logistic.type</c>; na falta, o modo) e o prazo
    /// de despacho (<c>shipping_option.estimated_handling_limit.date</c> ou <c>lead_time.estimated_handling_limit.date</c>). O endereço de entrega <b>não</b> é lido:
    /// a base ainda não o recebe por aqui e ele é dado pessoal (fica para a MKT-01g). Nulo: fora da forma.
    /// </summary>
    public static ShipmentBody? ReadShipment(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || Id(root, "id") is null)
        {
            return null;
        }

        var logistic = Child(root, "logistic");
        var mode = Text(root, "logistic_type") ?? (logistic is { } l ? Text(l, "type") : null) ?? Text(root, "mode") ?? (logistic is { } m ? Text(m, "mode") : null);
        var shipBy = Limit(Child(root, "shipping_option")) ?? Limit(Child(root, "lead_time"));
        var cost = Child(root, "shipping_option") is { } option && Money(option, "cost") is { } c && InRange(c, ChannelOrderInput.MaxAmount) ? c : (decimal?)null;
        return new ShipmentBody(Text(root, "status"), mode, shipBy, cost, Text(root, "substatus"));

        static DateTimeOffset? Limit(JsonElement? parent) => parent is { } p && Child(p, "estimated_handling_limit") is { } limit ? Date(limit, "date") : null;
    }

    // ---- faturamento do comprador

    /// <summary>
    /// Lê <c>/orders/{id}/billing_info</c> (formato <c>billing_info.doc_type</c>, <c>doc_number</c> e <c>additional_info[]</c> com <c>type</c> e <c>value</c>; a
    /// confirmar): nome (razão social na empresa; nome e sobrenome na pessoa), documento e endereço fiscal. Só em memória. Tipo de campo fora da lista (e-mail,
    /// telefone e qualquer outro) é descartado sem ler. Nulo: sem documento ou fora da forma (a base trata como faturamento ausente, CA 14).
    /// </summary>
    public static ChannelBuyerData? ReadBilling(JsonElement root, string? buyerId, string? nickname)
    {
        if (root.ValueKind != JsonValueKind.Object || Child(root, "billing_info") is not { } billing || Text(billing, "doc_number") is not { Length: > 0 and <= 30 } document)
        {
            return null;
        }

        var info = new Dictionary<string, string>(StringComparer.Ordinal);
        if (billing.TryGetProperty("additional_info", out var extra) && extra.ValueKind == JsonValueKind.Array)
        {
            foreach (var field in extra.EnumerateArray().Take(60))
            {
                if (field.ValueKind == JsonValueKind.Object && Text(field, "type") is { } type && BillingFields.Contains(type) && Text(field, "value") is { Length: > 0 and <= 300 } value)
                {
                    info.TryAdd(type, value);
                }
            }
        }

        var company = string.Equals(Text(billing, "doc_type"), "CNPJ", StringComparison.Ordinal);
        var person = string.Join(' ', new[] { info.GetValueOrDefault("FIRST_NAME"), info.GetValueOrDefault("LAST_NAME") }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var name = company && info.GetValueOrDefault("BUSINESS_NAME") is { Length: > 0 } business ? business : person.Length > 0 ? person : null;
        var state = info.GetValueOrDefault("STATE_CODE") is { Length: 2 } code ? code : States.GetValueOrDefault(info.GetValueOrDefault("STATE_NAME") ?? string.Empty);
        if (state is null && info.GetValueOrDefault("STATE_CODE") is { } prefixed && prefixed.StartsWith("BR-", StringComparison.Ordinal) && prefixed.Length == 5)
        {
            state = prefixed[3..];
        }

        var address = new ChannelBuyerAddressData(
            info.GetValueOrDefault("ZIP_CODE"), info.GetValueOrDefault("STREET_NAME"), info.GetValueOrDefault("STREET_NUMBER"), info.GetValueOrDefault("COMMENT"),
            info.GetValueOrDefault("NEIGHBORHOOD"), info.GetValueOrDefault("CITY_NAME"), state, null);
        return new ChannelBuyerData(buyerId, nickname, name, document, address);
    }

    /// <summary>Os únicos campos de faturamento lidos (a lista é fechada: telefone e e-mail não entram).</summary>
    public static IReadOnlySet<string> BillingFields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "FIRST_NAME", "LAST_NAME", "BUSINESS_NAME", "STREET_NAME", "STREET_NUMBER", "COMMENT", "NEIGHBORHOOD", "CITY_NAME", "STATE_CODE", "STATE_NAME", "ZIP_CODE",
    };

    /// <summary>Nome do estado → UF, para quando o canal manda só o nome.</summary>
    public static IReadOnlyDictionary<string, string> States { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Acre"] = "AC", ["Alagoas"] = "AL", ["Amapá"] = "AP", ["Amazonas"] = "AM", ["Bahia"] = "BA", ["Ceará"] = "CE", ["Distrito Federal"] = "DF",
        ["Espírito Santo"] = "ES", ["Goiás"] = "GO", ["Maranhão"] = "MA", ["Mato Grosso"] = "MT", ["Mato Grosso do Sul"] = "MS", ["Minas Gerais"] = "MG",
        ["Pará"] = "PA", ["Paraíba"] = "PB", ["Paraná"] = "PR", ["Pernambuco"] = "PE", ["Piauí"] = "PI", ["Rio de Janeiro"] = "RJ",
        ["Rio Grande do Norte"] = "RN", ["Rio Grande do Sul"] = "RS", ["Rondônia"] = "RO", ["Roraima"] = "RR", ["Santa Catarina"] = "SC", ["São Paulo"] = "SP",
        ["Sergipe"] = "SE", ["Tocantins"] = "TO",
    };

    // ---- juntar

    /// <summary>
    /// O pedido neutro (CA 2 a 9): situação pelo mapa, paga só com o aprovado cobrindo o total, refinada pelo envio; frete pago pelo comprador (o maior dos pagamentos
    /// aprovados; sem pagamento aprovado, o do envio; revisão M1); total = linhas pelo preço de venda − cupom + frete; carrinho com a chave do tipo e os membros;
    /// centro do canal pelo envio. O cupom, enquanto não se sabe quem o financia (MKT-000b), reduz a receita como desconto do pedido e deixa a observação na saúde
    /// (revisão M2): se for do canal, a conciliação do repasse corrige. O total do canal (<c>total_amount</c>) precisa fechar com as linhas: senão, a recusa neutra
    /// (CA 19). <paramref name="member"/>: leitura leve de membro do carrinho (só o pedido, sem envio nem faturamento, revisão M4): leva só a chave do carrinho e
    /// não reclama o faturamento, que é o do pedido que puxou a leitura. Nada de telefone nem e-mail em nenhum campo.
    /// </summary>
    public static ConnectorResult<ChannelOrderData> Compose(
        OrderBody order, IReadOnlyList<string>? packOrders, ShipmentBody? shipment, ChannelBuyerData? billing, bool member = false)
    {
        ArgumentNullException.ThrowIfNull(order);
        var shipping = order.ApprovedShipping ?? shipment?.Cost ?? 0m;
        var total = order.LinesAtSalePrice - order.Coupon + shipping;
        if (decimal.Round(order.LinesAtSalePrice, 2) != decimal.Round(order.ChannelItemsTotal, 2) || total < 0)
        {
            return ConnectorResult<ChannelOrderData>.Fail(ConnectorError.Rejected(TotalMismatchCode, TotalMismatchMessage));
        }

        var notes = new List<ChannelOrderNote>(order.Notes);
        if (order.Coupon > 0)
        {
            notes.Add(new ChannelOrderNote(ChannelOrderNoteKinds.CouponUnconfirmed));
        }

        ChannelOrderStatus status;
        if (!Statuses.TryGetValue(order.StatusCode, out var mapped))
        {
            status = ChannelOrderStatus.PendingPayment;
            notes.Add(new ChannelOrderNote(ChannelOrderNoteKinds.UnknownStatus, order.StatusCode));
        }
        else if (mapped == ChannelOrderStatus.Paid && order.Covered < total)
        {
            // CA 4: pagamento aprovado em parte (ou a soma dos aprovados abaixo do total) não é pago.
            status = ChannelOrderStatus.PendingPayment;
        }
        else
        {
            status = mapped;
        }

        if (status == ChannelOrderStatus.Paid && shipment?.Status is { } shipStatus && ShipmentStatuses.TryGetValue(shipStatus, out var shipped))
        {
            status = shipped;
        }

        if (billing is null && !member)
        {
            notes.Add(new ChannelOrderNote(ChannelOrderNoteKinds.BuyerBillingMissing));
        }

        string? cartId;
        IReadOnlyList<string>? members;
        if (member)
        {
            cartId = order.PackId is { } memberPack ? CartKey(memberPack) : null;
            members = null;
        }
        else
        {
            members = packOrders is { Count: > 1 } && order.PackId is not null && packOrders.Contains(order.Id) ? packOrders : null;
            cartId = members is null ? null : CartKey(order.PackId!);
        }

        var paid = status is not (ChannelOrderStatus.PendingPayment or ChannelOrderStatus.Cancelled);
        var data = new ChannelOrderData(
            order.Id,
            order.SellerId,
            status,
            shipment?.Mode == ChannelLogistic ? ChannelOrderFulfillment.Channel : ChannelOrderFulfillment.Seller,
            order.Currency ?? string.Empty,
            billing ?? new ChannelBuyerData(order.BuyerId, order.BuyerNickname),
            order.Lines,
            shipping,
            total,
            order.OrderedAt,
            paid ? order.PaidAt ?? order.ClosedAt ?? order.OrderedAt : null,
            shipment?.ShipBy,
            cartId,
            members,
            shipment?.Mode,
            shipment?.Status,
            status == ChannelOrderStatus.Cancelled ? order.CancelOrigin : null,
            status == ChannelOrderStatus.Cancelled ? order.CancelledAt : null,
            Incidents: order.Incidents.Count == 0 ? null : order.Incidents,
            PaidAmount: order.PaidAmount,
            Notes: notes.Count == 0 ? null : notes,
            InvoiceState: MercadoLivreInvoices.StateOf(shipment));
        return ConnectorResult<ChannelOrderData>.Ok(data);
    }

    public const string TotalMismatchCode = "order_total_mismatch";
    public const string TotalMismatchMessage = "A soma das linhas não fecha com o total do pedido no canal.";

    // ---- varredura

    /// <summary>
    /// Lê <c>/orders/search</c>: os ids (<c>results[].id</c>), o total da busca (<c>paging.total</c>) e a data de criação do último resultado (a busca vem pela data
    /// de criação, crescente: no teto de deslocamento, a varredura estreita a busca a partir dela, revisão M5). Página maior que a pedida ou id fora da forma: nulo.
    /// </summary>
    public static (IReadOnlyList<string> Ids, long Total, DateTimeOffset? LastCreated)? ReadSearch(JsonElement root, int pageSize)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array
            || results.GetArrayLength() > pageSize || Child(root, "paging") is not { } paging
            || !paging.TryGetProperty("total", out var t) || t.ValueKind != JsonValueKind.Number || !t.TryGetInt64(out var total) || total < 0)
        {
            return null;
        }

        var ids = new List<string>();
        DateTimeOffset? last = null;
        foreach (var result in results.EnumerateArray())
        {
            if (result.ValueKind != JsonValueKind.Object || Id(result, "id") is not { } id)
            {
                return null;
            }

            ids.Add(id);
            last = Date(result, "date_created");
        }

        return (ids, total, last);
    }

    /// <summary>Posição da varredura: o piso de criação (nulo: sem piso) e o deslocamento dentro dele.</summary>
    public readonly record struct SearchPosition(DateTimeOffset? CreatedFrom, int Offset);

    /// <summary>
    /// Cursor da varredura: <c>o:{deslocamento}</c> ou <c>c:{criação em ms Unix}:o:{deslocamento}</c> (revisão M5); nulo ou vazio é o começo. Fora da forma ou acima
    /// do teto: nulo (a chamada nem sai).
    /// </summary>
    public static SearchPosition? ParseCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return new SearchPosition(null, 0);
        }

        DateTimeOffset? from = null;
        var rest = cursor;
        if (cursor.StartsWith("c:", StringComparison.Ordinal))
        {
            var cut = cursor.IndexOf(':', 2);
            if (cut is < 3 or > 18 || !long.TryParse(cursor.AsSpan(2, cut - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
                || ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                return null;
            }

            from = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            rest = cursor[(cut + 1)..];
        }

        return rest.StartsWith("o:", StringComparison.Ordinal) && rest.Length is > 2 and <= 9 && rest[2..].All(char.IsAsciiDigit)
            && int.TryParse(rest[2..], NumberStyles.None, CultureInfo.InvariantCulture, out var offset) && offset < MercadoLivreLimits.OrderSearchMaxOffset
            ? new SearchPosition(from, offset)
            : null;
    }

    public static string Cursor(int offset) => "o:" + offset.ToString(CultureInfo.InvariantCulture);

    public static string Cursor(DateTimeOffset? createdFrom, int offset) =>
        createdFrom is { } from ? "c:" + from.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + ":" + Cursor(offset) : Cursor(offset);

    /// <summary>
    /// A próxima posição depois de uma página (revisão M5): fim da busca, nulo; abaixo do teto de deslocamento, o mesmo piso e o deslocamento seguinte; no teto, a
    /// busca recomeça com o piso de criação no último lido (os de mesma data são lidos de novo, e a releitura junta). Sem data no último ou sem avanço do piso: nulo,
    /// para não girar em falso.
    /// </summary>
    public static string? NextCursor(SearchPosition position, int read, long total, DateTimeOffset? lastCreated)
    {
        var after = position.Offset + read;
        if (read == 0 || after >= total)
        {
            return null;
        }

        if (after < MercadoLivreLimits.OrderSearchMaxOffset)
        {
            return Cursor(position.CreatedFrom, after);
        }

        return lastCreated is { } last && (position.CreatedFrom is not { } from || last > from) ? Cursor(last, 0) : null;
    }

    // ---- leitura de campo

    private static JsonElement? Child(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Id numérico do canal (número inteiro positivo; texto só de dígitos também vale).</summary>
    private static string? Id(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) && n > 0 => n.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String => value.GetString(),
            _ => null,
        };
        return IsNumericId(text) ? text : null;
    }

    /// <summary>Valor em dinheiro como o canal mandou (a base confere casas e sinal); ausente ou nulo: nulo; tipo errado: nulo.</summary>
    private static decimal? Money(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var amount) ? amount : null;

    private static DateTimeOffset? Date(JsonElement parent, string name) =>
        Text(parent, name) is { Length: > 0 and <= 40 } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
}
