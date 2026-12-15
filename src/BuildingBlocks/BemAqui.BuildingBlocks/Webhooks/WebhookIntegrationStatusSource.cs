using System.Globalization;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Webhooks;

/// <summary>
/// Cartão "Eventos recebidos" da Central (ITG-02): avisos parados (falharam 10 vezes) e com falha nos últimos 30 dias, e quando chegou o último. Só contagens e
/// datas; nunca o conteúdo do aviso.
/// </summary>
public sealed class WebhookIntegrationStatusSource(BemAquiDbContext db, TimeProvider clock) : IIntegrationStatusSource
{
    public const int WindowDays = 30;

    private const string Link = "/app/configuracoes/integracoes/eventos";

    public IReadOnlyList<string> Keys { get; } = [IntegrationCatalog.Events];

    public async Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var since = clock.GetUtcNow().AddDays(-WindowDays);
        var counts = await db.WebhookEvents.AsNoTracking()
            .Where(e => e.ReceivedAt >= since && (e.Status == WebhookEventStatus.DeadLettered || e.Status == WebhookEventStatus.Failed))
            .GroupBy(e => e.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        var last = await db.WebhookEvents.AsNoTracking().OrderByDescending(e => e.ReceivedAt).Select(e => (DateTimeOffset?)e.ReceivedAt).FirstOrDefaultAsync(cancellationToken);
        return [Status(counts.FirstOrDefault(c => c.Key == WebhookEventStatus.DeadLettered)?.Count ?? 0, counts.FirstOrDefault(c => c.Key == WebhookEventStatus.Failed)?.Count ?? 0, last)];
    }

    public static IntegrationStatus Status(int stalled, int failed, DateTimeOffset? lastReceivedAt)
    {
        var summary = lastReceivedAt is { } at ? "Último aviso em " + Time.BusinessTime.ToBusiness(at).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : null;
        if (stalled > 0)
        {
            var label = stalled == 1 ? "1 aviso parado" : stalled.ToString(CultureInfo.InvariantCulture) + " avisos parados";
            return new IntegrationStatus(IntegrationCatalog.Events, IntegrationTone.Critical, label, "Corrija a causa e reprocesse o aviso parado.", summary,
                new IntegrationAction("Ver avisos parados", Link + "?situacao=DeadLettered"), [], [], []);
        }

        if (failed > 0)
        {
            var label = failed == 1 ? "1 aviso com falha" : failed.ToString(CultureInfo.InvariantCulture) + " avisos com falha";
            return new IntegrationStatus(IntegrationCatalog.Events, IntegrationTone.Warning, label, "O sistema tenta de novo sozinho; confira se continuar falhando.", summary,
                new IntegrationAction("Ver avisos", Link + "?situacao=Failed"), [], [], []);
        }

        return lastReceivedAt is null
            ? new IntegrationStatus(IntegrationCatalog.Events, IntegrationTone.Info, "Nenhum aviso ainda", "Os avisos aparecem aqui quando o banco, o Emissor ou um aplicativo mandarem.", null, null, [], [], [])
            : new IntegrationStatus(IntegrationCatalog.Events, IntegrationTone.Ok, "Sem aviso parado", "Os avisos recebidos estão sendo processados.", summary, null, [], [], []);
    }
}
