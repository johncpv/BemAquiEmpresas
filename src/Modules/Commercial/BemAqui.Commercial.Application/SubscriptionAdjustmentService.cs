using System.Globalization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Identity.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Reajuste anual da assinatura (REC-01d). O job diário propõe (30 dias antes do aniversário, uma proposta por aniversário), completa o índice que chegou
/// depois e marca a vencida; a confirmação (rota com <c>subscriptions.approve</c>, 2FA recente e <c>Idempotency-Key</c>) grava na mesma transação a proposta
/// confirmada, o aditivo "Reajuste" do contrato, o evento <c>SubscriptionAdjusted</c> e o aviso ao cliente na fila. O novo valor vale a partir da
/// competência de vigência (o Finance lê pelo <c>ISubscriptionReader</c>); nada muda sozinho.
/// </summary>
public sealed partial class SubscriptionAdjustmentService(
    ICommercialDb db, IndexValueStore indexes, ISubscriptionBillingCalendar calendar, IParties parties, ICompanyIdentity company, IEmailSender email,
    EmailDispatchLimiter limiter, ITenantParameters tenantParameters, IUserDirectory users, ICurrentUser currentUser, INotificationService notifications,
    IEventPublisher events, TimeProvider clock, ILogger<SubscriptionAdjustmentService> logger)
{
    public const string UniqueIndex = "ux_subscription_adjustments_anniversary";
    public const string LeadDaysKey = "subscriptions.adjustment_lead_days";
    public const string NoticeTemplate = EmailDispatchLimiter.SubscriptionAdjustedTemplate;
    public const string RelatedType = "SubscriptionAdjustment";
    public const string PendingType = "subscriptions.adjustment_pending";
    public const string OverdueType = "subscriptions.adjustment_overdue";
    public const string TypedRequiredCode = "adjustment_typed_confirmation";
    public const string NoEmailMessage = "O cliente não tem contato de cobrança com e-mail no cadastro.";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] MonthNames = ["jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez"];

    public static string Link(Guid contractId) => $"/app/contratos/{contractId}?aba=assinatura";

    public static string MonthLabel(DateOnly month) => $"{MonthNames[month.Month - 1]}/{month.Year}";

    public static string IndexLabel(AdjustmentIndex index) => index switch
    {
        AdjustmentIndex.Ipca => "IPCA",
        AdjustmentIndex.IgpM => "IGP-M",
        AdjustmentIndex.Fixed => "% fixo",
        _ => "sem reajuste",
    };

    public static string Pct(decimal pct) => pct.ToString("0.00", PtBr) + "%";

    public async Task<int> LeadDaysAsync(CancellationToken cancellationToken = default)
    {
        var stored = await db.CommercialParameters.AsNoTracking().Where(p => p.Key == LeadDaysKey).Select(p => p.Value).FirstOrDefaultAsync(cancellationToken);
        return stored is { } v ? (int)Math.Clamp(v, AdjustmentRules.MinLeadDays, AdjustmentRules.MaxLeadDays) : AdjustmentRules.DefaultLeadDays;
    }

    /// <summary>Valor vigente para o próximo reajuste: o do último reajuste confirmado; sem nenhum, o contratado.</summary>
    private async Task<decimal> CurrentAmountAsync(ContractSubscription subscription, CancellationToken ct) =>
        await db.SubscriptionAdjustments.AsNoTracking().Where(a => a.SubscriptionId == subscription.Id && a.Status == AdjustmentStatus.Confirmed)
            .OrderByDescending(a => a.EffectiveCompetence).Select(a => a.NewAmount).FirstOrDefaultAsync(ct) ?? subscription.MonthlyAmount;

    /// <summary>
    /// Job diário (CA 1, 3 e 10): marca as vencidas, completa as que estavam "a informar" e cria a proposta das assinaturas ativas com aniversário dentro da
    /// antecedência. Idempotente: o índice único por (assinatura, aniversário) segura a repetição e o job em paralelo. Devolve quantas propostas criou.
    /// </summary>
    public async Task<int> RunDailyAsync(CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        await MarkOverdueAsync(today, cancellationToken);
        await FillMissingIndexAsync(cancellationToken);
        var lead = await LeadDaysAsync(cancellationToken);
        var subscriptions = await db.ContractSubscriptions.AsNoTracking()
            .Where(s => s.Status == SubscriptionStatus.Active && s.AdjustmentIndex != AdjustmentIndex.None && s.AdjustmentBaseDate != null)
            .OrderBy(s => s.Id).ToListAsync(cancellationToken);
        var created = 0;
        foreach (var subscription in subscriptions)
        {
            if (AdjustmentRules.OpenAnniversary(subscription.AdjustmentBaseDate!.Value, today, lead) is not { } anniversary
                || await db.SubscriptionAdjustments.AnyAsync(a => a.SubscriptionId == subscription.Id && a.Anniversary == anniversary, cancellationToken))
            {
                continue;
            }

            try
            {
                if (await ProposeAsync(subscription, anniversary, today, cancellationToken))
                {
                    created++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Uma assinatura com problema não derruba as outras; a próxima rodada tenta de novo.
                db.ChangeTracker.Clear();
                LogProposeFailed(logger, ex, subscription.Id);
            }
        }

        return created;
    }

    /// <summary>Atualiza as variações guardadas dos índices em uso (job mensal, CA 1); falha do BCB não bloqueia nada.</summary>
    public async Task<int> RefreshIndexesAsync(CancellationToken cancellationToken = default)
    {
        var used = await db.ContractSubscriptions.AsNoTracking()
            .Where(s => s.Status == SubscriptionStatus.Active && (s.AdjustmentIndex == AdjustmentIndex.Ipca || s.AdjustmentIndex == AdjustmentIndex.IgpM))
            .Select(s => s.AdjustmentIndex).Distinct().ToListAsync(cancellationToken);
        var (from, to) = AdjustmentRules.IndexWindow(BusinessTime.Today(clock));
        var count = 0;
        foreach (var index in used)
        {
            count += (await indexes.MonthsAsync(index, from, to, cancellationToken)).Count;
        }

        return count;
    }

    private async Task<bool> ProposeAsync(ContractSubscription subscription, DateOnly anniversary, DateOnly today, CancellationToken ct)
    {
        DateOnly? from = null, to = null;
        decimal? pct;
        if (subscription.AdjustmentIndex == AdjustmentIndex.Fixed)
        {
            // CA 5: % fixo do contrato, sem consultar o BCB.
            pct = subscription.AdjustmentFixedPct;
        }
        else
        {
            (from, to) = AdjustmentRules.IndexWindow(today);
            pct = await ComputedAsync(subscription.AdjustmentIndex, from.Value, to.Value, subscription.AdjustmentNoDeflation, ct);
        }

        var now = clock.GetUtcNow();
        // M4 (revisão de segurança): a proposta aberta de um aniversário anterior é substituída pela nova; nunca duas abertas na mesma assinatura.
        var older = await db.SubscriptionAdjustments
            .Where(a => a.SubscriptionId == subscription.Id && a.Anniversary < anniversary && (a.Status == AdjustmentStatus.Pending || a.Status == AdjustmentStatus.Overdue))
            .ToListAsync(ct);
        foreach (var old in older)
        {
            old.Supersede(anniversary.Year, now);
        }

        var proposal = SubscriptionAdjustment.Propose(subscription, anniversary, await CurrentAmountAsync(subscription, ct), pct, from, to, now);
        db.SubscriptionAdjustments.Add(proposal);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, UniqueIndex))
        {
            // Outro job criou a mesma proposta primeiro.
            db.ChangeTracker.Clear();
            return false;
        }

        // CA 3: avisa quem confirma, sem valor no texto (só o plano e o link).
        foreach (var user in await users.UsersWithPermissionAsync("subscriptions.approve", ct))
        {
            await notifications.NotifyOnceAsync(user, PendingType, $"Reajuste anual de {Short(subscription.PlanName)} pronto para confirmar", Link(subscription.ContractId),
                "subscription-adjustment:" + proposal.Id.ToString("N"), ct);
        }

        return true;
    }

    private async Task<decimal?> ComputedAsync(AdjustmentIndex index, DateOnly from, DateOnly to, bool noDeflation, CancellationToken ct)
    {
        var accumulated = await indexes.AccumulatedAsync(index, from, to, ct);
        return accumulated is { } a ? AdjustmentRules.WithClause(a, noDeflation) : null;
    }

    private async Task FillMissingIndexAsync(CancellationToken ct)
    {
        var open = await db.SubscriptionAdjustments
            .Where(a => (a.Status == AdjustmentStatus.Pending || a.Status == AdjustmentStatus.Overdue) && a.ComputedPct == null && a.IndexFrom != null && a.IndexTo != null)
            .ToListAsync(ct);
        if (open.Count == 0)
        {
            return;
        }

        var subscriptionIds = open.Select(a => a.SubscriptionId).ToList();
        var clauses = await db.ContractSubscriptions.AsNoTracking().Where(s => subscriptionIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.AdjustmentNoDeflation, ct);
        var changed = false;
        foreach (var proposal in open)
        {
            if (await ComputedAsync(proposal.Index, proposal.IndexFrom!.Value, proposal.IndexTo!.Value, clauses.GetValueOrDefault(proposal.SubscriptionId, true), ct) is { } pct)
            {
                changed |= proposal.FillComputed(pct);
            }
        }

        if (changed)
        {
            // xmin: a proposta editada por alguém ao mesmo tempo faz este passo falhar; a próxima rodada completa.
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task MarkOverdueAsync(DateOnly today, CancellationToken ct)
    {
        var late = await db.SubscriptionAdjustments.Where(a => a.Status == AdjustmentStatus.Pending && a.Anniversary < today).ToListAsync(ct);
        if (late.Count == 0)
        {
            return;
        }

        foreach (var proposal in late)
        {
            proposal.MarkOverdue(today);
        }

        await db.SaveChangesAsync(ct);
        var ids = late.Select(l => l.SubscriptionId).ToList();
        var plans = await db.ContractSubscriptions.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.PlanName, ct);
        var approvers = await users.UsersWithPermissionAsync("subscriptions.approve", ct);
        foreach (var proposal in late)
        {
            foreach (var user in approvers)
            {
                await notifications.NotifyOnceAsync(user, OverdueType, $"Reajuste anual de {Short(plans.GetValueOrDefault(proposal.SubscriptionId) ?? "assinatura")} passou do aniversário sem confirmação",
                    Link(proposal.ContractId), "subscription-adjustment-overdue:" + proposal.Id.ToString("N"), ct);
            }
        }
    }

    private static string Short(string text) => text.Length > 80 ? text[..80] : text;

    [LoggerMessage(Level = LogLevel.Error, Message = "Falha ao propor o reajuste da assinatura {SubscriptionId}.")]
    private static partial void LogProposeFailed(ILogger logger, Exception ex, Guid subscriptionId);
}
