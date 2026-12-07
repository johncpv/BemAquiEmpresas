using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerReceivables;

/// <summary>
/// Avisos de título do aplicativo (INT-10, ADR 0058 §14): quem muda o título chama <see cref="RaiseAsync"/> antes do <c>SaveChanges</c> e o evento
/// <see cref="PartnerReceivableNoticeRaised"/> entra no outbox na mesma transação (CA 1). Título que não é de aplicativo não gera nada (CA 4).
/// </summary>
public sealed class PartnerReceivableNotices(IFinanceDb db, IEventPublisher events, TimeProvider clock)
{
    /// <summary>Publica o aviso <paramref name="type"/> com a foto do título agora. Só adiciona ao DbContext: quem chama grava.</summary>
    public async Task RaiseAsync(Receivable receivable, string type, DateOnly? paidOn = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receivable);
        if (receivable.Origin != DocumentOrigin.PartnerApp || receivable.OriginId is not { } partnerId)
        {
            return;
        }

        var partner = db.PartnerReceivables.Local.FirstOrDefault(p => p.Id == partnerId)
            ?? await db.PartnerReceivables.AsNoTracking().FirstOrDefaultAsync(p => p.Id == partnerId, cancellationToken);
        if (partner is null)
        {
            return;
        }

        events.Publish(PartnerReceivableNoticeRules.Notice(type, partner, receivable, paidOn, clock.GetUtcNow()));
    }
}

/// <summary>Regras puras dos avisos de título (INT-10): a foto do título no evento e o <c>data</c> mínimo do aviso (CA 3). Testadas por unidade.</summary>
public static class PartnerReceivableNoticeRules
{
    /// <summary>Os únicos campos do <c>data</c> (CA 3): ids, código do aplicativo, número, situação, valor e datas.</summary>
    public static readonly IReadOnlyList<string> Fields = ["id", "external_id", "number", "status", "amount", "due_date", "paid_on", "party_id"];

    public static PartnerReceivableNoticeRaised Notice(string type, PartnerReceivable partner, Receivable receivable, DateOnly? paidOn, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(partner);
        ArgumentNullException.ThrowIfNull(receivable);
        if (!PartnerReceivableNoticeTypes.All.Contains(type, StringComparer.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "Tipo de aviso de título desconhecido.");
        }

        return new PartnerReceivableNoticeRaised(type, partner.AppId, receivable.Id, partner.ExternalId, receivable.Number, PartnerReceivableRules.StatusCode(receivable.Status),
            receivable.Amount, receivable.DueDate, type == PartnerReceivableNoticeTypes.Settled ? paidOn : null, receivable.PartyId, now);
    }

    /// <summary><c>data</c> do aviso, na ordem do contrato: o <c>id</c> é o do título no ERP (o mesmo <c>receivable_id</c> dos avisos <c>billing_slip.*</c>).</summary>
    public static Dictionary<string, object?> Data(PartnerReceivableNoticeRaised notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = notice.ReceivableId, ["external_id"] = notice.ExternalId, ["number"] = notice.Number, ["status"] = notice.Status, ["amount"] = notice.Amount,
            ["due_date"] = notice.DueDate, ["paid_on"] = notice.PaidOn, ["party_id"] = notice.PartyId,
        };
    }

    /// <summary>
    /// Depois de uma baixa (CA 1 e 6): quitou, <c>receivable.settled</c>; estorno que reabre o título quitado (<paramref name="wasPaid"/>), <c>receivable.issued</c> de
    /// novo com a situação aberta; baixa parcial ou estorno de baixa parcial (o título já estava aberto para o aplicativo), nenhum.
    /// </summary>
    public static string? AfterSettlement(ReceivableStatus status, bool reversal, bool wasPaid) =>
        reversal ? (wasPaid && status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid ? PartnerReceivableNoticeTypes.Issued : null)
        : status == ReceivableStatus.Paid ? PartnerReceivableNoticeTypes.Settled
        : null;

    /// <summary>
    /// Estorno que conta no ciclo do aviso de vencido (CA 2): só o da baixa que quitou o título (o principal cobriu o saldo de antes), o mesmo que reabre o título
    /// e avisa <c>receivable.issued</c>. Estorno de baixa parcial não abre ciclo novo.
    /// </summary>
    public static bool ReopensCycle(decimal principal, decimal balanceBefore) => principal >= balanceBefore;

    /// <summary>Vencido sem quitação (CA 2): aberto ou com baixa parcial, com vencimento antes de hoje.</summary>
    public static bool IsOverdue(ReceivableStatus status, DateOnly? dueDate, DateOnly today) =>
        status is ReceivableStatus.Open or ReceivableStatus.PartiallyPaid && dueDate is { } due && due < today;
}

/// <summary>
/// Rotina diária do aviso de vencido (INT-10 CA 2), dentro do job <c>finance-overdue-receivables</c> do tenant: um <c>receivable.overdue</c> por título de aplicativo
/// vencido sem quitação, marcado em <see cref="PartnerReceivableOverdueNotice"/> (título + vencimento + ciclo). Cada título grava sozinho; a marca repetida (rotina
/// em paralelo) esbarra na chave única e o aviso não sai de novo.
/// </summary>
public sealed class PartnerReceivableOverdueNotices(IFinanceDb db, PartnerReceivableNotices notices, TimeProvider clock)
{
    public const string UniqueIndex = "ux_partner_receivable_overdue_notices_cycle";
    public const int BatchSize = 500;

    /// <summary>Publica os avisos de vencido que faltam; devolve quantos saíram.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var published = 0;
        while (true)
        {
            var due = await (from r in db.Receivables.AsNoTracking()
                             join p in db.PartnerReceivables.AsNoTracking() on r.Id equals p.ReceivableId
                             where r.Origin == DocumentOrigin.PartnerApp && (r.Status == ReceivableStatus.Open || r.Status == ReceivableStatus.PartiallyPaid)
                                 && r.DueDate != null && r.DueDate < today
                             select new
                             {
                                 r.Id, PartnerId = p.Id, DueDate = r.DueDate!.Value,
                                 Cycle = db.ReceivableSettlements.Count(s => s.ReceivableId == r.Id && s.ReversedAt != null && s.Principal >= s.BalanceBefore), // ReopensCycle
                             })
                .Where(x => !db.PartnerReceivableOverdueNotices.Any(n => n.PartnerReceivableId == x.PartnerId && n.DueDate == x.DueDate && n.Cycle == x.Cycle))
                // INT-18 CA 27 (P1): com operação do aplicativo aguardando aprovação, o aviso do vencido fica pausado; decidida, sai na rodada seguinte.
                .Where(x => !db.PartnerPendingOperations.Any(o => o.PartnerReceivableId == x.PartnerId && o.Status == PartnerOperationStatuses.Pending))
                .OrderBy(x => x.Id).Take(BatchSize).ToListAsync(cancellationToken);
            if (due.Count == 0)
            {
                return published;
            }

            var progressed = false;
            foreach (var item in due)
            {
                var receivable = await db.Receivables.AsNoTracking().FirstAsync(r => r.Id == item.Id, cancellationToken);
                if (!PartnerReceivableNoticeRules.IsOverdue(receivable.Status, receivable.DueDate, today) || receivable.DueDate != item.DueDate)
                {
                    continue; // mudou entre a consulta e agora: a próxima passada confere de novo
                }

                db.PartnerReceivableOverdueNotices.Add(new PartnerReceivableOverdueNotice
                {
                    PartnerReceivableId = item.PartnerId, ReceivableId = item.Id, DueDate = item.DueDate, Cycle = item.Cycle, CreatedAt = clock.GetUtcNow(),
                });
                await notices.RaiseAsync(receivable, PartnerReceivableNoticeTypes.Overdue, null, cancellationToken);
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                    published++;
                    progressed = true;
                }
                catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, UniqueIndex))
                {
                    // Outra execução marcou o mesmo título no mesmo ciclo: a marca e o evento deste escopo são descartados.
                    db.ChangeTracker.Clear();
                }
            }

            if (!progressed || due.Count < BatchSize)
            {
                return published;
            }
        }
    }
}

/// <summary>
/// Tradutor dos avisos de título para os <c>receivable.*</c> do catálogo (INT-10 CA 1 a 4): vai só para a inscrição do aplicativo dono do título
/// (<see cref="OutboundWebhookMessage.OwnerAppId"/>), com o <c>data</c> mínimo. Roda na transação do consumidor (outbox + inbox).
/// </summary>
public sealed class PartnerReceivableWebhooks(IOutboundWebhookPublisher publisher) : IIntegrationEventConsumer<PartnerReceivableNoticeRaised>
{
    public Task HandleAsync(PartnerReceivableNoticeRaised integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        return publisher.PublishAsync(new OutboundWebhookMessage(integrationEvent.Type, integrationEvent.ReceivableId, integrationEvent.OccurredAt,
            PartnerReceivableNoticeRules.Data(integrationEvent), integrationEvent.AppId), cancellationToken);
    }
}
