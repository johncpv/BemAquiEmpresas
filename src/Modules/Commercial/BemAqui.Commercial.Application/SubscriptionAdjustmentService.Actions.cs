using System.Globalization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

public sealed partial class SubscriptionAdjustmentService
{
    /// <summary>Reajustes das assinaturas do contrato (CA 11, <c>subscriptions.view</c>): outro contrato ou outro tenant = 404; mais recentes primeiro.</summary>
    public async Task<Result<IReadOnlyList<SubscriptionAdjustmentView>>> ListAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        if (!await db.Contracts.AnyAsync(c => c.Id == contractId, cancellationToken))
        {
            return ContractService.NotFound();
        }

        var rows = await db.SubscriptionAdjustments.AsNoTracking().Where(a => a.ContractId == contractId).OrderByDescending(a => a.Anniversary).ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);
        var subscriptionIds = rows.Select(r => r.SubscriptionId).Distinct().ToList();
        var subscriptions = await db.ContractSubscriptions.AsNoTracking().Where(s => subscriptionIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, cancellationToken);
        var views = new List<SubscriptionAdjustmentView>(rows.Count);
        foreach (var row in rows)
        {
            views.Add(await ViewAsync(row, subscriptions[row.SubscriptionId], cancellationToken));
        }

        return views;
    }

    /// <summary>
    /// Confirmar (CA 4, 6, 7 e 8). Mesma transação: a proposta vira <c>Confirmed</c> com a vigência, nasce o aditivo "Reajuste" no contrato, sai o
    /// <c>SubscriptionAdjusted</c> no outbox e o aviso ao cliente entra na fila (sem e-mail ou no limite, a proposta fica confirmada e a tela oferece
    /// "Reenviar"). Versão diferente ou outra decisão no meio: 409.
    /// </summary>
    public async Task<Result<AdjustmentActionResult>> ConfirmAsync(Guid contractId, Guid id, ConfirmAdjustmentInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadOpenAsync(contractId, id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (adjustment, subscription) = loaded.Value;
        if (subscription.Status != SubscriptionStatus.Active)
        {
            return Error.Conflict("subscription_not_active", "A assinatura não está ativa: o reajuste não pode ser confirmado.");
        }

        if (AdjustmentRules.Check(input.AppliedPct, adjustment.ComputedPct, input.Reason, input.Confirmation, subscription.AdjustmentNoDeflation) is { } violation)
        {
            return Error.Validation(violation.NeedsTyped ? TypedRequiredCode : "adjustment_invalid", violation.Message,
                new Dictionary<string, string[]> { [violation.Field] = [violation.Message] });
        }

        var today = BusinessTime.Today(clock);
        var now = clock.GetUtcNow();
        var me = currentUser.UserId;
        var applied = input.AppliedPct!.Value;
        var readEffective = AdjustmentRules.EffectiveCompetence(adjustment.Anniversary, today, subscription.DueDay,
            await calendar.NextOpenCompetenceAsync(subscription.Id, subscription.DueDay, cancellationToken));
        var readAmount = await CurrentAmountAsync(subscription, cancellationToken);
        if (input.ExpectedEffectiveCompetence is { } shown && AdjustmentRules.MonthOf(shown) != readEffective)
        {
            return EffectiveChanged(readEffective);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Trava o contrato (o número do aditivo é sequencial no contrato, como na migração da REC-01c) e a assinatura (M4: duas confirmações da mesma
        // assinatura nunca correm juntas). Depois da trava, tudo é relido: o que mudou entre a leitura e a trava devolve 409.
        await db.Contracts.FromSql($"SELECT c.*, c.xmin FROM commercial.contracts c WHERE c.id = {contractId} FOR UPDATE").AsNoTracking().ToListAsync(cancellationToken);
        var locked = await db.ContractSubscriptions
            .FromSql($"SELECT s.*, s.xmin FROM commercial.contract_subscriptions s WHERE s.id = {subscription.Id} AND s.contract_id = {contractId} FOR UPDATE")
            .AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (locked is null || locked.Status != SubscriptionStatus.Active)
        {
            return Error.Conflict("subscription_not_active", "A assinatura não está ativa: o reajuste não pode ser confirmado.");
        }

        var nextOpen = await calendar.NextOpenCompetenceAsync(locked.Id, locked.DueDay, cancellationToken);
        var effective = AdjustmentRules.EffectiveCompetence(adjustment.Anniversary, today, locked.DueDay, nextOpen);
        if (effective != readEffective || await calendar.HasChargeAsync(locked.Id, effective, cancellationToken))
        {
            return EffectiveChanged(effective);
        }

        // M4: outro reajuste confirmado desta assinatura que a cobrança ainda não alcançou (confirmado em paralelo): nunca compor os dois.
        var pendingEffect = await db.SubscriptionAdjustments.AsNoTracking()
            .Where(a => a.SubscriptionId == locked.Id && a.Id != adjustment.Id && a.Status == AdjustmentStatus.Confirmed && a.EffectiveCompetence >= nextOpen)
            .Select(a => a.EffectiveCompetence).FirstOrDefaultAsync(cancellationToken);
        if (pendingEffect is { } other)
        {
            return Error.Conflict("adjustment_other_pending",
                $"Já há outro reajuste confirmado desta assinatura que vale a partir de {MonthLabel(other)} e ainda não chegou à cobrança. Recarregue: dispense esta proposta ou confirme depois que ele valer.");
        }

        // REC-01e: troca de plano aprovada que ainda não chegou à cobrança: o reajuste nunca compõe com ela (reajusta depois que o plano novo valer).
        if (await db.SubscriptionChanges.AsNoTracking().AnyAsync(c => c.SubscriptionId == locked.Id && c.Kind == SubscriptionChangeKind.PlanChange
                && c.Status == SubscriptionChangeStatus.Approved && c.EffectiveCompetence >= nextOpen, cancellationToken))
        {
            return Error.Conflict("adjustment_plan_change_pending",
                "Há uma troca de plano aprovada que ainda não chegou à cobrança. Dispense este reajuste: a data-base passa a ser a vigência do plano novo.");
        }

        var oldAmount = await CurrentAmountAsync(locked, cancellationToken);
        if (oldAmount != readAmount)
        {
            return Error.Conflict("concurrency_conflict", "O valor atual da assinatura mudou desde que você abriu. Recarregue e confirme de novo.");
        }

        var number = (await db.ContractAmendments.Where(a => a.ContractId == contractId).MaxAsync(a => (int?)a.Number, cancellationToken) ?? 0) + 1;
        var newAmount = AdjustmentRules.NewAmount(oldAmount, applied);
        // B4: a descrição do aditivo vai para o PDF do contrato (o cliente vê); o motivo interno fica só na proposta, que é auditada.
        var amendment = new ContractAmendment
        {
            ContractId = contractId, Number = number, Kind = AmendmentKind.Adjustment, Status = AmendmentStatus.Approved, ValueDelta = 0m, DaysDelta = 0,
            Description = AmendmentText(locked.PlanName, adjustment.Index, applied, oldAmount, newAmount, effective), SubmittedAt = now, ApprovedAt = now,
            ApprovedBy = me, CreatedAt = now, CreatedBy = me,
        };
        db.ContractAmendments.Add(amendment);
        adjustment.Confirm(applied, input.Reason, oldAmount, effective, me, amendment.Id, now);
        events.Publish(new SubscriptionAdjusted(subscription.Id, contractId, oldAmount, newAmount, effective));
        await NoticeAsync(adjustment, subscription, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var view = await ViewAsync(adjustment, subscription, cancellationToken);
        return new AdjustmentActionResult(view, adjustment.NoticeError is null
            ? $"Reajuste confirmado: {SubscriptionTexts.Money(newAmount)} a partir de {MonthLabel(effective)}. Aviso enviado ao cliente."
            : $"Reajuste confirmado: {SubscriptionTexts.Money(newAmount)} a partir de {MonthLabel(effective)}. Aviso não enviado: {adjustment.NoticeError}");
    }

    /// <summary>"Dispensar este ano" (CA 6): mesmo acesso da confirmação, com motivo; o valor não muda.</summary>
    public async Task<Result<AdjustmentActionResult>> DismissAsync(Guid contractId, Guid id, DismissAdjustmentInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > SubscriptionAdjustment.ReasonMaxLength)
        {
            const string message = "Informe o motivo para dispensar o reajuste deste ano (até 500 caracteres).";
            return Error.Validation("adjustment_invalid", message, new Dictionary<string, string[]> { ["reason"] = [message] });
        }

        var loaded = await LoadOpenAsync(contractId, id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (adjustment, subscription) = loaded.Value;
        adjustment.Dismiss(input.Reason, currentUser.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return new AdjustmentActionResult(await ViewAsync(adjustment, subscription, cancellationToken), "Reajuste dispensado este ano. O valor continua o mesmo.");
    }

    /// <summary>"Reenviar" (CA 9): o aviso do reajuste confirmado que não saiu (sem e-mail ou no limite diário).</summary>
    public async Task<Result<AdjustmentActionResult>> ResendNoticeAsync(Guid contractId, Guid id, CancellationToken cancellationToken = default)
    {
        var adjustment = await db.SubscriptionAdjustments.FirstOrDefaultAsync(a => a.Id == id && a.ContractId == contractId, cancellationToken);
        if (adjustment is null)
        {
            return NotFound();
        }

        if (adjustment.Status != AdjustmentStatus.Confirmed || (adjustment.NotifiedAt is not null && adjustment.NoticeError is null))
        {
            return Error.Conflict("adjustment_notice_sent", "O aviso deste reajuste já foi enviado.");
        }

        var subscription = await db.ContractSubscriptions.AsNoTracking().FirstAsync(s => s.Id == adjustment.SubscriptionId, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await NoticeAsync(adjustment, subscription, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (adjustment.NoticeError is { } error)
        {
            return Error.Conflict("adjustment_notice_failed", "Aviso não enviado: " + error);
        }

        return new AdjustmentActionResult(await ViewAsync(adjustment, subscription, cancellationToken), "Aviso enviado ao cliente.");
    }

    private async Task<Result<(SubscriptionAdjustment Adjustment, ContractSubscription Subscription)>> LoadOpenAsync(Guid contractId, Guid id, uint version, CancellationToken ct)
    {
        var adjustment = await db.SubscriptionAdjustments.FirstOrDefaultAsync(a => a.Id == id && a.ContractId == contractId, ct);
        if (adjustment is null)
        {
            return NotFound();
        }

        if (!adjustment.IsOpen)
        {
            return Error.Conflict("adjustment_decided", "Este reajuste já foi decidido. Recarregue.");
        }

        if (adjustment.Version != version)
        {
            return Error.Conflict("concurrency_conflict", "O reajuste mudou desde que você abriu. Recarregue.");
        }

        db.Entry(adjustment).Property(a => a.Version).OriginalValue = version;
        var subscription = await db.ContractSubscriptions.AsNoTracking().FirstAsync(s => s.Id == adjustment.SubscriptionId && s.ContractId == contractId, ct);
        return (adjustment, subscription);
    }

    private static Error NotFound() => Error.NotFound("adjustment_not_found", "Reajuste não encontrado neste contrato.");

    /// <summary>
    /// Aviso ao cliente (CA 9) pela fila, no limite diário de envios e com histórico em <c>email_logs</c>: plano, valores, índice, percentual, mês da vigência e
    /// como contestar. Sem CPF/CNPJ e sem anexo.
    /// </summary>
    private async Task NoticeAsync(SubscriptionAdjustment adjustment, ContractSubscription subscription, CancellationToken ct)
    {
        var to = (await parties.BillingContactUnmaskedAsync(subscription.PartyId, ct))?.Email?.Trim();
        if (to is null || !EmailAddresses.IsPlain(to))
        {
            adjustment.NoticeFailed(NoEmailMessage);
            return;
        }

        var me = currentUser.UserId;
        if (await limiter.CheckAsync(me, await tenantParameters.EmailDispatchMaxPerUserDayAsync(ct), ct) is { } limit)
        {
            adjustment.NoticeFailed(limit.Message);
            return;
        }

        var info = await company.GetAsync(ct);
        var name = EmailAddresses.OneLine(info.TradeName ?? info.LegalName);
        // B3: respostas do cliente vão para o e-mail de contato da empresa; sem ele, para quem confirmou (o padrão dos outros avisos de assinatura).
        var replyTo = info.Email?.Trim() is { Length: > 0 } contact && EmailAddresses.IsPlain(contact) ? contact
            : me is { } u ? await users.EmailOfAsync(u, ct) : null;
        var model = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tenant_name"] = name,
            ["plan"] = EmailAddresses.OneLine(subscription.PlanName),
            ["old_amount"] = SubscriptionTexts.Money(adjustment.OldAmount),
            ["new_amount"] = SubscriptionTexts.Money(adjustment.NewAmount!.Value),
            ["index"] = IndexLabel(adjustment.Index),
            ["pct"] = Pct(adjustment.AppliedPct!.Value),
            ["effective_month"] = adjustment.EffectiveCompetence!.Value.ToString("MM/yyyy", CultureInfo.InvariantCulture),
        };
        email.Enqueue(new EmailRequest(NoticeTemplate, to, model, RelatedType, adjustment.Id, null, null, replyTo, $"{name} via BemAqui", me));
        adjustment.NoticeQueued(clock.GetUtcNow());
    }

    public const string EffectiveChangedCode = "adjustment_effective_changed";

    /// <summary>M3: a vigência mudou (ou o mês já foi cobrado) entre a tela e a confirmação; nada foi gravado e o usuário confirma de novo.</summary>
    private static Error EffectiveChanged(DateOnly now) => Error.Conflict(EffectiveChangedCode,
        $"O mês em que o novo valor começa a valer mudou para {MonthLabel(now)} (a cobrança andou desde que você abriu). Nada foi gravado: recarregue, confira e confirme de novo.");

    /// <summary>Texto do aditivo (vai para o PDF do contrato): sem o motivo interno, que fica só na proposta.</summary>
    public static string AmendmentText(string plan, AdjustmentIndex index, decimal pct, decimal oldAmount, decimal newAmount, DateOnly effective)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var text = $"Reajuste anual {plan.Trim()}: {IndexLabel(index)} {Pct(pct)}, {SubscriptionTexts.Money(oldAmount)} → {SubscriptionTexts.Money(newAmount)} a partir de {MonthLabel(effective)}";
        return text.Length > 500 ? text[..500] : text;
    }

    private async Task<SubscriptionAdjustmentView> ViewAsync(SubscriptionAdjustment a, ContractSubscription s, CancellationToken ct)
    {
        DateOnly? effectiveToday = null, confirmBy = null;
        if (a.IsOpen && s.Status == SubscriptionStatus.Active)
        {
            var today = BusinessTime.Today(clock);
            effectiveToday = AdjustmentRules.EffectiveCompetence(a.Anniversary, today, s.DueDay, await calendar.NextOpenCompetenceAsync(s.Id, s.DueDay, ct));
            confirmBy = AdjustmentRules.ConfirmBy(effectiveToday.Value, s.DueDay);
        }

        var decidedBy = a.DecidedBy is { } by ? await users.DisplayNameAsync(by, ct) : null;
        return new SubscriptionAdjustmentView(
            a.Id, a.SubscriptionId, a.ContractId, s.PlanName, a.Anniversary, a.Index, a.IndexFrom, a.IndexTo, a.ComputedPct, a.AppliedPct, a.OldAmount, a.ProposedAmount, a.NewAmount,
            a.EffectiveCompetence, effectiveToday, confirmBy, a.Status, a.Reason, AdjustmentRules.TypedThreshold(a.ComputedPct), s.AdjustmentNoDeflation, a.DecidedAt, decidedBy,
            a.NotifiedAt, a.NoticeError, Summary(a, s.PlanName, effectiveToday), a.CreatedAt, a.Version);
    }

    /// <summary>"Reajuste de {plano}: IPCA 4,30% — R$ 500,00 → R$ 521,50 a partir de jan/2027" (a tela e o painel).</summary>
    public static string Summary(SubscriptionAdjustment a, string plan, DateOnly? effectiveToday)
    {
        ArgumentNullException.ThrowIfNull(a);
        var head = $"Reajuste de {plan.Trim()}: ";
        if (a.Status == AdjustmentStatus.Confirmed)
        {
            return head + $"{IndexLabel(a.Index)} {Pct(a.AppliedPct!.Value)} — {SubscriptionTexts.Money(a.OldAmount)} → {SubscriptionTexts.Money(a.NewAmount!.Value)} a partir de {MonthLabel(a.EffectiveCompetence!.Value)}";
        }

        if (a.Status == AdjustmentStatus.Dismissed)
        {
            return head + "dispensado este ano";
        }

        if (a.ComputedPct is not { } pct)
        {
            return head + $"{IndexLabel(a.Index)} a informar — o Banco Central não respondeu ou ainda não divulgou o mês";
        }

        var when = effectiveToday is { } e ? $" a partir de {MonthLabel(e)}" : string.Empty;
        return head + $"{IndexLabel(a.Index)} {Pct(pct)} — {SubscriptionTexts.Money(a.OldAmount)} → {SubscriptionTexts.Money(a.ProposedAmount!.Value)}{when}";
    }
}
