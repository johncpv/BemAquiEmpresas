using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// O que o envio e a conferência do estoque usam em comum (MKT-00g2): a saúde da importação de pedidos (CA 12), o aviso dos retidos a quem aprova (CA 15), o tempo
/// do movimento à chamada (CA 8) e o texto seguro da recusa do canal (CA 20).
/// </summary>
public sealed class StockSendSupport(
    IMarketplacesDb db, IChannelHealth health, INotificationService notifications, IUserDirectory users, IOptions<PublishedStockOptions> options, TimeProvider clock)
{
    public const string HeldNotificationType = "marketplaces.stock_held";
    public const string HeldLink = "/app/canais/retidos";
    public const string WaitingOrders = "Aguardando importar os pedidos";
    public const string RejectedFallback = "O canal recusou o estoque deste anúncio.";

    private PublishedStockOptions Options => options.Value;

    /// <summary>
    /// A importação dos pedidos da conta está em falta (CA 12)? Chave desligada, pedido a importar na fila ou em execução, pedido que parou (fila morta ou recusa) nas
    /// últimas 24 h, pendência "Não foi possível importar o pedido" aberta, ou a última varredura de pedidos mais velha que o limite. Enquanto estiver, só a correção
    /// para baixo sai: subir pode devolver ao canal uma unidade vendida lá.
    /// </summary>
    public async Task<bool> OrdersBehindAsync(ChannelAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (!account.ImportOrdersEnabled)
        {
            return true;
        }

        var now = clock.GetUtcNow();
        var day = now.AddHours(-24);
        string[] kinds = [OrderSyncKinds.Fetch, OrderSyncKinds.Sweep];
        if (await db.SyncRequests.AnyAsync(r => r.AccountId == account.Id && kinds.Contains(r.Kind)
                && (r.Status == SyncRequestStatus.Pending || r.Status == SyncRequestStatus.Running
                    || ((r.Status == SyncRequestStatus.DeadLettered || r.Status == SyncRequestStatus.Failed) && r.UpdatedAt >= day)), cancellationToken))
        {
            return true;
        }

        if (await db.HealthEvents.AnyAsync(h => h.AccountId == account.Id && h.Kind == HealthKinds.OrderImportFailed && h.ResolvedAt == null, cancellationToken))
        {
            return true;
        }

        var mark = await db.SyncCursors.AsNoTracking().Where(c => c.AccountId == account.Id && c.Kind == OrderSyncKinds.CursorMark).Select(c => c.LastRunAt).FirstOrDefaultAsync(cancellationToken);
        var reference = mark ?? account.ImportOrdersEnabledAt ?? now;
        return reference < now.AddMinutes(-Options.OrdersLateMinutes);
    }

    /// <summary>
    /// Avisa quem tem <c>marketplaces.approve</c> (CA 15): "N envios de estoque retidos: confira antes de publicar", agrupado por conta e por hora, com o evento de
    /// saúde. Sem retidos, o evento fecha.
    /// </summary>
    public async Task HeldChangedAsync(ChannelAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var links = db.ListingLinks.Where(k => k.AccountId == account.Id).Select(k => k.Id);
        var held = await db.PublishedStates.CountAsync(s => links.Contains(s.LinkId) && s.StockStatus == PublishedStockStatus.Held, cancellationToken);
        if (held == 0)
        {
            await health.ResolveAsync(account.Id, HealthKinds.StockPublishHeld, "held", cancellationToken);
            return;
        }

        var title = HeldTitle(held);
        await health.RecordAsync(account.Id, HealthKinds.StockPublishHeld, "held", HealthSeverity.Warning, title, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var key = $"mkt-held:{account.Id}:{now:yyyyMMddHH}";
        foreach (var user in await users.UsersWithPermissionAsync("marketplaces.approve", cancellationToken))
        {
            await notifications.NotifyGroupedAsync(user, HeldNotificationType, title + " (" + account.DisplayName + ")", HeldLink, key, cancellationToken);
        }
    }

    public static string HeldTitle(int count) =>
        count == 1 ? "1 envio de estoque retido: confira antes de publicar" : $"{count} envios de estoque retidos: confira antes de publicar";

    /// <summary>
    /// Tempo do movimento à chamada (CA 8): o percentil 95 da janela por conta. Acima do alvo, "Envio de estoque atrasado" na Saúde; de volta ao alvo, fecha.
    /// </summary>
    public async Task<int?> LatencyP95Async(Guid accountId, CancellationToken cancellationToken = default)
    {
        var since = clock.GetUtcNow().AddMinutes(-Options.LatencyWindowMinutes);
        var values = await db.StockSendLogs.AsNoTracking().Where(l => l.AccountId == accountId && l.At >= since && l.LatencyMs != null)
            .OrderByDescending(l => l.At).Take(1000).Select(l => l.LatencyMs!.Value).ToListAsync(cancellationToken);
        return Percentile95(values);
    }

    public static int? Percentile95(IReadOnlyCollection<int> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return null;
        }

        var sorted = values.OrderBy(v => v).ToList();
        var index = (int)Math.Ceiling(sorted.Count * 0.95) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }

    public async Task LatencyRecordedAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var p95 = await LatencyP95Async(accountId, cancellationToken);
        if (p95 is { } ms && ms > Options.TargetSeconds * 1000)
        {
            await health.RecordAsync(accountId, HealthKinds.StockPublishLate, "latency", HealthSeverity.Warning,
                $"Envio de estoque atrasado: chega ao canal em cerca de {Math.Round(ms / 1000.0)} s (alvo {Options.TargetSeconds} s).", cancellationToken);
        }
        else
        {
            await health.ResolveAsync(accountId, HealthKinds.StockPublishLate, "latency", cancellationToken);
        }
    }

    /// <summary>A mensagem da recusa do canal que fica gravada (CA 20): a mensagem segura do conector, curta e sem HTML; fora disso, o texto neutro.</summary>
    public static string SafeText(string? message) =>
        message is { Length: > 0 and <= ChannelValues.SafeMessageMax } && ChannelValues.IsSafeMessage(message) && message.IndexOfAny(['<', '>']) < 0 ? message : RejectedFallback;
}
