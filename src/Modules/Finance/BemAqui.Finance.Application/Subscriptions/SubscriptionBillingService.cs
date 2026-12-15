using System.Globalization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Identity.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Boleto e e-mail da mensalidade (REC-01b CA 7 a 9), fora da transação do título: o boleto com Pix sai pelo mesmo caso de uso da BNK-01b
/// (<see cref="BillingSlipService.IssueAsync"/>, com multa e juros de Configurações → Cobrança e o envio ao contato de cobrança quando o banco emite). Sem
/// Inter liberado, sem e-mail de cobrança ou com falha, o título fica como está e a cobrança vai a <c>BillingPending</c> com o motivo; o job tenta de novo
/// com recuo (3 tentativas em 24 h) e, esgotadas, avisa quem tem <c>finance.edit</c>. Nada vai ao cliente sem boleto, salvo "Enviar sem boleto".
/// </summary>
public sealed class SubscriptionBillingService(
    IFinanceDb db,
    BillingSlipService billing,
    BillingSettingsService billingSettings,
    SubscriptionSettingsService settings,
    ISubscriptionBillingJobs jobs,
    IParties parties,
    INotificationService notifications,
    IUserDirectory users,
    IEmailSender email,
    EmailDispatchLimiter limiter,
    ICompanyIdentity company,
    ICurrentUser currentUser,
    TimeProvider clock)
{
    public const string NotificationType = "finance.subscription_billing";
    public const string Link = "/app/financeiro/assinaturas";
    public const string NoticeTemplate = EmailDispatchLimiter.SubscriptionNoticeTemplate;
    public const string InterPendingMessage = "O Inter ainda não liberou a cobrança: o título está salvo e o boleto sai quando a conta for liberada.";
    public const string NoEmailMessage = "O cliente não tem contato que recebe cobrança com e-mail no cadastro.";
    public const string ConfirmCode = "confirmation_required";
    public const string ConfirmQuestion = "Enviar a cobrança sem o boleto? O cliente recebe só o valor e o vencimento, sem linha digitável nem Pix. O boleto sai depois, "
        + "num segundo e-mail, quando você usar \"Tentar de novo\" e o banco emitir.";
    public const string NoticeAlreadySentCode = "subscription_notice_already_sent";
    public const string NotExhaustedCode = "subscription_invoice_retrying";

    /// <summary>Recuo entre as tentativas automáticas: 2 h e 10 h depois (3 tentativas em 12 h, dentro das 24 h do CA 8).</summary>
    public static readonly IReadOnlyList<TimeSpan> Backoff = [TimeSpan.FromHours(2), TimeSpan.FromHours(10)];

    /// <summary>Nova consulta do boleto pedido ao banco (ainda <c>Requested</c>).</summary>
    public static readonly TimeSpan CheckDelay = TimeSpan.FromHours(1);

    private DateOnly Today => BusinessTime.Today(clock);

    /// <summary>
    /// Uma tentativa de emissão (consumidor do <c>SubscriptionInvoiceIssued</c>, job de reenvio e "Tentar de novo"). Automática: respeita a auto-cobrança e o
    /// limite de tentativas; manual: zera as tentativas e tenta já.
    /// </summary>
    public async Task<Result> BillAsync(Guid invoiceId, bool manual, CancellationToken cancellationToken = default)
    {
        var invoice = await db.SubscriptionInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        if (invoice is null)
        {
            return NotFound();
        }

        if (invoice.Settled || invoice.ReceivableId is not { } receivableId)
        {
            return manual ? Error.Conflict("subscription_invoice_settled", "Esta cobrança já tem boleto ou é cortesia.") : Result.Success();
        }

        var receivable = await db.Receivables.FirstAsync(r => r.Id == receivableId, cancellationToken);
        if (!BillingSlipRules.Eligible(receivable))
        {
            return manual ? Error.Conflict("receivable_not_eligible", "O título não está mais em aberto: nada a emitir.") : Result.Success();
        }

        if (!manual && !(await settings.GetAsync(cancellationToken)).AutoBilling)
        {
            return Result.Success();
        }

        if (manual)
        {
            invoice.ResetAttempts();
        }

        if (receivable.BillingSlipId is { } slipId && await db.BillingSlips.FirstOrDefaultAsync(s => s.Id == slipId, cancellationToken) is { } slip)
        {
            return await FollowSlipAsync(invoice, receivable, slip, manual, cancellationToken);
        }

        if (invoice.Attempts >= SubscriptionInvoice.MaxAttempts)
        {
            return Result.Success();
        }

        var first = invoice.Attempts == 0 && invoice.LastAttemptAt is null;
        invoice.RecordAttempt(clock.GetUtcNow());
        if (await PreconditionAsync(receivable, cancellationToken) is { } missing)
        {
            return await PendingAsync(invoice, missing, cancellationToken);
        }

        var account = (await AccountAsync(cancellationToken))!.Value;
        await db.SaveChangesAsync(cancellationToken);
        var defaults = await billingSettings.DefaultsAsync(cancellationToken);
        var due = receivable.DueDate!.Value >= Today ? receivable.DueDate.Value : Today.AddDays(SubscriptionSchedule.FirstDueMinDays);
        var issued = await billing.IssueAsync(receivable.Id, new BillingSlipInput(account, due, defaults.FinePct, defaults.InterestMonthPct, 0m, null, null, true, receivable.Version),
            first ? invoice.Id : null, cancellationToken);
        if (issued.IsFailure && issued.Error!.Code is BillingSlipService.ExistsCode or BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code)
        {
            // Outra tentativa (reentrega do evento, job ou clique) pediu o boleto ao mesmo tempo: não é falha; a consulta confirma depois.
            await jobs.ScheduleAsync(invoice.Id, CheckDelay, cancellationToken);
            return Result.Success();
        }

        if (issued.IsFailure)
        {
            var reason = issued.Error!.Code == BillingSlipService.MissingIntegrationCode ? InterPendingMessage : issued.Error.Message;
            return await PendingAsync(invoice, reason, cancellationToken);
        }

        // O banco emite no job do boleto; a confirmação chega pelo BillingSlipIssued (e esta consulta cobre o caso de falha no banco).
        await jobs.ScheduleAsync(invoice.Id, CheckDelay, cancellationToken);
        return Result.Success();
    }

    /// <summary>Boleto do título já pedido: emitido = <c>Billed</c>; pedido = consulta depois; falhou = conta a tentativa e reenvia pela BNK-01b.</summary>
    private async Task<Result> FollowSlipAsync(SubscriptionInvoice invoice, Receivable receivable, BillingSlip slip, bool manual, CancellationToken ct)
    {
        switch (slip.Status)
        {
            case BillingSlipStatus.Issued or BillingSlipStatus.Paid or BillingSlipStatus.PaidPendingReview:
                invoice.MarkBilled();
                await db.SaveChangesAsync(ct);
                return Result.Success();
            case BillingSlipStatus.Requested:
                await db.SaveChangesAsync(ct);
                if (invoice.LastAttemptAt is { } last && clock.GetUtcNow() - last < TimeSpan.FromDays(1))
                {
                    await jobs.ScheduleAsync(invoice.Id, CheckDelay, ct);
                }

                return Result.Success();
            case BillingSlipStatus.Failed when !slip.CancelPending:
                if (!manual && invoice.Attempts >= SubscriptionInvoice.MaxAttempts)
                {
                    invoice.MarkPending(slip.FailureReason ?? "A emissão do boleto falhou.");
                    await db.SaveChangesAsync(ct);
                    return Result.Success();
                }

                invoice.RecordAttempt(clock.GetUtcNow());
                invoice.MarkPending(slip.FailureReason ?? "A emissão do boleto falhou.");
                await db.SaveChangesAsync(ct);
                var retried = await billing.RetryAsync(receivable.Id, slip.Id, ct);
                if (retried.IsFailure)
                {
                    return await PendingAsync(invoice, retried.Error!.Message, ct);
                }

                // Revisão da REC-01b (B4): o reenvio do boleto que falhou segue o mesmo recuo (2 h e 10 h), não a consulta de 1 h, para as 3 tentativas
                // não se esgotarem em poucas horas.
                await jobs.ScheduleAsync(invoice.Id, NextDelay(invoice), ct);
                return Result.Success();
            default:
                // Cancelado ou expirado: a decisão é de quem cuida do título (a BNK-01b segue valendo); a cobrança mostra o motivo.
                return await PendingAsync(invoice, "O boleto deste título foi cancelado. Emita outro pelo título, se ainda for cobrar.", ct, retry: false);
        }
    }

    /// <summary>Falha: mantém o título, grava o motivo e agenda a próxima tentativa; na última, avisa quem tem <c>finance.edit</c> (CA 8).</summary>
    private async Task<Result> PendingAsync(SubscriptionInvoice invoice, string reason, CancellationToken ct, bool retry = true)
    {
        invoice.MarkPending(reason);
        await db.SaveChangesAsync(ct);
        if (!retry)
        {
            return Result.Success();
        }

        if (invoice.Attempts < SubscriptionInvoice.MaxAttempts)
        {
            await jobs.ScheduleAsync(invoice.Id, NextDelay(invoice), ct);
            return Result.Success();
        }

        var pending = await db.SubscriptionInvoices.CountAsync(i => i.Status == SubscriptionInvoiceStatus.BillingPending && i.Attempts >= SubscriptionInvoice.MaxAttempts
            && i.NoticeSentAt == null, ct);
        var title = pending == 1 ? "1 assinatura sem boleto" : $"{pending} assinaturas sem boleto";
        foreach (var user in await users.UsersWithPermissionAsync("finance.edit", ct))
        {
            await notifications.NotifyOnceAsync(user, NotificationType, title + ". Veja o motivo e tente de novo.", Link, "subscription-billing:" + invoice.Id, ct);
        }

        return Result.Success();
    }

    /// <summary>Espera até a próxima tentativa automática: 2 h depois da 1ª, 10 h depois da 2ª.</summary>
    public static TimeSpan NextDelay(SubscriptionInvoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        return Backoff[Math.Clamp(invoice.Attempts - 1, 0, Backoff.Count - 1)];
    }

    /// <summary>O que impede a emissão antes de chamar a BNK-01b: Inter não liberado ou sem e-mail de cobrança (nunca vai ao cliente sem boleto).</summary>
    private async Task<string?> PreconditionAsync(Receivable receivable, CancellationToken ct)
    {
        if (await AccountAsync(ct) is null)
        {
            return InterPendingMessage;
        }

        return await BillingEmailAsync(receivable.PartyId, ct) is null ? NoEmailMessage : null;
    }

    private async Task<string?> BillingEmailAsync(Guid partyId, CancellationToken ct) =>
        (await parties.BillingContactUnmaskedAsync(partyId, ct))?.Email?.Trim() is { Length: > 0 } to && EmailAddresses.IsPlain(to) ? to : null;

    /// <summary>Conta do Inter que emite: integração ativa e testada (a padrão primeiro), como a cobrança do pedido (VND-02a).</summary>
    private async Task<Guid?> AccountAsync(CancellationToken ct)
    {
        var rows = await db.BankIntegrations.AsNoTracking().Where(i => i.Status == BankIntegrationStatus.Active && i.LastTestOutcome == BankTestOutcome.Ok)
            .Join(db.BankAccounts.AsNoTracking().Where(a => a.IsActive), i => i.BankAccountId, a => a.Id, (i, a) => new { a.Id, a.Name, a.IsDefault }).ToListAsync(ct);
        return rows.OrderByDescending(r => r.IsDefault).ThenBy(r => r.Name, StringComparer.CurrentCulture).Select(r => (Guid?)r.Id).FirstOrDefault();
    }

    /// <summary>Boleto emitido pelo banco (BillingSlipIssued): a cobrança da mensalidade passa a <c>Billed</c>.</summary>
    public async Task MarkBilledAsync(Guid receivableId, CancellationToken cancellationToken = default)
    {
        var invoice = await db.SubscriptionInvoices.FirstOrDefaultAsync(i => i.ReceivableId == receivableId, cancellationToken);
        if (invoice is null || invoice.Status == SubscriptionInvoiceStatus.Billed)
        {
            return;
        }

        invoice.MarkBilled();
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// "Enviar sem boleto" (CA 8 e 9), só com a confirmação explícita: e-mail ao contato de cobrança do cadastro (nunca um endereço digitado), com empresa,
    /// mensalidade, competência, valor e vencimento; dentro do limite diário de Configurações → Cobrança.
    /// </summary>
    public async Task<Result<SubscriptionInvoiceActionResult>> SendWithoutSlipAsync(Guid invoiceId, SubscriptionNoticeInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var invoice = await db.SubscriptionInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        if (invoice is null)
        {
            return NotFound();
        }

        if (!input.Confirm)
        {
            return Error.Conflict(ConfirmCode, ConfirmQuestion);
        }

        if (invoice.NoticeSentAt is not null)
        {
            return Error.Conflict(NoticeAlreadySentCode, "A cobrança já foi enviada sem o boleto. Para mandar o boleto, use \"Tentar de novo\".");
        }

        if (invoice.Status != SubscriptionInvoiceStatus.BillingPending || invoice.ReceivableId is not { } receivableId)
        {
            return Error.Conflict("subscription_invoice_not_pending", "Só a cobrança sem boleto pode ser enviada sem o boleto.");
        }

        // Revisão da REC-01b (M1): só com as tentativas automáticas esgotadas. Assim nenhum boleto sai sozinho logo depois do aviso (o cliente não recebe
        // dois e-mails da mesma mensalidade sem ninguém pedir); o boleto, depois, só pelo "Tentar de novo".
        if (!invoice.Exhausted)
        {
            return Error.Conflict(NotExhaustedCode, "O sistema ainda está tentando emitir o boleto. Espere as tentativas automáticas terminarem para enviar sem o boleto.");
        }

        var receivable = await db.Receivables.AsNoTracking().FirstAsync(r => r.Id == receivableId, cancellationToken);
        if (!BillingSlipRules.Eligible(receivable))
        {
            return Error.Conflict("receivable_not_eligible", "O título não está mais em aberto.");
        }

        if (await BillingEmailAsync(receivable.PartyId, cancellationToken) is not { } to)
        {
            return Error.Validation("party_billing_email_missing", NoEmailMessage, new Dictionary<string, string[]> { ["partyId"] = [NoEmailMessage] });
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await limiter.BillingWithinLimitAsync((await billingSettings.DefaultsAsync(cancellationToken)).DailyEmailLimit, cancellationToken))
        {
            return Error.Conflict("email_daily_limit", "Limite diário de e-mails atingido. Envie amanhã.");
        }

        var info = await company.GetAsync(cancellationToken);
        var name = EmailAddresses.OneLine(info.TradeName ?? info.LegalName);
        var replyTo = currentUser.UserId is { } u ? await users.EmailOfAsync(u, cancellationToken) : null;
        var model = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["tenant_name"] = name,
            ["description"] = EmailAddresses.OneLine(receivable.Description),
            ["competence"] = invoice.Competence.ToString("MM/yyyy", CultureInfo.InvariantCulture),
            ["amount"] = ReceivableService.Money(receivable.Amount - receivable.PaidAmount),
            ["due_date"] = receivable.DueDate!.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        };
        email.Enqueue(new EmailRequest(NoticeTemplate, to, model, "SubscriptionInvoice", invoice.Id, null, null, replyTo, $"{name} via BemAqui", currentUser.UserId));
        invoice.NoticeSent(currentUser.UserId, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SubscriptionInvoiceActionResult(await RowAsync(invoice.Id, cancellationToken), "Enviado");
    }

    /// <summary>"Tentar de novo" (CA 8, <c>finance.edit</c>): zera as tentativas e pede a emissão já; o motivo, se falhar de novo, fica na linha.</summary>
    public async Task<Result<SubscriptionInvoiceActionResult>> RetryAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var result = await BillAsync(invoiceId, manual: true, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error!;
        }

        var row = await RowAsync(invoiceId, cancellationToken);
        return new SubscriptionInvoiceActionResult(row, row.Status == SubscriptionInvoiceStatus.BillingPending ? "Sem boleto: " + row.BillingError : "Emissão pedida");
    }

    private async Task<SubscriptionInvoiceRow> RowAsync(Guid id, CancellationToken ct) => (await RowsAsync(db.SubscriptionInvoices.AsNoTracking().Where(i => i.Id == id), ct))[0];

    /// <summary>Lista por competência (CA 13, <c>finance.view</c>), com filtro por cliente e mês; o chip vem do título quando já pago ou vencido.</summary>
    public async Task<BuildingBlocks.Paging.PagedList<SubscriptionInvoiceRow>> ListAsync(SubscriptionInvoiceQuery query, BuildingBlocks.Paging.PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(page);
        // REC-01c: o vínculo migrado desfeito é só histórico (auditoria); não aparece na lista.
        var rows = db.SubscriptionInvoices.AsNoTracking().Where(i => i.Status != SubscriptionInvoiceStatus.Unlinked);
        if (query.PartyId is { } party)
        {
            rows = rows.Where(i => i.PartyId == party);
        }

        if (query.Competence is { } month)
        {
            var competence = SubscriptionSchedule.CompetenceOf(month);
            rows = rows.Where(i => i.Competence == competence);
        }

        if (query.PendingOnly == true)
        {
            var manual = !(await settings.GetAsync(cancellationToken)).AutoBilling;
            rows = rows.Where(i => i.Status == SubscriptionInvoiceStatus.BillingPending || (manual && i.Status == SubscriptionInvoiceStatus.Generated && i.ReceivableId != null));
        }

        var total = await rows.CountAsync(cancellationToken);
        var normalized = page.Normalize();
        var pageRows = rows.OrderByDescending(i => i.Competence).ThenBy(i => i.DueDate).ThenBy(i => i.Id).Skip((normalized.Page - 1) * normalized.PageSize).Take(normalized.PageSize);
        return new BuildingBlocks.Paging.PagedList<SubscriptionInvoiceRow>(await RowsAsync(pageRows, cancellationToken), normalized.Page, normalized.PageSize, total);
    }

    /// <summary>
    /// Alerta do Financeiro (CA 8): cobranças sem boleto com as tentativas esgotadas e ainda sem o envio manual e, com a cobrança automática desligada
    /// (revisão da REC-01b), as geradas que ainda esperam o "Emitir boleto" (o título sem boleto não pode ficar invisível).
    /// </summary>
    public async Task<SubscriptionBillingSummary> SummaryAsync(CancellationToken cancellationToken = default)
    {
        var manual = !(await settings.GetAsync(cancellationToken)).AutoBilling;
        var awaiting = manual
            ? await db.SubscriptionInvoices.CountAsync(i => i.Status == SubscriptionInvoiceStatus.Generated && i.ReceivableId != null && i.NoticeSentAt == null, cancellationToken)
            : 0;
        var pending = await db.SubscriptionInvoices.CountAsync(i => i.Status == SubscriptionInvoiceStatus.BillingPending && i.NoticeSentAt == null, cancellationToken);
        var exhausted = await db.SubscriptionInvoices.CountAsync(i => i.Status == SubscriptionInvoiceStatus.BillingPending && i.NoticeSentAt == null
            && i.Attempts >= SubscriptionInvoice.MaxAttempts, cancellationToken);
        return new SubscriptionBillingSummary(pending + awaiting, exhausted, awaiting, await db.SubscriptionInvoices.AnyAsync(cancellationToken));
    }

    private async Task<List<SubscriptionInvoiceRow>> RowsAsync(IQueryable<SubscriptionInvoice> invoices, CancellationToken ct)
    {
        var list = await invoices.ToListAsync(ct);
        var receivableIds = list.Where(i => i.ReceivableId != null).Select(i => i.ReceivableId!.Value).ToList();
        var titles = await db.Receivables.AsNoTracking().Where(r => receivableIds.Contains(r.Id))
            .Select(r => new { r.Id, r.Number, r.Description, r.Status, r.Amount, r.PaidAmount, r.DueDate }).ToDictionaryAsync(r => r.Id, ct);
        var names = list.Count == 0 ? [] : (await parties.FindManyAsync(list.Select(i => i.PartyId).Distinct().ToList(), ct)).ToDictionary(p => p.Id, p => p.TradeName ?? p.LegalName);
        var today = Today;
        var manual = list.Count > 0 && !(await settings.GetAsync(ct)).AutoBilling;
        return list.Select(i =>
        {
            var title = i.ReceivableId is { } rid ? titles.GetValueOrDefault(rid) : null;
            var chip = i.Status switch
            {
                SubscriptionInvoiceStatus.Waived => SubscriptionInvoiceChip.Courtesy,
                _ when title?.Status == ReceivableStatus.Paid => SubscriptionInvoiceChip.Paid,
                _ when title is not null && (title.Status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid) && title.DueDate < today => SubscriptionInvoiceChip.Overdue,
                SubscriptionInvoiceStatus.Migrated => SubscriptionInvoiceChip.Migrated,
                SubscriptionInvoiceStatus.Billed => SubscriptionInvoiceChip.Billed,
                SubscriptionInvoiceStatus.BillingPending => SubscriptionInvoiceChip.NoSlip,
                _ => SubscriptionInvoiceChip.Generated,
            };
            return new SubscriptionInvoiceRow(i.Id, i.SubscriptionId, i.PartyId, names.GetValueOrDefault(i.PartyId), i.Competence, i.Kind, i.Status, chip, i.Amount, i.DueDate,
                i.ReceivableId, title?.Number, title?.Description, title?.Status, title is null ? null : title.Amount - title.PaidAmount, i.BillingError, i.Attempts,
                i.Exhausted, i.NoticeSentAt, manual && i.Status == SubscriptionInvoiceStatus.Generated && i.ReceivableId != null, i.Version);
        }).ToList();
    }

    private static Error NotFound() => Error.NotFound("subscription_invoice_not_found", "Cobrança da assinatura não encontrada.");
}
