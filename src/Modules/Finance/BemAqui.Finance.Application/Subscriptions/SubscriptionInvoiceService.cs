using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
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
    ILogger<SubscriptionInvoiceService> logger)
{
    public const string UniqueIndex = "ux_subscription_invoices_competence";
    public const string ReceivableIndex = "ux_receivables_subscription_invoice";

    /// <summary>Gera o que falta até hoje; devolve quantas cobranças novas (títulos e cortesias) gravou.</summary>
    public async Task<int> GenerateAsync(CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var config = await settings.GetAsync(cancellationToken);
        var due = await subscriptions.ListDueAsync(today.AddDays(config.LeadDays), cancellationToken);
        if (due.Count == 0)
        {
            return 0;
        }

        var ids = due.Select(s => s.Id).ToList();
        var done = (await db.SubscriptionInvoices.AsNoTracking().Where(i => ids.Contains(i.SubscriptionId)).Select(i => new { i.SubscriptionId, i.Competence }).ToListAsync(cancellationToken))
            .Select(i => (i.SubscriptionId, i.Competence)).ToHashSet();
        Guid? revenue = null;
        var created = 0;
        foreach (var subscription in due)
        {
            foreach (var charge in SubscriptionSchedule.DueUntil(subscription.MonthlyAmount, subscription.DueDay, subscription.StartedOn, subscription.FreeMonths,
                         subscription.ProratedFirstMonth, today, config.LeadDays))
            {
                if (done.Contains((subscription.Id, charge.Competence)))
                {
                    continue;
                }

                if (charge.Kind != SubscriptionInvoiceKind.Waived)
                {
                    revenue ??= await settings.RevenueAccountAsync(cancellationToken);
                }

                if (await TryCreateAsync(subscription, charge, revenue, today, cancellationToken))
                {
                    created++;
                }
            }
        }

        return created;
    }

    private async Task<bool> TryCreateAsync(BillableSubscription subscription, SubscriptionCharge charge, Guid? revenue, DateOnly today, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var id = Guid.CreateVersion7();
        var now = clock.GetUtcNow();
        var kind = charge.Kind.ToString();
        var status = (charge.Kind == SubscriptionInvoiceKind.Waived ? SubscriptionInvoiceStatus.Waived : SubscriptionInvoiceStatus.Generated).ToString();
        // CA 2: quem grava a linha primeiro cria o título; o outro (job paralelo ou repetido) não acha linha nova e segue.
        var inserted = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO finance.subscription_invoices (id, subscription_id, party_id, competence, kind, amount, due_date, status, attempts, created_at)
            VALUES ({id}, {subscription.Id}, {subscription.PartyId}, {charge.Competence}, {kind}, {charge.Amount}, {charge.DueDate}, {status}, 0, {now})
            ON CONFLICT (subscription_id, competence, kind) DO NOTHING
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
            LogNoRevenue(logger, subscription.Id);
            return false;
        }

        var receivable = new Receivable
        {
            Number = await numbers.NextAsync(ReceivableService.DocType, ct), PartyId = subscription.PartyId, Description = SubscriptionSchedule.Description(subscription.PlanName, charge),
            AccountId = account, Amount = charge.Amount, IssueDate = today, DueDate = charge.DueDate, Status = ReceivableStatus.Open, Origin = DocumentOrigin.Subscription,
            OriginId = id, CreatedAt = now,
        };
        db.Receivables.Add(receivable);
        var invoice = await db.SubscriptionInvoices.FirstAsync(i => i.Id == id, ct);
        invoice.ReceivableId = receivable.Id;
        events.Publish(new SubscriptionInvoiceIssued(id, subscription.Id, receivable.Id));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Assinatura {Subscription}: sem conta de receita ativa para o título da competência.")]
    private static partial void LogNoRevenue(ILogger logger, Guid subscription);
}
