using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>O XML da nota emitida por fora, já conferido pelo Fiscal e guardado como anexo (MKT-00p3 CA 19): o que o espelho grava.</summary>
public sealed record ChannelExternalInvoice(
    string AccessKey, Guid AttachmentId, string Sha256, string TaxesJson, decimal? Tax, Guid? By, string? Reason, bool Deliver, DateTimeOffset At);

public sealed partial class ChannelOrder
{
    public const int ExternalInvoiceReasonMax = 300;
    public const int ExternalInvoiceReasonMin = 10;
    public const string ExternalInvoiceKeyIndex = "ux_channel_orders_external_invoice_key";

    public const string ExternalAcceptedMessage = "A nota já foi aceita pelo canal e não muda mais.";
    public const string ExternalSystemInvoiceMessage = "Este pedido já tem nota emitida pelo sistema: o XML de fora não é aceito.";
    public const string ExternalReasonMessage = "Informe o motivo (de 10 a 300 caracteres).";

    /// <summary>MKT-00p3 CA 19: quem enviou o XML da nota emitida por fora e quando. Com o XML, a nota do pedido é a do lojista: o sistema não emite outra.</summary>
    public Guid? ExternalInvoiceBy { get; private set; }

    public DateTimeOffset? ExternalInvoiceAt { get; private set; }

    /// <summary>O anexo com o XML (dono <c>ChannelExternalInvoice</c>, dado pessoal, leitura auditada, eliminado com o dado do comprador).</summary>
    public Guid? ExternalInvoiceAttachmentId { get; private set; }

    /// <summary>SHA-256 do XML: o mesmo arquivo não entra (nem é encaminhado) duas vezes, e a fila confere o arquivo lido antes de entregar.</summary>
    public string? ExternalInvoiceSha256 { get; private set; }

    /// <summary>Os tributos lidos da nota (<c>jsonb</c>: código e valor), sem dado pessoal; o Resultado do canal usa a soma com a origem "nota enviada pelo lojista".</summary>
    public string? ExternalInvoiceTaxes { get; private set; }

    /// <summary>O motivo dado na troca do XML ou na confirmação da diferença com o pedido (CA 19 e 20); fica na auditoria com o antes e o depois.</summary>
    public string? ExternalInvoiceReason { get; private set; }

    public bool HasExternalInvoice => ExternalInvoiceAt is not null;

    /// <summary>Uma nota do sistema que conta (não cancelada) segura o XML de fora (e o contrário: <see cref="RecordInvoice"/>).</summary>
    public bool HasSystemInvoice => InvoiceId is not null && InvoiceSendStatus is not ChannelInvoiceSendStatus.Cancelled;

    /// <summary>O mesmo XML (pelo hash) já é o deste pedido.</summary>
    public bool IsSameExternalInvoice(string sha256) => HasExternalInvoice && string.Equals(ExternalInvoiceSha256, sha256, StringComparison.Ordinal);

    /// <summary>
    /// CA 19 e 20: grava o XML de fora. Nota do sistema no pedido ou nota já aceita pelo canal: recusa. Trocar o XML (já havia um) exige motivo; a entrega volta a
    /// pendente (ou "não precisa"). O imposto lido vira o imposto do pedido, com a origem "nota enviada pelo lojista".
    /// </summary>
    public Result RecordExternalInvoice(ChannelExternalInvoice input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (HasSystemInvoice)
        {
            return Error.Conflict("external_invoice_system_invoice", ExternalSystemInvoiceMessage);
        }

        if (InvoiceSendStatus == ChannelInvoiceSendStatus.Accepted)
        {
            return Error.Conflict("external_invoice_accepted", ExternalAcceptedMessage);
        }

        var reason = input.Reason?.Trim();
        if (HasExternalInvoice && reason is not { Length: >= ExternalInvoiceReasonMin and <= ExternalInvoiceReasonMax })
        {
            return Error.Validation("external_invoice_reason", ExternalReasonMessage, new Dictionary<string, string[]> { ["reason"] = [ExternalReasonMessage] });
        }

        var previousAttachment = ExternalInvoiceAttachmentId;
        ExternalInvoiceBy = input.By;
        ExternalInvoiceAt = input.At;
        ExternalInvoiceAttachmentId = input.AttachmentId;
        ExternalInvoiceSha256 = input.Sha256;
        ExternalInvoiceTaxes = input.TaxesJson;
        ExternalInvoiceReason = reason is { Length: > 0 } ? reason[..Math.Min(reason.Length, ExternalInvoiceReasonMax)] : null;
        InvoiceId = null;
        InvoiceAccessKey = input.AccessKey;
        InvoiceSentAt = null;
        InvoiceAcceptedAt = null;
        InvoiceSendError = null;
        InvoiceSendStatus = input.Deliver ? ChannelInvoiceSendStatus.Pending : ChannelInvoiceSendStatus.NotRequired;
        if (input.Tax is { } tax)
        {
            SetInvoiceTax(input.AttachmentId, tax, ChannelTaxSource.ExternalXml);
        }
        else if (previousAttachment is { } previous)
        {
            ClearInvoiceTax(previous);
        }

        return Result.Success();
    }
}
