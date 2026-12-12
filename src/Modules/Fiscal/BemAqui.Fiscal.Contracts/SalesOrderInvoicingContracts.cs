using BemAqui.SharedKernel;

namespace BemAqui.Fiscal.Contracts;

/// <summary>
/// MKT-00p: o intermediador da venda (NT 2020.006): CNPJ (14 dígitos) e a identificação do vendedor no cadastro dele (de 2 a 60 caracteres). Sem dado pessoal.
/// </summary>
public sealed record SaleIntermediary(string Cnpj, string SellerId);

/// <summary>
/// MKT-00p: quem sabe o intermediador de um pedido de venda de marketplace. O Fiscal pergunta, sem conhecer quem responde (mão única: o módulo de canais
/// implementa este contrato do Fiscal). Sem resposta (módulo desligado, conta sem o CNPJ do intermediador), a nota do pedido de marketplace não sai por aqui.
/// </summary>
public interface ISaleIntermediaries
{
    Task<SaleIntermediary?> ForSalesOrderAsync(Guid salesOrderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// O que segura a nota do pedido do lado de quem vendeu no canal (ex.: linha com produto genérico, revisão M5 da MKT-00j2): o texto para a tela, sem dado do
    /// comprador; null quando nada segura. Vale na emissão uma a uma e no conjunto.
    /// </summary>
    Task<string?> InvoiceRefusalAsync(Guid salesOrderId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

/// <summary>Uma linha da prévia do conjunto (MKT-00p CA 5): sai (com a nota, a versão e o valor) ou não sai (com o motivo e a ação). Nunca dado do comprador.</summary>
public sealed record SalesInvoicePreviewItem(
    Guid SalesOrderId, string? OrderNumber, Guid? InvoiceId, uint Version, decimal Total, bool Ok, string? Reason, string? Action, string? Link, bool BlockedByFiscal);

/// <summary>
/// A prévia do conjunto: as que saem (com o valor total) e, separadas, as que não saem. <paramref name="Stopped"/> diz que a emissão inteira está parada (emissor,
/// certificado ou configuração), com o motivo em <paramref name="StopReason"/>.
/// </summary>
public sealed record SalesInvoicePreview(IReadOnlyList<SalesInvoicePreviewItem> Items, int ReadyCount, decimal ReadyTotal, bool Stopped, string? StopReason);

/// <summary>O que emitir: o pedido, a nota e a versão do rascunho que a tela abriu (a chave de idempotência é a da nota, FIS-03a).</summary>
public sealed record SalesInvoiceIssueItem(Guid SalesOrderId, Guid InvoiceId, uint Version);

/// <summary>Situação de cada nota no fim do conjunto.</summary>
public enum SalesInvoiceIssueOutcome
{
    Authorized,
    Processing,
    Rejected,
    Failed,
    NotTried,
}

/// <summary>O resultado de uma nota do conjunto: a situação, o rótulo (NF-e série/número) e a mensagem segura (sem dado do comprador).</summary>
public sealed record SalesInvoiceIssueResult(Guid SalesOrderId, Guid InvoiceId, SalesInvoiceIssueOutcome Outcome, string? Label, string Message);

/// <summary>Resultado do conjunto: cada nota com o seu resultado; <paramref name="Stopped"/> quando o emissor ou a SEFAZ não respondeu e as restantes não foram tentadas.</summary>
public sealed record SalesInvoiceBatchResult(IReadOnlyList<SalesInvoiceIssueResult> Items, bool Stopped, string? StopReason);

/// <summary>O XML autorizado de uma nota de venda, só em memória (MKT-00p CA 15): nunca vai a fila, log nem mensagem.</summary>
public sealed record AuthorizedInvoiceXml(Guid InvoiceId, string AccessKey, byte[] Content);

/// <summary>
/// MKT-00p: a emissão em conjunto das notas de pedidos de venda, genérica (nada de canal): a prévia (sem emitir nada) e a execução, cada nota pelo fluxo da
/// FIS-03a, com a pessoa da requisição (a rota exige <c>fiscal.create</c>). E o XML autorizado de produção do pedido, conferido pelo hash gravado.
/// </summary>
public interface ISalesOrderInvoicing
{
    public const int MaxBatch = 50;

    Task<SalesInvoicePreview> PreviewAsync(IReadOnlyList<Guid> salesOrderIds, CancellationToken cancellationToken = default);

    Task<SalesInvoiceBatchResult> IssueAsync(IReadOnlyList<SalesInvoiceIssueItem> items, CancellationToken cancellationToken = default);

    /// <summary>
    /// O XML da nota <b>autorizada</b>, de <b>produção</b>, que é a nota atual do pedido e tem o id <paramref name="invoiceId"/>, com o anexo da própria nota, verificado
    /// pelo antivírus e com o hash igual ao gravado; qualquer outra situação: null.
    /// </summary>
    Task<AuthorizedInvoiceXml?> AuthorizedXmlAsync(Guid salesOrderId, Guid invoiceId, CancellationToken cancellationToken = default);
}
