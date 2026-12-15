using BemAqui.BuildingBlocks.Agenda;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Configurator.Domain.Memorials;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Detector do Configurador para a Minha pauta (CFG-03c): os memoriais em sugestão cuja validação alguém pediu ("Pedir validação"), do mais antigo para o
/// mais novo. Sugestão sem pedido não entra: a pauta mostra o que alguém está esperando, não todo cálculo salvo. O pedido é limpo quando o memorial é
/// cancelado ou recalculado, e a validação o tira da fila pela situação. Módulo não liberado: o agregador nem chama a fonte.
/// </summary>
public sealed class ConfiguratorAgendaSource(IConfiguratorDb db, IUserDirectory users) : IAgendaSource
{
    public const string ValidationPending = "configurator.validation_pending";
    public const string ListLink = "/app/configurador/memoriais?pedidas=true";

    private static readonly AgendaCategory[] Declared =
    [
        new(ValidationPending, "configurator", ConfigurationNotifier.ApprovePermission, AgendaTier.Unblocks, "os memoriais a validar"),
    ];

    public string Module => "configurator";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Wants(ValidationPending))
        {
            return [];
        }

        var waiting = db.Configurations.AsNoTracking().Where(c => c.Status == ConfigurationStatus.Suggested && c.ValidationRequestedAt != null);
        var count = await waiting.CountAsync(cancellationToken);
        if (count == 0)
        {
            return [];
        }

        var rows = await waiting.OrderBy(c => c.ValidationRequestedAt).ThenBy(c => c.Number)
            .Take(AgendaLimits.EntriesPerCategory)
            .Select(c => new { c.Id, c.Number, c.ConfiguratorId, c.ValidationRequestedAt, c.ValidationRequestedBy })
            .ToListAsync(cancellationToken);
        var configurators = rows.Select(r => r.ConfiguratorId).Distinct().ToList();
        var names = await db.Configurators.IgnoreQueryFilters().AsNoTracking().Where(c => configurators.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var people = await users.DisplayNamesAsync([.. rows.Where(r => r.ValidationRequestedBy is not null).Select(r => r.ValidationRequestedBy!.Value)], cancellationToken);
        var oldest = DateOnly.FromDateTime(BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(rows[0].ValidationRequestedAt!.Value).DateTime);
        return
        [
            new AgendaItem(
                ValidationPending,
                AgendaText.Count(count, "memorial a validar", "memoriais a validar"),
                AgendaText.Sentence("o pedido mais antigo é de " + AgendaText.DayMonth(oldest, request.Today)),
                ListLink, null, null, AgendaTier.Unblocks, count, "Validar memorial",
                [.. rows.Select(r => new AgendaEntry(
                    r.Number,
                    (names.GetValueOrDefault(r.ConfiguratorId) ?? "Configurador") + (r.ValidationRequestedBy is { } by && people.TryGetValue(by, out var who) ? " · pedido por " + who : string.Empty),
                    ConfigurationNotifier.MemorialLink(r.Id), null, null))]),
        ];
    }
}
