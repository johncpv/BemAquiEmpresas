using BemAqui.BuildingBlocks.Agenda;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerLimits;

/// <summary>Minha pauta (DSH-04) do teto de baixas (INT-18 CA 20): as operações dos aplicativos aguardando aprovação, para quem tem <c>finance.approve</c>.</summary>
public sealed class PartnerLimitAgendaSource(IFinanceDb db) : IAgendaSource
{
    private static readonly AgendaCategory[] Declared =
    [
        new(PartnerReceivableService.PendingNotification, "finance", "finance.approve", AgendaTier.Unblocks, "as baixas de aplicativos aguardando aprovação"),
    ];

    public string Module => "finance";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = new List<AgendaItem>();
        if (request.Wants(PartnerReceivableService.PendingNotification))
        {
            var pending = await db.PartnerPendingOperations.AsNoTracking().Where(o => o.Status == PartnerOperationStatuses.Pending).OrderBy(o => o.RequestedAt)
                .Select(o => new { o.AppName, o.Kind, o.Amount, o.RequestedAt }).ToListAsync(cancellationToken);
            if (pending.Count > 0)
            {
                var entries = pending.Take(AgendaLimits.EntriesPerCategory)
                    .Select(o => new AgendaEntry($"{o.AppName}: {PartnerOperationTexts.Kind(o.Kind)}", null, PartnerReceivableService.QueueLink, null, o.Amount)).ToList();
                var title = pending.Count == 1 ? "1 operação de aplicativo aguarda aprovação" : $"{pending.Count} operações de aplicativos aguardam aprovação";
                items.Add(new AgendaItem(PartnerReceivableService.PendingNotification, title,
                    "Passaram do teto de baixas automáticas (ou da alçada de cancelamento). Enquanto aguardam, o título não muda e a régua fica pausada.",
                    PartnerReceivableService.QueueLink, null, pending.Sum(o => o.Amount), AgendaTier.Unblocks, pending.Count, "Ver a fila", entries));
            }
        }

        return items;
    }
}

/// <summary>
/// Minha pauta (DSH-04) do teto de baixas (INT-18 CA 19): o aplicativo que passou de 80% do teto em 5 dias do mês, para quem tem <c>partner_apps.set_limits</c>,
/// com o link que abre a seção já com a sugestão. Fonte do módulo dos aplicativos parceiros (a categoria e a permissão são dele); o dado mora no financeiro.
/// </summary>
public sealed class PartnerLimitNearAgendaSource(IFinanceDb db) : IAgendaSource
{
    public const string LimitNearAgenda = "partner_apps.limit_near";

    private static readonly AgendaCategory[] Declared =
    [
        new(LimitNearAgenda, "partner_apps", "partner_apps.set_limits", AgendaTier.DueSoon, "os aplicativos perto do teto de baixas"),
    ];

    public string Module => "partner_apps";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = new List<AgendaItem>();
        if (request.Wants(LimitNearAgenda))
        {
            var first = new DateOnly(request.Today.Year, request.Today.Month, 1);
            var near = await db.PartnerLimitUsage.AsNoTracking().Where(u => u.Day >= first && u.Day <= request.Today && u.Near).GroupBy(u => u.ClientId)
                .Select(g => new { ClientId = g.Key, Days = g.Count() }).Where(g => g.Days >= PartnerLimitRules.NearDaysPerMonth).ToListAsync(cancellationToken);
            if (near.Count > 0)
            {
                var names = await db.PartnerReceivables.AsNoTracking().Where(p => near.Select(n => n.ClientId).Contains(p.ClientId))
                    .GroupBy(p => p.ClientId).Select(g => new { ClientId = g.Key, Name = g.Max(p => p.AppName) }).ToDictionaryAsync(g => g.ClientId, g => g.Name, cancellationToken);
                var entries = near.Take(AgendaLimits.EntriesPerCategory)
                    .Select(n => new AgendaEntry(names.GetValueOrDefault(n.ClientId) ?? n.ClientId, $"acima de 80% do teto em {n.Days} dias deste mês",
                        PartnerReceivableService.LimitsLink(n.ClientId) + "&sugestao=1", null, null)).ToList();
                var title = near.Count == 1 ? "1 aplicativo perto do teto de baixas" : $"{near.Count} aplicativos perto do teto de baixas";
                items.Add(new AgendaItem(LimitNearAgenda, title,
                    "O uso passou de 80% do teto em 5 dias do mês. Ajuste o limite para as baixas não pararem na fila de aprovação.",
                    entries[0].Link, null, null, AgendaTier.DueSoon, near.Count, "Ajustar limite", entries));
            }
        }

        return items;
    }
}
