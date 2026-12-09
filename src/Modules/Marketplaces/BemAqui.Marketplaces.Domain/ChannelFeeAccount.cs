using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// "Onde lançar cada tarifa" (<c>marketplaces.channel_fee_accounts</c>, modelo §2.1, MKT-00l CA 19 e 20): por conta do canal, a conta do plano de contas de cada tipo
/// de tarifa. Única por (conta, tipo). Só ids: a conta do plano é conferida na fonte, pelo contrato do Financeiro. A sugestão nunca é gravada sozinha; "Marcar como
/// confirmado" grava quem e quando e tira o selo "A confirmar com a contadora"; trocar a conta volta a pedir a confirmação. Auditada com antes e depois. Nada é
/// lançado nesta história: a despesa é da confirmação do repasse (MKT-00m2).
/// </summary>
[DocumentName("Onde lançar cada tarifa")]
public sealed class ChannelFeeAccount : Entity, IAuditable
{
    public const string UniqueIndex = "ux_channel_fee_accounts_kind";

    public Guid AccountId { get; private set; }

    public string FeeKind { get; private set; } = string.Empty;

    public Guid? LedgerAccountId { get; private set; }

    public bool Confirmed { get; private set; }

    public Guid? ConfirmedBy { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    public static ChannelFeeAccount Create(Guid accountId, string feeKind)
    {
        if (!ChannelFeeKinds.IsKnown(feeKind))
        {
            throw new ArgumentOutOfRangeException(nameof(feeKind), "Tipo de tarifa desconhecido.");
        }

        return new ChannelFeeAccount { AccountId = accountId, FeeKind = feeKind };
    }

    /// <summary>Troca a conta; devolve <c>true</c> quando mudou (e a confirmação volta a ser pedida).</summary>
    public bool SetLedgerAccount(Guid? ledgerAccountId)
    {
        if (LedgerAccountId == ledgerAccountId)
        {
            return false;
        }

        LedgerAccountId = ledgerAccountId;
        Confirmed = false;
        ConfirmedBy = null;
        ConfirmedAt = null;
        return true;
    }

    /// <summary>"Marcar como confirmado": só a linha com conta; grava quem e quando.</summary>
    public bool Confirm(Guid by, DateTimeOffset at)
    {
        if (LedgerAccountId is null || Confirmed)
        {
            return false;
        }

        Confirmed = true;
        ConfirmedBy = by;
        ConfirmedAt = at;
        return true;
    }
}
