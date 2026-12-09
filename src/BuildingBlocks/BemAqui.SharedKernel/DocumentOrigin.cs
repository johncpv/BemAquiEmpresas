using System.Text.Json.Serialization;

namespace BemAqui.SharedKernel;

/// <summary>
/// Origem de um título (ADR 0019 §14): vocabulário comum entre Finance e Commercial, no SharedKernel para nenhum Contracts
/// referenciar outro.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DocumentOrigin>))]
public enum DocumentOrigin
{
    /// <summary>Lançado à mão no Financeiro.</summary>
    Manual,

    /// <summary>Implantação financeira (FIN-00): em aberto na data de corte, fora do DRE por competência e da pontualidade.</summary>
    Opening,

    /// <summary>Parcela do contrato (COM-04b).</summary>
    Contract,

    /// <summary>Despesa recorrente (FIN-02).</summary>
    Recurring,

    /// <summary>OS de instalação, título a pagar do instalador (COM-06).</summary>
    Installer,

    /// <summary>Pedido de compra (Fase 3).</summary>
    Purchase,

    /// <summary>Folha (Fase 4).</summary>
    Payroll,

    /// <summary>Manutenção de patrimônio (Fase 3).</summary>
    Maintenance,

    /// <summary>Recebimento de compra (CMP-04, ADR 0024 §3): os títulos em aberto do próprio recebimento, um por parcela da condição do pedido.</summary>
    GoodsReceipt,

    /// <summary>Folha prevista (RH-02c CA 14, ADR 0036 §4): títulos <c>Planned</c> estimados que o RH mantém para os próximos meses.</summary>
    PayrollForecast,

    /// <summary>Nota de entrada (FIS-04b CA 9): os títulos da parte "Sem item de estoque" da NF-e recebida, uma parcela por duplicata.</summary>
    IncomingInvoice,

    /// <summary>Venda de canal sem caixa (VND-01): recebível por dia, canal, forma, provedor e vencimento (Pix, dinheiro, vale, fiado).</summary>
    Sale,

    /// <summary>Venda com cartão (VND-01): título contra a adquirente, com bruto, taxa prevista e líquido.</summary>
    CardSettlement,

    /// <summary>
    /// Pedido de venda cobrado por boleto com Pix (VND-02a): um título por pedido, contra o cliente. Fora da régua de cobrança e da receita por título
    /// (a receita entra pela venda que o pedido pago vira, ISalesRevenue).
    /// </summary>
    SalesOrder,

    /// <summary>Mensalidade da assinatura (REC-01b): um título por competência; <c>origin_id</c> = <c>subscription_invoices.id</c> (único).</summary>
    Subscription,

    /// <summary>
    /// Título a receber enviado por um aplicativo parceiro (INT-08a): <c>origin_id</c> = <c>finance.partner_receivables.id</c> (único). Valor e vencimento mudam só pelo
    /// aplicativo; a receita entra no DRE pela composição do título (só a <c>receita_propria</c>, na conta do mapa).
    /// </summary>
    PartnerApp,

    /// <summary>
    /// Pedido do canal de venda (MKT-00l): um título por pedido, contra o terceiro do canal, com bruto, tarifas esperadas e líquido; <c>origin_id</c> = o pedido de
    /// venda (único). Muda só pelo pedido; a receita entra pela venda (A-9), nunca pelo título.
    /// </summary>
    MarketplaceOrder,
}
