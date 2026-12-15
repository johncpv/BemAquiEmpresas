using System.Text.Json.Serialization;
using BemAqui.Finance.Contracts;
using BemAqui.Sales.Contracts;

namespace BemAqui.Sales.Application;

/// <summary>
/// Quem age no pedido (CA 2): sempre do principal autenticado, nunca do corpo. Pessoa = <see cref="SalesOrderOrigin.Backoffice"/> e o usuário; aplicativo
/// (ADR 0053, INT-01/INT-03) = a origem do aplicativo, o aplicativo (<see cref="SourceAppId"/>, INT-04 CA 6), o nome, quem autorizou
/// (<see cref="UserId"/>) e a conexão em uso (<see cref="ConnectionId"/>, só para a trilha).
/// </summary>
public sealed record SalesOrderActor(SalesOrderOrigin Origin, Guid? UserId, Guid? SourceAppId = null, string? AppName = null, Guid? ConnectionId = null)
{
    public bool IsApp => SourceAppId is not null;

    public static SalesOrderActor Person(Guid? userId) => new(SalesOrderOrigin.Backoffice, userId);

    /// <summary>Rótulo do autor na linha do tempo: "Integração {app}" (a pessoa que autorizou fica no id).</summary>
    public string? Label => IsApp ? "Integração " + (AppName ?? Origin.ToString()) : null;
}

/// <summary>Linha pedida: produto vendável, quantidade e desconto. O preço unitário, se vier, é ignorado (CA 5: sempre o da tabela).</summary>
public sealed record SalesOrderLineInput(Guid ProductId, decimal Quantity, decimal Discount = 0, decimal? UnitPrice = null);

/// <summary>Pedido novo (CA 1): cliente, linhas, desconto do pedido, local de estoque (nulo = o padrão), observação e, para aplicativo, o id externo.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderInput(
    Guid CustomerId, IReadOnlyList<SalesOrderLineInput> Lines, decimal OrderDiscount = 0, Guid? StockLocationId = null, Guid? StoreId = null, string? Note = null,
    string? ExternalId = null);

/// <summary>Edição (CA 8): no rascunho e no aberto; <c>Version</c> é o <c>xmin</c> lido.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderEditInput(
    Guid CustomerId, IReadOnlyList<SalesOrderLineInput> Lines, decimal OrderDiscount, Guid? StockLocationId, string? Note, uint Version);

/// <summary>"Confirmar pedido" (CA 9): com o preço mudado desde a criação, a primeira chamada responde 409 <c>price_changed</c> e a segunda aceita.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderConfirmInput(uint Version, bool AcceptNewPrices = false);

/// <summary>"Gerar cobrança" (CA 15): vencimento (<c>date</c>) e se o boleto sai por e-mail.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderChargeInput(DateOnly DueDate, bool SendEmail, uint Version);

/// <summary>"Registrar pagamento" (CA 20): a forma (dinheiro, maquininha, Pix recebido fora) e, no dinheiro, o valor entregue (troco).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderPaymentInput(Guid PaymentMethodId, uint Version, decimal? AmountReceived = null, string? CardBrand = null, string? Nsu = null);

/// <summary>"Cancelar pedido" (CA 25) e "Cancelar pedido e estornar venda" (CA 26: <c>RefundedOutside</c> = "Já devolvi o valor ao cliente").</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderCancelInput(string Reason, uint Version, bool RefundedOutside = false);

/// <summary>"Reabrir pedido" e "Devolver o valor" do pago depois de cancelado (CA 19).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderVersionInput(uint Version, string? Reason = null);

/// <summary>"Separar" (VND-02b-1 CA 1): só a versão lida (<c>xmin</c>); nada de estoque.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderPickInput(uint Version);

/// <summary>"Informar envio" (CA 6 e 8): a forma (entrega própria, transportadora, correio), o rastreio opcional e o motivo opcional de seguir sem nota.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderShipInput(uint Version, SalesOrderShippingMethod ShippingMethod, string? TrackingCode = null, string? WithoutInvoiceReason = null);

/// <summary>"Confirmar entrega" (enviado) ou "Entregar no balcão" (<c>AtCounter</c>, do separado), com o motivo opcional de seguir sem nota (CA 7 e 8).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderDeliverInput(uint Version, bool AtCounter = false, string? WithoutInvoiceReason = null);

/// <summary>
/// Próximo passo do pedido (a lista agrupa por ele): confirmar, cobrar, aguardar pagamento, separar, enviar e confirmar a entrega (VND-02b-1) ou nenhum.
/// Valor novo só no fim.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SalesOrderNextStep>))]
public enum SalesOrderNextStep
{
    Confirm,
    Charge,
    AwaitPayment,
    Pick,
    None,
    Ship,
    ConfirmDelivery,

    /// <summary>VND-02b-2: separado, a nota da venda a emitir (grupo "Para emitir nota"); faturado segue para <see cref="Ship"/>.</summary>
    IssueInvoice,
}

/// <summary>Faixa de problema do pedido (com a ação na tela).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SalesOrderProblem>))]
public enum SalesOrderProblem
{
    DiscountNeedsApproval,
    ReservationShort,
    PaymentInReview,
    PaidAfterCancel,

    /// <summary>PRC-04: linha abaixo do mínimo sem aprovação (rascunho).</summary>
    BelowMinimum,

    /// <summary>VND-02b-1 CA 2: pedido pago com falta de saldo na baixa da venda; "Separado" fica bloqueado até haver saldo.</summary>
    PickShortage,
}

public sealed record SalesOrderLineView(
    Guid Id, int LineNumber, Guid ProductId, Guid ItemId, string Description, string UnitCode, decimal Quantity, decimal UnitPrice, decimal Discount, decimal Total, decimal Reserved,
    long PriceListVersion, string? PriceListName = null, decimal? MinimumPrice = null, bool BelowMinimum = false, decimal Shortage = 0, decimal? ListPrice = null);

/// <summary>
/// Entrega do pedido (aba Entrega, VND-02b-1): forma, rastreio, motivo opcional de seguir sem nota e as datas; se dá para separar agora e, se não, o
/// motivo (falta de saldo ou pedido entregue pelo canal).
/// </summary>
public sealed record SalesOrderFulfillment(
    SalesOrderShippingMethod? ShippingMethod, string? TrackingCode, string? WithoutInvoiceReason, DateTimeOffset? PickedAt, DateTimeOffset? ShippedAt, DateTimeOffset? DeliveredAt,
    bool CanPick, string? PickBlockedReason);

/// <summary>
/// PRC-04: situação do preço abaixo do mínimo no pedido: quantas linhas, quem pediu (se foi o próprio usuário, para a tela não oferecer "Aprovar preço", e o nome) e quando
/// pediu a aprovação, quem aprovou e quando, e se foi "Autoaprovado".
/// </summary>
public sealed record SalesOrderPriceFloor(
    int BelowCount, bool RequestedByYou, string? RequestedBy, DateTimeOffset? RequestedAt, string? ApprovedBy, DateTimeOffset? ApprovedAt, bool SelfApproved);

/// <summary>Uma linha do tempo em linguagem simples (CA 29): estado de chegada, ação, quem, quando e o motivo.</summary>
public sealed record SalesOrderTimelineEntry(DateTimeOffset At, SalesOrderStatus? FromStatus, SalesOrderStatus ToStatus, string Action, string Actor, string? Reason);

public sealed record SalesOrderDetail(
    Guid Id,
    string Number,
    SalesOrderStatus Status,
    SalesOrderOrigin Origin,
    string? SourceAppName,
    string? ExternalId,
    string? AppLabel,
    Guid CustomerId,
    string CustomerName,
    Guid StockLocationId,
    string? StockLocationName,
    Guid? SaleId,
    Guid? ReceivableId,
    decimal Subtotal,
    decimal OrderDiscount,
    decimal DiscountTotal,
    decimal Total,
    DateTimeOffset? HoldUntil,
    string? Note,
    string? CancelReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    SalesOrderNextStep NextStep,
    IReadOnlyList<SalesOrderProblem> Problems,
    IReadOnlyList<SalesOrderLineView> Lines,
    OrderChargeView? Charge,
    IReadOnlyList<SalesOrderTimelineEntry> Timeline,
    uint Version,
    bool Replayed = false,
    SalesOrderPriceFloor? PriceFloor = null,
    SalesOrderFulfillment? Fulfillment = null,
    [property: System.Text.Json.Serialization.JsonIgnore] Guid? SourceAppId = null, // INT-06a-2 CA 20: só para a leitura pela API de integração, fora da tela
    SalesOrderInvoiceView? Invoice = null,
    SalesOrderExternalView? External = null,
    SalesOrderDeliveryView? Delivery = null,
    decimal ShippingAmount = 0,
    bool CustomerProtected = false);

/// <summary>Faixa da aba Nota (VND-02b-2): em processamento, rejeitada (M6), denegada, cancelada depois do envio (M5) ou autorizada de pedido cancelado (CA 14).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SalesOrderInvoiceBand>))]
public enum SalesOrderInvoiceBand
{
    Processing,
    Rejected,
    Denied,
    CancelledAfterShipment,
    AuthorizedAfterCancel,

    /// <summary>M4: nota autorizada em homologação: nota de teste, não fatura o pedido.</summary>
    TestInvoice,
}

/// <summary>
/// Aba Nota do pedido (VND-02b-2 CA 6, 9 a 11, 16, 17 e 21): a nota atual (situação, tentativa, número, chave, data, valor, prazo de cancelamento), a faixa, se o
/// Fiscal está liberado e o que a pessoa pode fazer. Sem dado do destinatário: o DANFE e o XML saem pela rota do Fiscal, com <c>fiscal.view</c>.
/// </summary>
public sealed record SalesOrderInvoiceView(
    bool FiscalReleased, bool ShipWithoutInvoiceEnabled, Guid? InvoiceId, string? Status, string? Label, int? Series, long? Number, string? AccessKey, DateOnly? IssuedOn,
    decimal? TotalAmount, string? Environment, int Attempt, DateTimeOffset? CancellationDeadline, bool IssuedOutside, string? RejectionReason, string? CalculationError,
    bool HasXml, bool HasDanfe, SalesOrderInvoiceBand? Band, bool CanViewFiles, bool CanIssue, bool CanCorrect, bool CanNewInvoice, bool CanRegisterOutside,
    bool CanShipWithoutInvoice, string? WithoutInvoiceRefusal, uint InvoiceVersion);

/// <summary>
/// MKT-00i1: o pedido pago fora no detalhe: a fonte (selo), o número de fora, se foi pago lá e quando ("Pago no canal"), o canal da venda e a marca de preço
/// praticado abaixo do mínimo (D-08: só informa). Nulo nos outros pedidos.
/// </summary>
public sealed record SalesOrderExternalView(string Source, string? Number, bool Paid, DateTimeOffset? PaidAt, SaleChannel SaleChannel, bool BelowMinimum);

/// <summary>
/// MKT-00i2: bloco Envio do pedido pago fora: o frete, a forma de envio, "Despachar até", a cidade e a UF (o endereço completo é dado pessoal e só sai mascarado),
/// se a fonte mandou o endereço, "Vendido sem saldo" e "Enviado pelo canal: não baixa o seu estoque". Nulo nos outros pedidos.
/// </summary>
public sealed record SalesOrderDeliveryView(
    decimal ShippingAmount, SalesOrderShippingMethod? ShippingMethod, DateTimeOffset? ShipBy, string? City, string? State, bool HasAddress, bool SoldWithoutStock,
    bool WithoutStockMovement, bool ShippingAboveItems = false);

public sealed record SalesOrderListItem(
    Guid Id, string Number, SalesOrderStatus Status, SalesOrderOrigin Origin, string? SourceAppName, Guid CustomerId, string CustomerName, decimal Total, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, DateTimeOffset? HoldUntil, SalesOrderNextStep NextStep, IReadOnlyList<SalesOrderProblem> Problems, bool Late, int? StalledDays = null,
    string? ExternalSource = null, string? ExternalNumber = null, DateTimeOffset? ShipBy = null, bool SoldWithoutStock = false, bool WithoutStockMovement = false,
    bool ShippingAboveItems = false);

public sealed record SalesOrderStepCount(SalesOrderNextStep Step, int Count);

/// <summary>Página da lista. MKT-00i1: <c>ExternalSources</c> são as fontes de pedido pago fora que a empresa tem (vazio: o filtro e a coluna "Canal" não aparecem).</summary>
public sealed record SalesOrderListPage(IReadOnlyList<SalesOrderListItem> Items, int Total, IReadOnlyList<SalesOrderStepCount> Counts, IReadOnlyList<string>? ExternalSources = null);

/// <summary>Filtros da lista (CA da tela): próximo passo, origem, aplicativo, cliente, período de criação, "parados há mais de N dias" e cancelados.</summary>
public sealed record SalesOrderListQuery(
    SalesOrderNextStep? Step, SalesOrderOrigin? Origin, Guid? SourceAppId, Guid? CustomerId, DateOnly? From, DateOnly? To, int? StaleDays, bool IncludeCancelled, string? Q,
    string? ExternalSource = null, Guid? ExternalAccountRef = null);

/// <summary>Diálogo "Gerar cobrança" já preenchido (CA 15 a 17): valor, vencimento, e-mail, o que falta no cadastro e a forma do boleto.</summary>
public sealed record SalesOrderChargeDraft(
    decimal Amount, DateOnly DueDate, string? Email, bool IntegrationReady, bool PaymentMethodConfigured, bool CustomerBillable, IReadOnlyList<string> Missing, Guid CustomerId, uint Version);

/// <summary>Produto para a consulta rápida do pedido: preço da tabela padrão e o disponível no local padrão (físico − reservado).</summary>
public sealed record SalesOrderProductOption(Guid ProductId, string Description, string UnitCode, decimal? Price, decimal Available, string? Gtin);

public sealed record SalesOrderCustomerOption(Guid Id, string Name, string? Document);

/// <summary>Parâmetros de Configurações → Parâmetros → Pedidos de venda (padrões em <c>SalesOrderRules</c>).</summary>
public sealed record SalesOrderParametersView(
    decimal DiscountLimitPct, decimal AppDiscountLimitPct, int HoldHours, int AppHoldHours, int ChargeDays, int AppChargeDays, decimal AppMaxLineQty, decimal AppMaxOrderQty,
    int AppUnpaidAlertCount, Guid? BankSlipPaymentMethodId, Guid? Id, IReadOnlyList<SalesOrderMethodOption> BankSlipMethods, bool ShipWithoutInvoice = false);

public sealed record SalesOrderMethodOption(Guid Id, string Name);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SalesOrderParametersInput(
    decimal DiscountLimitPct, decimal AppDiscountLimitPct, int HoldHours, int AppHoldHours, int ChargeDays, int AppChargeDays, decimal AppMaxLineQty, decimal AppMaxOrderQty,
    int AppUnpaidAlertCount, Guid? BankSlipPaymentMethodId, bool? ShipWithoutInvoice = null);

/// <summary>Contagem do card "Pedidos aguardando ação" do Início.</summary>
public sealed record SalesOrderSummaryView(int ToConfirm, int ToCharge, int AwaitingPayment, int WithProblem);

/// <summary>Forma para "Registrar pagamento" (dinheiro, maquininha, Pix recebido fora): só as ativas que não são boleto, fiado nem vale.</summary>
public sealed record SalesOrderPaymentOption(Guid Id, string Name, string Type, bool AllowsChange);
