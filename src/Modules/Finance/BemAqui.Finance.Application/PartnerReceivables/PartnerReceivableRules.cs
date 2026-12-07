using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;

namespace BemAqui.Finance.Application.PartnerReceivables;

/// <summary>Regras puras do título do aplicativo (INT-08a): códigos de situação e a situação da cobrança vista pelo aplicativo. Testadas por unidade.</summary>
public static class PartnerReceivableRules
{
    public const string NotCollected = "not_collected";
    public const string PendingSetup = "pending_setup";
    public const string Reissuing = "reissuing";

    public static string StatusCode(ReceivableStatus status) => status switch
    {
        ReceivableStatus.Paid => "paid",
        ReceivableStatus.PartiallyPaid => "partially_paid",
        ReceivableStatus.Cancelled => "cancelled",
        _ => "open",
    };

    public static string SlipStatus(BillingSlipStatus status) => status switch
    {
        BillingSlipStatus.Requested => "requested",
        BillingSlipStatus.Issued => "issued",
        BillingSlipStatus.Failed => "failed",
        BillingSlipStatus.Paid or BillingSlipStatus.PaidPendingReview => "paid",
        BillingSlipStatus.Cancelled => "cancelled",
        _ => "expired",
    };

    /// <summary>Texto de "Pendente de configuração" (CA 2), sem dado pessoal: diz o que falta no ERP, não de quem.</summary>
    public static string PendingMessage(string? code) => code switch
    {
        PartnerReceivableService.PendingNoBank => "Pendente de configuração: o ERP ainda não tem conta do Banco Inter conectada para emitir boletos.",
        PartnerReceivableService.PendingPayer => "Pendente de configuração: o cadastro do cliente no ERP está sem documento ou sem endereço de cobrança completo.",
        _ => "Pendente de configuração: o ERP não conseguiu pedir o boleto. A equipe financeira da empresa confere no ERP.",
    };

    /// <summary>
    /// O boleto que ainda ocupa o título não é o da versão atual (valor ou vencimento diferentes): a reemissão foi recusada ou o boleto expirou (revisão de segurança,
    /// M1). O aplicativo não recebe linha digitável, Pix nem PDF dele.
    /// </summary>
    public static bool SlipOutdated(Receivable receivable, BillingSlip? slip)
    {
        ArgumentNullException.ThrowIfNull(receivable);
        return slip is { HoldsReceivable: true } && receivable.IsOpen && (slip.Amount != receivable.Balance || slip.ReceivableDueDate != receivable.DueDate);
    }

    /// <summary>
    /// Revisão de segurança (A1, INT-08b): o aplicativo só recebe linha digitável, Pix e PDF do boleto emitido, sem cancelamento pendente, do título em aberto e com o
    /// valor e o vencimento de agora. Título baixado (pelo aplicativo ou no ERP) ou cancelado nunca entrega um meio de pagamento.
    /// </summary>
    public static bool SlipPayable(Receivable receivable, BillingSlip? slip)
    {
        ArgumentNullException.ThrowIfNull(receivable);
        return slip is { Status: BillingSlipStatus.Issued, CancelPending: false } && receivable.IsOpen && !SlipOutdated(receivable, slip);
    }

    /// <summary>
    /// Situação da cobrança (CA 1c e 2): cobrança do aplicativo, pendente de configuração, boleto sendo reemitido (CA 3) ou a situação do boleto mais recente. Título
    /// pago ou cancelado sem boleto fica com a situação do boleto que houve (ou <c>not_collected</c>).
    /// </summary>
    public static (string Status, string? Message) CollectionOf(PartnerReceivable partner, Receivable receivable, BillingSlipStatus? lastSlip, bool slipOutdated = false)
    {
        ArgumentNullException.ThrowIfNull(partner);
        ArgumentNullException.ThrowIfNull(receivable);
        if (partner.ReissuePending && receivable.IsOpen)
        {
            return (Reissuing, "O valor ou o vencimento mudou: o boleto anterior está sendo cancelado no banco e o novo sai em seguida.");
        }

        // Revisão de segurança (M1): com a reemissão recusada (billing_refused) e o boleto de valor ou vencimento antigo, a situação é a pendência, nunca "issued".
        if (partner.CollectionPending is { } pending && receivable.IsOpen
            && ((pending == PartnerReceivableService.PendingRefused && slipOutdated) || lastSlip is null or BillingSlipStatus.Cancelled or BillingSlipStatus.Expired))
        {
            return (PendingSetup, PendingMessage(pending));
        }

        if (lastSlip is { } slip)
        {
            return (SlipStatus(slip), null);
        }

        return partner.Collection == PartnerReceivable.CollectionNone || !receivable.IsOpen ? (NotCollected, null) : (PendingSetup, PendingMessage(partner.CollectionPending));
    }
}
