using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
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
        var rejected = await StatesOf(account.Id).CountAsync(s => s.PriceStatus == PublishedPriceStatus.RejectedByChannel, cancellationToken);
        await ToggleAsync(account.Id, HealthKinds.PriceBelowMinimum, "below_minimum", below,
            n => n == 1 ? "1 anúncio com o preço da tabela abaixo do mínimo: o canal não foi atualizado. Ver tabela de preço."
                : $"{n} anúncios com o preço da tabela abaixo do mínimo: o canal não foi atualizado. Ver tabela de preço.", cancellationToken);
        await ToggleAsync(account.Id, HealthKinds.PriceWithoutMinimum, "no_minimum", noMinimum,
            n => n == 1 ? "1 anúncio sem preço mínimo: o preço não é publicado. Definir o mínimo." : $"{n} anúncios sem preço mínimo: o preço não é publicado. Definir o mínimo.",
            cancellationToken);
        await ToggleAsync(account.Id, HealthKinds.PriceWithoutList, "no_price", noPrice,
            n => n == 1 ? "1 anúncio sem preço na tabela: o preço não é publicado." : $"{n} anúncios sem preço na tabela: o preço não é publicado.", cancellationToken);
        await ToggleAsync(account.Id, HealthKinds.PriceRejected, "rejected", rejected,
            n => n == 1 ? "1 anúncio com o preço recusado pelo canal: tentamos de novo em 24 h ou com \"Reenviar preço\"."
                : $"{n} anúncios com o preço recusado pelo canal: tentamos de novo em 24 h ou com \"Reenviar preço\".", cancellationToken, HealthSeverity.Info);
    }

    private async Task ToggleAsync(
        Guid accountId, string kind, string reference, int count, Func<int, string> message, CancellationToken cancellationToken, HealthSeverity severity = HealthSeverity.Warning)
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
            await health.RecordAsync(accountId, kind, reference, severity, text, cancellationToken);
        }
    }

    public const string DeactivatedMessage = "A tabela de preço desta conta foi desativada ou saiu da vigência: escolha outra.";

    /// <summary>
    /// A tabela da conta não vale hoje (CA 5 e revisão A3): "Enviar preço" desliga, as aprovações se apagam, os preços publicados ficam como estão e o alerta abre.
    /// Nunca cai na tabela padrão.
    /// </summary>
    public async Task ListUnavailableAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account?.PriceListId is not { } listId)
        {
            return;
        }

        if (account.TurnOffPublishPrice())
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        await ForgetApprovalsAsync(accountId, cancellationToken);
        await health.RecordAsync(accountId, HealthKinds.PriceListDeactivated, listId.ToString("N"), HealthSeverity.Warning, DeactivatedMessage, cancellationToken);
    }

    /// <summary>Desligar "Enviar preço" apaga as aprovações de preço da conta (revisão B3): ligar de novo pede nova conferência.</summary>
    public async Task ForgetApprovalsAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var approved = await StatesOf(accountId).Where(s => s.PriceApprovedAt != null).ToListAsync(cancellationToken);
        foreach (var state in approved)
        {
            state.PriceForgetApproval();
        }

        if (approved.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// O preço que está no canal ficou abaixo do mínimo (revisão M4), com a chave ligada ou desligada: o menor entre o publicado e o lido, contra o mínimo vezes as
    /// unidades. Alerta agrupado próprio, aberto enquanto houver anúncio assim.
    /// </summary>
    public async Task PublishedBelowMinimumAsync(Guid accountId, IReadOnlyCollection<PriceTargetLine> lines, CancellationToken cancellationToken = default)
    {
        var ids = lines.Select(l => l.LinkId).ToList();
        var published = await db.PublishedStates.AsNoTracking().Where(s => ids.Contains(s.LinkId)).ToDictionaryAsync(s => s.LinkId, s => s.PricePublished, cancellationToken);
        var count = lines.Count(l => l.Minimum is { } minimum
            && new[] { published.GetValueOrDefault(l.LinkId), l.ChannelPriceRead }.Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty(decimal.MaxValue).Min() is var low
            && low != decimal.MaxValue && PriceFloor.IsBelow(low, minimum));
        await ToggleAsync(accountId, HealthKinds.PricePublishedBelowMinimum, "published_below_minimum", count,
            n => n == 1 ? "1 anúncio com o preço no canal abaixo do mínimo: ajuste a tabela da conta ou o anúncio."
                : $"{n} anúncios com o preço no canal abaixo do mínimo: ajuste a tabela da conta ou o anúncio.", cancellationToken);
    }

    /// <summary>A situação conta para os alertas agrupados? (abaixo do mínimo, sem mínimo, sem preço, recusado pelo canal)</summary>
    public static bool CountsForAlerts(PublishedPriceStatus? status, string? reason) =>
        status is PublishedPriceStatus.BelowMinimum or PublishedPriceStatus.RejectedByChannel
        || (status == PublishedPriceStatus.Skipped && reason is PriceSkipReasons.NoMinimumPrice or PriceSkipReasons.NoPrice);
}
