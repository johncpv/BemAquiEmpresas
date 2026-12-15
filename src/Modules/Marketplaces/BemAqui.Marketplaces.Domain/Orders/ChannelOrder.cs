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

/// <summary>Quem despacha: o próprio vendedor ou o centro de distribuição do canal (MKT-00j2 CA 16: vira venda sem movimento de estoque).</summary>
public enum ChannelOrderFulfillment
{
    Seller,
    Channel,

    /// <summary>Carrinho com pedidos dos dois jeitos (revisão M2): recusado com "Carrinho com envio misto"; nunca decide por um deles.</summary>
    Mixed,
}

/// <summary>Situação de cada pedido do carrinho no canal (revisão A1): o cancelado ou devolvido sai das linhas e dos valores; entra no hash.</summary>
public sealed record ChannelCartMemberState(string ExternalId, ChannelOrderStatus Status, decimal? Total = null);

/// <summary>Quem cancelou o pedido no canal (MKT-00k1 CA 10): o comprador, o vendedor ou o próprio canal. Texto curto na coluna <c>cancel_origin</c>.</summary>
public enum ChannelCancelOrigin
{
    Buyer,
    Seller,
    Channel,
}

/// <summary>
/// Situação da importação (MKT-00j1 CA 14 e 20, A-6: nenhum pedido some). <c>Imported</c> virou pedido de venda; <c>MirrorOnly</c> ficou só no espelho com uma
/// pendência que diz o motivo; <c>BeforeImport</c> foi criado no canal antes de ligar "Importar pedidos" (somente leitura); <c>Failed</c> esgotou as tentativas.
/// MKT-00k1 CA 2: <c>Cancelled</c> foi cancelado no canal antes de virar pedido de venda (a reserva do espelho saiu e as pendências fecharam); estado final.
/// </summary>
public enum ChannelOrderImportState
{
    Pending,
    Imported,
    MirrorOnly,
    BeforeImport,
    Failed,
    Cancelled,
}

/// <summary>Linha do pedido como o canal a informou, já saneada (S-11): ids de formato conhecido, texto limpo, valores não negativos.</summary>
public sealed record ChannelOrderLineSnapshot(string ListingExternalId, string? VariationExternalId, string? Title, decimal Quantity, decimal UnitPrice, decimal LineTotal);

/// <summary>
/// Dado fiscal do comprador como o canal o informou, já saneado (MKT-00j2 CA 4 a 6): nome, documento válido e endereço fiscal. Dado pessoal (exceto cidade, UF e
/// IBGE): só em memória até ser gravado nas colunas marcadas do espelho; <see cref="ToString"/> nunca mostra o dado. Telefone e e-mail nunca chegam aqui (D-11).
/// </summary>
public sealed record ChannelBuyerSnapshot(
    [property: PersonalData] string? Name,
    [property: PersonalData] string? Document,
    [property: PersonalData] string? Zip,
    [property: PersonalData] string? Street,
    [property: PersonalData] string? Number,
    [property: PersonalData] string? Complement,
    [property: PersonalData] string? District,
    string? City,
    string? State,
    string? IbgeCode)
{
    public override string ToString() => "ChannelBuyerSnapshot { City = " + City + ", State = " + State + ", dados pessoais omitidos }";
}

/// <summary>
/// O pedido relido no canal, já saneado. Do comprador: o id no canal, o apelido e, quando o canal entrega, o dado fiscal (<see cref="Buyer"/>, MKT-00j2), cujo
/// valor fica fora do hash (só a presença do documento entra, revisão B2) e nunca aparece no <see cref="ToString"/>.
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
    decimal OrderDiscount = 0m,
    ChannelBuyerSnapshot? Buyer = null,
    IReadOnlyList<ChannelCartMemberState>? MemberStates = null,
    ChannelCancelOrigin? CancelOrigin = null,
    DateTimeOffset? CancelledAt = null)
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
        // MKT-00k1: quem cancelou e quando entram só quando o canal informa (o hash dos pedidos de antes não muda).
        if (CancelOrigin is not null || CancelledAt is not null)
        {
            Add(CancelOrigin);
            Add(CancelledAt?.ToUnixTimeMilliseconds());
        }

        // Revisão B2: só a presença do documento (o valor é dado pessoal e não entra no hash).
        Add(Buyer?.Document is not null);
        // Revisão A1: a situação de cada pedido do carrinho (o cancelamento de um membro muda o hash).
        foreach (var member in (MemberStates ?? []).OrderBy(m => m.ExternalId, StringComparer.Ordinal))
        {
            Add(member.ExternalId + "=" + member.Status);
        }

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
public sealed partial class ChannelOrder : Entity, IAuditable, IConcurrencyVersioned
{
    public const string ExternalIndex = "ux_channel_orders_account_external";
    public const int ExternalIdMax = 40;
    public const int NicknameMax = 80;
    public const int CartIdMax = 40;
    public const int BuyerNameMax = 200;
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

    /// <summary>Comprador anonimizado a pedido do titular (LGPD): a reconsulta não grava de novo o id, o apelido nem o dado fiscal.</summary>
    public DateTimeOffset? BuyerAnonymizedAt { get; private set; }

    // MKT-00j2 CA 4 (S-7 e S-8): o dado fiscal que o canal informou fica no pedido, nunca no cadastro. Dado pessoal, exceto cidade, UF e IBGE.
    [PersonalData]
    public string? BuyerName { get; private set; }

    [PersonalData]
    public string? BuyerDocument { get; private set; }

    [PersonalData]
    public string? BuyerAddressZip { get; private set; }

    [PersonalData]
    public string? BuyerAddressStreet { get; private set; }

    [PersonalData]
    public string? BuyerAddressNumber { get; private set; }

    [PersonalData]
    public string? BuyerAddressComplement { get; private set; }

    [PersonalData]
    public string? BuyerAddressDistrict { get; private set; }

    public string? BuyerAddressCity { get; private set; }

    public string? BuyerAddressState { get; private set; }

    public string? BuyerAddressIbge { get; private set; }

    /// <summary>CA 4: o canal informou nome ou endereço diferente do cadastro do terceiro já existente (o cadastro não muda).</summary>
    public bool BuyerDiffersFromRegistry { get; private set; }

    /// <summary>CA 9: quem acionou "Usar produto genérico" e quando (a ação é auditada pelo espelho; nunca acontece sozinha).</summary>
    public Guid? GenericProductBy { get; private set; }

    public DateTimeOffset? GenericProductAt { get; private set; }

    /// <summary>
    /// MKT-00o CA 7: dia a partir do qual o dado do comprador é eliminado (data do fato + prazo da empresa). Nulo enquanto o pedido não terminou, ou com ocorrência
    /// aberta (o prazo recomeça quando ela fecha). Fica gravado depois da eliminação, como registro.
    /// </summary>
    public DateOnly? BuyerDataPurgeAfter { get; private set; }

    /// <summary>MKT-00o CA 8: quando o dado do comprador foi eliminado (o pedido continua, com número, valores, tarifas e resultado).</summary>
    public DateTimeOffset? BuyerDataPurgedAt { get; private set; }

    /// <summary>MKT-00o CA 7: pedido com nota; saíram só o apelido, o id no canal e a entrega. Nome, documento e endereço fiscal seguem a guarda fiscal.</summary>
    public bool BuyerDataFiscalKept { get; private set; }

    /// <summary>
    /// Fim da guarda fiscal do dado do comprador (revisão M4): 5 anos do fim do exercício da nota. Passado, a segunda passada tira o dado fiscal e reavalia o
    /// terceiro. Fica gravado como registro.
    /// </summary>
    public DateOnly? BuyerDataFiscalKeptUntil { get; private set; }

    /// <summary>
    /// O titular pediu a anonimização com o pedido em andamento (revisão M7, LGPD art. 16): a entrega fica até o pedido terminar e o dado sai no dia em que ele
    /// chega a uma situação final, sem esperar o prazo da empresa.
    /// </summary>
    public DateTimeOffset? BuyerDataPurgeRequestedAt { get; private set; }

    /// <summary>Revisão M6: o terceiro do pedido já foi avaliado para a minimização depois da eliminação (a rodada seguinte não o pega de novo).</summary>
    public DateTimeOffset? BuyerPartyCheckedAt { get; private set; }

    public void RequestBuyerDataPurge(DateTimeOffset at) => BuyerDataPurgeRequestedAt ??= at;

    public void MarkBuyerPartyChecked(DateTimeOffset at) => BuyerPartyCheckedAt = at;

    /// <summary>
    /// Revisão M4: fim da guarda fiscal: anula o nome, o documento e o endereço fiscal (cidade, UF e IBGE ficam) e devolve o terceiro à avaliação da minimização.
    /// Só no pedido eliminado com a guarda fiscal; idempotente.
    /// </summary>
    public bool EndFiscalCustody()
    {
        if (BuyerDataPurgedAt is null || !BuyerDataFiscalKept)
        {
            return false;
        }

        BuyerName = null;
        BuyerDocument = null;
        BuyerAddressZip = null;
        BuyerAddressStreet = null;
        BuyerAddressNumber = null;
        BuyerAddressComplement = null;
        BuyerAddressDistrict = null;
        BuyerDataFiscalKept = false;
        BuyerPartyCheckedAt = null;
        return true;
    }

    /// <summary>O dado do comprador ainda pode ser gravado pela reconsulta (nem anonimizado a pedido do titular, nem eliminado pelo prazo).</summary>
    public bool BuyerDataOpen => BuyerAnonymizedAt is null && BuyerDataPurgedAt is null;

    /// <summary>CA 7: marca o dia da eliminação (nulo suspende: ocorrência aberta). Eliminado não muda mais.</summary>
    public bool ScheduleBuyerDataPurge(DateOnly? after)
    {
        if (BuyerDataPurgedAt is not null || BuyerDataPurgeAfter == after)
        {
            return false;
        }

        BuyerDataPurgeAfter = after;
        return true;
    }

    /// <summary>
    /// CA 8 e 7: anula o apelido e o id do comprador no canal e, sem nota (<paramref name="keepFiscal"/> falso), o nome, o documento e o endereço fiscal; cidade,
    /// UF e IBGE ficam (relatório e frete). Idempotente: a segunda chamada não muda nada.
    /// </summary>
    public bool PurgeBuyerData(bool keepFiscal, DateTimeOffset at) => PurgeBuyerData(keepFiscal ? DateOnly.MaxValue : null, at);

    /// <summary>Como o de cima, com o fim da guarda fiscal (<paramref name="fiscalKeptUntil"/> nulo: sem nota, sai tudo).</summary>
    public bool PurgeBuyerData(DateOnly? fiscalKeptUntil, DateTimeOffset at)
    {
        var keepFiscal = fiscalKeptUntil is not null;
        if (BuyerDataPurgedAt is not null)
        {
            return false;
        }

        BuyerDataFiscalKeptUntil = fiscalKeptUntil == DateOnly.MaxValue ? null : fiscalKeptUntil;

        BuyerNickname = null;
        BuyerExternalId = null;
        if (!keepFiscal)
        {
            BuyerName = null;
            BuyerDocument = null;
            BuyerAddressZip = null;
            BuyerAddressStreet = null;
            BuyerAddressNumber = null;
            BuyerAddressComplement = null;
            BuyerAddressDistrict = null;
        }

        BuyerDataFiscalKept = keepFiscal;
        BuyerDataPurgedAt = at;
        return true;
    }

    /// <summary>
    /// Anonimização do titular com a identificação retida pela guarda fiscal (pedido com nota, CA 12): sai o contato do canal (apelido e id); nome, documento e
    /// endereço fiscal ficam. A eliminação (o purgador) decide depois o resto, com o Fiscal.
    /// </summary>
    public void AnonymizeBuyerContact(string marker, DateTimeOffset? at = null)
    {
        BuyerNickname = marker.Length > NicknameMax ? marker[..NicknameMax] : marker;
        BuyerExternalId = null;
        BuyerAnonymizedAt ??= at ?? DateTimeOffset.UtcNow;
    }

    public void AnonymizeBuyer(string marker, DateTimeOffset? at = null)
    {
        BuyerNickname = marker.Length > NicknameMax ? marker[..NicknameMax] : marker;
        BuyerExternalId = null;
        BuyerName = BuyerName is null ? null : (marker.Length > BuyerNameMax ? marker[..BuyerNameMax] : marker);
        BuyerDocument = null;
        BuyerAddressZip = null;
        BuyerAddressStreet = null;
        BuyerAddressNumber = null;
        BuyerAddressComplement = null;
        BuyerAddressDistrict = null;
        BuyerAnonymizedAt ??= at ?? DateTimeOffset.UtcNow;
    }

    /// <summary>O dado fiscal do comprador gravado no pedido (ou <c>null</c>, sem documento).</summary>
    public ChannelBuyerSnapshot? BuyerFiscal() => BuyerDocument is null ? null
        : new ChannelBuyerSnapshot(BuyerName, BuyerDocument, BuyerAddressZip, BuyerAddressStreet, BuyerAddressNumber, BuyerAddressComplement, BuyerAddressDistrict,
            BuyerAddressCity, BuyerAddressState, BuyerAddressIbge);

    /// <summary>Grava o dado fiscal do comprador no pedido ("Completar o cadastro do comprador" também grava aqui). Anonimizado, nada é gravado de novo.</summary>
    public void SetBuyerFiscal(ChannelBuyerSnapshot? buyer)
    {
        if (buyer is null || !BuyerDataOpen)
        {
            return;
        }

        BuyerName = buyer.Name;
        BuyerDocument = buyer.Document;
        BuyerAddressZip = buyer.Zip;
        BuyerAddressStreet = buyer.Street;
        BuyerAddressNumber = buyer.Number;
        BuyerAddressComplement = buyer.Complement;
        BuyerAddressDistrict = buyer.District;
        BuyerAddressCity = buyer.City;
        BuyerAddressState = buyer.State;
        BuyerAddressIbge = buyer.IbgeCode;
    }

    public void MarkBuyerDiffers(bool differs) => BuyerDiffersFromRegistry = differs;

    /// <summary>
    /// CA 9: "Usar produto genérico" (com clique e confirmação, nunca sozinho): as linhas sem vínculo passam ao produto genérico, com a marca e o título do anúncio
    /// guardados; o pedido volta a pendente para ir ao Vendas na reconsulta seguinte. Devolve quantas linhas mudaram.
    /// </summary>
    public int UseGenericProduct(Guid productId, Guid by, DateTimeOffset at)
    {
        var changed = 0;
        foreach (var line in Lines.Where(l => l.ProductId is null))
        {
            line.UseGeneric(productId);
            changed++;
        }

        if (changed > 0)
        {
            GenericProductBy = by;
            GenericProductAt = at;
        }

        return changed;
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

    /// <summary>Revisão M4: quando as linhas vinculadas passaram a ter reserva em nome do espelho (A-6); nulo depois de liberada. A varredura libera a presa.</summary>
    public DateTimeOffset? MirrorReservedAt { get; private set; }

    public void MarkMirrorReserved(DateTimeOffset at) => MirrorReservedAt = at;

    public void MarkMirrorReleased() => MirrorReservedAt = null;

    public string RawHash { get; private set; } = string.Empty;

    public DateTimeOffset FirstFetchedAt { get; private set; }

    public DateTimeOffset LastFetchedAt { get; private set; }

    public DateTimeOffset? ImportedAt { get; private set; }

    /// <summary>MKT-00k1 CA 10: quando o canal cancelou (o que o canal informa; sem isso, a primeira reconsulta que viu o cancelamento).</summary>
    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>MKT-00k1 CA 10: quem cancelou no canal (comprador, vendedor ou canal); nulo quando o canal não diz.</summary>
    public ChannelCancelOrigin? CancelOrigin { get; private set; }

    /// <summary>MKT-00k1 CA 2: cancelado no canal antes de virar pedido de venda. Estado final; as pendências fecham e a reserva do espelho sai (quem chama libera).</summary>
    public void MarkCancelledBeforeImport(DateTimeOffset at)
    {
        ImportState = ChannelOrderImportState.Cancelled;
        ResolvePendings(_ => false, at);
    }

    public uint Version { get; set; }

    public List<ChannelOrderLine> Lines { get; private set; } = [];

    public List<ChannelOrderPending> Pendings { get; private set; } = [];

    public List<ChannelOrderMember> Members { get; private set; } = [];

    /// <summary>Faltas por produto do "Vendido sem saldo" (MKT-00j2 CA 11): regravadas a cada conferência.</summary>
    public List<ChannelOrderShortage> Shortages { get; private set; } = [];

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

    /// <summary>MKT-00m1 CA 11: tarifas finais (do repasse importado), cobranças menos créditos. Nulo até o repasse do pedido ser importado: o resultado passa a "Realizado".</summary>
    public decimal? FeesFinal { get; private set; }

    /// <summary>
    /// Regrava as tarifas finais do repasse (MKT-00m1 CA 11): as <c>Final</c> anteriores saem e entram as do relatório; as <c>Expected</c> nunca são tocadas. Devolve as
    /// que saíram, para quem grava removê-las do contexto. <paramref name="realized"/>: o pedido tem liberação casada em algum repasse (revisão B2: sem tarifa, o
    /// realizado é zero, não "sem repasse"); sem liberação, volta a nulo.
    /// </summary>
    public IReadOnlyList<ChannelOrderFee> ReplaceFinalFees(IReadOnlyList<ChannelFeeLine> lines, bool realized, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var removed = Fees.Where(f => f.Stage == ChannelFeeStage.Final).ToList();
        foreach (var fee in removed)
        {
            Fees.Remove(fee);
        }

        foreach (var line in lines)
        {
            Fees.Add(ChannelOrderFee.Final(Id, line, at));
        }

        FeesFinal = realized || lines.Count > 0 ? lines.Sum(l => l.SignedAmount) : null;
        return removed;
    }

    /// <summary>
    /// "Estorno no repasse" (MKT-00m1 CA 16, revisão B1): uma pendência pelo total estornado do pedido em todos os repasses. Aberta, o valor e o texto acompanham o
    /// total; já vista (ou resolvida) com o mesmo total ou mais, nada reabre; só um estorno novo, que aumenta o total, abre outra.
    /// </summary>
    public void NotePayoutReversals(decimal total, string detail, DateTimeOffset at)
    {
        if (total <= 0)
        {
            return;
        }

        var kind = ChannelOrderPendingKinds.PayoutRefund;
        if (Pendings.FirstOrDefault(p => p.Kind == kind && p.ResolvedAt is null) is { } open)
        {
            open.Restate(detail, total);
            return;
        }

        var handled = Pendings.Where(p => p.Kind == kind).Select(p => p.Amount ?? 0m).DefaultIfEmpty(0m).Max();
        if (total > handled)
        {
            OpenPending(kind, detail, total, at);
        }
    }

    public bool IsPaid => Status is not (ChannelOrderStatus.PendingPayment or ChannelOrderStatus.Cancelled);

    /// <summary>Estado final: a reconsulta com o mesmo hash não faz nada.</summary>
    public bool IsSettled => ImportState is ChannelOrderImportState.Imported or ChannelOrderImportState.MirrorOnly or ChannelOrderImportState.BeforeImport
        or ChannelOrderImportState.Cancelled;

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
        // MKT-00o: anonimizado ou eliminado pelo prazo, a reconsulta não grava o comprador de novo.
        BuyerExternalId = BuyerDataOpen ? snapshot.BuyerExternalId : BuyerExternalId;
        BuyerNickname = BuyerDataOpen ? snapshot.BuyerNickname : BuyerNickname;
        SetBuyerFiscal(snapshot.Buyer);
        ItemsTotal = snapshot.ItemsTotal;
        ShippingAmount = snapshot.ShippingAmount;
        OrderDiscount = snapshot.OrderDiscount;
        Total = snapshot.Total;
        OrderedAt = snapshot.OrderedAt;
        PaidAt = snapshot.PaidAt;
        ShipBy = snapshot.ShipBy;
        CartId = snapshot.CartId;
        if (snapshot.Status == ChannelOrderStatus.Cancelled)
        {
            CancelOrigin = snapshot.CancelOrigin ?? CancelOrigin;
            CancelledAt ??= snapshot.CancelledAt is { } at && at <= now ? at : now;
        }

        RawHash = snapshot.Hash();
        LastFetchedAt = now;

        // Linhas e membros: a reconsulta só os grava enquanto o pedido não virou pedido de venda. Depois, o pedido de venda nunca é editado (CA 12).
        if (SalesOrderId is null)
        {
            // CA 9: a escolha do produto genérico (feita por uma pessoa) vale para a mesma linha do anúncio na releitura.
            var generic = Lines.Where(l => l.IsGeneric).ToDictionary(l => (l.ListingExternalId, l.VariationExternalId), l => l.ProductId!.Value);
            Lines.Clear();
            var number = 0;
            foreach (var line in snapshot.Lines)
            {
                var created = ChannelOrderLine.Create(Id, ++number, line);
                if (generic.TryGetValue((line.ListingExternalId, line.VariationExternalId), out var product))
                {
                    created.UseGeneric(product);
                }

                Lines.Add(created);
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

    /// <summary>Ids dos pedidos do canal que formam o carrinho (o próprio, quando não é carrinho).</summary>
    public IReadOnlySet<string> MemberIds() => Members.Count == 0 ? new HashSet<string>(StringComparer.Ordinal) { ExternalId } : Members.Select(m => m.ExternalId).ToHashSet(StringComparer.Ordinal);

    /// <summary>Deixa os membros do carrinho iguais aos que o canal mostra (entra o novo, sai o que deixou o carrinho).</summary>
    public void SyncMembers(IEnumerable<string> ids)
    {
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        Members.RemoveAll(m => !wanted.Contains(m.ExternalId));
        foreach (var id in wanted.Where(w => Members.All(m => m.ExternalId != w)).Order(StringComparer.Ordinal))
        {
            Members.Add(ChannelOrderMember.Create(Id, id));
        }
    }

    /// <summary>
    /// Revisão A1: grava a situação de cada pedido do carrinho e devolve os que <b>passaram</b> a cancelado ou devolvido nesta leitura (o que já estava cancelado
    /// não volta a avisar).
    /// </summary>
    public IReadOnlyList<string> ApplyMemberStates(IReadOnlyList<ChannelCartMemberState>? states)
    {
        var cancelled = new List<string>();
        foreach (var state in states ?? [])
        {
            if (Members.FirstOrDefault(m => m.ExternalId == state.ExternalId) is not { } member)
            {
                continue;
            }

            var was = member.Status is ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned;
            var now = state.Status is ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned;
            if (now && !was)
            {
                cancelled.Add(state.ExternalId);
            }

            member.SetStatus(state.Status);
        }

        return cancelled;
    }

    /// <summary>Id de pedido no canal para a releitura: no carrinho, o primeiro membro (o canal relê pedido, não carrinho).</summary>
    public string FetchKey() => Members.Count == 0 ? ExternalId : Members.Select(m => m.ExternalId).Order(StringComparer.Ordinal).First();

    /// <summary>
    /// CA 13: as pendências em "Aguardando o canal confirmar" (a pessoa acionou "Já fiz") fecham quando o canal mostra o pedido cancelado e reabrem quando não.
    /// Devolve se algo mudou.
    /// </summary>
    public bool SettleDone(ChannelOrderStatus status, DateTimeOffset at)
    {
        var changed = false;
        foreach (var pending in Pendings.Where(p => p.AwaitingChannel))
        {
            if (status is ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)
            {
                pending.Resolve(at);
            }
            else
            {
                pending.Reopen(at);
            }

            changed = true;
        }

        return changed;
    }

    /// <summary>Troca as faltas por produto (CA 11).</summary>
    public void SetShortages(IEnumerable<(Guid ItemId, string Description, decimal Requested, decimal Reserved)> shortages)
    {
        Shortages.Clear();
        foreach (var (itemId, description, requested, reserved) in shortages)
        {
            Shortages.Add(ChannelOrderShortage.Create(Id, itemId, description, requested, reserved));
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

    /// <summary>
    /// Revisão M1: abre a pendência do tipo só se nenhuma pessoa já tiver resolvido uma dela (quem concluiu já decidiu; a reconsulta não a traz de volta).
    /// </summary>
    public ChannelOrderPending? OpenPendingUnlessDecided(string kind, string? detail, decimal? amount, DateTimeOffset at) =>
        Pendings.Any(p => p.Kind == kind && p.ResolvedBy is not null) ? null : OpenPending(kind, detail, amount, at);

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

    /// <summary>CA 9: "Linha com produto genérico": a linha sem vínculo entrou no produto genérico da empresa (sem reserva; o título do anúncio fica na linha).</summary>
    public bool IsGeneric { get; private set; }

    public void UseGeneric(Guid productId)
    {
        ProductId = productId;
        UnitsPerSale = 1;
        IsGeneric = true;
    }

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
[DocumentName("Pendência do pedido do canal")]
public sealed class ChannelOrderPending : Entity, IAuditable
{
    public const string OpenIndex = "ux_channel_order_pendings_open";
    public const int DetailMax = 300;

    public Guid ChannelOrderId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    public string? Detail { get; private set; }

    public decimal? Amount { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? ResolvedAt { get; private set; }

    /// <summary>Quem resolveu (a pessoa; nulo = o sistema, pela reconsulta ou pela conferência). CA 17.</summary>
    public Guid? ResolvedBy { get; private set; }

    /// <summary>"Marcar como visto" (CA 12): quem e quando; tira a pendência da fila.</summary>
    public Guid? SeenBy { get; private set; }

    public DateTimeOffset? SeenAt { get; private set; }

    /// <summary>"Já fiz" (CA 13): quem e quando; a pendência fica "Aguardando o canal confirmar" até a reconsulta seguinte.</summary>
    public Guid? DoneBy { get; private set; }

    public DateTimeOffset? DoneAt { get; private set; }

    /// <summary>Revisão M3: o canal não confirmou o "Já fiz" (quem e quando dele ficam guardados; a auditoria tem o histórico).</summary>
    public DateTimeOffset? ReopenedAt { get; private set; }

    public bool AwaitingChannel => ResolvedAt is null && DoneAt is not null && ReopenedAt is null;

    public void MarkSeen(Guid by, DateTimeOffset at)
    {
        SeenBy = by;
        SeenAt = at;
        Resolve(at, by);
    }

    /// <summary>"Já fiz" de novo depois de reaberta: o novo quem e quando valem (o anterior fica na auditoria da pendência).</summary>
    public void MarkDone(Guid by, DateTimeOffset at)
    {
        DoneBy = by;
        DoneAt = at;
        ReopenedAt = null;
    }

    /// <summary>O canal não confirmou: a pendência volta a pedir ação. Quem e quando do "Já fiz" ficam (histórico); a reabertura é anotada.</summary>
    public void Reopen(DateTimeOffset at) => ReopenedAt = at;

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

    /// <summary>A pendência aberta passa a dizer o valor atual (ex.: o total estornado no repasse cresceu antes de alguém ver).</summary>
    public void Restate(string? detail, decimal? amount)
    {
        Detail = ListingText.Clean(detail, DetailMax);
        Amount = amount;
    }

    public void Resolve(DateTimeOffset at, Guid? by = null)
    {
        if (ResolvedAt is null)
        {
            ResolvedAt = at;
            ResolvedBy = by;
        }
    }
}

/// <summary>Membro de um carrinho do canal (<c>marketplaces.channel_order_members</c>, A-10): outro pedido do mesmo pagamento. Só o id no canal.</summary>
public sealed class ChannelOrderMember : Entity
{
    public Guid ChannelOrderId { get; private set; }

    public string ExternalId { get; private set; } = string.Empty;

    /// <summary>Situação do pedido no canal (revisão A1); nulo nos membros gravados antes dela.</summary>
    public ChannelOrderStatus? Status { get; private set; }

    public void SetStatus(ChannelOrderStatus status) => Status = status;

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

/// <summary>
/// Falta de um item no "Vendido sem saldo" (<c>marketplaces.channel_order_shortages</c>, MKT-00j2 CA 11): o item (o kit falta pelos componentes), a descrição
/// do produto, o pedido e o que ficou reservado. Regravada a cada conferência; sem dado pessoal.
/// </summary>
public sealed class ChannelOrderShortage : Entity
{
    public const int DescriptionMax = 200;

    public Guid ChannelOrderId { get; private set; }

    public Guid ItemId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public decimal Requested { get; private set; }

    public decimal Reserved { get; private set; }

    public decimal Missing => Math.Max(0m, Requested - Reserved);

    public static ChannelOrderShortage Create(Guid orderId, Guid itemId, string description, decimal requested, decimal reserved) => new()
    {
        ChannelOrderId = orderId, ItemId = itemId, Description = ListingText.Clean(description, DescriptionMax) ?? "Produto", Requested = requested, Reserved = reserved,
    };
}

/// <summary>Tipos de pendência do pedido do canal: texto conferido aqui, sem <c>CHECK</c> fechado no banco (A-10).</summary>
public static class ChannelOrderPendingKinds
{
    public const int KindMax = 40;

    /// <summary>Linha sem vínculo confirmado (ou com pendência no vínculo): o pedido fica no espelho.</summary>
    public const string AwaitingLink = "AwaitingLink";

    /// <summary>MKT-00j1: pedido de carrinho que ficava no espelho. Desde a MKT-00j2 o carrinho é um pedido só; a pendência antiga fecha na reconsulta.</summary>
    public const string Cart = "Cart";

    /// <summary>MKT-00j1: despachado pelo centro do canal, que ficava no espelho. Desde a MKT-00j2 vira venda sem movimento de estoque; a antiga fecha.</summary>
    public const string ChannelFulfillment = "ChannelFulfillment";

    /// <summary>MKT-00j2 CA 5: o canal não entregou documento válido do comprador; o pedido segue com o comprador provisório ("Completar o cadastro do comprador").</summary>
    public const string BuyerDataMissing = "BuyerDataMissing";

    /// <summary>MKT-00j2 CA 15: os membros do carrinho mudaram depois de o pedido de venda existir; o pedido de venda não é editado.</summary>
    public const string CartChanged = "CartChanged";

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

    /// <summary>Revisão M2: carrinho com pedidos despachados pelo centro do canal e pelo vendedor; fica no espelho com o que fazer (nunca decide por um deles).</summary>
    public const string MixedFulfillment = "MixedFulfillment";

    /// <summary>Revisão M5: o pedido entrou com o produto genérico; a nota fica bloqueada até a troca pelo produto real (MKT-00p).</summary>
    public const string GenericLine = "GenericLine";

    /// <summary>MKT-00l CA 12: a tarifa esperada mudou depois da baixa do título; o título não muda e a diferença fica à vista (valor = nova − gravada).</summary>
    public const string FeesChangedAfterSettlement = "FeesChangedAfterSettlement";

    /// <summary>MKT-00l CA 13: pedido cancelado com o título já baixado; o título fica como está e o repasse resolve com a linha de estorno (MKT-00m1).</summary>
    public const string CancelledAfterSettlement = "CancelledAfterSettlement";

    /// <summary>
    /// MKT-00k1 CA 7 e 8: o canal cancelou um pedido com nota autorizada. Nada muda sozinho: a tarefa "Cancelar ou devolver a nota" é de quem tem
    /// <c>fiscal.approve</c> (ver e concluir) e mostra até quando dá para cancelar (o prazo é do Fiscal).
    /// </summary>
    public const string CancelOrReturnInvoice = "CancelOrReturnInvoice";

    /// <summary>MKT-00k1 CA 11: o canal cancelou ou reembolsou só uma parte (um item ou um pedido do carrinho); o pedido de venda não é editado.</summary>
    public const string PartialCancellation = "PartialCancellation";

    /// <summary>
    /// MKT-00k1 CA 12: o pedido de venda do canal foi cancelado no ERP e o canal ainda não mostra o cancelamento. Saída "Cancelar no {canal} (abre em outra aba)" e
    /// "Já fiz"; a reconsulta fecha (o canal mostra o cancelamento) ou reabre. O ERP não cancela venda no canal.
    /// </summary>
    public const string CancelInChannel = "CancelInChannel";

    /// <summary>
    /// Revisão A1 e A2 (PO): o canal cancelou depois do envio, ou o pedido foi devolvido no canal. Nada é estornado sozinho (o estorno mexe no estoque): a tarefa
    /// "Confirmar cancelamento / receber a devolução" pede o clique de uma pessoa, que estorna a venda (a entrada no estoque acontece uma vez, pelo estorno) e só
    /// então cancela o título contra o canal.
    /// </summary>
    public const string ConfirmCancellation = "ConfirmCancellation";

    /// <summary>MKT-00p CA 17: a nota do pedido não sai pelo sistema (DIFAL, ou sem o módulo fiscal): o detalhe é o texto do Fiscal.</summary>
    public const string InvoiceBlocked = "InvoiceBlocked";

    /// <summary>MKT-00p CA 14: o canal recusou a nota ou ficou fora do ar até esgotar as tentativas ("Reenviar nota").</summary>
    public const string InvoiceNotSent = "InvoiceNotSent";

    /// <summary>MKT-00p CA 16: a nota entregue ao canal foi cancelada; a pessoa confere o pedido no canal ("Já fiz"). O ERP não retira nada do canal sozinho.</summary>
    public const string InvoiceCancelled = "InvoiceCancelled";

    /// <summary>
    /// MKT-01f CA 8: a nota não vai pelo sistema (o pedido tem mais de um envio no canal): a pessoa envia a nota no painel do canal (abre em outra aba) e marca "Já
    /// fiz", que conta como aceita.
    /// </summary>
    public const string InvoiceInChannel = "InvoiceInChannel";

    /// <summary>MKT-00p3, revisão B4: o pedido tem o XML de fora e uma nota do sistema autorizada; a do sistema precisa ser cancelada no Fiscal ("Marcar como visto").</summary>
    public const string DuplicateInvoice = "DuplicateInvoice";

    /// <summary>MKT-00m1 CA 16: estorno ou contestação no repasse do canal. A venda não é estornada sozinha e o título não muda (MKT-00k2 e MKT-00m2).</summary>
    public const string PayoutRefund = "PayoutRefund";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        AwaitingLink, Cart, ChannelFulfillment, SoldWithoutStock, SoldBelowMinimum, CancelledInChannel, ExternalKeyTooLong, InputRejected, SalesRejected, SalesDiverged,
        BuyerDataMissing, CartChanged, FeesChangedAfterSettlement, CancelledAfterSettlement, MixedFulfillment, GenericLine, CancelOrReturnInvoice, PartialCancellation,
        CancelInChannel, ConfirmCancellation, InvoiceBlocked, InvoiceNotSent, InvoiceCancelled,
        PayoutRefund, DuplicateInvoice, InvoiceInChannel,
    };

    /// <summary>MKT-00k1: tarefas que só quem tem <c>fiscal.approve</c> vê e conclui (revisão §7).</summary>
    public static readonly IReadOnlySet<string> FiscalOnly = new HashSet<string>(StringComparer.Ordinal) { CancelOrReturnInvoice };

    /// <summary>Pendências que seguram o pedido no espelho (a rota as reavalia a cada reconsulta). Carrinho e centro do canal saíram na MKT-00j2.</summary>
    public static readonly IReadOnlySet<string> MirrorOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        AwaitingLink, Cart, ChannelFulfillment, CancelledInChannel, ExternalKeyTooLong, InputRejected, SalesRejected, MixedFulfillment,
    };

    /// <summary>
    /// Pendências que só informam: a saída é "Marcar como visto" (U-10, CA 12). Revisão M3: só o abaixo do mínimo; carrinho mudou e diferença do pedido de venda
    /// continuam à vista até o pedido de venda ser cancelado (o problema é real).
    /// </summary>
    public static readonly IReadOnlySet<string> Informative = new HashSet<string>(StringComparer.Ordinal) { SoldBelowMinimum, PayoutRefund, DuplicateInvoice };

    /// <summary>Revisão M3: fecham quando o pedido de venda é cancelado (a varredura confere; desde a MKT-00k1, também o consumidor de <c>OrderCancelled</c>).</summary>
    public static readonly IReadOnlySet<string> ClosedBySalesCancel = new HashSet<string>(StringComparer.Ordinal)
    {
        CartChanged, SalesDiverged, CancelledInChannel, PartialCancellation, CancelOrReturnInvoice, SoldWithoutStock, GenericLine, BuyerDataMissing, ConfirmCancellation,
        InvoiceInChannel,
    };

    /// <summary>Pendências com saída no painel do canal ("… no {canal} (abre em outra aba)" e "Já fiz", CA 13).</summary>
    public static readonly IReadOnlySet<string> ChannelExit = new HashSet<string>(StringComparer.Ordinal) { SoldWithoutStock, CancelInChannel, InvoiceCancelled, InvoiceInChannel };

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
        BuyerDataMissing => "comprador sem documento",
        CartChanged => "carrinho mudou no canal",
        FeesChangedAfterSettlement => "tarifa esperada mudou depois da baixa",
        CancelledAfterSettlement => "cancelado com o título já baixado: o repasse resolve",
        MixedFulfillment => "carrinho com envio misto",
        GenericLine => "linha com produto genérico",
        CancelOrReturnInvoice => "cancelar ou devolver a nota",
        PartialCancellation => "cancelamento parcial no canal",
        CancelInChannel => "cancelar no canal",
        ConfirmCancellation => "confirmar cancelamento / receber a devolução",
        InvoiceBlocked => "nota bloqueada",
        InvoiceNotSent => "nota não entregue ao canal",
        InvoiceCancelled => "nota cancelada depois de entregue",
        InvoiceInChannel => "enviar a nota no canal",
        PayoutRefund => "estorno no repasse",
        DuplicateInvoice => "nota do sistema a cancelar",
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

    /// <summary>MKT-00p: entrega do XML da nota autorizada ao canal (chave = id do pedido no canal; o XML nunca vai no payload, só é lido na hora).</summary>
    public const string Invoice = "orders.invoice";

    /// <summary>
    /// MKT-01i: releitura das ocorrências de um pedido (chave = a do espelho; no carrinho, a do carrinho, e o executor lê cada pedido dele). Varredura de
    /// ocorrências e "Buscar ocorrências" juntam na mesma reconsulta.
    /// </summary>
    public const string Incidents = "orders.incidents";

    /// <summary>MKT-01i: posição da varredura de ocorrências da conta (<c>sync_cursors</c>): quantos pedidos da volta já foram pedidos e quando a volta começou.</summary>
    public const string CursorIncidents = "orders.incidents";

    /// <summary>MKT-01i: teto de pedidos que a varredura de ocorrências pede por conta a cada passada (o resto fica para a passada seguinte da mesma volta).</summary>
    public const int IncidentsPerRun = 100;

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
