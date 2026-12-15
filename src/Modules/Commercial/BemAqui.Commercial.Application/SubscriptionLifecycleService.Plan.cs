using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class SubscriptionLifecycleService
{
    public const string EffectiveChangedCode = "subscription_change_effective_changed";
    public const string ChangePendingCode = "subscription_change_pending";
    public const string SelfApprovalCode = "subscription_change_self_approval";

    /// <summary>Índice parcial: no máximo uma troca pendente por assinatura (revisão B3: a corrida vira 409).</summary>
    public const string PendingIndex = "ux_subscription_changes_pending";

    /// <summary>
    /// Propor a troca de plano ou de valor (CA 1, <c>subscriptions.edit</c>): fica pendente até alguém com <c>subscriptions.approve</c> aprovar; uma pendente
    /// por assinatura. Quem aprova é avisado (sem valor no texto).
    /// </summary>
    public async Task<Result<PlanChangeResult>> ProposeChangeAsync(Guid contractId, Guid id, PlanChangeInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var s = await db.ContractSubscriptions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.ContractId == contractId, cancellationToken);
        if (s is null)
        {
            return NotFound();
        }

        if (s.ExternalId is not null)
        {
            return ExternalReadOnly();
        }

        if (s.Version != input.Version)
        {
            return Stale();
        }

        if (!SubscriptionLifecycleRules.CanChangePlan(s.Status))
        {
            return Error.Conflict("subscription_not_changeable", "Só a assinatura ativa ou suspensa troca de plano.");
        }

        if (await db.SubscriptionChanges.AnyAsync(c => c.SubscriptionId == id && c.Status == SubscriptionChangeStatus.Pending, cancellationToken))
        {
            return PendingConflict();
        }

        var valid = await PlanInputAsync(s, input, cancellationToken);
        if (valid.IsFailure)
        {
            return valid.Error!;
        }

        var (planName, fidelity) = valid.Value;
        var change = SubscriptionChange.ProposePlan(s, input.ItemId ?? s.ItemId, planName, Math.Round(input.MonthlyAmount, 2, MidpointRounding.AwayFromZero), fidelity,
            input.RestartFidelity, input.AutoRenew, input.EndsOn, input.ChargeDifference, input.Reason!.Trim(), currentUser.UserId, clock.GetUtcNow());
        db.SubscriptionChanges.Add(change);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, PendingIndex))
        {
            // Revisão B3: duas propostas ao mesmo tempo; o índice segura a segunda.
            db.Entry(change).State = EntityState.Detached;
            return PendingConflict();
        }

        foreach (var user in await users.UsersWithPermissionAsync("subscriptions.approve", cancellationToken))
        {
            await notifications.NotifyOnceAsync(user, ChangePendingType, $"Troca de plano de {Short(s.PlanName)} esperando aprovação", SubscriptionAdjustmentService.Link(contractId),
                "subscription-change:" + change.Id.ToString("N"), cancellationToken);
        }

        return new PlanChangeResult(await ChangeViewAsync(change, s, cancellationToken), "Troca proposta. Quem aprova assinaturas foi avisado.");
    }

    /// <summary>
    /// Aprovar a troca (CA 1 e 2, <c>subscriptions.approve</c> + 2FA + <c>Idempotency-Key</c> + versão). Na mesma transação, com a trava do contrato (número
    /// do aditivo) e da assinatura (job de cobrança): vigência = a primeira competência sem título; reajustes abertos dispensados; aditivo "Assinatura"; plano,
    /// fidelidade e prazo novos; diferença proporcional, se pedida e houver aumento; <see cref="SubscriptionPlanChanged"/> no outbox.
    /// </summary>
    public async Task<Result<PlanChangeResult>> ApproveChangeAsync(Guid contractId, Guid changeId, ApprovePlanChangeInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var change = await db.SubscriptionChanges.FirstOrDefaultAsync(c => c.Id == changeId && c.ContractId == contractId && c.Kind == SubscriptionChangeKind.PlanChange,
            cancellationToken);
        if (change is null)
        {
            return ChangeNotFound();
        }

        if (!change.IsPending)
        {
            return Error.Conflict("subscription_change_decided", "Esta troca já foi decidida. Recarregue.");
        }

        if (change.Version != input.Version)
        {
            return Error.Conflict("concurrency_conflict", "A troca mudou desde que você abriu. Recarregue.");
        }

        // Revisão M4: quem propôs não aprova, exceto o Proprietário único (SoleOwnerRule).
        if (change.RequestedBy is { } proposer && proposer == currentUser.UserId
            && !((await users.OwnerIdsAsync(cancellationToken)).Contains(proposer)
                 && await SoleOwnerRule.NoOtherEligibleAsync(users, "subscriptions.approve", proposer, [proposer], cancellationToken)))
        {
            return Error.Forbidden(SelfApprovalCode, "Quem propôs a troca não aprova. Peça a outra pessoa que aprova assinaturas.");
        }

        var selfApproved = change.RequestedBy is { } requester && requester == currentUser.UserId;
        db.Entry(change).Property(c => c.Version).OriginalValue = input.Version;
        var revenue = change.ChargeDifference ? await charges.RevenueAccountAsync(cancellationToken) : null;
        var current = await db.ContractSubscriptions.AsNoTracking().Where(x => x.Id == change.SubscriptionId).Select(x => x.Version).FirstAsync(cancellationToken);
        var locked = await LockAsync(contractId, change.SubscriptionId, current, cancellationToken);
        if (locked.IsFailure)
        {
            return locked.Error!;
        }

        var (transaction, s) = locked.Value;
        string message;
        await using (transaction)
        {
            await db.Contracts.FromSql($"SELECT c.*, c.xmin FROM commercial.contracts c WHERE c.id = {contractId} FOR UPDATE").AsNoTracking().ToListAsync(cancellationToken);
            if (!SubscriptionLifecycleRules.CanChangePlan(s.Status))
            {
                return Error.Conflict("subscription_not_changeable", "A assinatura não está ativa nem suspensa: a troca não pode ser aprovada.");
            }

            var today = Today;
            var effective = await calendar.NextOpenCompetenceAsync(s.Id, s.DueDay, cancellationToken);
            if (SubscriptionLifecycleRules.MonthOf(input.ExpectedEffectiveCompetence) != effective)
            {
                return Error.Conflict(EffectiveChangedCode,
                    $"O mês em que o plano novo começa mudou para {Month(effective)} (a cobrança andou desde que você abriu). Nada foi gravado: confira e aprove de novo.");
            }

            // Nota da REC-01d: reajuste confirmado que ainda não chegou à cobrança nunca compõe com a troca.
            if (await db.SubscriptionAdjustments.AsNoTracking().AnyAsync(a => a.SubscriptionId == s.Id && a.Status == AdjustmentStatus.Confirmed && a.EffectiveCompetence >= effective,
                    cancellationToken)
                || await db.SubscriptionChanges.AsNoTracking().AnyAsync(c => c.SubscriptionId == s.Id && c.Status == SubscriptionChangeStatus.Approved
                    && c.EffectiveCompetence >= effective, cancellationToken))
            {
                return Error.Conflict("subscription_price_pending",
                    "Há um reajuste ou troca já confirmado que ainda não chegou à cobrança. Aprove esta troca depois que ele valer, ou recuse e proponha de novo.");
            }

            var now = clock.GetUtcNow();
            var me = currentUser.UserId;
            var fromAmount = await SubscriptionPricing.CurrentAmountAsync(db, s, cancellationToken);
            var toAmount = change.ToAmount!.Value;
            foreach (var open in await db.SubscriptionAdjustments.Where(a => a.SubscriptionId == s.Id
                         && (a.Status == AdjustmentStatus.Pending || a.Status == AdjustmentStatus.Overdue)).ToListAsync(cancellationToken))
            {
                open.Dismiss("Troca de plano: a data-base do reajuste passa a ser a vigência do plano novo.", me, now);
            }

            var number = (await db.ContractAmendments.Where(a => a.ContractId == contractId).MaxAsync(a => (int?)a.Number, cancellationToken) ?? 0) + 1;
            var amendment = new ContractAmendment
            {
                ContractId = contractId, Number = number, Kind = AmendmentKind.Subscription, Status = AmendmentStatus.Approved, ValueDelta = 0m, DaysDelta = 0,
                Description = AmendmentText(change, fromAmount, effective), SubmittedAt = change.CreatedAt, ApprovedAt = now, ApprovedBy = me, CreatedAt = now,
                CreatedBy = change.RequestedBy,
            };
            db.ContractAmendments.Add(amendment);
            decimal? difference = null;
            if (change.ChargeDifference && await DifferenceAsync(s, fromAmount, toAmount, today, effective, cancellationToken) is > 0 and var diff)
            {
                if (revenue is null)
                {
                    return Error.Conflict(RevenueMissingCode, "Falta a conta de receita das assinaturas para o título da diferença: escolha em Financeiro → Cobranças de assinaturas.");
                }

                var issued = await charges.IssueExtraAsync(new SubscriptionExtraCharge(s.Id, s.PartyId, SubscriptionLifecycleRules.MonthOf(today), false, diff,
                    SubscriptionLifecycleRules.Due(SubscriptionLifecycleRules.MonthOf(today.AddDays(SubscriptionLifecycleRules.FeeDueDays)), s.DueDay) is var due && due > today.AddDays(3)
                        ? due : today.AddDays(SubscriptionLifecycleRules.FeeDueDays),
                    $"Diferença da troca para {change.ToPlanName} até {Month(effective.AddMonths(-1))}", revenue.Value), cancellationToken);
                if (issued.IsFailure)
                {
                    return issued.Error!;
                }

                difference = diff;
            }

            s.ChangePlan(change.ToItemId, change.ToPlanName!, change.ToFidelityMonths ?? s.FidelityMonths, change.RestartFidelity, change.ToAutoRenew ?? true, change.ToEndsOn,
                effective);
            change.Approve(fromAmount, effective, difference, amendment.Id, me, now);
            if (selfApproved)
            {
                origin.Label = SoleOwnerRule.SelfApprovedLabel + (origin.Label is null ? string.Empty : " · " + origin.Label);
            }

            events.Publish(new SubscriptionPlanChanged(s.Id, contractId, fromAmount, toAmount, effective));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            message = $"Troca aprovada: {SubscriptionTexts.Money(toAmount)} a partir de {Month(effective)} (aditivo {number})."
                + (difference is { } d ? $" Título da diferença de {SubscriptionTexts.Money(d)} gerado." : string.Empty);
        }

        return new PlanChangeResult(await ChangeViewAsync(change, s, cancellationToken), message);
    }

    /// <summary>Recusar ou retirar a troca pendente (<c>subscriptions.edit</c>): motivo; nada muda na assinatura.</summary>
    public async Task<Result<PlanChangeResult>> RejectChangeAsync(Guid contractId, Guid changeId, RejectPlanChangeInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ReasonError(input.Reason, "Informe o motivo para recusar a troca") is { } invalid)
        {
            return invalid;
        }

        var change = await db.SubscriptionChanges.FirstOrDefaultAsync(c => c.Id == changeId && c.ContractId == contractId && c.Kind == SubscriptionChangeKind.PlanChange,
            cancellationToken);
        if (change is null)
        {
            return ChangeNotFound();
        }

        if (!change.IsPending)
        {
            return Error.Conflict("subscription_change_decided", "Esta troca já foi decidida. Recarregue.");
        }

        if (change.Version != input.Version)
        {
            return Error.Conflict("concurrency_conflict", "A troca mudou desde que você abriu. Recarregue.");
        }

        db.Entry(change).Property(c => c.Version).OriginalValue = input.Version;
        change.Reject(input.Reason!.Trim(), currentUser.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        var s = await db.ContractSubscriptions.AsNoTracking().FirstAsync(x => x.Id == change.SubscriptionId, cancellationToken);
        return new PlanChangeResult(await ChangeViewAsync(change, s, cancellationToken), "Troca recusada. A assinatura continua como estava.");
    }

    /// <summary>Planos para a troca (CA 1): os itens de serviço recorrentes ativos. O contrato da rota precisa existir (outro = 404).</summary>
    public async Task<Result<IReadOnlyList<MigrationPlanOption>>> PlansAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        if (!await db.Contracts.AnyAsync(c => c.Id == contractId, cancellationToken))
        {
            return ContractService.NotFound();
        }

        return (await items.SearchAsync(BemAqui.Inventory.Contracts.ItemType.Service, null, 200, cancellationToken)).Where(i => i.IsRecurring && i.IsActive && !i.IsDeleted)
            .Select(i => new MigrationPlanOption(i.Id, i.Code, i.Name)).ToList();
    }

    /// <summary>Plano (item recorrente ativo, ou o mesmo), mensalidade, fidelidade, prazo e motivo.</summary>
    private async Task<Result<(string PlanName, int Fidelity)>> PlanInputAsync(ContractSubscription s, PlanChangeInput input, CancellationToken ct)
    {
        var planName = s.PlanName;
        if (input.ItemId is { } itemId && itemId != s.ItemId)
        {
            var found = await items.FindAsync([itemId], ct);
            var item = found.Count > 0 ? found[0] : null;
            if (item is null || !item.IsRecurring || !item.IsActive || item.IsDeleted)
            {
                return Invalid("itemId", "Escolha um plano: item recorrente ativo.");
            }

            planName = item.Name.Length > 300 ? item.Name[..300] : item.Name;
        }

        if (input.MonthlyAmount <= 0 || input.MonthlyAmount > SubscriptionTerms.MaxMonthlyAmount)
        {
            return Invalid("monthlyAmount", "Informe a mensalidade, maior que zero.");
        }

        var fidelity = input.FidelityMonths ?? s.FidelityMonths;
        if (fidelity is < 0 or > SubscriptionTerms.MaxFidelityMonths)
        {
            return Invalid("fidelityMonths", $"A fidelidade vai de 0 a {SubscriptionTerms.MaxFidelityMonths} meses.");
        }

        if (!input.AutoRenew && (input.EndsOn is not { } end || end <= Today))
        {
            return Invalid("endsOn", "Sem renovação automática, informe o fim do prazo (depois de hoje).");
        }

        if (input.ItemId == s.ItemId && Math.Round(input.MonthlyAmount, 2) == await CurrentAmountAsync(s, ct) && fidelity == s.FidelityMonths && !input.RestartFidelity
            && input.AutoRenew == s.AutoRenew && (input.AutoRenew || input.EndsOn == s.EndsOn))
        {
            return Invalid("monthlyAmount", "Nada mudou: troque o plano, o valor, a fidelidade ou o prazo.");
        }

        return ReasonError(input.Reason, "Informe o motivo da troca") is { } invalid ? invalid : (planName, fidelity);
    }

    /// <summary>Revisão M1: a diferença só sobre as competências com mensalidade titulada e não cancelada (lista do Finance), a partir do piso.</summary>
    private async Task<decimal> DifferenceAsync(ContractSubscription s, decimal fromAmount, decimal toAmount, DateOnly today, DateOnly effective, CancellationToken ct)
    {
        if (toAmount <= fromAmount || effective <= SubscriptionLifecycleRules.MonthOf(today))
        {
            return 0m;
        }

        var billed = await charges.BilledMonthsAsync(s.Id, SubscriptionLifecycleRules.MonthOf(today), effective, ct);
        return SubscriptionLifecycleRules.Difference(fromAmount, toAmount, today, effective, billed, s.BillingStartCompetence);
    }

    private static Error PendingConflict() =>
        Error.Conflict(ChangePendingCode, "Já há uma troca de plano esperando aprovação. Aprove ou recuse antes de propor outra.");

    private static Error Invalid(string field, string message) =>
        Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] });

    private static Error ChangeNotFound() => Error.NotFound("subscription_change_not_found", "Troca de plano não encontrada neste contrato.");

    private static string Short(string text) => text.Length > 80 ? text[..80] : text;

    /// <summary>Texto do aditivo "Assinatura" (vai para o PDF do contrato): de/para, vigência, fidelidade e prazo; sem o motivo interno.</summary>
    public static string AmendmentText(SubscriptionChange change, decimal fromAmount, DateOnly effective)
    {
        ArgumentNullException.ThrowIfNull(change);
        var plan = string.Equals(change.FromPlanName, change.ToPlanName, StringComparison.Ordinal)
            ? $"Assinatura {change.ToPlanName}: {SubscriptionTexts.Money(fromAmount)} → {SubscriptionTexts.Money(change.ToAmount!.Value)}"
            : $"Troca de plano {change.FromPlanName} → {change.ToPlanName}: {SubscriptionTexts.Money(fromAmount)} → {SubscriptionTexts.Money(change.ToAmount!.Value)}";
        var text = $"{plan} a partir de {Month(effective)}; fidelidade de {change.ToFidelityMonths} meses{(change.RestartFidelity ? " contada da vigência" : string.Empty)}; "
            + (change.ToAutoRenew == false && change.ToEndsOn is { } end ? $"prazo até {end:dd/MM/yyyy}" : "renovação automática");
        return text.Length > 500 ? text[..500] : text;
    }

    private async Task<SubscriptionChangeView> ChangeViewAsync(SubscriptionChange c, ContractSubscription s, CancellationToken ct)
    {
        DateOnly? effectiveToday = null;
        decimal? current = null, differenceToday = null;
        if (c.IsPending)
        {
            effectiveToday = await calendar.NextOpenCompetenceAsync(s.Id, s.DueDay, ct);
            current = await SubscriptionPricing.CurrentAmountAsync(db, s, ct);
            differenceToday = c.ChargeDifference ? await DifferenceAsync(s, current.Value, c.ToAmount ?? 0m, Today, effectiveToday.Value, ct) : null;
        }

        var requestedBy = c.RequestedBy is { } r ? await users.DisplayNameAsync(r, ct) : null;
        var decidedBy = c.DecidedBy is { } d ? await users.DisplayNameAsync(d, ct) : null;
        return new SubscriptionChangeView(c.Id, c.SubscriptionId, c.Kind, c.Status, c.On, c.FromPlanName, c.ToPlanName, c.FromAmount, c.ToAmount, c.ToFidelityMonths,
            c.RestartFidelity, c.ToAutoRenew, c.ToEndsOn, c.ChargeDifference, c.EffectiveCompetence, effectiveToday, current, c.DifferenceAmount, differenceToday, c.ComputedFee,
            c.FeeAmount, c.Reason, c.DecisionReason, requestedBy, decidedBy, c.CreatedAt, c.DecidedAt, ChangeSummary(c), c.Version);
    }

    /// <summary>Uma linha do histórico em PT-BR.</summary>
    public static string ChangeSummary(SubscriptionChange c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return c.Kind switch
        {
            SubscriptionChangeKind.PlanChange => c.Status switch
            {
                SubscriptionChangeStatus.Pending => $"Troca proposta: {c.ToPlanName} por {SubscriptionTexts.Money(c.ToAmount ?? 0m)}, esperando aprovação",
                SubscriptionChangeStatus.Rejected => $"Troca para {c.ToPlanName} recusada",
                _ => $"Troca aprovada: {c.ToPlanName} por {SubscriptionTexts.Money(c.ToAmount ?? 0m)} a partir de {(c.EffectiveCompetence is { } e ? Month(e) : "-")}",
            },
            SubscriptionChangeKind.Suspend => "Suspensa",
            SubscriptionChangeKind.Resume => "Retomada",
            SubscriptionChangeKind.Cancel => $"Cancelada; fim em {c.ToEndsOn:dd/MM/yyyy}; multa {SubscriptionTexts.Money(c.FeeAmount ?? 0m)}",
            SubscriptionChangeKind.FeeWaived => $"Multa dispensada: {SubscriptionTexts.Money(c.ComputedFee ?? 0m)} → {SubscriptionTexts.Money(c.FeeAmount ?? 0m)}",
            SubscriptionChangeKind.CancelUndone => "Cancelamento desfeito",
            SubscriptionChangeKind.End => "Encerrada ao fim do prazo",
            _ => c.Reason ?? "Regra de atraso alterada",
        };
    }
}
