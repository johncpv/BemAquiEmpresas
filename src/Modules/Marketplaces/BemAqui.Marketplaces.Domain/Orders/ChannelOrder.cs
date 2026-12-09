using System.Globalization;
using System.Text;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Situação do pedido <b>no canal</b> (o canal é a verdade do que aconteceu lá). Só a leitura; o pedido de venda tem a sua.</summary>
public enum ChannelOrderStatus
{
    PendingPayment,
    Paid,
    ReadyToShip,
    Shipped,
    Delivered,
    Cancelled,
    Returned,
}

/// <summary>Quem despacha: o próprio vendedor ou o centro de distribuição do canal (este só fica no espelho até a MKT-00j2).</summary>
public enum ChannelOrderFulfillment
{
    Seller,
    Channel,
}

/// <summary>
/// Situação da importação (MKT-00j1 CA 14 e 20, A-6: nenhum pedido some). <c>Imported</c> virou pedido de venda; <c>MirrorOnly</c> ficou só no espelho com uma
/// pendência que diz o motivo; <c>BeforeImport</c> foi criado no canal antes de ligar "Importar pedidos" (somente leitura); <c>Failed</c> esgotou as tentativas.
/// </summary>
public enum ChannelOrderImportState
{
    Pending,
    Imported,
    MirrorOnly,
    BeforeImport,
    Failed,
}

/// <summary>Linha do pedido como o canal a informou, já saneada (S-11): ids de formato conhecido, texto limpo, valores não negativos.</summary>
public sealed record ChannelOrderLineSnapshot(string ListingExternalId, string? VariationExternalId, string? Title, decimal Quantity, decimal UnitPrice, decimal LineTotal);

/// <summary>
/// O pedido relido no canal, já saneado. O comprador guardado é só o id no canal e o apelido; nome, documento e endereço nunca chegam aqui (MKT-00j1 CA 18).
/// </summary>
public sealed record ChannelOrderSnapshot(
    string ExternalId,
    ChannelOrderStatus Status,
    ChannelOrderFulfillment Fulfillment,
    string? BuyerExternalId,
    string? BuyerNickname,
    decimal ItemsTotal,
    decimal ShippingAmount,
    decimal Total,
    DateTimeOffset OrderedAt,
    DateTimeOffset? PaidAt,
    DateTimeOffset? ShipBy,
    string? CartId,
    IReadOnlyList<string> CartMembers,
    string? ShipmentMode,
    string? ShipmentStatus,
    IReadOnlyList<ChannelOrderLineSnapshot> Lines,
    decimal OrderDiscount = 0m)
{
    public bool IsPaid => Status is not (ChannelOrderStatus.PendingPayment or ChannelOrderStatus.Cancelled);

    public bool IsCart => CartId is not null || CartMembers.Count > 0;

    /// <summary>Sem o comprador (id e apelido são dado pessoal): o objeto pode ir para log sem vazar.</summary>
    public override string ToString() =>
        $"ChannelOrderSnapshot {{ ExternalId = {ExternalId}, Status = {Status}, Total = {Total.ToString(CultureInfo.InvariantCulture)}, Lines = {Lines.Count} }}";

    /// <summary>Hash do que foi lido (ordem fixa, cultura invariante): igual ao gravado = nada mudou, a execução para sem efeito (CA 7).</summary>
    public string Hash()
    {
        var builder = new StringBuilder();
        void Add(object? value) => builder.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\u001f');
        Add(ExternalId);
        Add(Status);
        Add(Fulfillment);
        Add(BuyerExternalId);
        Add(BuyerNickname);
        Add(ItemsTotal);
        Add(ShippingAmount);
        Add(Total);
        Add(OrderedAt.ToUnixTimeMilliseconds());
        Add(PaidAt?.ToUnixTimeMilliseconds());
        Add(ShipBy?.ToUnixTimeMilliseconds());
        Add(CartId);
        Add(string.Join(',', CartMembers));
        Add(ShipmentMode);
        Add(ShipmentStatus);
        Add(OrderDiscount);
        foreach (var line in Lines)
        {
            Add(line.ListingExternalId);
            Add(line.VariationExternalId);
            Add(line.Title);
            Add(line.Quantity);
            Add(line.UnitPrice);
            Add(line.LineTotal);
        }

        return ListingText.Hash(builder.ToString());
    }
}

/// <summary>
/// Espelho do pedido do canal (<c>marketplaces.channel_orders</c>, modelo §2.4, MKT-00j1). Único por (conta, id do pedido no canal): duas reconsultas do mesmo pedido
/// deixam um espelho. Auditado com antes e depois; o apelido do comprador é dado pessoal (sai mascarado na auditoria e na API). Nunca é apagado.
/// </summary>
[DocumentName("Pedido do canal")]
public sealed class ChannelOrder : Entity, IAuditable, IConcurrencyVersioned
{
    public const string ExternalIndex = "ux_channel_orders_account_external";
    public const int ExternalIdMax = 40;
    public const int NicknameMax = 80;
    public const int CartIdMax = 40;
    public const int ModeMax = 40;

    public Guid AccountId { get; private set; }

    public string Channel { get; private set; } = string.Empty;

    /// <summary>Número do pedido no canal (o que o lojista vê lá).</summary>
    public string ExternalId { get; private set; } = string.Empty;

    public ChannelOrderStatus Status { get; private set; }

    public ChannelOrderFulfillment Fulfillment { get; private set; }

    /// <summary>Id do comprador no canal: identifica a pessoa no canal, então é dado pessoal (anonimizado junto com o apelido).</summary>
    [PersonalData]
    public string? BuyerExternalId { get; private set; }

    [PersonalData]
    public string? BuyerNickname { get; private set; }

    /// <summary>Comprador anonimizado a pedido do titular (LGPD): a reconsulta não grava de novo o id nem o apelido.</summary>
    public DateTimeOffset? BuyerAnonymizedAt { get; private set; }

    public void AnonymizeBuyer(string marker, DateTimeOffset? at = null)
    {
        BuyerNickname = marker.Length > NicknameMax ? marker[..NicknameMax] : marker;
        BuyerExternalId = null;
        BuyerAnonymizedAt ??= at ?? DateTimeOffset.UtcNow;
    }

    /// <summary>Desconto do pedido no canal (cupom): itens + frete − total. Vai ao Vendas como desconto do pedido.</summary>
    public decimal OrderDiscount { get; private set; }

    /// <summary>Comprador provisório (terceiro sem dado pessoal) usado no pedido de venda.</summary>
    public Guid? BuyerPartyId { get; private set; }

    public decimal ItemsTotal { get; private set; }

    public decimal ShippingAmount { get; private set; }

    public decimal Total { get; private set; }

    public DateTimeOffset OrderedAt { get; private set; }

    public DateTimeOffset? PaidAt { get; private set; }

    public DateTimeOffset? ShipBy { get; private set; }

    public string? CartId { get; private set; }

    public Guid? SalesOrderId { get; private set; }

    public Guid? SaleId { get; private set; }

    /// <summary>O pedido de venda já está pago (importado pago ou marcado pago depois): a reconsulta que vê o pedido pago no canal não chama o Vendas de novo.</summary>
    public bool SalesOrderPaid { get; private set; }

    public ChannelOrderImportState ImportState { get; private set; } = ChannelOrderImportState.Pending;

    public string RawHash { get; private set; } = string.Empty;

    public DateTimeOffset FirstFetchedAt { get; private set; }

    public DateTimeOffset LastFetchedAt { get; private set; }

    public DateTimeOffset? ImportedAt { get; private set; }

    public uint Version { get; set; }

    public List<ChannelOrderLine> Lines { get; private set; } = [];

    public List<ChannelOrderPending> Pendings { get; private set; } = [];

    public List<ChannelOrderMember> Members { get; private set; } = [];

    public ChannelShipment? Shipment { get; private set; }

    /// <summary>Tarifas do pedido (MKT-00l): as esperadas, regravadas a cada reconsulta, e as finais do repasse (MKT-00m1).</summary>
    public List<ChannelOrderFee> Fees { get; private set; } = [];

    /// <summary>Situação das tarifas: "Tarifas a confirmar" é <see cref="ChannelOrderFeesState.ToConfirm"/> (CA 6 e 7).</summary>
    public ChannelOrderFeesState FeesState { get; private set; } = ChannelOrderFeesState.NotInformed;

    /// <summary>Tarifas esperadas: cobranças menos créditos, com a comissão dentro (CA 3). Nulo até o canal informar.</summary>
    public decimal? FeesExpected { get; private set; }

    /// <summary>Bruto do pedido de venda (mercadoria + frete do comprador − descontos), lido pelo contrato do Vendas, nunca o número do canal (CA 7).</summary>
    public decimal? GrossExpected { get; private set; }

    /// <summary>Data prevista do repasse (CA 9).</summary>
    public DateOnly? ExpectedPayoutDate { get; private set; }

    /// <summary>"Data do repasse a confirmar": sem a data do canal e sem a entrega prevista com o prazo da conta, vale a data do pagamento.</summary>
    public bool PayoutDateToConfirm { get; private set; }

    /// <summary>Título contra o canal no Financeiro (CA 8): só o id; o título é lido pelo contrato do Financeiro.</summary>
    public Guid? ReceivableId { get; private set; }

    public DateTimeOffset? FeesFetchedAt { get; private set; }

    /// <summary>
    /// MKT-00n CA 13: o imposto da nota do pedido, copiado do evento do Fiscal (soma dos tributos, sem o DIFAL), com a origem (<c>Invoice</c> ou <c>ExternalXml</c>) e o
    /// id da nota. Nulo = sem nota do sistema (vale o imposto estimado da conta, ou "Sem imposto: falta a nota"). O imposto estimado não é copiado: sai do parâmetro.
    /// </summary>
    public decimal? TaxAmount { get; private set; }

    public ChannelTaxSource? TaxSource { get; private set; }

    public Guid? TaxInvoiceId { get; private set; }

    /// <summary>A nota autorizada em produção do pedido: o imposto passa a ser o dela. Devolve <c>true</c> quando mudou.</summary>
    public bool SetInvoiceTax(Guid invoiceId, decimal amount, ChannelTaxSource source)
    {
        if (TaxInvoiceId == invoiceId && TaxAmount == amount && TaxSource == source)
        {
            return false;
        }

        TaxInvoiceId = invoiceId;
        TaxAmount = amount;
        TaxSource = source;
        return true;
    }

    /// <summary>A nota do imposto foi cancelada: o pedido volta à regra do imposto estimado. Nota de outra (antiga) não mexe.</summary>
    public bool ClearInvoiceTax(Guid invoiceId)
    {
        if (TaxInvoiceId != invoiceId)
        {
            return false;
        }

        TaxInvoiceId = null;
        TaxAmount = null;
        TaxSource = null;
        return true;
    }

    /// <summary>Líquido esperado: bruto − tarifas, nunca negativo. Nulo sem o bruto.</summary>
    public decimal? NetExpected => GrossExpected is { } gross ? Math.Max(0m, gross - (FeesExpected ?? 0m)) : null;

    /// <summary>
    /// Regrava as tarifas esperadas (CA 3 e 4): as <c>Expected</c> anteriores saem e entram as novas; as <c>Final</c> nunca são tocadas. Devolve as que saíram, para
    /// quem grava removê-las do contexto.
    /// </summary>
    public IReadOnlyList<ChannelOrderFee> ReplaceExpectedFees(ChannelFeesSnapshot snapshot, decimal? gross, DateOnly expectedPayout, bool payoutToConfirm, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var removed = Fees.Where(f => f.Stage == ChannelFeeStage.Expected).ToList();
        foreach (var fee in removed)
        {
            Fees.Remove(fee);
        }

        foreach (var line in snapshot.Lines)
        {
            Fees.Add(ChannelOrderFee.Expected(Id, line, at));
        }

        FeesState = ChannelOrderFeesState.Informed;
        FeesExpected = snapshot.Total;
        GrossExpected = gross;
        ExpectedPayoutDate = expectedPayout;
        PayoutDateToConfirm = payoutToConfirm;
        FeesFetchedAt = at;
        return removed;
    }

    /// <summary>
    /// "Tarifas a confirmar" (CA 6 e 7): o canal não informou ou os valores foram recusados. As tarifas que já estavam ficam; sem nenhuma, a tarifa esperada é zero e
    /// a data do repasse é a escolhida sem a data do canal.
    /// </summary>
    public void MarkFeesToConfirm(decimal? gross, DateOnly expectedPayout, bool payoutToConfirm, DateTimeOffset at)
    {
        FeesState = ChannelOrderFeesState.ToConfirm;
        GrossExpected = gross ?? GrossExpected;
        if (Fees.All(f => f.Stage != ChannelFeeStage.Expected))
        {
            FeesExpected = 0m;
            ExpectedPayoutDate = expectedPayout;
            PayoutDateToConfirm = payoutToConfirm;
        }

        FeesFetchedAt = at;
    }

    public void SetReceivable(Guid receivableId) => ReceivableId = receivableId;

    public bool IsPaid => Status is not (ChannelOrderStatus.PendingPayment or ChannelOrderStatus.Cancelled);

    /// <summary>Estado final: a reconsulta com o mesmo hash não faz nada.</summary>
    public bool IsSettled => ImportState is ChannelOrderImportState.Imported or ChannelOrderImportState.MirrorOnly or ChannelOrderImportState.BeforeImport;

    public static ChannelOrder Create(Guid accountId, string channel, ChannelOrderSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var order = new ChannelOrder { AccountId = accountId, Channel = channel, ExternalId = snapshot.ExternalId, FirstFetchedAt = now };
        order.Fill(snapshot, now);
        return order;
    }

    /// <summary>
    /// Espelho mínimo do pedido que o saneamento recusou (revisão M5: nenhum pedido some): só número, situação e total, sem linhas e sem comprador, com a
    /// pendência "Recusado: {motivo}". A releitura que passar no saneamento preenche o resto.
    /// </summary>
    public static ChannelOrder CreateRejected(Guid accountId, string channel, string externalId, ChannelOrderStatus status, decimal total, DateTimeOffset orderedAt,
        DateTimeOffset now) =>
        new()
        {
            AccountId = accountId, Channel = channel, ExternalId = externalId, Status = status, Total = total, OrderedAt = orderedAt, FirstFetchedAt = now,
            LastFetchedAt = now, ImportState = ChannelOrderImportState.MirrorOnly,
        };

    /// <summary>A releitura foi recusada no saneamento: o espelho que ainda não virou pedido de venda fica só no espelho (a pendência diz o motivo).</summary>
    public void MarkInputRejected(DateTimeOffset now)
    {
        LastFetchedAt = now;
        RawHash = string.Empty;
        if (ImportState is ChannelOrderImportState.Pending or ChannelOrderImportState.Failed)
        {
            ImportState = ChannelOrderImportState.MirrorOnly;
        }
    }

    /// <summary>Aplica o que foi relido. <c>false</c> = mesmo hash: nada mudou e nada é gravado (CA 7).</summary>
    public bool Apply(ChannelOrderSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Hash() == RawHash)
        {
            return false;
        }

        Fill(snapshot, now);
        return true;
    }

    private void Fill(ChannelOrderSnapshot snapshot, DateTimeOffset now)
    {
        Status = snapshot.Status;
        Fulfillment = snapshot.Fulfillment;
        BuyerExternalId = BuyerAnonymizedAt is null ? snapshot.BuyerExternalId : BuyerExternalId;
        BuyerNickname = BuyerAnonymizedAt is null ? snapshot.BuyerNickname : BuyerNickname;
        ItemsTotal = snapshot.ItemsTotal;
        ShippingAmount = snapshot.ShippingAmount;
        OrderDiscount = snapshot.OrderDiscount;
        Total = snapshot.Total;
        OrderedAt = snapshot.OrderedAt;
        PaidAt = snapshot.PaidAt;
        ShipBy = snapshot.ShipBy;
        CartId = snapshot.CartId;
        RawHash = snapshot.Hash();
        LastFetchedAt = now;

        // Linhas e membros: a reconsulta só os grava enquanto o pedido não virou pedido de venda. Depois, o pedido de venda nunca é editado (CA 12).
        if (SalesOrderId is null)
        {
            Lines.Clear();
            var number = 0;
            foreach (var line in snapshot.Lines)
            {
                Lines.Add(ChannelOrderLine.Create(Id, ++number, line));
            }

            foreach (var member in snapshot.CartMembers.Where(m => Members.All(x => x.ExternalId != m)))
            {
                Members.Add(ChannelOrderMember.Create(Id, member));
            }
        }

        if (snapshot.ShipmentMode is not null || snapshot.ShipmentStatus is not null || snapshot.ShipBy is not null)
        {
            if (Shipment is null)
            {
                Shipment = ChannelShipment.Create(Id, snapshot.ShipmentMode, snapshot.ShipmentStatus, snapshot.ShipBy);
            }
            else
            {
                Shipment.Update(snapshot.ShipmentMode, snapshot.ShipmentStatus, snapshot.ShipBy);
            }
        }
    }

    public void SetBuyer(Guid partyId) => BuyerPartyId = partyId;

    /// <summary>Criado no canal antes de ligar a importação: fica no espelho, somente leitura, para o estoque não ser baixado duas vezes (CA 3).</summary>
    public void MarkBeforeImport() => ImportState = ChannelOrderImportState.BeforeImport;

    public void MarkMirrorOnly() => ImportState = ChannelOrderImportState.MirrorOnly;

    public void MarkFailed()
    {
        if (ImportState is not ChannelOrderImportState.Imported)
        {
            ImportState = ChannelOrderImportState.Failed;
        }
    }

    /// <summary>"Tentar de novo": a falha volta a pendente para a próxima reconsulta retomar do ponto certo.</summary>
    public void Retry()
    {
        if (ImportState is ChannelOrderImportState.Failed or ChannelOrderImportState.MirrorOnly)
        {
            ImportState = ChannelOrderImportState.Pending;
            RawHash = string.Empty;
        }
    }

    public void MarkImported(Guid salesOrderId, Guid? saleId, DateTimeOffset at, bool paid)
    {
        SalesOrderId = salesOrderId;
        SaleId ??= saleId;
        ImportedAt ??= at;
        ImportState = ChannelOrderImportState.Imported;
        SalesOrderPaid |= paid;
    }

    public void MarkSalesOrderPaid() => SalesOrderPaid = true;

    /// <summary>O motivo de ficar só no espelho saiu (ex.: o vínculo foi feito e o pedido relido): volta a pendente para ir ao Vendas.</summary>
    public void ResetToPending()
    {
        if (ImportState is ChannelOrderImportState.MirrorOnly or ChannelOrderImportState.Failed)
        {
            ImportState = ChannelOrderImportState.Pending;
        }
    }

    /// <summary>Abre a pendência do tipo, se ainda não houver uma aberta (único parcial por pedido e tipo).</summary>
    public ChannelOrderPending? OpenPending(string kind, string? detail, decimal? amount, DateTimeOffset at)
    {
        if (Pendings.Any(p => p.Kind == kind && p.ResolvedAt is null))
        {
            return null;
        }

        var pending = ChannelOrderPending.Open(Id, kind, detail, amount, at);
        Pendings.Add(pending);
        return pending;
    }

    /// <summary>Resolve as pendências abertas que não valem mais (ex.: o vínculo foi feito e o pedido entrou).</summary>
    public void ResolvePendings(Func<string, bool> stillOpen, DateTimeOffset at)
    {
        foreach (var pending in Pendings.Where(p => p.ResolvedAt is null && !stillOpen(p.Kind)))
        {
            pending.Resolve(at);
        }
    }

    public IReadOnlyList<string> OpenPendingKinds() => [.. Pendings.Where(p => p.ResolvedAt is null).Select(p => p.Kind)];
}

/// <summary>Linha do pedido do canal (<c>marketplaces.channel_order_lines</c>). Guarda a cópia de <c>units_per_sale</c> do momento em que virou pedido (CA 10).</summary>
public sealed class ChannelOrderLine : Entity
{
    public const int TitleMax = 200;

    public Guid ChannelOrderId { get; private set; }

    public int LineNumber { get; private set; }

    public string ListingExternalId { get; private set; } = string.Empty;

    public string? VariationExternalId { get; private set; }

    public string? Title { get; private set; }

    public decimal Quantity { get; private set; }

    public decimal UnitPrice { get; private set; }

    public decimal LineTotal { get; private set; }

    public Guid? ProductId { get; private set; }

    public int? UnitsPerSale { get; private set; }

    public decimal? ListPrice { get; private set; }

    public decimal? MinimumPrice { get; private set; }

    public static ChannelOrderLine Create(Guid orderId, int lineNumber, ChannelOrderLineSnapshot line) => new()
    {
        ChannelOrderId = orderId,
        LineNumber = lineNumber,
        ListingExternalId = line.ListingExternalId,
        VariationExternalId = line.VariationExternalId,
        Title = line.Title,
        Quantity = line.Quantity,
        UnitPrice = line.UnitPrice,
        LineTotal = line.LineTotal,
    };

    public void Resolve(Guid productId, int unitsPerSale, decimal? listPrice, decimal? minimumPrice)
    {
        ProductId = productId;
        UnitsPerSale = unitsPerSale;
        ListPrice = listPrice;
        MinimumPrice = minimumPrice;
    }
}

/// <summary>
/// Pendência do pedido do canal (<c>marketplaces.channel_order_pendings</c>, A-10): tabela, não jsonb. O tipo é texto conferido no domínio, sem <c>CHECK</c>
/// fechado; uma aberta por (pedido, tipo). As saídas de cada pendência são da MKT-00j2.
/// </summary>
public sealed class ChannelOrderPending : Entity
{
    public const string OpenIndex = "ux_channel_order_pendings_open";
    public const int DetailMax = 300;

    public Guid ChannelOrderId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    public string? Detail { get; private set; }

    public decimal? Amount { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    public static ChannelOrderPending Open(Guid orderId, string kind, string? detail, decimal? amount, DateTimeOffset at)
    {
        if (!ChannelOrderPendingKinds.IsKnown(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), "Tipo de pendência desconhecido.");
        }

        return new ChannelOrderPending
        {
            ChannelOrderId = orderId,
            Kind = kind,
            Detail = ListingText.Clean(detail, DetailMax),
            Amount = amount,
            OpenedAt = at,
        };
    }

    public void Resolve(DateTimeOffset at) => ResolvedAt ??= at;
}

/// <summary>Membro de um carrinho do canal (<c>marketplaces.channel_order_members</c>, A-10): outro pedido do mesmo pagamento. Só o id no canal.</summary>
public sealed class ChannelOrderMember : Entity
{
    public Guid ChannelOrderId { get; private set; }

    public string ExternalId { get; private set; } = string.Empty;

    public static ChannelOrderMember Create(Guid orderId, string externalId) => new() { ChannelOrderId = orderId, ExternalId = externalId };
}

/// <summary>Envio do pedido no canal (<c>marketplaces.channel_shipments</c>): só o que a importação lê (modo, situação e prazo). Etiqueta e entrega são de outra história.</summary>
public sealed class ChannelShipment : Entity
{
    public Guid ChannelOrderId { get; private set; }

    public string? Mode { get; private set; }

    public string? Status { get; private set; }

    public DateTimeOffset? ShipBy { get; private set; }

    public static ChannelShipment Create(Guid orderId, string? mode, string? status, DateTimeOffset? shipBy) =>
        new() { ChannelOrderId = orderId, Mode = mode, Status = status, ShipBy = shipBy };

    public void Update(string? mode, string? status, DateTimeOffset? shipBy)
    {
        Mode = mode;
        Status = status;
        ShipBy = shipBy;
    }
}

/// <summary>Tipos de pendência do pedido do canal: texto conferido aqui, sem <c>CHECK</c> fechado no banco (A-10). A MKT-00j2 acrescenta os seus.</summary>
public static class ChannelOrderPendingKinds
{
    public const int KindMax = 40;

    /// <summary>Linha sem vínculo confirmado (ou com pendência no vínculo): o pedido fica no espelho.</summary>
    public const string AwaitingLink = "AwaitingLink";

    /// <summary>Pedido de carrinho (vários pedidos num pagamento): fica no espelho até a MKT-00j2.</summary>
    public const string Cart = "Cart";

    /// <summary>Despachado pelo centro de distribuição do canal: o estoque não é do vendedor; fica no espelho até a MKT-00j2.</summary>
    public const string ChannelFulfillment = "ChannelFulfillment";

    /// <summary>Entrou sem saldo para tudo (D-07): as faltas por produto vêm do Vendas.</summary>
    public const string SoldWithoutStock = "SoldWithoutStock";

    /// <summary>Entrou abaixo do preço mínimo (D-08): o valor é a diferença.</summary>
    public const string SoldBelowMinimum = "SoldBelowMinimum";

    /// <summary>Cancelado no canal antes de virar pedido de venda.</summary>
    public const string CancelledInChannel = "CancelledInChannel";

    /// <summary>A chave externa passaria de 80 caracteres: erro do conector, nunca cortada (CA 8).</summary>
    public const string ExternalKeyTooLong = "ExternalKeyTooLong";

    /// <summary>O pedido relido não passou no saneamento (revisão M5): fica um espelho mínimo com "Recusado: {motivo}". O detalhe é o motivo, sem nada do canal.</summary>
    public const string InputRejected = "InputRejected";

    /// <summary>O Vendas recusou o pedido por validação (revisão A1/M4): estado final, sem nova tentativa, com o motivo do Vendas no detalhe.</summary>
    public const string SalesRejected = "SalesRejected";

    /// <summary>O pedido de venda já existia com outros valores (revisão B3): ele nunca é editado; a diferença fica para a pessoa conferir.</summary>
    public const string SalesDiverged = "SalesDiverged";

    /// <summary>MKT-00l CA 12: a tarifa esperada mudou depois da baixa do título; o título não muda e a diferença fica à vista (valor = nova − gravada).</summary>
    public const string FeesChangedAfterSettlement = "FeesChangedAfterSettlement";

    /// <summary>MKT-00l CA 13: pedido cancelado com o título já baixado; o título fica como está e o repasse resolve com a linha de estorno (MKT-00m1).</summary>
    public const string CancelledAfterSettlement = "CancelledAfterSettlement";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        AwaitingLink, Cart, ChannelFulfillment, SoldWithoutStock, SoldBelowMinimum, CancelledInChannel, ExternalKeyTooLong, InputRejected, SalesRejected, SalesDiverged,
        FeesChangedAfterSettlement, CancelledAfterSettlement,
    };

    /// <summary>Pendências que seguram o pedido no espelho (não viram pedido de venda nesta história).</summary>
    public static readonly IReadOnlySet<string> MirrorOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        AwaitingLink, Cart, ChannelFulfillment, CancelledInChannel, ExternalKeyTooLong, InputRejected, SalesRejected,
    };

    public static bool IsKnown(string? kind) => kind is not null && Known.Contains(kind);

    /// <summary>Motivo legível ("Só no espelho: {motivo}").</summary>
    public static string Describe(string kind) => kind switch
    {
        AwaitingLink => "anúncio sem vínculo",
        Cart => "pedido de carrinho",
        ChannelFulfillment => "despachado pelo canal",
        SoldWithoutStock => "vendido sem saldo",
        SoldBelowMinimum => "vendido abaixo do mínimo",
        CancelledInChannel => "cancelado no canal",
        ExternalKeyTooLong => "número do pedido fora do padrão",
        InputRejected => "recusado",
        SalesRejected => "recusado pelo pedido de venda",
        SalesDiverged => "diferente do pedido de venda",
        FeesChangedAfterSettlement => "tarifa esperada mudou depois da baixa",
        CancelledAfterSettlement => "cancelado com o título já baixado: o repasse resolve",
        _ => "pendência",
    };

    /// <summary>Motivo com o detalhe, quando o tipo é uma recusa ("Recusado: {motivo}").</summary>
    public static string Describe(string kind, string? detail) => kind switch
    {
        InputRejected when !string.IsNullOrWhiteSpace(detail) => "Recusado: " + detail,
        SalesRejected when !string.IsNullOrWhiteSpace(detail) => "Recusado pelo pedido de venda: " + detail,
        _ => Describe(kind),
    };
}

/// <summary>Chave externa do pedido de venda (A-4): <c>&lt;canal&gt;:&lt;conta no canal&gt;:&lt;id&gt;</c>, no máximo 80 caracteres e nunca cortada.</summary>
public static class ChannelOrderKey
{
    public const int Max = 80;

    public static string Build(string channel, string sellerId, string orderId) => channel + ":" + sellerId + ":" + orderId;

    public static bool Fits(string key) => key.Length <= Max;
}

/// <summary>
/// Resolução de linha (CA 10): quantidade × unidades por venda; o preço unitário é o total da linha dividido pela quantidade resolvida, arredondado para cima em
/// centavos, e a sobra do centavo vai para o desconto da linha. Assim a linha do pedido de venda fecha exatamente com o total do canal.
/// </summary>
public static class ChannelOrderLineMath
{
    public static (decimal Quantity, decimal UnitPrice, decimal Discount) Resolve(decimal channelQuantity, int unitsPerSale, decimal lineTotal)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(unitsPerSale, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(channelQuantity, 0m);
        var quantity = channelQuantity * unitsPerSale;

        var unit = Math.Ceiling(lineTotal / quantity * 100m) / 100m;
        var discount = unit * quantity - lineTotal;
        return (quantity, unit, Math.Round(discount, 2));
    }
}

/// <summary>Tipos de pedido da fila e cursores da importação de pedidos (MKT-00j1).</summary>
public static class OrderSyncKinds
{
    /// <summary>Releitura de um pedido (chave = id do pedido no canal): aviso, varredura, "Buscar pedido" e "Tentar de novo".</summary>
    public const string Fetch = NoticeSyncKinds.FetchOrder;

    /// <summary>Varredura de pedidos da conta (uma página por execução): ao ligar a chave, ao retomar, ao reautorizar e acima do teto de avisos.</summary>
    public const string Sweep = "orders.sweep";

    /// <summary>Tarifas de um pedido importado (MKT-00l, chave = id do pedido no canal): depois da importação, a cada mudança relevante e na varredura das "a confirmar".</summary>
    public const string Fees = "orders.fees";

    /// <summary>Idade máxima do pedido para a varredura repetir "Tarifas a confirmar" ou o título que faltou (revisão: observação).</summary>
    public const int FeesRetryDays = 30;

    /// <summary>Teto de pedidos com "Tarifas a confirmar" que a varredura periódica pede de novo por conta, a cada vez.</summary>
    public const int FeesRetryPerRun = 50;

    public const string SweepKey = "all";

    /// <summary>Cursor da varredura (<c>sync_cursors</c>, fora da linha auditada da conta, A-10): a marca "desde quando" das varreduras concluídas.</summary>
    public const string CursorMark = "orders.mark";

    /// <summary>Varredura em andamento: a posição da página no canal e o início da corrida.</summary>
    public const string CursorRun = "orders.run";

    /// <summary>Primeira varredura depois de ligar a chave: olha esta janela para trás, para os pedidos abertos entrarem no espelho como "Anterior à importação".</summary>
    public static readonly TimeSpan FirstWindow = TimeSpan.FromDays(30);

    /// <summary>Sobreposição entre varreduras: um pedido alterado na virada não escapa (a reconsulta é idempotente).</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(10);

    /// <summary>Teto de pedidos por página aceitos da varredura (o resto fica para a próxima página).</summary>
    public const int PageMax = 100;

    public const int CursorMax = 400;

    /// <summary>Teto de páginas numa corrida da varredura (revisão B2): passou, a corrida para e a próxima varredura continua da posição guardada.</summary>
    public const int MaxPagesPerRun = 50;
}
