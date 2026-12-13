using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// MKT-00p2 (CA 10 a 12, U-9): a emissão da nota sem clique, por consentimento permanente da conta. Regras puras: o que segura a emissão (sem consentimento, conta
/// fora de "Conectada", pausa da conta ou geral) e o teto diário (notas e valor), sempre no dia de São Paulo.
/// </summary>
public static class ChannelAutoInvoiceRules
{
    /// <summary>O texto aceito, gravado na conta com quem e quando (CA 11). Vem do servidor; a tela só o mostra.</summary>
    public const string Terms = "Autorizo emitir sozinho as notas dos pedidos pagos deste canal. As notas dos pedidos pagos desta conta serão emitidas sem ninguém clicar. "
        + "Você pode desligar quando quiser.";

    public const int TermsMax = 500;

    /// <summary>Revisão M3: o hash (SHA-256, hex minúsculo) do texto vigente. A tela devolve o hash do texto que mostrou; diferente, o servidor recusa (409).</summary>
    public static string TermsHash { get; } = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Terms)));
    public const int ReasonMax = 200;
    public const int MaxDailyCount = 500;
    public const decimal MaxDailyAmount = 10_000_000m;
    public const int MinFailureLimit = 1;
    public const int MaxFailureLimit = 10;
    public const int DefaultFailureLimit = 3;

    public const string NoConsent = "A emissão sem clique não está autorizada nesta conta.";
    public const string NotConnected = "A conta não está conectada: a emissão sem clique não roda.";
    public const string AccountPaused = "A emissão sem clique desta conta está pausada.";
    public const string GeneralPaused = "A emissão sem clique está pausada em todas as contas.";
    public const string FellDisconnected = "A conta foi desconectada.";
    public const string FellAccessExpired = "O acesso à conta venceu.";
    public const string FellPermission = "Quem autorizou não tem mais a permissão de aprovar no Fiscal e de editar os canais.";
    public const string Revoked = "Desligada por pessoa.";
    public const string FellOtherEnvironment = "Conta copiada de outro ambiente.";
    public const string FellReauthorized = "A conta foi reautorizada: autorize de novo a emissão sem clique.";

    /// <summary>O que segura a emissão sem clique da conta agora (conferido na hora de emitir); null quando nada segura.</summary>
    public static string? Blocker(ChannelAccount account, DateTimeOffset? generalPausedAt)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (!account.AutoInvoice || account.AutoInvoiceBy is null || account.AutoInvoiceAt is null)
        {
            return NoConsent;
        }

        if (account.Status != ChannelAccountStatus.Connected)
        {
            return NotConnected;
        }

        if (generalPausedAt is not null)
        {
            return GeneralPaused;
        }

        return account.AutoInvoicePausedAt is not null ? AccountPaused : null;
    }

    /// <summary>
    /// O teto diário (CA 12): mais uma nota de <paramref name="next"/> passa do número ou do valor do dia? Devolve o motivo, sem dado do comprador; null quando cabe.
    /// </summary>
    public static string? CapBlocker(int dailyCount, decimal dailyAmount, int todayCount, decimal todayAmount, decimal next)
    {
        if (todayCount + 1 > dailyCount)
        {
            return $"Teto diário de {dailyCount} notas atingido: a emissão sem clique volta amanhã.";
        }

        return todayAmount + next > dailyAmount ? "Teto diário de valor atingido: a emissão sem clique volta amanhã." : null;
    }

    /// <summary>Os limites que a pessoa escolhe ao autorizar (sem padrão para os tetos: quem autoriza decide).</summary>
    public static Dictionary<string, string[]> Validate(int dailyCount, decimal dailyAmount, int failureLimit)
    {
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (dailyCount is < 1 or > MaxDailyCount)
        {
            fields["dailyCount"] = [$"Informe de 1 a {MaxDailyCount} notas por dia."];
        }

        if (dailyAmount <= 0m || dailyAmount > MaxDailyAmount || decimal.Round(dailyAmount, 2) != dailyAmount)
        {
            fields["dailyAmount"] = ["Informe o valor máximo por dia, maior que zero, em reais e centavos."];
        }

        if (failureLimit is < MinFailureLimit or > MaxFailureLimit)
        {
            fields["failureLimit"] = [$"Informe de {MinFailureLimit} a {MaxFailureLimit} falhas seguidas."];
        }

        return fields;
    }
}

public sealed partial class ChannelAccount
{
    /// <summary>MKT-00p2: a conta autorizou emitir sem clique as notas dos pedidos pagos. Nasce <c>false</c> em toda conta.</summary>
    public bool AutoInvoice { get; private set; }

    /// <summary>Quem autorizou (tinha <c>fiscal.approve</c> e <c>marketplaces.edit</c> e confirmou o 2FA).</summary>
    public Guid? AutoInvoiceBy { get; private set; }

    public DateTimeOffset? AutoInvoiceAt { get; private set; }

    /// <summary>O texto aceito, como estava na hora.</summary>
    public string? AutoInvoiceTerms { get; private set; }

    /// <summary>Teto diário de notas emitidas sem clique nesta conta.</summary>
    public int AutoInvoiceDailyCount { get; private set; }

    /// <summary>Teto diário do valor das notas emitidas sem clique nesta conta.</summary>
    public decimal AutoInvoiceDailyAmount { get; private set; }

    /// <summary>Falhas seguidas que pausam a emissão sem clique da conta.</summary>
    public int AutoInvoiceFailureLimit { get; private set; } = ChannelAutoInvoiceRules.DefaultFailureLimit;

    /// <summary>Falhas seguidas até agora (zera na nota emitida e ao autorizar de novo).</summary>
    public int AutoInvoiceFailures { get; private set; }

    public DateTimeOffset? AutoInvoicePausedAt { get; private set; }

    /// <summary>Quem pausou; null quando foi o sistema (falhas seguidas).</summary>
    public Guid? AutoInvoicePausedBy { get; private set; }

    public string? AutoInvoicePauseReason { get; private set; }

    /// <summary>Quando o consentimento acabou (desligado por pessoa ou caído sozinho), por quem (null: o sistema) e por quê.</summary>
    public DateTimeOffset? AutoInvoiceEndedAt { get; private set; }

    public Guid? AutoInvoiceEndedBy { get; private set; }

    public string? AutoInvoiceEndReason { get; private set; }

    /// <summary>
    /// CA 11: liga (ou renova, com novos limites) o consentimento. Só conta conectada. Renovar tira a pausa e zera as falhas: é a forma de retomar, e pede o mesmo que
    /// autorizar (<c>fiscal.approve</c>, <c>marketplaces.edit</c> e 2FA no ato, na rota).
    /// </summary>
    public Result GrantAutoInvoice(Guid by, DateTimeOffset at, int dailyCount, decimal dailyAmount, int failureLimit)
    {
        if (Status != ChannelAccountStatus.Connected)
        {
            return Refuse("Só a conta conectada autoriza a emissão sem clique.");
        }

        var fields = ChannelAutoInvoiceRules.Validate(dailyCount, dailyAmount, failureLimit);
        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira os limites da emissão sem clique.", fields);
        }

        AutoInvoice = true;
        AutoInvoiceBy = by;
        AutoInvoiceAt = at;
        AutoInvoiceTerms = ChannelAutoInvoiceRules.Terms;
        AutoInvoiceDailyCount = dailyCount;
        AutoInvoiceDailyAmount = dailyAmount;
        AutoInvoiceFailureLimit = failureLimit;
        AutoInvoiceFailures = 0;
        AutoInvoicePausedAt = null;
        AutoInvoicePausedBy = null;
        AutoInvoicePauseReason = null;
        AutoInvoiceEndedAt = null;
        AutoInvoiceEndedBy = null;
        AutoInvoiceEndReason = null;
        return Result.Success();
    }

    /// <summary>Pausa imediata da conta (por pessoa, ou pelo sistema nas falhas seguidas). O consentimento fica; retomar é autorizar de novo. Já pausada: nada muda.</summary>
    public bool PauseAutoInvoice(Guid? by, DateTimeOffset at, string reason)
    {
        if (!AutoInvoice || AutoInvoicePausedAt is not null)
        {
            return false;
        }

        AutoInvoicePausedAt = at;
        AutoInvoicePausedBy = by;
        AutoInvoicePauseReason = Cut(reason);
        return true;
    }

    /// <summary>Revogação (por pessoa, sem 2FA) ou queda sozinha (conta desconectada, acesso vencido, quem autorizou perdeu a permissão). Sem consentimento: nada muda.</summary>
    public bool EndAutoInvoice(Guid? by, DateTimeOffset? at, string reason)
    {
        if (!AutoInvoice)
        {
            return false;
        }

        AutoInvoice = false;
        AutoInvoiceEndedAt = at;
        AutoInvoiceEndedBy = by;
        AutoInvoiceEndReason = Cut(reason);
        AutoInvoicePausedAt = null;
        AutoInvoicePausedBy = null;
        AutoInvoicePauseReason = null;
        return true;
    }

    /// <summary>
    /// CA 12: o resultado de uma tentativa. Nota emitida (ou em processamento) zera as falhas; falha soma e, no limite, pausa a conta. Devolve <c>true</c> quando
    /// esta falha pausou (quem autorizou é avisado).
    /// </summary>
    public bool RecordAutoInvoiceAttempt(bool failed, DateTimeOffset at)
    {
        if (!failed)
        {
            AutoInvoiceFailures = 0;
            return false;
        }

        AutoInvoiceFailures++;
        return AutoInvoiceFailures >= AutoInvoiceFailureLimit
            && PauseAutoInvoice(null, at, $"{AutoInvoiceFailures} falhas seguidas na emissão sem clique. Confira as notas e autorize de novo para retomar.");
    }

    private static string Cut(string reason) => reason.Length <= ChannelAutoInvoiceRules.ReasonMax ? reason : reason[..ChannelAutoInvoiceRules.ReasonMax];
}

public sealed partial class ChannelOrder
{
    /// <summary>
    /// MKT-00p2: quando a emissão sem clique tomou este pedido (a reserva no teto do dia, gravada sob a trava da conta: duas réplicas nunca tomam o mesmo pedido).
    /// Solta na falha antes da SEFAZ; fica na nota emitida, em processamento ou rejeitada (conta no teto).
    /// </summary>
    public DateTimeOffset? AutoInvoiceClaimedAt { get; private set; }

    /// <summary>O valor da nota que a prévia mostrou, para o teto de valor do dia.</summary>
    public decimal? AutoInvoiceAmount { get; private set; }

    /// <summary>A última vez que a emissão sem clique olhou o pedido (a prévia que recusa espera um tempo antes de olhar de novo).</summary>
    public DateTimeOffset? AutoInvoiceCheckedAt { get; private set; }

    /// <summary>O que aconteceu na última vez: <c>Refused</c> (a prévia recusou), <c>Authorized</c>, <c>Processing</c>, <c>Rejected</c> ou <c>Failed</c>.</summary>
    public string? AutoInvoiceResult { get; private set; }

    public const int AutoInvoiceResultMax = 16;

    /// <summary>Toma o pedido para a emissão sem clique. Já tomado: <c>false</c> (outra réplica ou outra rodada).</summary>
    public bool ClaimAutoInvoice(decimal amount, DateTimeOffset at)
    {
        if (AutoInvoiceClaimedAt is not null)
        {
            return false;
        }

        AutoInvoiceClaimedAt = at;
        AutoInvoiceAmount = amount;
        AutoInvoiceCheckedAt = at;
        return true;
    }

    /// <summary>O resultado da tentativa; <paramref name="release"/> solta a reserva (a nota não saiu e pode ser tentada de novo, sem contar no teto).</summary>
    public void RecordAutoInvoice(string result, bool release, DateTimeOffset at)
    {
        AutoInvoiceResult = result.Length <= AutoInvoiceResultMax ? result : result[..AutoInvoiceResultMax];
        AutoInvoiceCheckedAt = at;
        if (release)
        {
            AutoInvoiceClaimedAt = null;
            AutoInvoiceAmount = null;
        }
    }
}

public sealed partial class ChannelOrderSettings
{
    /// <summary>MKT-00p2: pausa geral da emissão sem clique (todas as contas da empresa), imediata. Retomar pede o mesmo que autorizar.</summary>
    public DateTimeOffset? AutoInvoicePausedAt { get; private set; }

    public Guid? AutoInvoicePausedBy { get; private set; }

    public bool PauseAutoInvoice(Guid by, DateTimeOffset at)
    {
        if (AutoInvoicePausedAt is not null)
        {
            return false;
        }

        AutoInvoicePausedAt = at;
        AutoInvoicePausedBy = by;
        UpdatedBy = by;
        UpdatedAt = at;
        return true;
    }

    public bool ResumeAutoInvoice(Guid by, DateTimeOffset at)
    {
        if (AutoInvoicePausedAt is null)
        {
            return false;
        }

        AutoInvoicePausedAt = null;
        AutoInvoicePausedBy = null;
        UpdatedBy = by;
        UpdatedAt = at;
        return true;
    }
}
