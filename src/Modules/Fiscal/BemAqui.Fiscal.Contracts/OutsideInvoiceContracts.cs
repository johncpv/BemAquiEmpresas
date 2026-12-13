using BemAqui.SharedKernel;

namespace BemAqui.Fiscal.Contracts;

/// <summary>
/// MKT-00p3: a NF-e emitida por fora (em outro sistema) lida e conferida pelo Fiscal: a chave, o número, a data, o documento do destinatário (só para comparar, nunca
/// para mostrar: é dado pessoal), o valor total (<c>vNF</c>), os tributos lidos dos totais e a soma das quantidades dos itens. Nada do conteúdo vai a mensagem.
/// </summary>
public sealed record OutsideInvoiceRead(
    string AccessKey, int Series, long Number, DateTimeOffset IssuedAt, string? RecipientDocument, decimal Total, IReadOnlyList<InvoiceTaxAmount> Taxes, decimal ItemsQuantity,
    int ItemCount)
{
    /// <summary>Sem o documento do destinatário (dado pessoal) no texto do registro.</summary>
    public override string ToString() => $"OutsideInvoiceRead {{ Series = {Series}, Number = {Number}, Total = {Total}, dados pessoais omitidos }}";
}

/// <summary>
/// MKT-00p3 (U-8): leitura conferida do XML de uma NF-e de saída emitida por fora, que chega de quem não é o Fiscal (o lojista, pelo pedido do canal). O arquivo é
/// <b>entrada não confiável</b>: leitor sem DTD nem entidade externa, sem resolver endereço, com teto de tamanho e de profundidade; só o leiaute oficial da NF-e 4.00
/// com o protocolo; modelo 55; protocolo autorizado (<c>cStat</c> 100 ou 150) com a mesma chave; chave de 44 dígitos com o dígito verificador; ambiente de produção;
/// emitente igual ao CNPJ da empresa; assinatura do documento e a cadeia ICP-Brasil; chave que não é de nota emitida pelo sistema. Qualquer falha recusa com o motivo,
/// sem repetir o conteúdo. Não grava nada. Funciona com o módulo fiscal liberado ou não (só lê).
/// </summary>
public interface IOutsideInvoiceReader
{
    /// <summary>Teto do arquivo (o mesmo do XML da nota de entrada e do XML entregue ao canal).</summary>
    public const int MaxBytes = 2 * 1024 * 1024;

    Task<Result<OutsideInvoiceRead>> ReadAsync(byte[] content, CancellationToken cancellationToken = default);
}
