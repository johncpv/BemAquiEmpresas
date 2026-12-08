using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Finance.Application;

/// <summary>
/// Geração diária das cobranças das assinaturas (REC-01b CA 1 a 6), copiando o desenho das despesas recorrentes (FIN-02) do lado da receita. Para cada
/// assinatura <c>Active</c> (lida só pelo <see cref="ISubscriptionReader"/>) e cada competência com vencimento em até <c>lead_days</c>, grava numa transação a
/// linha de <c>subscription_invoices</c> com <c>INSERT … ON CONFLICT DO NOTHING</c> (o índice único decide quem cria) e, se a linha é nova, o título
/// <c>Subscription</c> e o <see cref="SubscriptionInvoiceIssued"/> no outbox. O Inter nunca é chamado aqui: o boleto sai pelo consumidor do evento.
/// </summary>
public sealed partial class SubscriptionInvoiceService(
    IFinanceDb db, ISubscriptionReader subscriptions, SubscriptionSettingsService settings, INumberSequence numbers, IEventPublisher events, TimeProvider clock,
    ISubscriptionBillingJobs jobs, INotificationService notifications, IUserDirectory users, ILogger<SubscriptionInvoiceService> logger)
{
    public const string UniqueIndex = "ux_subscription_invoices_competence";
    public const string ReceivableIndex = "ux_receivables_subscription_invoice";
    public const string BilledCompetenceIndex = "ux_subscription_invoices_billed_competence";
    public const string NoRevenueType = "finance.subscription_revenue_missing";
    public const string NoRevenueMessage = "Mensalidades de assinatura sem título: falta uma conta de receita ativa. Escolha a conta em Cobranças de assinaturas.";

    /// <summary>Folga da varredura diária (revisão da REC-01b, B3): a última tentativa mais antiga que o maior recuo (10 h) com margem.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(12);

    /// <summary>Gera o que falta até hoje; devolve quantas cobranças novas (títulos e cortesias) gravou.</summary>
    public async Task<int> GenerateAsync(CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var config = await settings.GetAsync(cancellationToken);
        if (config.AutoBilling)
        {
            try
            {
                await ResumeStalledAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogResumeFailed(logger, ex);
            }
        }

        var due = await subscriptions.ListDueAsync(today.AddDays(config.LeadDays), cancellationToken);
        if (due.Count == 0)
        {
            return 0;
        }

        var ids = due.Select(s => s.Id).ToList();
        // Revisão da REC-01e (A1): só os tipos que cobrem a competência; a multa ou a diferença na mesma competência não tiram a mensalidade.
        var done = (await db.SubscriptionInvoices.AsNoTracking().Where(i => ids.Contains(i.SubscriptionId) && SubscriptionInvoice.CoveringKinds.Contains(i.Kind)).Select(i => new { i.SubscriptionId, i.Competence }).ToListAsync(cancellationToken))
            .Select(i => (i.SubscriptionId, i.Competence)).ToHashSet();
        Guid? revenue = null;
        var created = 0;
        var missingRevenue = false;
        foreach (var subscription in due)
        {
            // Revisão da REC-01b (B2): uma assinatura com problema não derruba a rodada das outras; o erro vai ao log e a próxima rodada tenta de novo.
            try
            {
                foreach (var scheduled in SubscriptionSchedule.DueUntil(subscription.AmountFor, subscription.DueDay, subscription.StartedOn, subscription.FreeMonths,
                             subscription.ProratedFirstMonth, today, config.LeadDays, subscription.BillFrom, subscription.BillUntil))
                {
                    // REC-01g CA 5: a competência com variação acima do limite (e as seguintes) espera a confirmação de uma pessoa: nenhum título sai sozinho.
                    if (done.Contains((subscription.Id, scheduled.Competence)) || subscription.IsHeld(scheduled.Competence))
                    {
                        continue;
                    }

                    var charge = UsageCharge(subscription, scheduled);

                    if (charge.Kind != SubscriptionInvoiceKind.Waived)
                    {
                        revenue ??= await settings.RevenueAccountAsync(cancellationToken);
                        if (revenue is null)
                        {
                            missingRevenue = true;
                            LogNoRevenue(logger, subscription.Id);
                            continue;
                        }
                    }

                    if (await TryCreateAsync(subscription, charge, revenue, today, cancellationToken))
                    {
                        created++;
                    }
                }

                // Carga noturna (5 mil assinaturas passava de 7 min): cada título e cobrança gravados ficavam rastreados no contexto, e todo
                // SaveChanges seguinte (DetectChanges e auditoria) varria a lista inteira, custo quadrático. Gravado e confirmado, nada é relido daqui.
                db.ChangeTracker.Clear();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                LogFailed(logger, ex, subscription.Id);
            }
        }

        if (missingRevenue)
        {
            await AlertNoRevenueAsync(today, cancellationToken);
        }

        return created;
    }

    /// <summary>Sem conta de receita, nenhum título sai: avisa quem tem <c>finance.edit</c> (uma vez por dia), com o atalho para escolher a conta.</summary>
    private async Task AlertNoRevenueAsync(DateOnly today, CancellationToken ct)
    {
        foreach (var user in await users.UsersWithPermissionAsync("finance.edit", ct))
        {
            await notifications.NotifyOnceAsync(user, NoRevenueType, NoRevenueMessage, SubscriptionBillingService.Link,
                "subscription-revenue-missing:" + today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ct);
        }
    }

    /// <summary>
    /// Revisão da REC-01b (B3): a emissão cujo job não chegou ao Hangfire (falha ao enfileirar depois do commit) é retomada aqui, na rodada diária. Pega a
    /// cobrança com título e sem boleto que nunca tentou há mais de 1 h, ou que ainda tem tentativa e está parada há mais que o maior recuo. O job relê tudo
    /// e é idempotente, então reenfileirar o que já estava na fila não emite outro boleto.
    /// </summary>
    public async Task<IReadOnlyList<Guid>> ResumeStalledAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var neverTried = now.AddHours(-1);
        var stale = now - StaleAfter;
        var ids = await db.SubscriptionInvoices.AsNoTracking()
            .Where(i => i.ReceivableId != null && i.Attempts < SubscriptionInvoice.MaxAttempts && i.NoticeSentAt == null
                && ((i.Status == SubscriptionInvoiceStatus.Generated && i.LastAttemptAt == null && i.CreatedAt < neverTried)
                    || (i.Status == SubscriptionInvoiceStatus.BillingPending && i.LastAttemptAt != null && i.LastAttemptAt < stale)))
            .Select(i => i.Id).Take(500).ToListAsync(cancellationToken);
        foreach (var id in ids)
        {
            await jobs.EnqueueNowAsync(id, cancellationToken);
        }

        return ids;
    }

    private async Task<bool> TryCreateAsync(BillableSubscription subscription, SubscriptionCharge charge, Guid? revenue, DateOnly today, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // REC-01e (corrida com o cancelamento, a suspensão e a troca): a trava da assinatura, depois a releitura. Se a competência saiu da janela (suspensa,
        // cancelada antes dela, fim do prazo) ou o valor mudou desde a leitura da rodada, nada é gravado; a próxima rodada calcula de novo.
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock({SubscriptionLocks.KeyOf(subscription.Id)})) AS l").ToListAsync(ct);
        if (await subscriptions.FindBillableAsync(subscription.Id, ct) is not { } fresh || !StillDue(subscription, fresh, charge))
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        var id = Guid.CreateVersion7();
        var now = clock.GetUtcNow();
        var kind = charge.Kind.ToString();
        var status = (charge.Kind == SubscriptionInvoiceKind.Waived ? SubscriptionInvoiceStatus.Waived : SubscriptionInvoiceStatus.Generated).ToString();
        // CA 2: quem grava a linha primeiro cria o título; o outro (job paralelo ou repetido) não acha linha nova e segue. Sem alvo no ON CONFLICT: vale também
        // o índice parcial por (assinatura, competência) dos tipos com título (revisão da REC-01b, B1), então dois jobs que calculem tipos diferentes para a
        // mesma competência (regular e proporcional, por exemplo) não geram dois títulos.
        var inserted = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO finance.subscription_invoices (id, subscription_id, party_id, competence, kind, amount, due_date, status, attempts, created_at)
            VALUES ({id}, {subscription.Id}, {subscription.PartyId}, {charge.Competence}, {kind}, {charge.Amount}, {charge.DueDate}, {status}, 0, {now})
            ON CONFLICT DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        if (inserted.Count == 0)
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        if (charge.Kind == SubscriptionInvoiceKind.Waived)
        {
            // CA 4: cortesia sem título nem boleto.
            await transaction.CommitAsync(ct);
            return true;
        }

        if (revenue is not { } account)
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        var receivable = new Receivable
        {
            Number = await numbers.NextAsync(ReceivableService.DocType, ct), PartyId = subscription.PartyId, Description = SubscriptionSchedule.Description(subscription.PlanNameFor(charge.Competence), charge),
            AccountId = account, Amount = charge.Amount, IssueDate = today, DueDate = charge.DueDate, Status = ReceivableStatus.Open, Origin = DocumentOrigin.Subscription,
            OriginId = id, CreatedAt = now,
        };
        db.Receivables.Add(receivable);
        var invoice = await db.SubscriptionInvoices.FirstAsync(i => i.Id == id, ct);
        invoice.ReceivableId = receivable.Id;
        AddLines(fresh, charge, id);
        events.Publish(new SubscriptionInvoiceIssued(id, subscription.Id, receivable.Id));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    /// <summary>
    /// A cobrança calculada na leitura ainda vale com a assinatura relida na trava: mesmo piso, competência até o fim e o mesmo valor (a troca de plano
    /// aprovada no meio muda o degrau). O piso pode ser ultrapassado só pelo "Gerar competência agora" (REC-01c), que já o ignorava na leitura.
    /// </summary>
    public static bool StillDue(BillableSubscription read, BillableSubscription fresh, SubscriptionCharge charge) =>
        fresh.BillFrom == read.BillFrom && (fresh.BillUntil is not { } until || charge.Competence <= until)
        && fresh.AmountFor(charge.Competence) == read.AmountFor(charge.Competence) && !fresh.IsHeld(charge.Competence);

    /// <summary>
    /// REC-01g (decisão conservadora): na assinatura por uso, o mês com valor zero (todas as quantidades zeradas) vira cortesia, sem título de R$ 0,00 nem
    /// boleto. As demais cobranças não mudam.
    /// </summary>
    public static SubscriptionCharge UsageCharge(BillableSubscription subscription, SubscriptionCharge charge)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(charge);
        return subscription.ByUsage && charge.Kind == SubscriptionInvoiceKind.Regular && charge.Amount == 0m ? charge with { Kind = SubscriptionInvoiceKind.Waived } : charge;
    }

    /// <summary>
    /// REC-01g CA 2b: as linhas do título da assinatura por uso (uma por item), lidas da assinatura relida na trava; só no título mensal cheio, cuja soma é
    /// o valor. A assinatura que não é por uso não ganha linha (o título fica igual ao de antes).
    /// </summary>
    private void AddLines(BillableSubscription fresh, SubscriptionCharge charge, Guid invoiceId)
    {
        if (charge.Kind != SubscriptionInvoiceKind.Regular || fresh.LinesFor(charge.Competence) is not { Count: > 0 } lines)
        {
            return;
        }

        // Revisão da REC-01g (B4): a soma das linhas diferente do valor não deveria acontecer; o título sai sem linhas e o log avisa para conferir.
        var sum = lines.Sum(l => l.Amount);
        if (sum != charge.Amount)
        {
            LogLinesMismatch(logger, fresh.Id, charge.Competence, sum, charge.Amount);
            return;
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            db.SubscriptionInvoiceLines.Add(new SubscriptionInvoiceLine
            {
                InvoiceId = invoiceId, Position = i + 1, ItemId = line.ItemId, Description = line.Description.Length > 300 ? line.Description[..300] : line.Description,
                Quantity = line.Quantity, UnitPrice = line.UnitPrice, Amount = line.Amount,
            });
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Assinatura {Subscription}, competência {Competence}: a soma das linhas ({LinesSum}) difere do valor do título ({Amount}); o título foi gravado sem linhas.")]
    private static partial void LogLinesMismatch(ILogger logger, Guid subscription, DateOnly competence, decimal linesSum, decimal amount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Assinatura {Subscription}: sem conta de receita ativa para o título da competência.")]
    private static partial void LogNoRevenue(ILogger logger, Guid subscription);

    [LoggerMessage(Level = LogLevel.Error, Message = "Assinatura {Subscription}: a geração da cobrança falhou; a próxima rodada tenta de novo.")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid subscription);

    [LoggerMessage(Level = LogLevel.Error, Message = "A retomada das emissões paradas das assinaturas falhou; a próxima rodada diária tenta de novo.")]
    private static partial void LogResumeFailed(ILogger logger, Exception exception);
}
