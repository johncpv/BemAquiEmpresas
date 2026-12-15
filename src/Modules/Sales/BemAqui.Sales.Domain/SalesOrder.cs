using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Sales.Domain;

/// <summary>Como o pedido foi pago: pela baixa do título do boleto (BNK-02) ou registrado à mão (dinheiro, maquininha, Pix recebido fora).</summary>
public enum SalesOrderPaymentKind
{
    BankSlip,
    Manual,

    /// <summary>MKT-00i1: pago fora do sistema (canal de venda, loja virtual); a venda leva a forma de sistema "Pago fora".</summary>
    PaidExternally,
}

/// <summary>
/// Pedido de venda (<c>sales.orders</c>, VND-02a): documento comercial, nunca apagado, só cancelado. Enquanto não é pago é só pedido (estoque reservado e,
/// cobrado, o título <c>SalesOrder</c>); pago, vira a venda <see cref="SaleId"/> da VND-01 (o id é reservado na confirmação). A origem, o aplicativo e
/// quem criou vêm do principal autenticado (CA 2). Toda transição passa pelo <c>xmin</c> (<see cref="Version"/>).
/// </summary>
[DocumentName("O pedido")]
public sealed class SalesOrder : Entity, IAuditable, IConcurrencyVersioned, ITermsDocument
{
    public string Number { get; init; } = string.Empty;

    public SalesOrderStatus Status { get; private set; } = SalesOrderStatus.Draft;

    public SalesOrderOrigin Origin { get; init; }

    /// <summary>
    /// Aplicativo que criou (<c>connected_apps.id</c>, INT-04 CA 6 e ADR 0053 §13); nulo para pessoa. Ações, limite de pedidos em aberto, id externo e
    /// idempotência são por aplicativo + tenant: reconectar não deixa o pedido sem dono.
    /// </summary>
    public Guid? SourceAppId { get; init; }

    /// <summary>Conexão que criou o pedido: só para a trilha (INT-04 CA 6).</summary>
    public Guid? SourceConnectionId { get; init; }

    /// <summary>Nome do aplicativo, para o rótulo "Pedido de {aplicativo}" e a trilha.</summary>
    public string? SourceAppName { get; init; }

    /// <summary>Id do pedido no sistema de origem; único por origem e aplicativo (CA 2).</summary>
    public string? ExternalId { get; init; }

    /// <summary>Hash do corpo do pedido externo: o mesmo id com outro corpo é 409 <c>external_id_conflict</c>.</summary>
    public string? ExternalHash { get; init; }

    /// <summary>
    /// MKT-00i1: canal da venda que o pedido vira; nulo = <see cref="Contracts.SaleChannel.Online"/> (o pedido de pessoa e de aplicativo, como antes). Só o pedido pago
    /// fora grava.
    /// </summary>
    public SaleChannel? SaleChannel { get; init; }

    /// <summary>MKT-00i1: de onde veio o pedido pago fora (texto curto escolhido por quem chamou o contrato; o Vendas não interpreta). Preenchido = pedido pago fora.</summary>
    public string? ExternalSource { get; init; }

    /// <summary>MKT-00i1: a conta de fora (id opaco de quem chamou).</summary>
    public Guid? ExternalAccountRef { get; init; }

    /// <summary>MKT-00i1: o número do pedido lá fora, para mostrar.</summary>
    public string? ExternalNumber { get; init; }

    /// <summary>MKT-00i1: pago num sistema de fora: sem cobrança do ERP, sem edição de linhas, cliente ou preço.</summary>
    public bool PaidExternally { get; init; }

    /// <summary>MKT-00i1 (D-08): o preço praticado lá ficou abaixo do mínimo. Só a marca: não abre aprovação (PRC-04) e não bloqueia.</summary>
    public bool BelowMinimumExternal { get; init; }

    /// <summary>É pedido pago fora (criado pelo contrato <c>IExternallyPaidOrders</c>).</summary>
    public bool IsExternallyPaid => ExternalSource is not null;

    /// <summary>MKT-00i2: frete pago pelo comprador (<c>numeric(18,2)</c>, padrão 0). Soma no total, fica fora da base de desconto e da conta do mínimo.</summary>
    public decimal ShippingAmount { get; private set; }

    /// <summary>MKT-00i2: endereço de entrega, cópia no documento (não altera o cadastro do cliente). Dado pessoal: só cidade e UF saem na API e na tela.</summary>
    [PersonalData]
    public string? ShipToName { get; private set; }

    [PersonalData]
    public string? ShipToZip { get; private set; }

    [PersonalData]
    public string? ShipToStreet { get; private set; }

    [PersonalData]
    public string? ShipToNumber { get; private set; }

    [PersonalData]
    public string? ShipToComplement { get; private set; }

    [PersonalData]
    public string? ShipToDistrict { get; private set; }

    [PersonalData]
    public string? ShipToCity { get; private set; }

    /// <summary>Código do município no IBGE (7 dígitos).</summary>
    [PersonalData]
    public string? ShipToIbge { get; private set; }

    [PersonalData]
    public string? ShipToState { get; private set; }

    [PersonalData]
    public string? ShipToNotes { get; private set; }

    /// <summary>MKT-00i2: "Despachar até", o prazo de despacho informado pela fonte.</summary>
    public DateTimeOffset? ShipBy { get; private set; }

    /// <summary>MKT-00i2 (D-07): o pedido pago fora entrou com alguma falta de saldo na reserva ("Vendido sem saldo").</summary>
    public bool SoldWithoutStock { get; private set; }

    /// <summary>MKT-00i2 (revisão B9): marca "Vendido sem saldo" (a reserva do disponível não cobriu tudo). Só a importação do pedido pago fora chama.</summary>
    public void MarkSoldWithoutStock() => SoldWithoutStock = true;

    /// <summary>
    /// MKT-00i2 (A-6): como o pedido mexe no estoque da empresa; nulo é o comportamento de sempre (reserva e baixa). <see cref="SalesOrderStockHandling.NoMovement"/>:
    /// despachado do centro de quem vendeu, sem reserva e sem baixa.
    /// </summary>
    public SalesOrderStockHandling? StockHandling { get; init; }

    /// <summary>Sem movimento de estoque: a mercadoria não sai do estoque da empresa (não é separada aqui).</summary>
    public bool WithoutStockMovement => StockHandling == SalesOrderStockHandling.NoMovement;

    /// <summary>Tem algum dado de endereço de entrega.</summary>
    /// <summary>MKT-00i2 (revisão B4): frete maior que o valor dos itens (já com desconto): marca para revisão, nunca recusa.</summary>
    public bool ShippingAboveItems => ShippingAmount > 0 && ShippingAmount > Subtotal - DiscountTotal;

    public bool HasShipTo => ShipToZip is not null || ShipToStreet is not null || ShipToCity is not null || ShipToState is not null || ShipToName is not null;

    /// <summary>Quem criou: a pessoa da sessão ou quem autorizou o aplicativo.</summary>
    public Guid? CreatedBy { get; init; }

    public Guid CustomerId { get; set; }

    public Guid? StoreId { get; set; }

    public Guid StockLocationId { get; set; }

    /// <summary>Id da venda, reservado na confirmação (a conversão usa o mesmo: idempotente, VND-01 CA 4).</summary>
    public Guid? SaleId { get; private set; }

    /// <summary>Título <c>SalesOrder</c> da cobrança atual.</summary>
    public Guid? ReceivableId { get; set; }

    public SalesOrderPaymentKind? PaymentKind { get; private set; }

    public decimal Subtotal { get; private set; }

    /// <summary>Descontos das linhas + desconto do pedido.</summary>
    public decimal DiscountTotal { get; private set; }

    /// <summary>Desconto do pedido inteiro (além das linhas).</summary>
    public decimal OrderDiscount { get; private set; }

    public decimal Total { get; private set; }

    /// <summary>Até quando a reserva vale (CA 12); nulo no rascunho e no pedido pago.</summary>
    public DateTimeOffset? HoldUntil { get; set; }

    /// <summary>Desconto acima do limite do aplicativo: só rascunho, confirma no ERP quem tem <c>sales.approve</c> (CA 5).</summary>
    public bool DiscountNeedsApproval { get; set; }

    /// <summary>PRC-04: alguma linha ficou abaixo do mínimo (líquido de desconto) na última gravação.</summary>
    public bool BelowMinimum { get; set; }

    /// <summary>PRC-04 CA 8: quem por último gravou linhas abaixo do mínimo ou pediu a aprovação (nulo no pedido de aplicativo: qualquer aprovador aprova).</summary>
    public Guid? PriceFloorRequestedBy { get; set; }

    /// <summary>PRC-04 CA 7: quando a aprovação foi pedida ("Pedir aprovação"); nulo = não pedida.</summary>
    public DateTimeOffset? PriceFloorRequestedAt { get; set; }

    /// <summary>PRC-04: quem aprovou o preço abaixo do mínimo; qualquer edição apaga (CA 9).</summary>
    public Guid? PriceFloorApprovedBy { get; set; }

    public DateTimeOffset? PriceFloorApprovedAt { get; set; }

    /// <summary>Aprovado por quem pediu, sem outro aprovador elegível (SoleOwnerRule: "Autoaprovado").</summary>
    public bool PriceFloorSelfApproved { get; set; }

    /// <summary>PRC-04 CA 9: apaga a aprovação (edição das linhas ou dos descontos).</summary>
    public void ClearPriceFloorApproval()
    {
        PriceFloorApprovedBy = null;
        PriceFloorApprovedAt = null;
        PriceFloorSelfApproved = false;
        PriceFloorRequestedAt = null;
    }

    /// <summary>Pago depois de cancelado (CA 19): alerta com "Reabrir pedido" ou "Devolver o valor".</summary>
    public bool PaidAfterCancel { get; set; }

    public string? Note { get; set; }

    public string? CancelReason { get; private set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    public DateTimeOffset? ChargedAt { get; private set; }

    public DateTimeOffset? PaidAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>VND-02b-1: quando o pedido foi separado (só registro; separar não mexe em estoque).</summary>
    public DateTimeOffset? PickedAt { get; private set; }

    /// <summary>VND-02b-2: quando a NF-e da venda foi autorizada (ou informada por fora); a nota cancelada antes do envio limpa.</summary>
    public DateTimeOffset? InvoicedAt { get; private set; }

    public DateTimeOffset? ShippedAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>Forma de entrega (VND-02b-1 CA 6 e 7); <see cref="SalesOrderShippingMethod.CounterPickup"/> na entrega no balcão.</summary>
    public SalesOrderShippingMethod? ShippingMethod { get; private set; }

    /// <summary>Código de rastreio (opcional). Nunca vai no payload dos eventos (CA 9): lê-se pela API do pedido com <c>sales.view</c>.</summary>
    public string? TrackingCode { get; private set; }

    /// <summary>Motivo de enviar ou entregar sem nota fiscal: obrigatório desde a VND-02b-2 (parâmetro "Enviar sem nota", CA 19); opcional na VND-02b-1.</summary>
    public string? ShippedWithoutInvoiceReason { get; private set; }

    /// <summary>Modelo de termos escolhido (COM-10b); nulo = texto sem modelo ou nenhum texto. O texto é a cópia do documento.</summary>
    public Guid? TermsTemplateId { get; set; }

    public int? TermsTemplateRevision { get; set; }

    /// <summary>Termos na marcação do <c>TermsMarkup</c> (com os campos). Nulo = sem termos (o documento sai como antes).</summary>
    public string? TermsText { get; set; }

    /// <summary>Termos montados e congelados na confirmação do pedido (JSON dos blocos); depois disso o texto não muda.</summary>
    [AuditOnCreateOnly]
    public string? TermsFrozen { get; set; }

    public uint Version { get; set; }

    public bool FromApp => SourceAppId is not null;

    public static SalesOrder Create(
        Guid id, string number, SalesOrderOrigin origin, Guid? sourceAppId, string? sourceAppName, string? externalId, string? externalHash, Guid? createdBy, Guid customerId, Guid? storeId,
        Guid stockLocationId, string? note, DateTimeOffset now, Guid? sourceConnectionId = null) =>
        new()
        {
            Id = id, Number = number, Origin = origin, SourceAppId = sourceAppId, SourceConnectionId = sourceConnectionId, SourceAppName = sourceAppName, ExternalId = externalId, ExternalHash = externalHash, CreatedBy = createdBy,
            CustomerId = customerId, StoreId = storeId, StockLocationId = stockLocationId, Note = note, CreatedAt = now, UpdatedAt = now,
        };

    /// <summary>
    /// MKT-00i1: pedido pago fora, criado pelo contrato. Nasce <c>Open</c> (reserva até <paramref name="holdUntil"/>) ou já <c>Paid</c>, sem passar por <c>Draft</c>
    /// nem <c>AwaitingPayment</c>; o id da venda é reservado aqui.
    /// </summary>
    public static SalesOrder ImportExternal(
        Guid id, string number, SalesOrderOrigin origin, string externalKey, string externalHash, string externalSource, Guid? externalAccountRef, string? externalNumber,
        SaleChannel saleChannel, bool belowMinimum, Guid customerId, Guid? storeId, Guid stockLocationId, string? note, bool paid, DateTimeOffset? holdUntil, DateTimeOffset now,
        SalesOrderStockHandling? stockHandling = null) =>
        new()
        {
            StockHandling = stockHandling,
            Id = id, Number = number, Origin = origin, ExternalId = externalKey, ExternalHash = externalHash, ExternalSource = externalSource, ExternalAccountRef = externalAccountRef,
            ExternalNumber = externalNumber, SaleChannel = saleChannel, PaidExternally = true, BelowMinimumExternal = belowMinimum, CustomerId = customerId, StoreId = storeId,
            StockLocationId = stockLocationId, Note = note, CreatedAt = now, UpdatedAt = now, Status = SalesOrderStatus.Open, SaleId = Guid.CreateVersion7(), ConfirmedAt = now,
            HoldUntil = paid ? null : holdUntil,
        };

    /// <summary>Totais a partir das linhas e do desconto do pedido (dinheiro em 2 casas). MKT-00i2: total = subtotal − descontos + frete (o frete não entra na base do desconto).</summary>
    public void ApplyTotals(IReadOnlyCollection<SalesOrderLine> lines, decimal orderDiscount)
    {
        ArgumentNullException.ThrowIfNull(lines);
        Subtotal = SaleRules.Money(lines.Sum(l => l.Gross));
        OrderDiscount = SaleRules.Money(orderDiscount);
        DiscountTotal = SaleRules.Money(lines.Sum(l => l.Discount) + OrderDiscount);
        Total = SaleRules.Money(Subtotal - DiscountTotal + ShippingAmount);
    }

    /// <summary>LGPD (MKT-00i2): apaga o endereço de entrega do pedido encerrado; ficam só cidade e UF (receita por região).</summary>
    public void ClearShipToAddress()
    {
        (ShipToName, ShipToZip, ShipToStreet, ShipToNumber, ShipToComplement, ShipToDistrict, ShipToIbge, ShipToNotes) = (null, null, null, null, null, null, null, null);
    }

    /// <summary>MKT-00i2: o frete (antes do <see cref="ApplyTotals"/>). Nunca negativo.</summary>
    public void SetShipping(decimal amount)
    {
        if (amount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Frete não pode ser negativo.");
        }

        ShippingAmount = SaleRules.Money(amount);
    }

    /// <summary>
    /// MKT-00i2 CA 12 e 13: a entrega (endereço inteiro, prazo e forma). Endereço nulo fica como está; vazio (todos os campos nulos) apaga. Devolve o que mudou
    /// ("endereço", "prazo de despacho", "forma de envio"), sem valor; nada mudou, nada é tocado (revisão M2b).
    /// </summary>
    public IReadOnlyList<string> SetDelivery(SalesOrderShipTo? shipTo, DateTimeOffset? shipBy, SalesOrderShippingMethod? method, DateTimeOffset now)
    {
        var changed = new List<string>();
        if (shipTo is not null && shipTo != CurrentShipTo())
        {
            (ShipToName, ShipToZip, ShipToStreet, ShipToNumber, ShipToComplement, ShipToDistrict, ShipToCity, ShipToIbge, ShipToState, ShipToNotes) =
                (shipTo.Name, shipTo.Zip, shipTo.Street, shipTo.Number, shipTo.Complement, shipTo.District, shipTo.City, shipTo.IbgeCode, shipTo.State, shipTo.Notes);
            changed.Add("endereço");
        }

        // Microssegundos, como o banco grava: o mesmo prazo relido não conta como mudança.
        if (shipBy is { } by && (ShipBy is not { } current || current.UtcTicks / 10 != by.UtcTicks / 10))
        {
            ShipBy = by;
            changed.Add("prazo de despacho");
        }

        if (method is { } m && ShippingMethod != m)
        {
            ShippingMethod = m;
            changed.Add("forma de envio");
        }

        if (changed.Count > 0)
        {
            UpdatedAt = now;
        }

        return changed;
    }

    private SalesOrderShipTo CurrentShipTo() =>
        new(ShipToName, ShipToZip, ShipToStreet, ShipToNumber, ShipToComplement, ShipToDistrict, ShipToCity, ShipToIbge, ShipToState, ShipToNotes);

    public void Confirm(Guid saleId, DateTimeOffset holdUntil, DateTimeOffset now)
    {
        Move(SalesOrderStatus.Open, now);
        SaleId ??= saleId;
        ConfirmedAt = now;
        HoldUntil = holdUntil;
    }

    public void Charged(Guid receivableId, DateTimeOffset holdUntil, DateTimeOffset now)
    {
        Move(SalesOrderStatus.AwaitingPayment, now);
        ReceivableId = receivableId;
        ChargedAt = now;
        HoldUntil = holdUntil;
    }

    /// <summary>Cobrança cancelada ou vencida sem pagamento: volta a <c>Open</c>, com a reserva pelo prazo de pessoa ou de aplicativo.</summary>
    public void ChargeLapsed(DateTimeOffset holdUntil, DateTimeOffset now)
    {
        Move(SalesOrderStatus.Open, now);
        HoldUntil = holdUntil;
    }

    public void Pay(SalesOrderPaymentKind kind, DateTimeOffset now)
    {
        Move(SalesOrderStatus.Paid, now);
        PaymentKind = kind;
        PaidAt = now;
        HoldUntil = null;
        PaidAfterCancel = false;
    }

    /// <summary>"Separado" (VND-02b-1 CA 1): só registra; o estoque já saiu na venda.</summary>
    public void Pick(DateTimeOffset now)
    {
        Move(SalesOrderStatus.Picked, now);
        PickedAt = now;
    }

    /// <summary>VND-02b-2 CA 6: NF-e autorizada (separado → faturado).</summary>
    public void Invoice(DateTimeOffset now)
    {
        Move(SalesOrderStatus.Invoiced, now);
        InvoicedAt = now;
    }

    /// <summary>VND-02b-2 CA 10: NF-e cancelada antes do envio (faturado → separado); "Nova nota" cria a tentativa seguinte.</summary>
    public void Uninvoice(DateTimeOffset now)
    {
        Move(SalesOrderStatus.Picked, now);
        InvoicedAt = null;
    }

    /// <summary>"Informar envio" (CA 6 e 8): a forma, o rastreio opcional e o motivo opcional de seguir sem nota.</summary>
    public void Ship(SalesOrderShippingMethod method, string? trackingCode, string? withoutInvoiceReason, DateTimeOffset now)
    {
        Move(SalesOrderStatus.Shipped, now);
        ShippingMethod = method;
        TrackingCode = trackingCode;
        ShippedWithoutInvoiceReason = withoutInvoiceReason ?? ShippedWithoutInvoiceReason;
        ShippedAt = now;
    }

    /// <summary>"Confirmar entrega" (do enviado) ou "Entregar no balcão" (do separado: a forma vira retirada no balcão).</summary>
    public void Deliver(bool atCounter, string? withoutInvoiceReason, DateTimeOffset now)
    {
        Move(SalesOrderStatus.Delivered, now);
        if (atCounter)
        {
            ShippingMethod = SalesOrderShippingMethod.CounterPickup;
            TrackingCode = null;
        }

        ShippedWithoutInvoiceReason = withoutInvoiceReason ?? ShippedWithoutInvoiceReason;
        DeliveredAt = now;
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        Move(SalesOrderStatus.Cancelled, now);
        CancelReason = reason;
        CancelledAt = now;
        HoldUntil = null;
    }

    private void Move(SalesOrderStatus to, DateTimeOffset now)
    {
        Status = to;
        UpdatedAt = now;
    }
}

/// <summary>MKT-00i2: como o pedido mexe no estoque da empresa (coluna <c>stock_handling</c>; nulo é o de sempre).</summary>
public enum SalesOrderStockHandling
{
    /// <summary>Sem reserva e sem baixa: a mercadoria sai do centro de distribuição de quem vendeu.</summary>
    NoMovement,
}

/// <summary>MKT-00i2: endereço de entrega já validado (textos limpos e cortados), para gravar no pedido.</summary>
public sealed record SalesOrderShipTo(
    [property: PersonalData] string? Name, [property: PersonalData] string? Zip, [property: PersonalData] string? Street, [property: PersonalData] string? Number,
    [property: PersonalData] string? Complement, [property: PersonalData] string? District, string? City, [property: PersonalData] string? IbgeCode, string? State,
    [property: PersonalData] string? Notes)
{
    /// <summary>Revisão B2: nunca o endereço em texto (log, exceção, depuração); só cidade e UF.</summary>
    public override string ToString() => "SalesOrderShipTo { City = " + City + ", State = " + State + " }";
}

/// <summary>
/// Linha do pedido (<c>sales.order_lines</c>): produto vendável, item de estoque, quantidade (<c>numeric(18,4)</c>), preço da tabela padrão lido na criação
/// e relido na confirmação (<see cref="PriceListVersion"/>), desconto e total (<c>numeric(18,2)</c>).
/// </summary>
public sealed class SalesOrderLine : Entity, IAuditable
{
    public Guid OrderId { get; init; }

    public int LineNumber { get; set; }

    public Guid ProductId { get; init; }

    public Guid ItemId { get; init; }

    public string Description { get; init; } = string.Empty;

    public string UnitCode { get; init; } = string.Empty;

    public decimal Quantity { get; set; }

    public decimal UnitPrice { get; set; }

    public decimal Discount { get; set; }

    public decimal Total { get; set; }

    public long PriceListVersion { get; set; }

    /// <summary>PRC-04: preço mínimo do item no momento (gravado na criação/edição e relido na confirmação); nulo = sem mínimo.</summary>
    public decimal? MinimumPrice { get; set; }

    /// <summary>Revisão de segurança da PRC-04 (M1): o líquido por unidade que a aprovação do preço cobriu; nulo = sem aprovação. Líquido menor pede de novo.</summary>
    public decimal? ApprovedNetPrice { get; set; }

    /// <summary>Tabela de onde veio o preço (CAT-03a CA 9, pelo resolvedor do Catálogo); nula nos pedidos de antes (a padrão).</summary>
    public Guid? PriceListId { get; set; }

    /// <summary>Nome da tabela no momento (snapshot); nulo na padrão.</summary>
    public string? PriceListName { get; set; }

    /// <summary>MKT-00i1: no pedido pago fora, o preço que o resolvedor daria (o de tabela) ao lado do praticado em <see cref="UnitPrice"/>; nulo sem preço e nos outros pedidos.</summary>
    public decimal? ListPrice { get; set; }

    public decimal Gross => SaleRules.Money(Quantity * UnitPrice);

    public static SalesOrderLine Create(Guid orderId, int lineNumber, Guid productId, Guid itemId, string description, string unitCode, decimal quantity, decimal unitPrice, decimal discount,
        long priceListVersion, Guid? priceListId = null, string? priceListName = null)
    {
        var line = new SalesOrderLine
        {
            OrderId = orderId, LineNumber = lineNumber, ProductId = productId, ItemId = itemId, Description = description, UnitCode = unitCode,
            Quantity = SaleRules.Quantity(quantity), UnitPrice = SaleRules.Money(unitPrice), Discount = SaleRules.Money(discount), PriceListVersion = priceListVersion,
            PriceListId = priceListId, PriceListName = priceListName,
        };
        line.Total = SaleRules.Money(line.Gross - line.Discount);
        return line;
    }

    public void Reprice(decimal unitPrice, long version, Guid? priceListId = null, string? priceListName = null)
    {
        UnitPrice = SaleRules.Money(unitPrice);
        PriceListVersion = version;
        PriceListId = priceListId ?? PriceListId;
        PriceListName = priceListId is null ? PriceListName : priceListName;
        Total = SaleRules.Money(Gross - Discount);
    }
}

/// <summary>
/// Linha do tempo do pedido (<c>sales.order_transitions</c>, CA 6 e 29): de que estado para qual, a ação, quem (pessoa ou "Integração {app} (autorizada
/// por {pessoa})"), a origem, o motivo e quando. Só inclusão.
/// </summary>
public sealed class SalesOrderTransition : Entity
{
    public Guid OrderId { get; init; }

    public SalesOrderStatus? FromStatus { get; init; }

    public SalesOrderStatus ToStatus { get; init; }

    /// <summary>Código da ação (<c>create</c>, <c>confirm</c>, <c>charge</c>, <c>pay</c>, <c>cancel</c>…).</summary>
    public string Action { get; init; } = string.Empty;

    public Guid? ActorId { get; init; }

    /// <summary>Rótulo do autor quando não é pessoa ("Banco Inter", "Prazo de pagamento", "Integração Conecta").</summary>
    public string? ActorLabel { get; init; }

    public SalesOrderOrigin Origin { get; init; }

    public string? Reason { get; init; }

    public DateTimeOffset At { get; init; }
}

/// <summary>
/// Parâmetros do pedido de venda (<c>sales.order_parameters</c>, uma linha; Configurações → Parâmetros → Pedidos de venda). Sem a linha, valem os padrões
/// de <see cref="SalesOrderRules"/>. Auditado.
/// </summary>
public sealed class SalesOrderParameters : Entity, IAuditable
{
    public decimal DiscountLimitPct { get; set; } = SalesOrderRules.DefaultDiscountLimitPct;

    public decimal AppDiscountLimitPct { get; set; } = SalesOrderRules.DefaultAppDiscountLimitPct;

    public int HoldHours { get; set; } = SalesOrderRules.DefaultHoldHours;

    public int AppHoldHours { get; set; } = SalesOrderRules.DefaultAppHoldHours;

    public int ChargeDays { get; set; } = SalesOrderRules.DefaultChargeDays;

    public int AppChargeDays { get; set; } = SalesOrderRules.MaxAppChargeDays;

    public decimal AppMaxLineQty { get; set; } = SalesOrderRules.DefaultAppMaxLineQty;

    public decimal AppMaxOrderQty { get; set; } = SalesOrderRules.DefaultAppMaxOrderQty;

    public int AppUnpaidAlertCount { get; set; } = SalesOrderRules.DefaultAppUnpaidAlertCount;

    /// <summary>Forma de pagamento do tipo <c>BankSlip</c> que a venda do pedido pago por boleto usa (CA 16).</summary>
    public Guid? BankSlipPaymentMethodId { get; set; }

    /// <summary>
    /// VND-02b-2 CA 18 (<c>sales.order_ship_without_invoice</c>, padrão desligado): "Enviar sem nota" e "Entregar sem nota" do pedido separado. Ligar ou desligar
    /// exige <c>sales.approve</c>, fica na auditoria e avisa os Proprietários.
    /// </summary>
    public bool ShipWithoutInvoice { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
