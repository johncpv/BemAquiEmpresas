using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Price;

/// <summary>
/// O que o envio e a conferência do preço usam em comum (MKT-00h): o aviso dos retidos a quem aprova (CA 16) e os alertas agrupados por conta da Saúde — "abaixo do
/// mínimo" (CA 10), "sem preço mínimo" (CA 11) e "sem preço na tabela" (CA 12). Só contagens: nada do comprador, nenhum custo.
/// </summary>
public sealed class PriceSendSupport(IMarketplacesDb db, IChannelHealth health, INotificationService notifications, IUserDirectory users, TimeProvider clock)
{
    public const string HeldNotificationType = "marketplaces.price_held";
    public const string HeldLink = "/app/canais/retidos";

    private IQueryable<PublishedState> StatesOf(Guid accountId)
    {
        var links = db.ListingLinks.Where(k => k.AccountId == accountId && k.Status == ListingLinkStatus.Confirmed).Select(k => k.Id);
        return db.PublishedStates.Where(s => links.Contains(s.LinkId));
    }

    /// <summary>"N preços retidos: confira antes de publicar" (CA 16) a quem tem <c>marketplaces.approve</c>, agrupado por conta e por hora; sem retidos, o evento fecha.</summary>
    public async Task HeldChangedAsync(ChannelAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var held = await StatesOf(account.Id).CountAsync(s => s.PriceStatus == PublishedPriceStatus.Held, cancellationToken);
        if (held == 0)
        {
            await health.ResolveAsync(account.Id, HealthKinds.PricePublishHeld, "held", cancellationToken);
            return;
        }

        var title = HeldTitle(held);
        await health.RecordAsync(account.Id, HealthKinds.PricePublishHeld, "held", HealthSeverity.Warning, title, cancellationToken);
        var key = $"mkt-price-held:{account.Id}:{clock.GetUtcNow().UtcDateTime:yyyyMMddHH}";
        foreach (var user in await users.UsersWithPermissionAsync("marketplaces.approve", cancellationToken))
        {
            await notifications.NotifyGroupedAsync(user, HeldNotificationType, title + " (" + account.DisplayName + ")", HeldLink, key, cancellationToken);
        }
    }

    public static string HeldTitle(int count) => count == 1 ? "1 preço retido: confira antes de publicar" : $"{count} preços retidos: confira antes de publicar";

    /// <summary>Os alertas agrupados da conta (CA 10 a 12): cada um aberto com a contagem enquanto houver anúncio na situação, fechado quando não houver.</summary>
    public async Task AlertsAsync(ChannelAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var counts = await StatesOf(account.Id)
            .Where(s => s.PriceStatus == PublishedPriceStatus.BelowMinimum
                || (s.PriceStatus == PublishedPriceStatus.Skipped && (s.PriceSkipReason == PriceSkipReasons.NoMinimumPrice || s.PriceSkipReason == PriceSkipReasons.NoPrice)))
            .GroupBy(s => new { s.PriceStatus, s.PriceSkipReason }).Select(g => new { g.Key.PriceStatus, g.Key.PriceSkipReason, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var below = counts.Where(c => c.PriceStatus == PublishedPriceStatus.BelowMinimum).Sum(c => c.Count);
        var noMinimum = counts.Where(c => c.PriceSkipReason == PriceSkipReasons.NoMinimumPrice && c.PriceStatus == PublishedPriceStatus.Skipped).Sum(c => c.Count);
        var noPrice = counts.Where(c => c.PriceSkipReason == PriceSkipReasons.NoPrice && c.PriceStatus == PublishedPriceStatus.Skipped).Sum(c => c.Count);
        await ToggleAsync(account.Id, HealthKinds.PriceBelowMinimum, "below_minimum", below,
            n => n == 1 ? "1 anúncio com o preço da tabela abaixo do mínimo: o canal não foi atualizado. Ver tabela de preço."
                : $"{n} anúncios com o preço da tabela abaixo do mínimo: o canal não foi atualizado. Ver tabela de preço.", cancellationToken);
        await ToggleAsync(account.Id, HealthKinds.PriceWithoutMinimum, "no_minimum", noMinimum,
            n => n == 1 ? "1 anúncio sem preço mínimo: o preço não é publicado. Definir o mínimo." : $"{n} anúncios sem preço mínimo: o preço não é publicado. Definir o mínimo.",
            cancellationToken);
        await ToggleAsync(account.Id, HealthKinds.PriceWithoutList, "no_price", noPrice,
            n => n == 1 ? "1 anúncio sem preço na tabela: o preço não é publicado." : $"{n} anúncios sem preço na tabela: o preço não é publicado.", cancellationToken);
    }

    private async Task ToggleAsync(Guid accountId, string kind, string reference, int count, Func<int, string> message, CancellationToken cancellationToken)
    {
        if (count == 0)
        {
            await health.ResolveAsync(accountId, kind, reference, cancellationToken);
            return;
        }

        var open = await db.HealthEvents.AsNoTracking().Where(h => h.AccountId == accountId && h.Kind == kind && h.Reference == reference && h.ResolvedAt == null)
            .Select(h => h.Message).FirstOrDefaultAsync(cancellationToken);
        var text = message(count);
        if (open != text)
        {
            // Só grava quando a contagem muda: o mesmo número não soma ocorrência a cada execução.
            await health.RecordAsync(accountId, kind, reference, HealthSeverity.Warning, text, cancellationToken);
        }
    }

    /// <summary>A situação conta para os alertas agrupados? (abaixo do mínimo, sem mínimo, sem preço)</summary>
    public static bool CountsForAlerts(PublishedPriceStatus? status, string? reason) =>
        status == PublishedPriceStatus.BelowMinimum
        || (status == PublishedPriceStatus.Skipped && reason is PriceSkipReasons.NoMinimumPrice or PriceSkipReasons.NoPrice);
}
