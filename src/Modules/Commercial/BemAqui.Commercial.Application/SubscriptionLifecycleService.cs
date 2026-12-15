using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Ciclo de vida da assinatura (REC-01e): suspender e retomar, regra de sugestão por atraso, cancelar com aviso prévio e multa de fidelidade, desfazer, e
/// trocar de plano (aditivo "Assinatura", em <c>SubscriptionLifecycleService.Plan.cs</c>). Toda rota confere o contrato e a assinatura (outro = 404) e a
/// versão (409). Cada escrita roda numa transação com a trava da assinatura (<see cref="SubscriptionLocks"/>), a mesma que o job de cobrança toma por título,
/// e relê a assinatura depois da trava. Os títulos são do Finance, pelo <see cref="ISubscriptionCharges"/>, na mesma transação e sem chamar o Inter.
/// </summary>
public sealed partial class SubscriptionLifecycleService(
    ICommercialDb db, ISubscriptionCharges charges, IOverdueReader overdue, ISubscriptionBillingCalendar calendar, IItems items, IPermissionChecker permissions,
    IFinanceParameters financeParameters, ICurrentUser currentUser, IUserDirectory users, INotificationService notifications, IEventPublisher events, AuditOrigin origin, MilestoneStages stages, TimeProvider clock)
{
    public const string TypedRequiredCode = "subscription_typed_confirmation";
    public const string FeeChangedCode = "subscription_fee_changed";
    public const string WaiverForbiddenCode = "fee_waiver_requires_approval";
    public const string RevenueMissingCode = "subscription_revenue_missing";
    public const string FeeWaivedLabel = "Multa dispensada";
    public const string ChangePendingType = "subscriptions.change_pending";

    /// <summary>Aviso ao Proprietário (revisão A2 e M3): títulos cancelados pelo ciclo de vida e multa dispensada ou reduzida.</summary>
    public const string OwnerAlertType = "subscriptions.owner_alert";

    /// <summary>Revisão A2: acima do limite de cancelamento da FIN-01, só com <c>finance.approve</c>.</summary>
    public const string CancelApprovalCode = "cancel_requires_approval";

    /// <summary>Revisão A2: título vencido só é cancelado pelo ciclo de vida com <c>finance.approve</c>.</summary>
    public const string OverdueApprovalCode = "subscription_overdue_requires_approval";

    /// <summary>Revisão A2: sem <c>subscriptions.approve</c>, a data do pedido vai de 3 dias atrás até hoje.</summary>
    public const int RequestedOnBackDays = 3;

    private DateOnly Today => BusinessTime.Today(clock);

    public static string Month(DateOnly competence) => competence.ToString("MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>Suspender (CA 3, <c>subscriptions.edit</c> + 2FA): para a geração; os títulos já gerados seguem abertos e voltam na resposta.</summary>
    public async Task<Result<SubscriptionActionResult>> SuspendAsync(Guid contractId, Guid id, SuspendSubscriptionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ReasonError(input.Reason, "Informe o motivo da suspensão") is { } invalid)
        {
            return invalid;
        }

        var locked = await LockAsync(contractId, id, input.Version, cancellationToken);
        if (locked.IsFailure)
        {
            return locked.Error!;
        }

        var (transaction, s) = locked.Value;
        await using (transaction)
        {
            if (!SubscriptionLifecycleRules.CanSuspend(s.Status))
            {
                return Error.Conflict("subscription_not_active", "Só a assinatura ativa é suspensa.");
            }

            var now = clock.GetUtcNow();
            var reason = input.Reason!.Trim();
            db.SubscriptionChanges.Add(SubscriptionChange.Applied(s, SubscriptionChangeKind.Suspend, Today, reason, currentUser.UserId, now));
            s.Suspend(reason, now);
            events.Publish(new SubscriptionSuspended(s.Id, s.ContractId, Today));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var open = await charges.OpenChargesAsync(s.Id, cancellationToken);
        var message = open.Count == 0 ? "Suspensa. Nenhuma mensalidade nova será gerada até a retomada."
            : $"Suspensa. {open.Count} {(open.Count == 1 ? "título já gerado segue" : "títulos já gerados seguem")} em aberto ({SubscriptionTexts.Money(open.Sum(c => c.Balance))}): cancele pelo Financeiro se não for cobrar.";
        return await ActionAsync(s, message, open, [], null, cancellationToken);
    }

    /// <summary>Retomar (CA 3, <c>subscriptions.edit</c> + 2FA): volta a <c>Active</c>; a cobrança recomeça na competência seguinte ao dia, sem retroativo.</summary>
    public async Task<Result<SubscriptionActionResult>> ResumeAsync(Guid contractId, Guid id, ResumeSubscriptionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var locked = await LockAsync(contractId, id, input.Version, cancellationToken);
        if (locked.IsFailure)
        {
            return locked.Error!;
        }

        var (transaction, s) = locked.Value;
        DateOnly floor;
        await using (transaction)
        {
            if (!SubscriptionLifecycleRules.CanResume(s.Status))
            {
                return Error.Conflict("subscription_not_suspended", "Só a assinatura suspensa é retomada.");
            }

            floor = SubscriptionLifecycleRules.ResumeFloor(Today, s.DueDay);
            db.SubscriptionChanges.Add(SubscriptionChange.Applied(s, SubscriptionChangeKind.Resume, Today, null, currentUser.UserId, clock.GetUtcNow()));
            s.Resume(floor);
            events.Publish(new SubscriptionResumed(s.Id, s.ContractId, s.BillingStartCompetence ?? floor));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return await ActionAsync(s, $"Retomada. A cobrança volta na competência {Month(s.BillingStartCompetence ?? floor)} (os meses suspensos não são cobrados).", [], [], null,
            cancellationToken);
    }

    /// <summary>Regra "Suspender por inadimplência" (CA 4, <c>subscriptions.edit</c>): só sugere a suspensão; dias de 5 a 90.</summary>
    public async Task<Result<ContractSubscriptionView>> SetOverdueRuleAsync(Guid contractId, Guid id, OverdueRuleInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.SuspendAfterDays is < SubscriptionLifecycleRules.MinOverdueDays or > SubscriptionLifecycleRules.MaxOverdueDays)
        {
            var message = $"Os dias de atraso vão de {SubscriptionLifecycleRules.MinOverdueDays} a {SubscriptionLifecycleRules.MaxOverdueDays}.";
            return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["suspendAfterDays"] = [message] });
        }

        var s = await db.ContractSubscriptions.FirstOrDefaultAsync(x => x.Id == id && x.ContractId == contractId, cancellationToken);
        if (s is null)
        {
            return NotFound();
        }

        if (s.Version != input.Version)
        {
            return Stale();
        }

        db.Entry(s).Property(x => x.Version).OriginalValue = input.Version;
        var text = input.SuspendOnOverdue ? $"Sugerir a suspensão com {input.SuspendAfterDays} dias de atraso" : "Sem sugestão de suspensão por atraso";
        db.SubscriptionChanges.Add(SubscriptionChange.Applied(s, SubscriptionChangeKind.OverdueRule, Today, text, currentUser.UserId, clock.GetUtcNow()));
        s.ConfigureOverdue(input.SuspendOnOverdue, input.SuspendAfterDays);
        await db.SaveChangesAsync(cancellationToken);
        return await ViewAsync(s, cancellationToken);
    }

    /// <summary>Prévia do cancelamento (CA 5 e 7, <c>subscriptions.cancel</c>): nada é gravado.</summary>
    public async Task<Result<SubscriptionCancelPreview>> PreviewCancelAsync(Guid contractId, Guid id, CancelPreviewInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var s = await db.ContractSubscriptions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.ContractId == contractId, cancellationToken);
        if (s is null)
        {
            return NotFound();
        }

        if (!SubscriptionLifecycleRules.CanCancel(s.Status))
        {
            return Error.Conflict("subscription_not_cancellable", "Esta assinatura já está cancelada ou encerrada.");
        }

        var requested = await RequestedOnAsync(input.RequestedOn, s, cancellationToken);
        if (requested.IsFailure)
        {
            return requested.Error!;
        }

        var terms = await TermsAsync(s, requested.Value, cancellationToken);
        IReadOnlyList<SubscriptionChargeInfo> after = s.StartedOn is null ? [] : await charges.ChargesAfterAsync(s.Id, terms.LastBilledCompetence, cancellationToken);
        var hasRevenue = terms.Fee <= 0 || await charges.RevenueAccountAsync(cancellationToken) is not null;
        var canWaive = await permissions.HasPermissionAsync("subscriptions", "approve", cancellationToken);
        var sees = await permissions.HasPermissionAsync("finance", "view", cancellationToken);
        List<SubscriptionChargeInfo> toCancel = [.. after.Where(c => c.Blocker is null)];
        List<SubscriptionChargeInfo> kept = [.. after.Where(c => c.Blocker is not null)];
        var overdueCharges = toCancel.Where(c => IsOverdue(c, Today)).ToList();
        var blocked = await FinanceGateAsync(toCancel, cancellationToken) is not null;
        return new SubscriptionCancelPreview(requested.Value, requested.Value.AddDays(s.NoticeDays), s.NoticeDays, terms.LastBilledCompetence, terms.EndsOn,
            terms.RemainingFidelityMonths, terms.MonthlyAmount, terms.FeePct, terms.Fee, Today.AddDays(SubscriptionLifecycleRules.FeeDueDays),
            sees ? toCancel : [], sees ? kept : [], canWaive, hasRevenue, CancelSummary(s, terms), toCancel.Count, toCancel.Sum(c => c.Balance), kept.Count,
            kept.Sum(c => c.Amount), overdueCharges.Count, overdueCharges.Sum(c => c.Balance), blocked, sees);
    }

    /// <summary>
    /// Cancelar (CA 5 a 8, <c>subscriptions.cancel</c> + 2FA + <c>Idempotency-Key</c> + versão + "CANCELAR"). Na mesma transação e com a trava: a assinatura
    /// vai a <c>Cancelled</c> com o fim, os títulos posteriores sem baixa são cancelados (FIN-01, boleto pela BNK-01b), a multa vira um título
    /// <c>Fee</c> e sai o <see cref="SubscriptionCancelled"/>. Dispensar ou reduzir a multa exige <c>subscriptions.approve</c> e motivo.
    /// </summary>
    public async Task<Result<SubscriptionActionResult>> CancelAsync(Guid contractId, Guid id, CancelSubscriptionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ReasonError(input.Reason, "Informe o motivo do cancelamento") is { } invalid)
        {
            return invalid;
        }

        if (!string.Equals(input.Confirmation?.Trim(), SubscriptionLifecycleRules.CancelTyped, StringComparison.Ordinal))
        {
            const string message = "Digite CANCELAR para confirmar.";
            return Error.Validation(TypedRequiredCode, message, new Dictionary<string, string[]> { ["confirmation"] = [message] });
        }

        // A conta de receita é resolvida antes da transação (na primeira vez ela é criada numa transação própria).
        var revenue = await charges.RevenueAccountAsync(cancellationToken);
        var locked = await LockAsync(contractId, id, input.Version, cancellationToken);
        if (locked.IsFailure)
        {
            return locked.Error!;
        }

        var (transaction, s) = locked.Value;
        IReadOnlyList<SubscriptionChargeInfo> kept;
        Guid? feeReceivable = null;
        decimal fee;
        CancellationTerms terms;
        await using (transaction)
        {
            if (!SubscriptionLifecycleRules.CanCancel(s.Status))
            {
                return Error.Conflict("subscription_not_cancellable", "Esta assinatura já está cancelada ou encerrada.");
            }

            var requested = await RequestedOnAsync(input.RequestedOn, s, cancellationToken);
            if (requested.IsFailure)
            {
                return requested.Error!;
            }

            terms = await TermsAsync(s, requested.Value, cancellationToken);
            if (terms.Fee != input.ExpectedFee)
            {
                return Error.Conflict(FeeChangedCode, $"A multa mudou para {SubscriptionTexts.Money(terms.Fee)} desde a prévia. Nada foi gravado: confira e confirme de novo.");
            }

            var feeCheck = await FeeAsync(terms.Fee, input.FeeAmount, input.FeeReason, cancellationToken);
            if (feeCheck.IsFailure)
            {
                return feeCheck.Error!;
            }

            fee = feeCheck.Value;
            if (fee > 0 && revenue is null)
            {
                return Error.Conflict(RevenueMissingCode, "Falta a conta de receita das assinaturas: escolha em Financeiro → Cobranças de assinaturas e cancele de novo.");
            }

            if (fee > 0 && await charges.HasExtraAsync(s.Id, terms.LastBilledCompetence, true, cancellationToken))
            {
                return Error.Conflict("subscription_fee_exists",
                    $"Já houve uma multa desta assinatura para {Month(terms.LastBilledCompetence)} (cancelamento desfeito). Dispense a multa aqui e, se for cobrar, lance o título pelo Financeiro.");
            }

            var now = clock.GetUtcNow();
            var me = currentUser.UserId;
            var reason = input.Reason!.Trim();
            IReadOnlyList<SubscriptionChargeInfo> after = s.StartedOn is null ? [] : await charges.ChargesAfterAsync(s.Id, terms.LastBilledCompetence, cancellationToken);
            kept = [.. after.Where(c => c.Blocker is not null)];

            // Revisão A2: o mesmo limite da FIN-01 sobre a soma dos saldos; vencido só com finance.approve.
            if (await FinanceGateAsync([.. after.Where(c => c.Blocker is null)], cancellationToken) is { } gate)
            {
                return gate;
            }

            IReadOnlyList<SubscriptionChargeInfo> cancelled = s.StartedOn is null ? [] : await charges.CancelAfterAsync(s.Id, terms.LastBilledCompetence, "Assinatura cancelada: " + reason, cancellationToken);
            var who = await WhoAsync(cancellationToken);
            if (cancelled.Count > 0)
            {
                await NotifyOwnersAsync(s,
                    $"Assinatura {Short(s.PlanName)} cancelada por {who}: {cancelled.Count} {(cancelled.Count == 1 ? "título cancelado" : "títulos cancelados")} ({SubscriptionTexts.Money(cancelled.Sum(c => c.Balance))})",
                    cancellationToken);
            }
            db.SubscriptionChanges.Add(SubscriptionChange.Applied(s, SubscriptionChangeKind.Cancel, requested.Value, reason, me, now, terms.EndsOn, terms.Fee, fee, cancelled.Count));
            if (fee < terms.Fee)
            {
                // CA 6: "Multa dispensada" no histórico e na auditoria, com quem e o motivo.
                origin.Label = FeeWaivedLabel + (origin.Label is null ? string.Empty : " · " + origin.Label);
                db.SubscriptionChanges.Add(SubscriptionChange.Applied(s, SubscriptionChangeKind.FeeWaived, requested.Value, input.FeeReason!.Trim(), me, now, null, terms.Fee, fee));

                // Revisão M3: o Proprietário fica sabendo da dispensa ou da redução.
                await NotifyOwnersAsync(s, $"Multa da assinatura {Short(s.PlanName)} {(fee == 0 ? "dispensada" : "reduzida")} por {who}: "
                    + $"{SubscriptionTexts.Money(terms.Fee)} → {SubscriptionTexts.Money(fee)}", cancellationToken);
            }

            s.Cancel(requested.Value, terms.EndsOn, reason, fee, fee < terms.Fee ? me : null, me, now);
            if (fee > 0)
            {
                var issued = await charges.IssueExtraAsync(new SubscriptionExtraCharge(s.Id, s.PartyId, terms.LastBilledCompetence, true, fee,
                    Today.AddDays(SubscriptionLifecycleRules.FeeDueDays), "Multa por rescisão antecipada " + s.PlanName, revenue!.Value), cancellationToken);
                if (issued.IsFailure)
                {
                    return issued.Error!;
                }

                feeReceivable = issued.Value;
            }

            events.Publish(new SubscriptionCancelled(s.Id, s.ContractId, terms.EndsOn, fee));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var text = s.StartedOn is null ? "Cancelada. A assinatura ainda não tinha começado: nada a cobrar."
            : $"Cancelada. Última mensalidade: {Month(terms.LastBilledCompetence)}; fim em {terms.EndsOn:dd/MM/yyyy}."
              + (fee > 0 ? $" Multa de {SubscriptionTexts.Money(fee)} gerada, vencimento em {SubscriptionLifecycleRules.FeeDueDays} dias." : " Sem multa.")
              + (kept.Count > 0 ? $" {kept.Count} título(s) com baixa ficaram: fale com o financeiro." : string.Empty);
        return await ActionAsync(s, text, [], kept, feeReceivable, cancellationToken);
    }

    /// <summary>
    /// Desfazer o cancelamento (CA 9, <c>subscriptions.approve</c> + 2FA): até o dia do fim e com a multa sem baixa (o título dela é cancelado). Se o cancelamento
    /// cancelou mensalidades, não desfaz (elas não voltam sozinhas): cria-se assinatura nova.
    /// </summary>
    public async Task<Result<SubscriptionActionResult>> UndoCancelAsync(Guid contractId, Guid id, UndoCancelInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var locked = await LockAsync(contractId, id, input.Version, cancellationToken);
        if (locked.IsFailure)
        {
            return locked.Error!;
        }

        var (transaction, s) = locked.Value;
        await using (transaction)
        {
            if (!SubscriptionLifecycleRules.CanUndoCancel(s, Today))
            {
                return Error.Conflict("subscription_undo_closed", "Só dá para desfazer o cancelamento feito aqui e até o dia do fim. Depois, crie uma assinatura nova.");
            }

            var cancel = await db.SubscriptionChanges.AsNoTracking().Where(c => c.SubscriptionId == s.Id && c.Kind == SubscriptionChangeKind.Cancel)
                .OrderByDescending(c => c.CreatedAt).FirstAsync(cancellationToken);
            if (cancel.CancelledCharges is > 0)
            {
                return Error.Conflict("subscription_undo_charges_cancelled",
                    "O cancelamento cancelou mensalidades já geradas: elas não voltam sozinhas. Crie uma assinatura nova ou lance os títulos pelo Financeiro.");
            }

            var endsOn = s.EndsOn!.Value;
            if (s.FeeAmount is > 0)
            {
                var feeCancelled = await charges.CancelFeeAsync(s.Id, SubscriptionLifecycleRules.MonthOf(endsOn), "Cancelamento da assinatura desfeito", cancellationToken);
                if (feeCancelled.IsFailure)
                {
                    return feeCancelled.Error!;
                }
            }

            db.SubscriptionChanges.Add(SubscriptionChange.Applied(s, SubscriptionChangeKind.CancelUndone, Today, null, currentUser.UserId, clock.GetUtcNow(), cancel.FromEndsOn));
            s.UndoCancel(cancel.FromStatus ?? SubscriptionStatus.Active, cancel.FromEndsOn, cancel.FromBillingStart);
            events.Publish(new SubscriptionCancellationUndone(s.Id, s.ContractId));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return await ActionAsync(s, "Cancelamento desfeito. A assinatura volta a cobrar normalmente.", [], [], null, cancellationToken);
    }

    /// <summary>Histórico da assinatura (<c>subscriptions.view</c>), mais recente primeiro.</summary>
    public async Task<Result<IReadOnlyList<SubscriptionChangeView>>> HistoryAsync(Guid contractId, Guid id, CancellationToken cancellationToken = default)
    {
        var s = await db.ContractSubscriptions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.ContractId == contractId, cancellationToken);
        if (s is null)
        {
            return NotFound();
        }

        var rows = await db.SubscriptionChanges.AsNoTracking().Where(c => c.SubscriptionId == id).OrderByDescending(c => c.CreatedAt).Take(200).ToListAsync(cancellationToken);
        var views = new List<SubscriptionChangeView>(rows.Count);
        foreach (var row in rows)
        {
            views.Add(await ChangeViewAsync(row, s, cancellationToken));
        }

        return views;
    }

    /// <summary>Multa cobrada: a calculada, ou menor (dispensa ou redução) só com <c>subscriptions.approve</c> e motivo.</summary>
    private async Task<Result<decimal>> FeeAsync(decimal computed, decimal? requested, string? reason, CancellationToken ct)
    {
        var fee = requested is { } r ? Math.Round(r, 2, MidpointRounding.AwayFromZero) : computed;
        if (fee < 0 || fee > computed)
        {
            var message = $"A multa cobrada vai de R$ 0,00 até a calculada ({SubscriptionTexts.Money(computed)}).";
            return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["feeAmount"] = [message] });
        }

        if (fee == computed)
        {
            return fee;
        }

        if (!await permissions.HasPermissionAsync("subscriptions", "approve", ct))
        {
            return Error.Forbidden(WaiverForbiddenCode, "Dispensar ou reduzir a multa é de quem aprova assinaturas. Peça a essa pessoa para cancelar, ou cobre a multa inteira.");
        }

        return ReasonError(reason, "Informe o motivo para dispensar ou reduzir a multa", "feeReason") is { } invalid ? invalid : fee;
    }

    /// <summary>
    /// Data do pedido: do início da assinatura até hoje. Revisão A2: sem <c>subscriptions.approve</c>, no máximo <see cref="RequestedOnBackDays"/> dias
    /// atrás (a data retroativa empurra o fim para trás e cancela títulos já vencidos).
    /// </summary>
    private async Task<Result<DateOnly>> RequestedOnAsync(DateOnly? input, ContractSubscription s, CancellationToken ct)
    {
        var requested = input ?? Today;
        var floor = s.StartedOn ?? DateOnly.FromDateTime(s.CreatedAt.UtcDateTime);
        if (requested > Today || requested < floor.AddDays(-1))
        {
            return Invalid("requestedOn", "A data do pedido vai do início da assinatura até hoje.");
        }

        if (requested < Today.AddDays(-RequestedOnBackDays) && !await permissions.HasPermissionAsync("subscriptions", "approve", ct))
        {
            return Invalid("requestedOn", $"A data do pedido vai de {RequestedOnBackDays} dias atrás até hoje. Data mais antiga, só quem aprova assinaturas.");
        }

        return requested;
    }

    /// <summary>Título vencido: competência passada ou vencimento antes de hoje.</summary>
    public static bool IsOverdue(SubscriptionChargeInfo charge, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(charge);
        return charge.Competence < SubscriptionLifecycleRules.MonthOf(today) || charge.DueDate is { } due && due < today;
    }

    /// <summary>
    /// Revisão A2 (regra da FIN-01): cancelar título vencido, ou somar saldos acima de <c>CancelApprovalAmount</c>, exige <c>finance.approve</c>. Nulo = pode.
    /// </summary>
    private async Task<Error?> FinanceGateAsync(List<SubscriptionChargeInfo> toCancel, CancellationToken ct)
    {
        if (toCancel.Count == 0 || await permissions.HasPermissionAsync("finance", "approve", ct))
        {
            return null;
        }

        var overdueCount = toCancel.Count(c => IsOverdue(c, Today));
        if (overdueCount > 0)
        {
            return Error.Forbidden(OverdueApprovalCode,
                $"O cancelamento cancelaria {overdueCount} {(overdueCount == 1 ? "título vencido" : "títulos vencidos")}: só quem aprova em Caixa e pagamentos confirma. Use a data do pedido de hoje ou peça a essa pessoa.");
        }

        var limit = (await financeParameters.LimitsAsync(ct)).CancelApprovalAmount;
        var total = toCancel.Sum(c => c.Balance);
        return total > limit
            ? Error.Forbidden(CancelApprovalCode, $"Os títulos a cancelar somam {SubscriptionTexts.Money(total)}, acima de {SubscriptionTexts.Money(limit)}: só quem aprova em Caixa e pagamentos confirma.")
            : null;
    }

    /// <summary>Aviso ao Proprietário (como a FIN-01), gravado junto com a ação.</summary>
    private async Task NotifyOwnersAsync(ContractSubscription s, string title, CancellationToken ct)
    {
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            notifications.Notify(owner, OwnerAlertType, title, SubscriptionAdjustmentService.Link(s.ContractId));
        }
    }

    private async Task<string> WhoAsync(CancellationToken ct) =>
        currentUser.UserId is { } me ? await users.DisplayNameAsync(me, ct) ?? "um usuário" : "o sistema";

    /// <summary>Resultado da ação; sem <c>finance.view</c> (revisão M5), só a quantidade e o total dos títulos.</summary>
    private async Task<SubscriptionActionResult> ActionAsync(ContractSubscription s, string message, IReadOnlyList<SubscriptionChargeInfo> open,
        IReadOnlyList<SubscriptionChargeInfo> kept, Guid? feeReceivable, CancellationToken ct)
    {
        var sees = await permissions.HasPermissionAsync("finance", "view", ct);
        return new SubscriptionActionResult(await ViewAsync(s, ct), message, sees ? open : [], sees ? kept : [], feeReceivable, open.Count, open.Sum(c => c.Balance), kept.Count,
            kept.Sum(c => c.Amount), sees);
    }

    private async Task<CancellationTerms> TermsAsync(ContractSubscription s, DateOnly requestedOn, CancellationToken ct)
    {
        var monthly = await CurrentAmountAsync(s, ct);
        return SubscriptionLifecycleRules.Cancellation(requestedOn, s.NoticeDays, s.StartedOn, s.FidelityStart, s.FidelityMonths, monthly, s.EarlyCancelFeePct);
    }

    /// <summary>Mensalidade vigente hoje (com reajuste e troca já valendo).</summary>
    private async Task<decimal> CurrentAmountAsync(ContractSubscription s, CancellationToken ct)
    {
        var steps = await SubscriptionPricing.StepsAsync(db, [s.Id], ct);
        return SubscriptionPricing.AmountFor(s.MonthlyAmount, steps.TryGetValue(s.Id, out var x) ? x.Steps : null, SubscriptionLifecycleRules.MonthOf(Today));
    }

    private static string CancelSummary(ContractSubscription s, CancellationTerms t)
    {
        if (s.StartedOn is null)
        {
            return "A assinatura ainda não começou: cancela sem cobrança e sem multa.";
        }

        var fee = t.Fee > 0
            ? $"Multa: {SubscriptionTexts.Money(t.MonthlyAmount)} × {t.RemainingFidelityMonths} {(t.RemainingFidelityMonths == 1 ? "mês" : "meses")} de fidelidade × {t.FeePct.ToString("0.##", CultureInfo.GetCultureInfo("pt-BR"))}% = {SubscriptionTexts.Money(t.Fee)}."
            : t.RemainingFidelityMonths > 0 ? "Sem multa (0% no contrato)." : "Sem multa (fidelidade cumprida).";
        return $"Última mensalidade cobrada: {Month(t.LastBilledCompetence)} (aviso prévio de {s.NoticeDays} dias). {fee}";
    }

    /// <summary>
    /// Abre a transação, toma a trava da assinatura (a mesma do job de cobrança) e lê a assinatura do contrato já travada; versão diferente = 409. Quem
    /// chama descarta a transação.
    /// </summary>
    private async Task<Result<(IDbContextTransaction Transaction, ContractSubscription Subscription)>> LockAsync(Guid contractId, Guid id, uint version, CancellationToken ct)
    {
        if (!await db.ContractSubscriptions.AsNoTracking().AnyAsync(x => x.Id == id && x.ContractId == contractId, ct))
        {
            return NotFound();
        }

        var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock({SubscriptionLocks.KeyOf(id)})) AS l").ToListAsync(ct);
        var s = await db.ContractSubscriptions.FirstAsync(x => x.Id == id && x.ContractId == contractId, ct);
        if (s.ExternalId is not null)
        {
            await transaction.DisposeAsync();
            return ExternalReadOnly();
        }

        if (s.Version != version)
        {
            await transaction.DisposeAsync();
            return Stale();
        }

        db.Entry(s).Property(x => x.Version).OriginalValue = version;
        return (transaction, s);
    }

    /// <summary>Assinatura do aplicativo parceiro (INT-07b): suspender, cancelar e trocar de plano são do aplicativo, não do ERP.</summary>
    internal static Error ExternalReadOnly() =>
        Error.Conflict("external_contract_read_only", "Esta assinatura vem de um aplicativo parceiro e não muda no ERP.");

    private static Error? ReasonError(string? reason, string ask, string field = "reason")
    {
        if (!string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= SubscriptionChange.ReasonInputMaxLength)
        {
            return null;
        }

        var message = $"{ask} (até {SubscriptionChange.ReasonInputMaxLength} caracteres, sem dado pessoal).";
        return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] });
    }

    private static Error NotFound() => Error.NotFound("subscription_not_found", "Assinatura não encontrada neste contrato.");

    private static Error Stale() => Error.Conflict("concurrency_conflict", "A assinatura mudou desde que você abriu. Recarregue.");

    private async Task<ContractSubscriptionView> ViewAsync(ContractSubscription s, CancellationToken ct)
    {
        var kind = await db.Projects.AsNoTracking().Where(p => p.ContractId == s.ContractId).Select(p => (ExecutionKind?)p.ExecutionKind).FirstOrDefaultAsync(ct);
        var fresh = await db.ContractSubscriptions.AsNoTracking().FirstAsync(x => x.Id == s.Id, ct);
        var view = ContractSubscriptionService.View(fresh, kind ?? ExecutionKind.Service, await stages.ForContractAsync(s.ContractId, ct));
        return (await LifecycleAsync([view], [fresh], ct))[0];
    }

    /// <summary>Completa as linhas da aba com o ciclo de vida (versão, vigente, atraso, troca pendente e as ações que cabem hoje).</summary>
    public async Task<IReadOnlyList<ContractSubscriptionView>> LifecycleAsync(IReadOnlyList<ContractSubscriptionView> views, IReadOnlyList<ContractSubscription> rows,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return views;
        }

        var ids = rows.Select(r => r.Id).ToList();
        var today = Today;
        var steps = await SubscriptionPricing.StepsAsync(db, ids, ct);
        var pending = await db.SubscriptionChanges.AsNoTracking().Where(c => ids.Contains(c.SubscriptionId) && c.Status == SubscriptionChangeStatus.Pending)
            .Select(c => new { c.SubscriptionId, c.Id }).ToDictionaryAsync(c => c.SubscriptionId, c => c.Id, ct);
        var late = new Dictionary<Guid, SubscriptionOverdue>();
        foreach (var group in rows.Where(r => r.SuspendOnOverdue && r.Status == SubscriptionStatus.Active).GroupBy(r => r.SuspendAfterDays))
        {
            foreach (var o in await overdue.OverdueAsync(group.Select(r => r.Id).ToList(), today.AddDays(-group.Key), ct))
            {
                late[o.SubscriptionId] = o;
            }
        }

        return views.Select(v =>
        {
            var s = rows.First(r => r.Id == v.Id);
            var current = SubscriptionPricing.AmountFor(s.MonthlyAmount, steps.TryGetValue(s.Id, out var x) ? x.Steps : null, SubscriptionLifecycleRules.MonthOf(today));
            var o = late.GetValueOrDefault(s.Id);
            DateOnly? fidelityUntil = s.FidelityStart is { } f && s.FidelityMonths > 0 ? SubscriptionLifecycleRules.MonthOf(f).AddMonths(s.FidelityMonths).AddDays(-1) : null;
            return v with
            {
                Version = s.Version,
                Lifecycle = new SubscriptionLifecycleView(current, s.EndsOn, s.AutoRenew, s.SuspendedAt, s.SuspendReason, s.CancelRequestedOn, s.CancelReason, s.FeeAmount,
                    s.FeeWaivedBy is not null, s.SuspendOnOverdue, s.SuspendAfterDays, s.FidelityStart, fidelityUntil, o is null ? null : today.DayNumber - o.OldestDueDate.DayNumber,
                    o?.Count ?? 0, pending.TryGetValue(s.Id, out var p) ? p : null, SubscriptionLifecycleRules.CanSuspend(s.Status), SubscriptionLifecycleRules.CanResume(s.Status),
                    SubscriptionLifecycleRules.CanChangePlan(s.Status) && !pending.ContainsKey(s.Id), SubscriptionLifecycleRules.CanCancel(s.Status),
                    SubscriptionLifecycleRules.CanUndoCancel(s, today)),
            };
        }).ToList();
    }
}
