using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>"Emitir a nota a partir de" (MKT-00p CA 4): pago no canal (padrão) ou separado. Vale para os pedidos que ainda não têm nota.</summary>
public enum ChannelInvoiceFrom
{
    Paid,
    Picked,
}

/// <summary>
/// Entrega da nota ao canal (MKT-00p CA 13 e 14): pendente (na fila), entregue e aguardando o canal aceitar, aceita, falhou (pendência <c>InvoiceNotSent</c>), não
/// precisa (o canal não recebe nota ou o pedido é do centro do canal) e cancelada (a nota foi cancelada depois da entrega). MKT-01f: "no canal" (a nota não vai
/// pelo sistema; a pessoa a envia no painel do canal e marca "Já fiz").
/// </summary>
public enum ChannelInvoiceSendStatus
{
    Pending,
    Sent,
    Accepted,
    Failed,
    NotRequired,
    Cancelled,
    InChannel,
}

/// <summary>A situação da nota no envio, como o canal a informa na releitura do pedido (MKT-01f CA 3).</summary>
public enum ChannelInvoiceState
{
    Awaiting,
    Accepted,
    Refused,
}

/// <summary>Etapas da lista de pedidos do canal (MKT-00p CA 3, U-7): a única fila do auxiliar.</summary>
public enum ChannelOrderStage
{
    ToPick,
    ToInvoice,
    AwaitingChannel,
    ToLabel,
}

public sealed partial class ChannelAccount
{
    /// <summary>MKT-00p CA 4: a partir de quando o pedido entra em "Emitir nota". Padrão: pago no canal.</summary>
    public ChannelInvoiceFrom InvoiceFrom { get; private set; } = ChannelInvoiceFrom.Paid;

    /// <summary>
    /// MKT-00p: CNPJ do intermediador desta conta (NT 2020.006), só dígitos. Vai na NF-e do pedido com a identificação do vendedor no canal (o apelido da conta).
    /// Configuração do lojista: o ERP não fixa CNPJ de canal.
    /// </summary>
    public string? IntermediaryCnpj { get; private set; }

    /// <summary>MKT-00p CA 4: parâmetros da nota da conta. O CNPJ é conferido (14 dígitos com o verificador); vazio apaga.</summary>
    public Result SetInvoiceParameters(ChannelInvoiceFrom from, string? intermediaryCnpj, Func<string, bool> validCnpj)
    {
        ArgumentNullException.ThrowIfNull(validCnpj);
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem parâmetros para editar.");
        }

        if (!Enum.IsDefined(from))
        {
            const string Message = "Escolha \"pago no canal\" ou \"separado\".";
            return Error.Validation(Error.Codes.Validation, Message, new Dictionary<string, string[]> { ["invoiceFrom"] = [Message] });
        }

        var digits = intermediaryCnpj is null ? null : new string(intermediaryCnpj.Where(char.IsAsciiDigit).ToArray());
        if (string.IsNullOrEmpty(digits))
        {
            digits = null;
        }
        else if (!validCnpj(digits))
        {
            const string Message = "Informe o CNPJ do intermediador com 14 dígitos válidos.";
            return Error.Validation(Error.Codes.Validation, Message, new Dictionary<string, string[]> { ["intermediaryCnpj"] = [Message] });
        }

        InvoiceFrom = from;
        IntermediaryCnpj = digits;
        return Result.Success();
    }
}

public sealed partial class ChannelOrder
{
    public const int InvoiceErrorMax = 300;

    /// <summary>MKT-00p CA 13: a nota autorizada do pedido (só o id e a chave; o resto mora no Fiscal).</summary>
    public Guid? InvoiceId { get; private set; }

    public string? InvoiceAccessKey { get; private set; }

    public ChannelInvoiceSendStatus? InvoiceSendStatus { get; private set; }

    public DateTimeOffset? InvoiceSentAt { get; private set; }

    public DateTimeOffset? InvoiceAcceptedAt { get; private set; }

    /// <summary>A mensagem segura do conector na última recusa (nunca o XML nem dado do comprador).</summary>
    public string? InvoiceSendError { get; private set; }

    /// <summary>
    /// CA 13 e 14: a nota autorizada de produção chegou. Com entrega ao canal, fica pendente (a fila entrega); sem (o canal não recebe a nota, ou o pedido é do
    /// centro do canal), "não precisa". A mesma nota de novo não muda nada. Devolve <c>true</c> quando a entrega precisa entrar na fila.
    /// </summary>
    public bool RecordInvoice(Guid invoiceId, string accessKey, bool deliver)
    {
        if (HasExternalInvoice)
        {
            return false; // MKT-00p3: a nota do pedido é a que o lojista enviou; a do sistema não entra por cima (e a emissão já é recusada).
        }

        if (InvoiceId == invoiceId && InvoiceSendStatus is not null and not ChannelInvoiceSendStatus.Cancelled)
        {
            return InvoiceSendStatus == ChannelInvoiceSendStatus.Pending;
        }

        InvoiceId = invoiceId;
        InvoiceAccessKey = accessKey;
        InvoiceSentAt = null;
        InvoiceAcceptedAt = null;
        InvoiceSendError = null;
        InvoiceSendStatus = deliver ? ChannelInvoiceSendStatus.Pending : ChannelInvoiceSendStatus.NotRequired;
        return deliver;
    }

    /// <summary>XML entregue: aceito na hora (ou "já enviada") vai a aceita; senão, aguardando o canal aceitar.</summary>
    public void MarkInvoiceDelivered(bool accepted, DateTimeOffset at)
    {
        InvoiceSentAt ??= at;
        InvoiceSendError = null;
        if (accepted)
        {
            InvoiceAcceptedAt = at;
            InvoiceSendStatus = ChannelInvoiceSendStatus.Accepted;
        }
        else
        {
            InvoiceSendStatus = ChannelInvoiceSendStatus.Sent;
        }
    }

    /// <summary>O canal recusou ou ficou fora do ar até esgotar as tentativas: a mensagem segura fica no pedido.</summary>
    public void MarkInvoiceFailed(string? safeMessage)
    {
        InvoiceSendStatus = ChannelInvoiceSendStatus.Failed;
        InvoiceSendError = ListingText.Clean(safeMessage, InvoiceErrorMax) ?? "O canal não aceitou a nota.";
    }

    /// <summary>O conector não recebe a nota (sem a capability): "não precisa".</summary>
    public void MarkInvoiceNotRequired() => InvoiceSendStatus = ChannelInvoiceSendStatus.NotRequired;

    public const string RefusedAfterSend = "O canal recusou a nota depois de recebê-la: confira a nota no canal e reenvie.";

    /// <summary>
    /// MKT-01f CA 8: a nota não vai pelo sistema (ex.: pedido com mais de um envio): fica "no canal" com a mensagem segura do conector, até a pessoa enviar no
    /// painel do canal e marcar "Já fiz".
    /// </summary>
    public void MarkInvoiceInChannel(string? safeMessage)
    {
        InvoiceSendStatus = ChannelInvoiceSendStatus.InChannel;
        InvoiceSendError = ListingText.Clean(safeMessage, InvoiceErrorMax) ?? "Envie a nota no painel do canal.";
    }

    /// <summary>MKT-01f CA 8: "Já fiz" na pendência "Enviar a nota no canal": a pessoa enviou a nota no painel do canal; conta como aceita.</summary>
    public bool MarkInvoiceSentInChannel(DateTimeOffset at)
    {
        if (InvoiceSendStatus != ChannelInvoiceSendStatus.InChannel)
        {
            return false;
        }

        InvoiceSentAt ??= at;
        InvoiceAcceptedAt = at;
        InvoiceSendError = null;
        InvoiceSendStatus = ChannelInvoiceSendStatus.Accepted;
        return true;
    }

    /// <summary>
    /// MKT-01f CA 3: a releitura do envio diz a situação da nota. Só a nota entregue e aguardando o canal muda: aceita vai a aceita; recusada vai a "falhou" com a
    /// mensagem fixa e a pendência "Nota não entregue ao canal" ("Reenviar nota"); aguardando não muda nada. Devolve se mudou (nada mudou, nada é gravado).
    /// Nunca reenvia: o reenvio é só pelo botão.
    /// </summary>
    public bool ApplyChannelInvoiceState(ChannelInvoiceState? state, DateTimeOffset at)
    {
        if (InvoiceSendStatus != ChannelInvoiceSendStatus.Sent || state is null or ChannelInvoiceState.Awaiting)
        {
            return false;
        }

        if (state == ChannelInvoiceState.Accepted)
        {
            InvoiceAcceptedAt = at;
            InvoiceSendError = null;
            InvoiceSendStatus = ChannelInvoiceSendStatus.Accepted;
            return true;
        }

        MarkInvoiceFailed(RefusedAfterSend);
        OpenPending(ChannelOrderPendingKinds.InvoiceNotSent, InvoiceSendError, null, at);
        return true;
    }

    /// <summary>Revisão: o pedido foi cancelado ou devolvido no canal (situação lá ou alerta aberto); a nota não é emitida.</summary>
    public bool CancelledInChannel => Status is ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned
        || Pendings.Any(p => p.ResolvedAt is null && p.Kind == ChannelOrderPendingKinds.CancelledInChannel);

    /// <summary>"Reenviar nota" (CA 14): só a que falhou volta a pendente.</summary>
    public bool RetryInvoice()
    {
        if (InvoiceSendStatus != ChannelInvoiceSendStatus.Failed || (InvoiceId is null && !HasExternalInvoice))
        {
            return false;
        }

        InvoiceSendStatus = ChannelInvoiceSendStatus.Pending;
        InvoiceSendError = null;
        // MKT-01f (revisão de segurança B5): o prazo de aceitação conta da nova entrega, não da anterior.
        InvoiceSentAt = null;
        InvoiceAcceptedAt = null;
        return true;
    }

    /// <summary>
    /// CA 16: a nota foi cancelada. Devolve se ela pode ter chegado ao canal (então o alerta "confira o pedido no canal" abre). <c>Pending</c> conta como
    /// entregue (revisão): o envio pode estar em voo ou ter saído sem a resposta gravada.
    /// </summary>
    public bool CancelInvoice(Guid invoiceId)
    {
        if (InvoiceId != invoiceId)
        {
            return false;
        }

        // MKT-01f: "no canal" conta como entregue (a pessoa pode ter enviado no painel do canal).
        var delivered = InvoiceSendStatus is ChannelInvoiceSendStatus.Pending or ChannelInvoiceSendStatus.Sent or ChannelInvoiceSendStatus.Accepted
            or ChannelInvoiceSendStatus.InChannel;
        InvoiceSendStatus = ChannelInvoiceSendStatus.Cancelled;
        return delivered;
    }
}
