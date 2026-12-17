using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>A conta como a importação a enxerga: id, vendedor e os endereços do canal (links). Nunca credencial.</summary>
public sealed record ListingImportTarget(Guid AccountId, string SellerId, IReadOnlyCollection<string> ChannelHosts, int PageLimit);

/// <summary>De onde a importação continua: o cursor do canal e quando a importação começou (marca de "visto" para detectar o que sumiu).</summary>
public sealed record ImportRun(string? Cursor, DateTimeOffset StartedAt, int Pages = 0);

/// <summary>O que uma página deixou: se há mais páginas (<see cref="NextCursor"/>), o que entrou e o que mudou.</summary>
public sealed record PageOutcome(bool HasMore, string? NextCursor, int Created, int Updated, bool Invalid);

/// <summary>
/// A importação de anúncios, sem tocar no canal (MKT-00e1): quem chama o conector é o executor da fila; aqui só se confere, grava e avisa. O cursor mora em
/// <c>sync_cursors</c> (A-10), então uma página que falha permite retomar dali e repetir a página não duplica (gravação por <c>(conta, id no canal)</c>).
/// </summary>
public sealed class ListingImporter(
    IMarketplacesDb db, IChannelHealth health, IUserDirectory users, INotificationService notifications, IOptions<ListingImportOptions> options, TimeProvider clock,
    Links.LinkSuggester suggester, Links.ListingLinkIntegrity integrity)
{
    public const string NewListingsNotificationType = "marketplaces.listings_new";
    public const string HealthReference = "import";
    public const int CursorMax = 380;
    private const char PagesSeparator = '|';
    private const int PageMargin = 5;

    /// <summary>Retoma a importação em andamento ou começa uma nova (a parada há muito tempo recomeça: o cursor do canal pode ter vencido).</summary>
    public async Task<ImportRun> BeginAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var run = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Kind == ListingCursorKinds.Run, cancellationToken);
        if (run?.LastRunAt is { } started && now - started <= TimeSpan.FromHours(Math.Max(1, options.Value.RunExpiryHours)))
        {
            var (pages, cursor) = ParseRunCursor(run.Cursor);
            return new ImportRun(cursor, started, pages);
        }

        if (run is null)
        {
            run = SyncCursor.Create(accountId, ListingCursorKinds.Run);
            db.SyncCursors.Add(run);
        }

        run.Advance(null, now);
        await db.SyncCursors.Where(c => c.AccountId == accountId && c.Kind == ListingCursorKinds.Incomplete).ExecuteDeleteAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ImportRun(null, now);
    }

    /// <summary>Quantos anúncios a importação em andamento já viu (para "Importando os anúncios… N até agora").</summary>
    public Task<int> SeenSinceAsync(Guid accountId, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        db.Listings.CountAsync(l => l.AccountId == accountId && l.LastSeenAt >= since, cancellationToken);

    public async Task<PageOutcome> ApplyPageAsync(ListingImportTarget target, ImportRun run, ListingPage page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(page);
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var next = string.IsNullOrEmpty(page.NextCursor) ? null : page.NextCursor;
        if (next is not null && (next.Length > CursorMax || next.Any(char.IsControl)))
        {
            // Cursor fora da forma: o canal é entrada não confiável; a página não é gravada e a importação tenta de novo dali.
            return new PageOutcome(false, null, 0, 0, true);
        }

        if (page.Items is null)
        {
            // Lista ausente não é "conta sem anúncios": a página é recusada e a importação não conclui remoção.
            await MarkIncompleteAsync(target.AccountId, now, cancellationToken);
            await health.RecordAsync(target.AccountId, ListingSyncKinds.HealthRejected, HealthReference, HealthSeverity.Warning, "O canal devolveu a lista de anúncios sem itens.", cancellationToken);
            return new PageOutcome(false, null, 0, 0, true);
        }

        var sanitized = ListingSanitizer.SanitizePage(page, target.SellerId, target.ChannelHosts, target.PageLimit, settings);
        var hadCompleted = await db.SyncCursors.AnyAsync(c => c.AccountId == target.AccountId && c.Kind == ListingCursorKinds.Completed && c.LastRunAt != null, cancellationToken);
        var ids = sanitized.Accepted.Select(s => s.ExternalId).ToList();
        var existing = (await db.Listings.Include(l => l.Variations).Where(l => l.AccountId == target.AccountId && ids.Contains(l.ExternalId)).ToListAsync(cancellationToken))
            .ToDictionary(l => l.ExternalId, StringComparer.Ordinal);
        var room = settings.MaxListingsPerAccount - await db.Listings.CountAsync(l => l.AccountId == target.AccountId && l.RemovedAt == null, cancellationToken);
        var created = 0;
        var updated = 0;
        var capped = false;
        var unchanged = new List<Guid>();
        var changed = new List<Guid>();
        var written = new HashSet<string>(StringComparer.Ordinal);
        foreach (var snapshot in sanitized.Accepted)
        {
            var hash = snapshot.Hash();
            if (existing.TryGetValue(snapshot.ExternalId, out var listing))
            {
                var wasRemoved = listing.RemovedAt is not null;
                if (wasRemoved && room <= 0)
                {
                    capped = true;
                    continue;
                }

                if (ApplyTracked(listing, snapshot, hash, now))
                {
                    updated++;
                    changed.Add(listing.Id);
                    written.Add(snapshot.ExternalId);
                    room -= wasRemoved ? 1 : 0;
                }
                else
                {
                    unchanged.Add(listing.Id);
                }
            }
            else if (room <= 0)
            {
                capped = true;
            }
            else
            {
                db.Listings.Add(Listing.Create(target.AccountId, snapshot, hash, hadCompleted, now));
                written.Add(snapshot.ExternalId);
                created++;
                room--;
            }
        }

        // O que não mudou só renova a marca de "visto" (uma escrita para o lote todo, antes do cursor andar: se cair no meio, a página repete).
        if (unchanged.Count > 0)
        {
            await db.Listings.Where(l => unchanged.Contains(l.Id)).ExecuteUpdateAsync(s => s.SetProperty(l => l.LastSeenAt, now), cancellationToken);
        }

        var pages = run.Pages + 1;
        var maxPages = (int)Math.Ceiling(settings.MaxListingsPerAccount / (double)Math.Max(1, target.PageLimit)) + PageMargin;
        var looping = next is not null && pages > maxPages;
        var stuck = (next is not null && string.Equals(next, run.Cursor, StringComparison.Ordinal)) || looping;
        // Lista instável (B1): o conector viu a lista mudar no meio da paginação por deslocamento; algum anúncio pode ter sido pulado, então nada é marcado como removido.
        var incomplete = sanitized.Truncated || sanitized.ItemsCapped || sanitized.Invalid > 0 || stuck || capped || page.Unstable;
        if (incomplete)
        {
            await MarkIncompleteAsync(target.AccountId, now, cancellationToken, save: false);
        }

        var finished = next is null || stuck || capped;
        var runRow = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == target.AccountId && c.Kind == ListingCursorKinds.Run, cancellationToken);
        if (runRow is not null && !finished)
        {
            runRow.Advance(next is null ? null : pages.ToString(System.Globalization.CultureInfo.InvariantCulture) + PagesSeparator + next, run.StartedAt);
        }

        await db.SaveChangesAsync(cancellationToken);
        // Confere TODOS os anúncios aceitos da página, não só os que mudaram: se a conferência falhou depois de gravar o anúncio, a repetição vê o hash igual e a
        // pendência ainda assim abre. Idempotente (a pendência aberta não duplica).
        await integrity.CheckAsync(changed.Concat(unchanged).ToList(), cancellationToken);
        await ReportAsync(target.AccountId, sanitized, capped, stuck, settings.MaxListingsPerAccount, cancellationToken);
        if (page.Unstable)
        {
            await health.RecordAsync(
                target.AccountId, ListingSyncKinds.HealthIncomplete, HealthReference, HealthSeverity.Warning,
                "A lista de anúncios mudou no canal durante a importação: nenhum anúncio foi marcado como removido nesta rodada. A próxima importação confere de novo.", cancellationToken);
        }
        await ReportNotesAsync(target.AccountId, page.Items.Where(i => i is not null && written.Contains(i.ExternalId) && i.SellerId == target.SellerId), cancellationToken);
        if (finished)
        {
            await CompleteAsync(target.AccountId, run, hadCompleted, capped, cancellationToken);
        }

        return new PageOutcome(!finished, next, created, updated, false);
    }

    /// <summary>
    /// Fim da importação: o que não foi visto nesta importação ganha <c>removed_at</c> (nunca é apagado), a menos que ela tenha ficado incompleta; o cursor de
    /// retomada sai, a data da última importação é gravada e, se a conta já tinha importado antes, os anúncios novos viram um aviso agrupado (U-15).
    /// </summary>
    private async Task CompleteAsync(Guid accountId, ImportRun run, bool hadCompleted, bool capped, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var incomplete = await db.SyncCursors.AnyAsync(c => c.AccountId == accountId && c.Kind == ListingCursorKinds.Incomplete, cancellationToken);
        if (!incomplete && !await db.Listings.AnyAsync(l => l.AccountId == accountId && l.LastSeenAt >= run.StartedAt, cancellationToken)
            && await db.Listings.AnyAsync(l => l.AccountId == accountId && l.RemovedAt == null, cancellationToken))
        {
            // O canal disse "nenhum anúncio" para uma conta que tinha anúncios ativos: mais provável falha do canal do que conta zerada. Nada é removido.
            incomplete = true;
            await health.RecordAsync(accountId, ListingSyncKinds.HealthIncomplete, HealthReference, HealthSeverity.Warning, "O canal devolveu zero anúncios para uma conta que já tinha anúncios: nenhum foi marcado como removido.", cancellationToken);
        }

        if (!incomplete)
        {
            await db.Listings.Where(l => l.AccountId == accountId && l.RemovedAt == null && l.LastSeenAt < run.StartedAt).ExecuteUpdateAsync(s => s.SetProperty(l => l.RemovedAt, now), cancellationToken);
        }

        await db.SyncCursors.Where(c => c.AccountId == accountId && (c.Kind == ListingCursorKinds.Run || c.Kind == ListingCursorKinds.Incomplete)).ExecuteDeleteAsync(cancellationToken);
        var completed = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Kind == ListingCursorKinds.Completed, cancellationToken);
        if (completed is null)
        {
            completed = SyncCursor.Create(accountId, ListingCursorKinds.Completed);
            db.SyncCursors.Add(completed);
        }

        completed.Advance(null, now);
        await db.SaveChangesAsync(cancellationToken);
        if (!incomplete)
        {
            await health.ResolveAsync(accountId, ListingSyncKinds.HealthIncomplete, HealthReference, cancellationToken);
        }

        if (!capped)
        {
            await health.ResolveAsync(accountId, ListingSyncKinds.HealthCap, HealthReference, cancellationToken);
        }

        if (hadCompleted)
        {
            var fresh = await db.Listings.CountAsync(l => l.AccountId == accountId && l.IsNew && l.RemovedAt == null && l.FirstSeenAt >= run.StartedAt, cancellationToken);
            await NotifyNewAsync(accountId, fresh, "mkt-listings-new:" + accountId.ToString("N") + ":" + run.StartedAt.UtcTicks, cancellationToken);
        }

        // MKT-00e2 CA 6: as sugestões de vínculo são refeitas a cada importação; vínculo confirmado nunca é tocado.
        await suggester.RefreshAsync(accountId, null, cancellationToken);
    }

    /// <summary>Uma releitura (aviso de anúncio alterado): só aquele anúncio. Igual ao guardado (mesmo hash), nada é gravado. Vendedor diferente ou dado inválido: descartado.</summary>
    public async Task ApplyOneAsync(ListingImportTarget target, string expectedExternalId, ListingData data, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var settings = options.Value;
        var now = clock.GetUtcNow();
        // A resposta tem de ser do anúncio pedido: outro id (mesmo do próprio vendedor) é resposta fora do esperado.
        var sanitized = data is not null && !string.Equals(data.ExternalId, expectedExternalId, StringComparison.Ordinal)
            ? new SanitizedListing(null, ListingRejection.Invalid)
            : ListingSanitizer.Sanitize(data, target.SellerId, target.ChannelHosts, settings);
        if (sanitized.Snapshot is not { } snapshot)
        {
            await health.RecordAsync(
                target.AccountId, sanitized.Rejection == ListingRejection.Foreign ? ListingSyncKinds.HealthForeign : ListingSyncKinds.HealthRejected, HealthReference, HealthSeverity.Warning,
                sanitized.Rejection == ListingRejection.Foreign ? ForeignMessage(1) : RejectedMessage(1), cancellationToken);
            return;
        }

        var hash = snapshot.Hash();
        var listing = await db.Listings.Include(l => l.Variations).FirstOrDefaultAsync(l => l.AccountId == target.AccountId && l.ExternalId == snapshot.ExternalId, cancellationToken);
        if (listing is not null)
        {
            if (listing.RemovedAt is not null && await CountOpenAsync(target.AccountId, cancellationToken) >= settings.MaxListingsPerAccount)
            {
                await health.RecordAsync(target.AccountId, ListingSyncKinds.HealthCap, HealthReference, HealthSeverity.Warning, CapMessage(settings.MaxListingsPerAccount), cancellationToken);
                return;
            }

            if (ApplyTracked(listing, snapshot, hash, now))
            {
                await db.SaveChangesAsync(cancellationToken);
                await ReportNotesAsync(target.AccountId, [data!], cancellationToken);
            }

            // Sempre, mesmo com o hash igual: se a conferência falhou depois da gravação anterior, a releitura repetida ainda abre a pendência (idempotente).
            await integrity.CheckAsync([listing.Id], cancellationToken);

            await suggester.RefreshAsync(target.AccountId, [listing.Id], cancellationToken);

            return;
        }

        if (await CountOpenAsync(target.AccountId, cancellationToken) >= settings.MaxListingsPerAccount)
        {
            await health.RecordAsync(target.AccountId, ListingSyncKinds.HealthCap, HealthReference, HealthSeverity.Warning, CapMessage(settings.MaxListingsPerAccount), cancellationToken);
            return;
        }

        var hadCompleted = await db.SyncCursors.AnyAsync(c => c.AccountId == target.AccountId && c.Kind == ListingCursorKinds.Completed && c.LastRunAt != null, cancellationToken);
        var created = Listing.Create(target.AccountId, snapshot, hash, hadCompleted, now);
        db.Listings.Add(created);
        await db.SaveChangesAsync(cancellationToken);
        await ReportNotesAsync(target.AccountId, [data!], cancellationToken);
        if (hadCompleted)
        {
            await NotifyNewAsync(target.AccountId, 1, "mkt-listing-new:" + created.Id.ToString("N"), cancellationToken);
        }

        await suggester.RefreshAsync(target.AccountId, [created.Id], cancellationToken);
    }

    /// <summary>
    /// Aplica o que o canal informou no anúncio rastreado e marca as variações novas como inclusão. A variação nasce com o id (Guid v7) já preenchido; achada só pela
    /// navegação, o EF a trataria como existente e mandaria UPDATE (0 linhas, DbUpdateConcurrencyException) em vez de INSERT.
    /// </summary>
    private bool ApplyTracked(Listing listing, ListingSnapshot snapshot, string hash, DateTimeOffset now)
    {
        var known = listing.Variations.Select(v => v.Id).ToHashSet();
        if (!listing.Apply(snapshot, hash, now))
        {
            return false;
        }

        foreach (var variation in listing.Variations.Where(v => !known.Contains(v.Id)))
        {
            db.ListingVariations.Add(variation);
        }

        return true;
    }

    /// <summary>O canal diz que o anúncio não existe mais: ganha <c>removed_at</c> e fica guardado.</summary>
    public async Task MarkRemovedAsync(Guid accountId, string externalId, CancellationToken cancellationToken = default)
    {
        var listing = await db.Listings.FirstOrDefaultAsync(l => l.AccountId == accountId && l.ExternalId == externalId, cancellationToken);
        if (listing is null || listing.RemovedAt is not null)
        {
            return;
        }

        listing.MarkRemoved(clock.GetUtcNow());
        // MKT-00g1 (revisão, achado 5): anúncio removido do canal não tem estoque a publicar.
        await db.SaveChangesAsync(cancellationToken);
        var links = await db.ListingLinks.Where(k => k.ListingId == listing.Id).Select(k => k.Id).ToListAsync(cancellationToken);
        await Stock.PublishedStockService.ForgetLinksAsync(db, links, clock.GetUtcNow(), cancellationToken);
        await suggester.RefreshAsync(accountId, [listing.Id], cancellationToken);
    }

    /// <summary>
    /// Abandona a importação em andamento (a varredura do canal venceu vezes demais, M3): o cursor de retomada sai, para a próxima importação recomeçar do início;
    /// nada é marcado como removido e fica o evento de saúde.
    /// </summary>
    public async Task AbandonRunAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        await db.SyncCursors.Where(c => c.AccountId == accountId && (c.Kind == ListingCursorKinds.Run || c.Kind == ListingCursorKinds.Incomplete)).ExecuteDeleteAsync(cancellationToken);
        await health.RecordAsync(accountId, ListingSyncKinds.HealthIncomplete, HealthReference, HealthSeverity.Warning, ListingErrorCodes.ScanRestartsExceededMessage, cancellationToken);
    }

    private static (int Pages, string? Cursor) ParseRunCursor(string? stored)
    {
        if (stored is null)
        {
            return (0, null);
        }

        var at = stored.IndexOf(PagesSeparator, StringComparison.Ordinal);
        return at > 0 && int.TryParse(stored.AsSpan(0, at), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pages) ? (pages, stored[(at + 1)..]) : (0, stored);
    }

    private async Task MarkIncompleteAsync(Guid accountId, DateTimeOffset now, CancellationToken cancellationToken, bool save = true)
    {
        if (await db.SyncCursors.AnyAsync(c => c.AccountId == accountId && c.Kind == ListingCursorKinds.Incomplete, cancellationToken))
        {
            return;
        }

        var flag = SyncCursor.Create(accountId, ListingCursorKinds.Incomplete);
        flag.Advance(null, now);
        db.SyncCursors.Add(flag);
        if (save)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private Task<int> CountOpenAsync(Guid accountId, CancellationToken cancellationToken) => db.Listings.CountAsync(l => l.AccountId == accountId && l.RemovedAt == null, cancellationToken);

    private async Task ReportAsync(Guid accountId, SanitizedPage page, bool capped, bool stuck, int cap, CancellationToken cancellationToken)
    {
        if (page.Invalid > 0)
        {
            await health.RecordAsync(accountId, ListingSyncKinds.HealthRejected, HealthReference, HealthSeverity.Warning, RejectedMessage(page.Invalid), cancellationToken);
        }

        if (page.Foreign > 0)
        {
            await health.RecordAsync(accountId, ListingSyncKinds.HealthForeign, HealthReference, HealthSeverity.Warning, ForeignMessage(page.Foreign), cancellationToken);
        }

        if (page.Truncated || page.ItemsCapped || page.Invalid > 0 || stuck)
        {
            await health.RecordAsync(
                accountId, ListingSyncKinds.HealthIncomplete, HealthReference, HealthSeverity.Warning,
                "O canal devolveu a lista fora do esperado: a importação terminou sem marcar anúncios como removidos.", cancellationToken);
        }

        if (capped)
        {
            await health.RecordAsync(accountId, ListingSyncKinds.HealthCap, HealthReference, HealthSeverity.Warning, CapMessage(cap), cancellationToken);
        }
    }

    /// <summary>Teto de códigos distintos de situação desconhecida registrados por página (o canal é entrada não confiável: não abre um evento por valor inventado).</summary>
    private const int UnknownStatusCodesMax = 5;

    /// <summary>
    /// As observações do conector sobre os anúncios gravados (MKT-01c CA 4 e moeda): eventos de saúde <b>informativos</b>. Situação desconhecida: um evento por
    /// código (só o código com forma de id vai à mensagem). Moeda fora do real: um evento com a contagem. Nada muda no que foi gravado.
    /// </summary>
    private async Task ReportNotesAsync(Guid accountId, IEnumerable<ListingData> items, CancellationToken cancellationToken)
    {
        var notes = items.SelectMany(i => i.Notes ?? []).Where(n => n is not null).ToList();
        if (notes.Count == 0)
        {
            return;
        }

        var codes = notes.Where(n => n.Kind == ListingNoteKinds.UnknownStatus)
            .Select(n => n.Code is { Length: <= 40 } code && ChannelValues.IsExternalId(code) ? code : "desconhecido").Distinct(StringComparer.Ordinal).Take(UnknownStatusCodesMax);
        foreach (var code in codes)
        {
            await health.RecordAsync(
                accountId, ListingSyncKinds.HealthUnknownStatus, code, HealthSeverity.Info,
                "O canal informou uma situação de anúncio que o sistema não conhece (código " + code + "): o anúncio ficou como \"Em revisão\" e não recebe nada até a situação ser conhecida.",
                cancellationToken);
        }

        var currency = notes.Count(n => n.Kind == ListingNoteKinds.CurrencyNotSupported);
        if (currency > 0)
        {
            await health.RecordAsync(
                accountId, ListingSyncKinds.HealthCurrency, HealthReference, HealthSeverity.Info,
                currency == 1 ? "1 anúncio com preço em moeda diferente do real foi importado sem preço." : currency + " anúncios com preço em moeda diferente do real foram importados sem preço.",
                cancellationToken);
        }

        // MKT-06h2 CA 8: observações de qualidade e de revisão do canal viram "Atenção" (informativo), uma por tipo com a contagem; a situação não muda.
        foreach (var group in items.Where(i => i.Notes is not null).SelectMany(i => i.Notes!.Where(n => n is not null && ListingNoteKinds.Message(n.Kind) is not null)
                     .Select(n => (n.Kind, i.ExternalId))).Distinct().GroupBy(n => n.Kind, StringComparer.Ordinal))
        {
            var count = group.Count();
            await health.RecordAsync(
                accountId, ListingSyncKinds.HealthQuality, group.Key, HealthSeverity.Info,
                (count == 1 ? "1 anúncio: " : count + " anúncios: ") + ListingNoteKinds.Message(group.Key), cancellationToken);
        }
    }

    private async Task NotifyNewAsync(Guid accountId, int count, string dedupKey, CancellationToken cancellationToken)
    {
        if (count <= 0)
        {
            return;
        }

        var title = count == 1 ? "1 anúncio novo para vincular" : count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " anúncios novos para vincular";
        var link = "/app/canais/anuncios?conta=" + accountId + "&novos=1";
        foreach (var user in await users.UsersWithPermissionAsync("marketplaces.edit", cancellationToken))
        {
            await notifications.NotifyOnceAsync(user, NewListingsNotificationType, title, link, dedupKey, cancellationToken);
        }
    }

    private static string RejectedMessage(int count) => count + (count == 1 ? " anúncio com dados fora do esperado foi ignorado na importação." : " anúncios com dados fora do esperado foram ignorados na importação.");

    private static string ForeignMessage(int count) => count + (count == 1 ? " anúncio de outro vendedor foi descartado." : " anúncios de outro vendedor foram descartados.");

    private static string CapMessage(int cap) => "A conta tem mais anúncios do que o limite configurado (" + cap + "): a importação parou. Peça ao suporte para ajustar o limite.";
}
