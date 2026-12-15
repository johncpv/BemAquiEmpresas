using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Parâmetros do Finance (ADR 0016 adendo M6, FIN-01): limites de desconto, cancelamento e data retroativa. O seed grava os
/// padrões sem sobrescrever; Configurações → Parâmetros edita com <c>settings.edit</c>, com auditoria.
/// </summary>
public sealed class FinanceParametersService(IFinanceDb db, IPermissionChecker permissions, IUserDirectory users, ICurrentUser currentUser, INotificationService notifications, IStepUpTwoFactor stepUp, TimeProvider clock)
    : IFinanceParameters
{
    public const string DiscountPct = "finance.discount_approval_pct";
    public const string DiscountAmount = "finance.discount_approval_amount";
    public const string CancelAmount = "finance.cancel_approval_amount";
    public const string BackdateDays = "finance.backdate_days";
    public const string OwnerCanApproveOwn = "finance.owner_can_approve_own";
    public const string PaymentTolerance = "finance.payment_tolerance";
    public const string TransferNotifyAmount = "finance.transfer_notify_amount";
    public const string AdjustedDefaultThreshold = "finance.adjusted_default_threshold_pct";
    public const string OfxBankEntryCap = "finance.ofx_bank_entry_cap";
    public const string ReconciliationSelfConfirm = "finance.reconciliation_self_confirm";
    public const string ReconciliationSelfConfirmCap = "finance.reconciliation_self_confirm_cap";
    public const string ReconciliationSelfConfirmDailyCap = "finance.reconciliation_self_confirm_daily_cap";
    public const string PartnerDailySettlements = "finance.partner_daily_settlements";
    public const string PartnerDailySettledAmount = "finance.partner_daily_settled_amount";
    public const string PartnerLimitDefaultCount = "finance.partner_limit_default_count";
    public const string PartnerLimitDefaultDailyAmount = "finance.partner_limit_default_daily_amount";
    public const string PartnerLimitDefaultSingleAmount = "finance.partner_limit_default_single_amount";

    /// <summary>FIN-10a CA 17: o modo mudou desde que a tela abriu, ou outra gravação ganhou a corrida.</summary>
    public const string ChangedCode = "parameters_changed";
    public const string ChangedMessage = "Outra pessoa mudou os parâmetros. Recarregue e tente de novo.";
    public const string TwoFactorRequiredCode = "two_factor_required";
    public const string TwoFactorInvalidCode = "two_factor_invalid";
    public const string OnlyOwnerMessage = "Só o Proprietário muda esta regra.";
    public const string EnrollMessage = "Para continuar, ative a verificação em duas etapas.";
    public const string CodeMissingMessage = "Confirme com o código do autenticador.";
    public const string CodeInvalidMessage = "Código inválido ou já usado. Peça um novo.";
    public const string SelfApprovalQuestion = "Quem solicitou a ordem pode aprová-la?";
    public const string SelfConfirmQuestion = "Quem importou o extrato pode confirmar a conciliação dele?";

    /// <summary>Padrões aprovados pelo PO (D8): 5,00%, R$ 500,00, R$ 1.000,00 e 7 dias.</summary>
    public static readonly IReadOnlyDictionary<string, decimal> Defaults = new Dictionary<string, decimal>(StringComparer.Ordinal)
    {
        [DiscountPct] = 5m,
        [DiscountAmount] = 500m,
        [CancelAmount] = 1000m,
        [BackdateDays] = 7m,
        [OwnerCanApproveOwn] = 0m,
        [PaymentTolerance] = 0m,
        [TransferNotifyAmount] = 10_000m,
        [AdjustedDefaultThreshold] = 20m, // FIN-07 CA 3 e 15
        [OfxBankEntryCap] = 500m, // BNK-03b CA 6: lançar sem OP a partir de linha de OFX acima disto exige finance.approve
        [ReconciliationSelfConfirm] = 0m, // FIN-10b CA 1: desligado em todos os tenants (opt-in do Proprietário, com o código do autenticador)
        [ReconciliationSelfConfirmCap] = 1000m, // FIN-10b: valor máximo do par que quem importou pode confirmar (até R$ 10.000,00)
        [ReconciliationSelfConfirmDailyCap] = 5000m, // FIN-10b: quanto cada usuário pode autoconfirmar por dia (5 vezes o máximo por par)
        [PartnerDailySettlements] = 10m, // INT-08b (revisão de segurança, M1b): acima disto de baixas do aplicativo no dia, o Proprietário é avisado
        [PartnerDailySettledAmount] = 50_000m, // INT-08b (M1b): acima disto recebido pelo aplicativo no dia, o Proprietário é avisado
        [PartnerLimitDefaultCount] = 10m, // INT-18 D8: teto inicial do aplicativo novo, baixas por dia
        [PartnerLimitDefaultDailyAmount] = 20_000m, // INT-18 D8: teto inicial, valor total por dia
        [PartnerLimitDefaultSingleAmount] = 5_000m, // INT-18 D8: teto inicial, valor máximo de uma baixa
    };

    /// <summary>Um parâmetro pela chave, com o padrão quando o tenant ainda não o tem gravado (parâmetros sem campo na tela).</summary>
    public static async Task<decimal> ValueAsync(IFinanceDb db, string key, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var stored = await db.FinanceParameters.AsNoTracking().Where(p => p.Key == key).Select(p => (decimal?)p.Value).FirstOrDefaultAsync(cancellationToken);
        return stored ?? Defaults[key];
    }

    public async Task<FinanceLimits> LimitsAsync(CancellationToken cancellationToken = default)
    {
        var keys = Defaults.Keys.ToList();
        var values = await db.FinanceParameters.AsNoTracking().Where(p => keys.Contains(p.Key)).ToDictionaryAsync(p => p.Key, p => p.Value, cancellationToken);
        decimal Get(string key) => values.TryGetValue(key, out var v) ? v : Defaults[key];
        var mode = PaymentOrderRules.ModeOf(Get(OwnerCanApproveOwn));
        return new FinanceLimits(Get(DiscountPct), Get(DiscountAmount), Get(CancelAmount), (int)Get(BackdateDays), mode != SelfApprovalMode.Never, Get(PaymentTolerance), Get(TransferNotifyAmount),
            Get(AdjustedDefaultThreshold), Get(OfxBankEntryCap), mode, PaymentOrderRules.ModeOf(Get(ReconciliationSelfConfirm)), Get(ReconciliationSelfConfirmCap),
            Get(ReconciliationSelfConfirmDailyCap));
    }

    public async Task<Result<FinanceLimits>> UpdateAsync(FinanceLimitsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!await permissions.HasPermissionAsync("settings", "edit", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Você não tem acesso a esta funcionalidade. Fale com o administrador.");
        }

        if (input.DiscountApprovalPct is < 0 or > 100)
        {
            return ReceivableService.Invalid("discountApprovalPct", "Informe um percentual entre 0 e 100.");
        }

        if (input.DiscountApprovalAmount < 0 || input.CancelApprovalAmount < 0)
        {
            return ReceivableService.Invalid(input.DiscountApprovalAmount < 0 ? "discountApprovalAmount" : "cancelApprovalAmount", "Informe um valor maior ou igual a zero.");
        }

        if (input.PaymentTolerance is < 0 or > 1000)
        {
            return ReceivableService.Invalid("paymentTolerance", "Informe uma tolerância de R$ 0,00 a R$ 1.000,00.");
        }

        if (input.TransferNotifyAmount < 0)
        {
            return ReceivableService.Invalid("transferNotifyAmount", "Informe um valor maior ou igual a zero.");
        }

        if (input.AdjustedDefaultThresholdPct is < 0 or > 100)
        {
            return ReceivableService.Invalid("adjustedDefaultThresholdPct", "Informe um limite de inadimplência entre 0,00% e 100,00%.");
        }

        if (input.OfxBankEntryCap is < 0)
        {
            return ReceivableService.Invalid("ofxBankEntryCap", "Informe um valor maior ou igual a zero.");
        }

        if (input.BackdateDays is < 0 or > 365)
        {
            return ReceivableService.Invalid("backdateDays", "Informe de 0 a 365 dias.");
        }

        if (input.SelfApprovalMode is { } asked && !Enum.IsDefined(asked))
        {
            return ReceivableService.Invalid("selfApprovalMode", "Escolha uma das opções.");
        }

        if (input.ReconciliationSelfConfirm is { } askedConfirm && !Enum.IsDefined(askedConfirm))
        {
            return ReceivableService.Invalid("reconciliationSelfConfirm", "Escolha uma das opções.");
        }

        if (input.ReconciliationSelfConfirmCap is < 0 or > SelfConfirmRules.MaxCap)
        {
            return ReceivableService.Invalid("reconciliationSelfConfirmCap", $"Informe um valor de R$ 0,00 a {ReceivableService.Money(SelfConfirmRules.MaxCap)}.");
        }

        if (input.ReconciliationSelfConfirmDailyCap is < 0 or > SelfConfirmRules.MaxDailyCap)
        {
            return ReceivableService.Invalid("reconciliationSelfConfirmDailyCap", $"Informe um valor de R$ 0,00 a {ReceivableService.Money(SelfConfirmRules.MaxDailyCap)}.");
        }

        var before = await LimitsAsync(cancellationToken);
        var mode = PaymentOrderRules.ResolveMode(before.SelfApprovalMode, input.SelfApprovalMode, input.OwnerCanApproveOwn);
        var modeChanged = mode != before.SelfApprovalMode;
        // FIN-10b: a autoconfirmação da conciliação (modo e valor máximo) muda pelas mesmas regras (Proprietário, código, modo visto).
        var confirmMode = input.ReconciliationSelfConfirm ?? before.ReconciliationSelfConfirm;
        var confirmCap = Math.Round(input.ReconciliationSelfConfirmCap ?? before.ReconciliationSelfConfirmCap, 2, MidpointRounding.AwayFromZero);
        var confirmDailyCap = Math.Round(input.ReconciliationSelfConfirmDailyCap ?? before.ReconciliationSelfConfirmDailyCap, 2, MidpointRounding.AwayFromZero);
        var confirmChanged = confirmMode != before.ReconciliationSelfConfirm || confirmCap != before.ReconciliationSelfConfirmCap
            || confirmDailyCap != before.ReconciliationSelfConfirmDailyCap;
        if ((modeChanged || confirmChanged) && await ModeChangeErrorAsync(input, before, modeChanged, confirmChanged, cancellationToken) is { } refused)
        {
            return refused;
        }

        var values = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            [DiscountPct] = Math.Round(input.DiscountApprovalPct, 4),
            [DiscountAmount] = Math.Round(input.DiscountApprovalAmount, 2),
            [CancelAmount] = Math.Round(input.CancelApprovalAmount, 2),
            [BackdateDays] = input.BackdateDays,
            [PaymentTolerance] = Math.Round(input.PaymentTolerance, 2),
            [TransferNotifyAmount] = Math.Round(input.TransferNotifyAmount, 2),
        };
        // FIN-07 CA 15: sem o campo (telas antigas), o limite do ajustado fica como está.
        values[AdjustedDefaultThreshold] = Math.Round(input.AdjustedDefaultThresholdPct ?? before.AdjustedDefaultThresholdPct, 2, MidpointRounding.AwayFromZero);
        // BNK-03b CA 6: teto do lançamento sem OP a partir de linha de OFX; sem o campo, fica como está.
        values[OfxBankEntryCap] = Math.Round(input.OfxBankEntryCap ?? before.OfxBankEntryCap, 2, MidpointRounding.AwayFromZero);
        // Achado M3: as regras que só o Proprietário muda (com o código) entram só quando mudaram; assim quem salva os outros limites nunca
        // reescreve o modo ou os valores máximos, nem com o valor que leu antes de o Proprietário trocar (corrida).
        if (modeChanged)
        {
            values[OwnerCanApproveOwn] = (int)mode;
        }

        if (confirmChanged)
        {
            values[ReconciliationSelfConfirm] = (int)confirmMode;
            values[ReconciliationSelfConfirmCap] = confirmCap;
            values[ReconciliationSelfConfirmDailyCap] = confirmDailyCap;
        }

        var existing = await db.FinanceParameters.Where(p => values.Keys.Contains(p.Key)).ToDictionaryAsync(p => p.Key, cancellationToken);
        // FIN-10a CA 17: a linha rastreada (com o xmin de agora) ainda tem o modo lido antes; se outra troca entrou no meio, 409.
        if ((modeChanged && existing.TryGetValue(OwnerCanApproveOwn, out var tracked) && PaymentOrderRules.ModeOf(tracked.Value) != before.SelfApprovalMode)
            || (confirmChanged && existing.TryGetValue(ReconciliationSelfConfirm, out var trackedConfirm) && PaymentOrderRules.ModeOf(trackedConfirm.Value) != before.ReconciliationSelfConfirm)
            || (confirmChanged && existing.TryGetValue(ReconciliationSelfConfirmCap, out var trackedCap) && trackedCap.Value != before.ReconciliationSelfConfirmCap)
            || (confirmChanged && existing.TryGetValue(ReconciliationSelfConfirmDailyCap, out var trackedDaily) && trackedDaily.Value != before.ReconciliationSelfConfirmDailyCap))
        {
            db.ChangeTracker.Clear();
            return Error.Conflict(ChangedCode, ChangedMessage);
        }

        foreach (var (key, value) in values)
        {
            if (existing.TryGetValue(key, out var parameter))
            {
                if (parameter.Value != value)
                {
                    parameter.Value = value;
                    parameter.UpdatedAt = clock.GetUtcNow();
                }
            }
            else
            {
                db.FinanceParameters.Add(new FinanceParameter { Key = key, Value = value, UpdatedAt = clock.GetUtcNow() });
            }
        }

        if (modeChanged || confirmChanged)
        {
            // FIN-10a CA 16 e FIN-10b CA 3: os outros Proprietários são avisados no mesmo SaveChanges da troca; a auditoria (antes/depois)
            // vem do interceptor e grava mesmo sem ninguém a avisar.
            var me = currentUser.UserId;
            var who = me is { } id ? await users.DisplayNameAsync(id, cancellationToken) ?? "Um usuário" : "O sistema";
            var titles = new List<string>();
            if (modeChanged)
            {
                titles.Add($"{who} mudou \"{SelfApprovalQuestion}\" de {Label(before.SelfApprovalMode)} para {Label(mode)}.");
            }

            if (confirmChanged)
            {
                titles.Add($"{who} mudou \"{SelfConfirmQuestion}\" de {ConfirmLabel(before.ReconciliationSelfConfirm, before.ReconciliationSelfConfirmCap, before.ReconciliationSelfConfirmDailyCap)} para {ConfirmLabel(confirmMode, confirmCap, confirmDailyCap)}.");
            }

            foreach (var owner in (await users.OwnerIdsAsync(cancellationToken)).Where(o => o != me))
            {
                foreach (var title in titles)
                {
                    notifications.Notify(owner, "finance.parameters", title, "/app/configuracoes/parametros");
                }
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear(); // nada da troca recusada (nem o aviso) fica para outra gravação do escopo
            return Error.Conflict(ChangedCode, ChangedMessage);
        }

        return await LimitsAsync(cancellationToken);
    }

    /// <summary>Rótulo do modo na tela, no aviso e na ajuda (FIN-10a CA 3 e 16).</summary>
    public static string Label(SelfApprovalMode mode) => mode switch
    {
        SelfApprovalMode.OwnerOnly => "Só o Proprietário",
        SelfApprovalMode.AnyApprover => "Qualquer aprovador (só no 1º nível)",
        _ => "Nunca",
    };

    /// <summary>Rótulo da autoconfirmação da conciliação no aviso (FIN-10b CA 3): o modo e, ligado, os valores máximos por par e por dia.</summary>
    public static string ConfirmLabel(SelfApprovalMode mode, decimal cap, decimal dailyCap) => mode switch
    {
        SelfApprovalMode.OwnerOnly => $"Só o Proprietário (até {ReceivableService.Money(cap)} por par e {ReceivableService.Money(dailyCap)} por dia)",
        SelfApprovalMode.AnyApprover => $"Qualquer aprovador (até {ReceivableService.Money(cap)} por par e {ReceivableService.Money(dailyCap)} por dia)",
        _ => "Nunca",
    };

    /// <summary>
    /// Trocar o modo (FIN-10a CA 13, 14 e 17; FIN-10b CA 3), nesta ordem: é do Proprietário; o modo visto ainda é o gravado; tem 2FA ativo;
    /// mandou o código; o código vale e não foi usado (uso único, sem a janela do "2FA recente"; um código só para as duas regras).
    /// </summary>
    private async Task<Error?> ModeChangeErrorAsync(FinanceLimitsInput input, FinanceLimits stored, bool modeChanged, bool confirmChanged, CancellationToken ct)
    {
        if (currentUser.UserId is not { } me || !(await users.OwnerIdsAsync(ct)).Contains(me))
        {
            return Error.Forbidden(Error.Codes.Forbidden, OnlyOwnerMessage);
        }

        if ((modeChanged && input.SelfApprovalModeSeen is { } seen && seen != stored.SelfApprovalMode)
            || (confirmChanged && input.ReconciliationSelfConfirmSeen is { } seenConfirm && seenConfirm != stored.ReconciliationSelfConfirm))
        {
            return Error.Conflict(ChangedCode, ChangedMessage);
        }

        if (!await stepUp.IsEnrolledAsync(me, ct))
        {
            return Error.Forbidden(TwoFactorRequiredCode, EnrollMessage) with { Data = new Dictionary<string, object?> { ["enrolled"] = false } };
        }

        if (string.IsNullOrWhiteSpace(input.Code))
        {
            return Error.Forbidden(TwoFactorRequiredCode, CodeMissingMessage) with { Data = new Dictionary<string, object?> { ["enrolled"] = true } };
        }

        return await stepUp.VerifyAsync(me, input.Code, ct) ? null : Error.Forbidden(TwoFactorInvalidCode, CodeInvalidMessage);
    }
}
