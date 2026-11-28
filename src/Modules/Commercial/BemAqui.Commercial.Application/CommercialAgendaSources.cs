using BemAqui.BuildingBlocks.Agenda;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Parties.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Detector de Projetos para a Minha pauta (DSH-04 CA 2): aditivo aguardando aprovação, para quem tem <c>projects.approve</c>, menos o
/// autor; a exceção é a mesma do <c>canDecide</c> do aditivo (COM-07, D6): o Proprietário único, ou com o parâmetro ligado, decide o próprio.
/// </summary>
public sealed class ProjectsAgendaSource(ICommercialDb db, IUserDirectory users, IFinanceParameters financeParameters, BemAqui.Commercial.Contracts.IProjects projects) : IAgendaSource
{
    public const string AmendmentsPending = "projects.amendments_pending";

    /// <summary>EXE-01b CA 16: aceite do cliente pendente no projeto de serviço (o destinatário é o responsável do projeto).</summary>
    public const string AcceptancePending = "projects.acceptance_pending";

    /// <summary>Sem parcela ligada ao aceite, o lembrete aparece a partir de 7 dias corridos depois da entrega.</summary>
    public const int AcceptanceReminderDays = 7;

    /// <summary>EXE-03c CA 7: etapa pronta para começar e etapa atrasada (para o responsável da etapa); etapa aguardando aprovação.</summary>
    public const string StagesReady = "projects.stages_ready";
    public const string StagesLate = "projects.stages_late";
    public const string StagesAwaitingApproval = "projects.stages_awaiting_approval";

    private static readonly AgendaCategory[] Declared =
    [
        new(AmendmentsPending, "projects", "projects.approve", AgendaTier.Unblocks, "os aditivos aguardando aprovação"),
        new(AcceptancePending, "projects", "projects.view", AgendaTier.Unblocks, "os aceites do cliente pendentes"),
        new(StagesAwaitingApproval, "projects", "projects.approve", AgendaTier.Unblocks, "as etapas aguardando aprovação"),
        new(StagesLate, "projects", "projects.view", AgendaTier.Overdue, "as etapas atrasadas"),
        new(StagesReady, "projects", "projects.view", AgendaTier.DueSoon, "as etapas prontas para começar"),
    ];

    public string Module => "projects";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = new List<AgendaItem>();
        if (request.Wants(AmendmentsPending) && await AmendmentsAsync(request, cancellationToken) is { } amendments)
        {
            items.Add(amendments);
        }

        if (request.Wants(AcceptancePending) && await AcceptancesAsync(request, cancellationToken) is { } acceptances)
        {
            items.Add(acceptances);
        }

        items.AddRange(await StagesAsync(request, cancellationToken));
        return items;
    }

    /// <summary>
    /// Etapas do projeto de serviço na pauta (EXE-03c CA 7): prontas e atrasadas vão ao responsável da etapa; aguardando aprovação, a quem tem
    /// <c>projects.approve</c>. Pelo <c>IProjects.StageAgendaAsync</c>.
    /// </summary>
    private async Task<IReadOnlyList<AgendaItem>> StagesAsync(AgendaRequest request, CancellationToken ct)
    {
        var wantsReady = request.Wants(StagesReady);
        var wantsLate = request.Wants(StagesLate);
        var wantsApproval = request.Wants(StagesAwaitingApproval);
        if (!wantsReady && !wantsLate && !wantsApproval)
        {
            return [];
        }

        var stages = await projects.StageAgendaAsync(request.Today, ct);
        var me = request.UserId;
        var items = new List<AgendaItem>();
        var awaiting = stages.Where(s => s.Kind == BemAqui.Commercial.Contracts.StageAgendaKind.AwaitingApproval).ToList();
        if (wantsApproval && awaiting.Count > 0)
        {
            items.Add(new AgendaItem(
                StagesAwaitingApproval, AgendaText.Count(awaiting.Count, "etapa aguarda aprovação", "etapas aguardam aprovação"), "Quem concluiu espera a aprovação para seguir.",
                null, null, null, AgendaTier.Unblocks, awaiting.Count, "Aprovar etapa",
                [.. awaiting.Take(AgendaLimits.EntriesPerCategory).Select(s => new AgendaEntry(
                    $"Etapa {s.Code} {s.Name} de {s.ProjectNumber} aguarda aprovação", Short(s.ProjectName), StageLink(s.ProjectId), null, null))]));
        }

        var late = stages.Where(s => s.Kind == BemAqui.Commercial.Contracts.StageAgendaKind.Late && s.ResponsibleUserId == me && s.PlannedEnd is not null).OrderBy(s => s.PlannedEnd).ToList();
        if (wantsLate && late.Count > 0)
        {
            var oldest = late[0].PlannedEnd!.Value;
            items.Add(new AgendaItem(
                StagesLate, AgendaText.Count(late.Count, "etapa sua atrasada", "etapas suas atrasadas"),
                AgendaText.Sentence("a mais antiga devia terminar em " + AgendaText.DayMonth(oldest, request.Today)), null, oldest, null, AgendaTier.Overdue, late.Count,
                "Ver etapa",
                [.. late.Take(AgendaLimits.EntriesPerCategory).Select(s => new AgendaEntry(
                    $"Etapa {s.Code} de {s.ProjectNumber} atrasada desde {AgendaText.DayMonth(s.PlannedEnd!.Value, request.Today)}", Short(s.ProjectName), StageLink(s.ProjectId),
                    s.PlannedEnd, null))]));
        }

        var ready = stages.Where(s => s.Kind == BemAqui.Commercial.Contracts.StageAgendaKind.Ready && s.ResponsibleUserId == me).ToList();
        if (wantsReady && ready.Count > 0)
        {
            items.Add(new AgendaItem(
                StagesReady, AgendaText.Count(ready.Count, "etapa sua pronta para começar", "etapas suas prontas para começar"), "A etapa anterior foi concluída.",
                null, null, null, AgendaTier.DueSoon, ready.Count, "Iniciar etapa",
                [.. ready.Take(AgendaLimits.EntriesPerCategory).Select(s => new AgendaEntry(
                    $"Etapa {s.Code} {s.Name} de {s.ProjectNumber} pronta para começar", Short(s.ProjectName), StageLink(s.ProjectId), s.PlannedEnd, null))]));
        }

        return items;
    }

    private static string StageLink(Guid projectId) => $"/app/projetos/{projectId}?aba=etapas";

    /// <summary>
    /// Aceite do cliente pendente (EXE-01b CA 16): para o responsável do projeto (sem responsável, quem tem <c>projects.register_acceptance</c>).
    /// Com parcela ligada ao aceite, desde o dia da entrega ("libera R$ …"); sem parcela, a partir de 7 dias corridos depois da entrega.
    /// </summary>
    private async Task<AgendaItem?> AcceptancesAsync(AgendaRequest request, CancellationToken ct)
    {
        var me = request.UserId;
        var canRegister = request.Permissions.Has("projects.register_acceptance");
        var mine = (await projects.AwaitingAcceptanceAsync(request.Today, ct))
            .Where(p => p.ManagerUserId == me || (p.ManagerUserId is null && canRegister))
            .Where(p => p.AcceptanceAmount is not null ? p.DaysSinceDelivery >= 0 : p.DaysSinceDelivery >= AcceptanceReminderDays)
            .ToList();
        if (mine.Count == 0)
        {
            return null;
        }

        var total = mine.Sum(p => p.AcceptanceAmount ?? 0);
        var oldest = mine.Min(p => p.DeliveredOn);
        return new AgendaItem(
            AcceptancePending,
            AgendaText.Count(mine.Count, "aceite do cliente pendente", "aceites do cliente pendentes"),
            AgendaText.Sentence(total > 0 ? "libera " + AgendaText.Money(total) + " para cobrança" : null, "o mais antigo foi entregue em " + AgendaText.DayMonth(oldest, request.Today)),
            null, null, total > 0 ? total : null, AgendaTier.Unblocks, mine.Count, "Registrar aceite do cliente",
            [.. mine.Take(AgendaLimits.EntriesPerCategory).Select(p => new AgendaEntry(
                p.AcceptanceAmount is { } amount ? $"Aceite do cliente pendente: {p.Number}, libera {AgendaText.Money(amount)}" : $"Aceite do cliente pendente: {p.Number}",
                Short(p.Name), $"/app/projetos/{p.Id}?acao=aceite", null, p.AcceptanceAmount))]);
    }

    private async Task<AgendaItem?> AmendmentsAsync(AgendaRequest request, CancellationToken cancellationToken)
    {
        var me = request.UserId;
        var pending = db.ContractAmendments.AsNoTracking().Where(a => a.Status == AmendmentStatus.PendingApproval);
        if (!await MayDecideOwnAsync(me, cancellationToken))
        {
            pending = pending.Where(a => a.CreatedBy != me);
        }

        var count = await pending.CountAsync(cancellationToken);
        if (count == 0)
        {
            return null;
        }

        var total = await pending.SumAsync(a => a.ValueDelta, cancellationToken);
        var rows = await pending.OrderBy(a => a.SubmittedAt).Take(AgendaLimits.EntriesPerCategory)
            .Join(db.Contracts.AsNoTracking(), a => a.ContractId, c => c.Id, (a, c) => new { a.Id, a.ContractId, a.Number, a.Description, a.ValueDelta, a.SubmittedAt, Contract = c.Number })
            .ToListAsync(cancellationToken);
        var oldest = rows.Where(r => r.SubmittedAt != null).Select(r => r.SubmittedAt!.Value).DefaultIfEmpty().Min();
        var since = oldest == default ? null : "o mais antigo foi enviado em " + AgendaText.DayMonth(DateOnly.FromDateTime(BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(oldest).DateTime), request.Today);
        return new AgendaItem(
            AmendmentsPending,
            AgendaText.Count(count, "aditivo de contrato aguarda aprovação", "aditivos de contrato aguardam aprovação"),
            AgendaText.Sentence((total >= 0 ? "+" : string.Empty) + AgendaText.Money(total) + " no valor dos contratos", since),
            null, null, total, AgendaTier.Unblocks, count, "Aprovar",
            [.. rows.OrderBy(r => r.SubmittedAt).Select(r => new AgendaEntry(
                $"Aditivo {r.Number} do {r.Contract}", Short(r.Description), $"/app/contratos/{r.ContractId}/aditivos/{r.Id}", null, r.ValueDelta))]);
    }

    /// <summary>Regra do autor (D6): só o Proprietário de um membro, ou com o parâmetro ligado, aprova o próprio aditivo.</summary>
    private async Task<bool> MayDecideOwnAsync(Guid me, CancellationToken ct)
    {
        var owners = await users.OwnerIdsAsync(ct);
        return owners.Contains(me) && (owners.Count == 1 || (await financeParameters.LimitsAsync(ct)).OwnerCanApproveOwn);
    }

    private static string? Short(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Length > 80 ? text[..79] + "…" : text;
}

/// <summary>
/// Detector de Orçamentos para a Minha pauta (DSH-04 CA 2): orçamentos enviados do autor com validade em até 7 dias, para quem tem
/// <c>quotes.edit</c>. O autor é o criador da revisão atual ou da revisão 0 (o mesmo do "Vencendo" do funil).
/// </summary>
public sealed class QuotesAgendaSource(ICommercialDb db, IParties parties) : IAgendaSource
{
    public const string Expiring = "quotes.expiring";

    /// <summary>Validade em até 7 dias (ponto 16 da revisão).</summary>
    public const int HorizonDays = 7;

    private static readonly AgendaCategory[] Declared =
    [
        new(Expiring, "quotes", "quotes.edit", AgendaTier.DueSoon, "os orçamentos vencendo"),
    ];

    public string Module => "quotes";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Wants(Expiring))
        {
            return [];
        }

        var me = request.UserId;
        var today = request.Today;
        var limit = today.AddDays(HorizonDays);
        var expiring = db.Quotes.AsNoTracking().Where(q => q.IsCurrent && q.Status == QuoteStatus.Sent && q.ValidUntil != null && q.ValidUntil >= today && q.ValidUntil <= limit
            && (q.CreatedBy == me || db.Quotes.Any(o => o.Number == q.Number && o.Revision == 0 && o.CreatedBy == me)));
        var count = await expiring.CountAsync(cancellationToken);
        if (count == 0)
        {
            return [];
        }

        var total = await expiring.SumAsync(q => q.TotalPrice, cancellationToken);
        var first = (await expiring.MinAsync(q => q.ValidUntil, cancellationToken))!.Value;
        var rows = await expiring.OrderBy(q => q.ValidUntil).ThenByDescending(q => q.TotalPrice).Take(AgendaLimits.EntriesPerCategory)
            .Select(q => new { q.Id, q.Number, q.Revision, q.PartyId, q.ValidUntil, q.TotalPrice }).ToListAsync(cancellationToken);
        var ids = rows.Select(r => r.PartyId).Distinct().ToList();
        var names = (await parties.FindManyAsync(ids, cancellationToken)).ToDictionary(p => p.Id, p => p.TradeName ?? p.LegalName);
        return
        [
            new AgendaItem(
                Expiring,
                AgendaText.Count(count, "orçamento seu vence em breve", "orçamentos seus vencem em breve"),
                AgendaText.Sentence(AgendaText.Total(total), AgendaText.Due("o primeiro", first, today)),
                "/app/orcamentos/funil", first, total, AgendaTier.DueSoon, count, "Prorrogar validade",
                [.. rows.Select(r => new AgendaEntry(
                    r.Revision > 0 ? $"{r.Number} rev. {r.Revision}" : r.Number, names.GetValueOrDefault(r.PartyId), $"/app/orcamentos/{r.Id}?acao=prorrogar", r.ValidUntil, r.TotalPrice))]),
        ];
    }
}
