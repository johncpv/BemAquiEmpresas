using System.Globalization;
using BemAqui.BuildingBlocks.Agenda;
using BemAqui.Commercial.Domain;
using BemAqui.HR.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Horas do projeto na Minha pauta (EXE-04b CA 8):
/// <list type="bullet">
/// <item>"Cargo {cargo} sem custo-hora: {n} lançamentos sem custo." para quem tem <c>hr.edit</c> (quem informa o custo-hora). A categoria é do módulo
/// <c>projects</c> (regra da pauta: a permissão é do módulo da fonte), com <c>projects.view</c>, e a fonte confere <c>hr.edit</c> por dentro.</item>
/// <item>"Etapa {letra} {nome} de {projeto} passou do previsto ({lançadas} de {previstas} h)." para o responsável do projeto, com "Ver horas".</item>
/// </list>
/// Só projetos de serviço abertos (não encerrados nem cancelados).
/// </summary>
public sealed class ProjectTimeAgendaSource(ICommercialDb db, IEmployees employees) : IAgendaSource
{
    public const string PositionsWithoutCost = "projects.time_positions_without_cost";
    public const string StagesOverPlanned = "projects.time_stages_over_planned";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly AgendaCategory[] Declared =
    [
        new(PositionsWithoutCost, "projects", "projects.view", AgendaTier.Overdue, "os cargos sem custo-hora nas horas dos projetos"),
        new(StagesOverPlanned, "projects", "projects.view", AgendaTier.Overdue, "as etapas que passaram das horas previstas"),
    ];

    public string Module => "projects";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = new List<AgendaItem>();
        if (request.Wants(PositionsWithoutCost) && request.Permissions.Has("hr.edit") && await PositionsAsync(cancellationToken) is { } positions)
        {
            items.Add(positions);
        }

        if (request.Wants(StagesOverPlanned) && await OverPlannedAsync(request.UserId, cancellationToken) is { } over)
        {
            items.Add(over);
        }

        return items;
    }

    private IQueryable<Project> OpenProjects =>
        db.Projects.AsNoTracking().Where(p => p.ExecutionKind == ExecutionKind.Service && p.Status != ProjectStatus.Closed && p.Status != ProjectStatus.Cancelled
            && !db.Contracts.Any(c => c.Id == p.ContractId && c.Status == ContractStatus.Cancelled));

    private async Task<AgendaItem?> PositionsAsync(CancellationToken ct)
    {
        var rows = await (from e in db.ProjectTimeEntries.AsNoTracking()
                          join p in OpenProjects on e.ProjectId equals p.Id
                          where e.CostMissing && e.DeletedAt == null && e.PositionId != null
                          group e by new { e.PositionId, e.EmployeeId } into g
                          select new { PositionId = g.Key.PositionId!.Value, g.Key.EmployeeId, Count = g.Count() }).ToListAsync(ct);
        var missing = rows.GroupBy(r => r.PositionId).Select(g => new { PositionId = g.Key, Count = g.Sum(r => r.Count), Sample = g.First().EmployeeId }).ToList();
        if (missing.Count == 0)
        {
            return null;
        }

        // O RH não tem contrato de nome do cargo: o nome vem do funcionário que lançou (cargo atual dele; se mudou, "cargo anterior").
        var people = (await employees.FindAsync(missing.Select(m => m.Sample).Distinct().ToList(), ct)).ToDictionary(e => e.Id);
        var ordered = missing.Select(m => (m.PositionId, Name: people.TryGetValue(m.Sample, out var e) && e.PositionId == m.PositionId ? e.PositionName : "Cargo anterior", m.Count))
            .OrderByDescending(p => p.Count).ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList();
        var entries = ordered.Sum(p => p.Count);
        return new AgendaItem(
            PositionsWithoutCost,
            AgendaText.Count(ordered.Count, "cargo sem custo-hora nas horas dos projetos", "cargos sem custo-hora nas horas dos projetos"),
            AgendaText.Sentence(AgendaText.Count(entries, "lançamento de horas ficou sem custo", "lançamentos de horas ficaram sem custo")),
            "/app/rh/cargos", null, null, AgendaTier.Overdue, ordered.Count, "Informar custo-hora",
            [.. ordered.Take(AgendaLimits.EntriesPerCategory).Select(p => new AgendaEntry(
                PositionMessage(p.Name, p.Count), null, "/app/rh/cargos?cargo=" + p.PositionId, null, null))]);
    }

    private async Task<AgendaItem?> OverPlannedAsync(Guid me, CancellationToken ct)
    {
        var rows = await (from s in db.ProjectServiceStages.AsNoTracking()
                          join p in OpenProjects on s.ProjectId equals p.Id
                          where p.ManagerUserId == me && s.PlannedHours > 0
                          let minutes = db.ProjectTimeEntries.Where(e => e.StageId == s.Id && e.DeletedAt == null).Sum(e => (int?)e.Minutes) ?? 0
                          where minutes > s.PlannedHours * 60
                          orderby p.Number, s.Sequence
                          select new { ProjectId = p.Id, p.Number, s.Code, s.Name, s.PlannedHours, Minutes = minutes }).Take(100).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return null;
        }

        return new AgendaItem(
            StagesOverPlanned, AgendaText.Count(rows.Count, "etapa passou das horas previstas", "etapas passaram das horas previstas"), "As horas lançadas já passam do previsto na etapa.",
            null, null, null, AgendaTier.Overdue, rows.Count, "Ver horas",
            [.. rows.Take(AgendaLimits.EntriesPerCategory).Select(r => new AgendaEntry(
                OverMessage(r.Code, r.Name, r.Number, ProjectTimeRules.Hours(r.Minutes), r.PlannedHours), null, $"/app/projetos/{r.ProjectId}?aba=horas", null, null))]);
    }

    /// <summary>"Cargo {cargo} sem custo-hora: {n} lançamentos sem custo." (CA 8).</summary>
    public static string PositionMessage(string position, int count) =>
        $"Cargo {position} sem custo-hora: {AgendaText.Count(count, "lançamento sem custo", "lançamentos sem custo")}.";

    /// <summary>"Etapa {letra} {nome} de {projeto} passou do previsto ({lançadas} de {previstas} h)." (CA 8).</summary>
    public static string OverMessage(string code, string name, string project, decimal logged, decimal planned) =>
        $"Etapa {code} {name} de {project} passou do previsto ({Hours(logged)} de {Hours(planned)} h).";

    private static string Hours(decimal hours) => hours.ToString("0.##", PtBr);
}
