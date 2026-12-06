using BemAqui.BuildingBlocks.Agenda;
using BemAqui.BuildingBlocks.Integration;

namespace BemAqui.Finance.Application.PartnerHealth;

/// <summary>
/// Minha pauta (DSH-04) do lote de aplicativo que não chegou (INT-15 CA 2): para quem tem <c>finance.view</c>, cada conta em que um aplicativo parceiro visível na
/// empresa deixou de mandar o lote de um dia útil com extrato, depois do prazo (padrão 2 dias úteis). Uma linha por aplicativo e conta, com o dia mais antigo que falta.
/// O link vai às Liquidações do Financeiro (a tela que quem tem <c>finance.view</c> abre); a saúde do aplicativo mostra o mesmo item.
/// </summary>
public sealed class PartnerBatchAgendaSource(PartnerHealthService health, IPartnerAppAccess access) : IAgendaSource
{
    public const string MissingBatch = "finance.partner_batch_missing";

    private const string Link = "/app/financeiro/liquidacoes";

    private static readonly AgendaCategory[] Declared =
    [
        new(MissingBatch, "finance", "finance.view", AgendaTier.Overdue, "os lotes de aplicativo que não chegaram"),
    ];

    public string Module => "finance";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Wants(MissingBatch))
        {
            return [];
        }

        var scans = await health.ScanAsync(null, request.Today, reconciliation: false, cancellationToken);
        var missing = new List<PartnerHealthService.AccountScan>();
        foreach (var scan in scans.Where(s => s.Missing.Count > 0))
        {
            if (await access.FindVisibleAsync(scan.ClientId, cancellationToken) is not null)
            {
                missing.Add(scan);
            }
        }

        if (missing.Count == 0)
        {
            return [];
        }

        var ordered = missing.OrderBy(s => s.Missing[0]).ThenBy(s => s.AppName, StringComparer.CurrentCulture).ToList();
        var days = ordered.Sum(s => s.Missing.Count);
        var entries = ordered.Take(AgendaLimits.EntriesPerCategory)
            .Select(s => new AgendaEntry($"Falta o lote de {PartnerHealthRules.DayLabel(s.Missing[0])}", $"{s.AppName} · {s.AccountName}" +
                (s.Missing.Count > 1 ? $" · mais {s.Missing.Count - 1} {(s.Missing.Count == 2 ? "dia" : "dias")}" : string.Empty), Link, s.Missing[0], null))
            .ToList();
        var title = days == 1 ? "1 lote de aplicativo não chegou" : $"{days} lotes de aplicativo não chegaram";
        return
        [
            new AgendaItem(MissingBatch, title, "O aplicativo não mandou o lote do dia no prazo. Sem ele, o caixa do dia não concilia e o mês não fecha.", Link,
                ordered[0].Missing[0], null, AgendaTier.Overdue, days, "Ver liquidações", entries),
        ];
    }
}
