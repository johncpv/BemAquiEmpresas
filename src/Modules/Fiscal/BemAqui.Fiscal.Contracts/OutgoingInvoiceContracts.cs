using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Fiscal.Contracts;

/// <summary>Tipo da nota de saída: NF-e do equipamento e das peças (FIS-03a) ou NFS-e da instalação (FIS-06).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<InvoiceType>))]
public enum InvoiceType
{
    NFe,
    NFSe,
}

/// <summary>Um tributo da nota autorizada (sem dado pessoal): o código (<c>ICMS</c>, <c>PIS</c>…), o valor e se entra no custo do projeto.</summary>
public sealed record InvoiceTaxAmount(string Tax, decimal Amount, bool IsCost);

/// <summary>
/// Nota de saída autorizada (FIS-03a CA 7): só ids, datas e valores, nunca o destinatário. O Commercial grava o imposto realizado na razão
/// do projeto (fonte <c>InvoiceTax</c>, ADR 0025 adendo) quando <paramref name="ProjectTaxApplies"/> é verdadeiro: nota de produção com
/// data a partir da data de corte <c>fiscal.project_tax_cutover_on</c>; nota de homologação nunca entra. Nenhum consumidor no Inventory: a
/// nota só referencia o romaneio, que já baixou o estoque (D4). VND-02b-2: a nota da venda leva o <paramref name="SaleId"/> (aditivo; consumidores antigos
/// ignoram) e nunca entra no custo do projeto nem na receita por nota (a receita vem do <c>ISalesRevenue</c>).
/// </summary>
public sealed record InvoiceAuthorized(
    Guid InvoiceId, InvoiceType Type, Guid? ProjectId, Guid? ShipmentId, Guid? PartyId, DateOnly IssuedOn, decimal TotalAmount, IReadOnlyList<InvoiceTaxAmount> Taxes,
    decimal CostTaxAmount, bool ProjectTaxApplies = false, Guid? SaleId = null) : IIntegrationEvent;

/// <summary>
/// Nota de saída cancelada na SEFAZ (FIS-03b CA 1 e 5): só ids, datas e valores, nunca o destinatário nem o motivo. O Commercial grava o
/// reverso do imposto na razão do projeto (fonte <c>InvoiceTaxReversal</c>, valor negativo igual ao da <c>InvoiceTax</c>) quando a nota tinha
/// entrado no custo (<paramref name="ProjectTaxApplies"/>). A receita sai sozinha: o <c>IOutgoingInvoices</c> deixa de contar a nota. Nenhum
/// consumidor no Inventory: cancelar não mexe no estoque (D12); o romaneio continua expedido.
/// </summary>
public sealed record InvoiceCancelled(
    Guid InvoiceId, InvoiceType Type, Guid? ProjectId, Guid? ShipmentId, DateOnly CancelledOn, decimal CostTaxAmount, decimal TotalAmount, bool ProjectTaxApplies = false,
    Guid? SaleId = null)
    : IIntegrationEvent;

/// <summary>Nota rejeitada pela SEFAZ (FIS-03a CA 8): só o sino de quem emitiu; o motivo fica na nota. VND-02b-2: <paramref name="SaleId"/> aditivo.</summary>
public sealed record InvoiceRejected(Guid InvoiceId, InvoiceType Type, Guid? ProjectId, int? Code, Guid? SaleId = null) : IIntegrationEvent;

/// <summary>Nota denegada pela SEFAZ (FIS-03a CA 9): irregularidade do destinatário; o número fica registrado como denegado. VND-02b-2: <paramref name="SaleId"/> aditivo.</summary>
public sealed record InvoiceDenied(Guid InvoiceId, InvoiceType Type, Guid? ProjectId, Guid? PartyId, Guid? SaleId = null) : IIntegrationEvent;

/// <summary>
/// Situação da nota vista pelos outros módulos (nome de <c>OutgoingInvoiceStatus</c>). VND-02b-2 (aditivo): a venda, a tentativa sobre a venda (M4), o prazo
/// de cancelamento (MKT-00k1), se foi informada por fora, o motivo da rejeição (sem dado pessoal), se o XML e o DANFE estão guardados, a versão (<c>xmin</c>)
/// para "Emitir nota" e a pendência do cálculo.
/// </summary>
public sealed record OutgoingInvoiceSummary(
    Guid Id, InvoiceType Type, string Status, int? Series, long? Number, string? AccessKey, Guid? ProjectId, Guid? ShipmentId, Guid? PartyId, DateOnly? IssuedOn,
    decimal TotalAmount, string Environment, string Link, Guid? SaleId = null, int SaleAttempt = 1, DateTimeOffset? CancellationDeadline = null, bool IssuedOutside = false,
    string? RejectionReason = null, bool HasXml = false, bool HasDanfe = false, uint Version = 0, string? CalculationError = null)
{
    /// <summary>"NF-e 2/42", "NFS-e 9001" ou "Rascunho" (sem número).</summary>
    public string Label => Number is { } n ? Type == InvoiceType.NFe ? $"NF-e {Series}/{n}" : $"NFS-e {n}" : "Rascunho de nota";
}

/// <summary>Receita de uma nota autorizada e não cancelada (FIN-08 pela data da nota, D4): valor total e data da nota.</summary>
public sealed record InvoicedRevenue(Guid InvoiceId, InvoiceType Type, Guid? ProjectId, Guid? PartyId, int? Series, long? Number, DateOnly IssuedOn, decimal Amount);

/// <summary>Faturado de um projeto (DSH-01a/01b "a faturar" = contratado − notas): NF-e do equipamento e NFS-e do serviço separadas.</summary>
public sealed record ProjectInvoicing(Guid ProjectId, decimal EquipmentAmount, decimal ServiceAmount, int Count)
{
    public decimal Total => EquipmentAmount + ServiceAmount;
}

/// <summary>
/// Notas de saída para os outros módulos (FIS-03a CA 12, 13 e 15, ADR 0006). Só contam como receita e faturamento as notas
/// <b>autorizadas</b> (sem as canceladas) do ambiente de <b>produção</b>: nota de homologação não tem valor fiscal.
/// </summary>
public interface IOutgoingInvoices
{
    /// <summary>Nota ativa do romaneio (rascunho, processando, contingência ou autorizada; sem as descartadas): a Produção recusa o estorno da expedição (CA 12).</summary>
    Task<OutgoingInvoiceSummary?> ActiveForShipmentAsync(Guid shipmentId, CancellationToken cancellationToken = default);

    /// <summary>Notas ativas de vários romaneios (a fila "A emitir" e a tela do romaneio), por romaneio.</summary>
    Task<IReadOnlyDictionary<Guid, OutgoingInvoiceSummary>> ActiveForShipmentsAsync(IReadOnlyCollection<Guid> shipmentIds, CancellationToken cancellationToken = default);

    /// <summary>Notas do projeto (todas as situações, sem os rascunhos descartados), da mais nova à mais antiga (CA 15).</summary>
    Task<IReadOnlyList<OutgoingInvoiceSummary>> ByProjectAsync(Guid projectId, CancellationToken cancellationToken = default);

    /// <summary>Receita pela data da nota de <paramref name="from"/> a <paramref name="to"/>; <paramref name="projectIds"/> nulo = todas (CA 13).</summary>
    Task<IReadOnlyList<InvoicedRevenue>> RevenueAsync(DateOnly from, DateOnly to, IReadOnlyCollection<Guid>? projectIds, CancellationToken cancellationToken = default);

    /// <summary>Faturado por projeto, separando NF-e e NFS-e (CA 13); projeto sem nota fica fora.</summary>
    Task<IReadOnlyDictionary<Guid, ProjectInvoicing>> InvoicedByProjectAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken = default);

    /// <summary>Data de corte fiscal (<c>fiscal.project_tax_cutover_on</c>): a data da primeira nota autorizada em produção; nula antes dela.</summary>
    Task<DateOnly?> CutoverOnAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// A nota de produção (não descartada) pelo id, para a API de integração (INT-03 CA 18); homologação, descartada ou inexistente: null.
    /// </summary>
    Task<OutgoingInvoiceSummary?> FindProductionAsync(Guid invoiceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// A nota de produção (não descartada) do pedido de venda (INT-03 CA 18): a mais recente, em qualquer situação (inclusive <c>Processing</c>); sem nota,
    /// null. A nota de homologação fica de fora (sem valor fiscal).
    /// </summary>
    Task<OutgoingInvoiceSummary?> ForSalesOrderAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// VND-02b-2 CA 22: a nota atual do pedido (a mais recente não descartada, em qualquer situação), com a tentativa e o prazo de cancelamento. Com
    /// <paramref name="includeHomologation"/>, também a de homologação (a tela do pedido e os consumidores do Sales); sem nota, null.
    /// </summary>
    Task<OutgoingInvoiceSummary?> ForSalesOrderAsync(Guid orderId, bool includeHomologation, CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00o (revisão M3): a data da nota de produção <b>autorizada e não cancelada</b> mais recente do pedido de venda ou da venda (com ou sem imposto, com o
    /// módulo fiscal ligado ou não); null sem nota. Decide a guarda fiscal do dado do comprador do canal na hora da eliminação.
    /// </summary>
    Task<DateOnly?> AuthorizedIssuedOnAsync(Guid? salesOrderId, Guid? saleId, CancellationToken cancellationToken = default) => Task.FromResult<DateOnly?>(null);

    /// <summary>MKT-00p: a nota atual de vários pedidos de venda de uma vez (a lista de pedidos do canal), por pedido; o mesmo critério do anterior.</summary>
    async Task<IReadOnlyDictionary<Guid, OutgoingInvoiceSummary>> ForSalesOrdersAsync(IReadOnlyCollection<Guid> orderIds, bool includeHomologation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderIds);
        var found = new Dictionary<Guid, OutgoingInvoiceSummary>();
        foreach (var id in orderIds.Distinct())
        {
            if (await ForSalesOrderAsync(id, includeHomologation, cancellationToken) is { } summary)
            {
                found[id] = summary;
            }
        }

        return found;
    }
}

/// <summary>
/// Guarda fiscal do dado do destinatário (MKT-00o, revisão M4; a mesma regra da tabela de retenção, ADR 0037): 5 anos contados do fim do exercício da nota
/// (31/12 do ano da emissão).
/// </summary>
public static class FiscalCustody
{
    public const int Years = 5;

    public static DateOnly Until(DateOnly issuedOn) => new DateOnly(issuedOn.Year, 12, 31).AddYears(Years);
}

/// <summary>Por que o Sales pede para tirar o rascunho da nota do caminho (VND-02b-2 CA 12, 13, 19 e 20).</summary>
public enum SalesOrderInvoiceRelease
{
    /// <summary>Cancelar o pedido: nota em processamento, contingência ou autorizada recusa ("Cancele a NF-e {número} antes.").</summary>
    OrderCancel,

    /// <summary>"Enviar sem nota": qualquer nota que não seja rascunho nem cancelada recusa.</summary>
    ShipWithoutInvoice,
}

/// <summary>
/// O Fiscal visto pelo pedido de venda (VND-02b-2): chamado pelo Sales <b>na mesma transação</b> do cancelamento ou do "Enviar sem nota" (o mesmo banco do
/// tenant; quem chama grava). O rascunho é descartado (exclusão lógica, sem número); nota ativa recusa com 409 e a mensagem para a tela.
/// </summary>
public interface ISalesOrderInvoices
{
    Task<Result> ReleaseAsync(Guid orderId, SalesOrderInvoiceRelease reason, CancellationToken cancellationToken = default);
}
