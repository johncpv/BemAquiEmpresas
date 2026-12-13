using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Price;

/// <summary>Uma tabela que pode ser a da conta (CA 4): a padrão ou uma do canal Marketplace, ativa.</summary>
public sealed record AccountPriceListOptionDto(Guid Id, string Name, bool IsDefault);

/// <summary>
/// O preço da conta (CA 4, 7 e 19): a tabela escolhida (nula = nenhuma), as opções, a chave "Enviar preço", o limite de queda do disjuntor (com o teto) e o lote da
/// conta. <c>PriceListMissing</c>: a tabela gravada não existe mais ou foi desativada. <c>CanApprove</c>: quem lê pode mudar o limite.
/// </summary>
public sealed record AccountPriceDto(
    Guid? PriceListId, string? PriceListName, bool PriceListMissing, IReadOnlyList<AccountPriceListOptionDto> Options, bool PublishPriceEnabled, int PriceDropLimitPercent,
    int PriceDropLimitCeiling, int PublishBatchLimit, bool CanApprove, uint Version);

public sealed record AccountPriceListInput(Guid? PriceListId, uint Version, string? PreviewId = null);

public sealed record PublishPriceInput(bool Enabled, string? PreviewId, uint Version);

public sealed record PriceBreakerInput(int PriceDropLimitPercent, uint Version);

/// <summary>Um grupo da prévia de preço (CA 7): <c>Drop</c>, <c>Rise</c>, <c>Unread</c>, <c>BelowMinimum</c>, <c>NoMinimum</c>, <c>NoPrice</c>, <c>Same</c>, <c>Excluded</c>.</summary>
public sealed record PricePreviewGroupDto(string Key, string Label, int Count);

/// <summary>
/// Uma linha da prévia de preço: "No canal" (o publicado, ou a última leitura do canal), "Seria publicado" (o alvo), o mínimo e a variação em %. Na queda, a
/// variação é medida contra o maior publicado das 24 h (<c>PeakPublished</c>, só quando passa do que está no canal; MKT-00h2).
/// </summary>
public sealed record PricePreviewLineDto(
    Guid ListingId, Guid? VariationId, Guid LinkId, string ExternalId, string Title, string? Variation, string? ProductCode, string? ProductName, decimal? ChannelPrice,
    decimal? Target, decimal? Minimum, string Group, decimal? ChangePercent, bool FromPromotion = false, decimal? PeakPublished = null);

/// <summary>
/// A prévia completa e agrupada de "Enviar preço" (CA 7). <c>PreviewId</c> é o identificador que a confirmação leva (409 <c>preview_stale</c> se mudou).
/// <c>Changed</c>: quantos mudam de preço; acima de <c>BatchLimit</c>, as quedas ficam retidas para quem tem <c>marketplaces.approve</c> (a confirmação de quem
/// tem a ação conta como aprovação). <c>DropsOverLimit</c>: quedas acima do limite da conta (retidas sem a ação).
/// </summary>
public sealed record PricePreviewDto(
    string PreviewId, IReadOnlyList<PricePreviewGroupDto> Groups, string Group, IReadOnlyList<PricePreviewLineDto> Items, int Page, int PageSize, int Total, int Changed,
    int BatchLimit, int DropsOverLimit, bool CanApprove);

/// <summary>
/// O preço publicado de um anúncio ou variação (CA 21): <b>Publicado</b>, <b>Tabela da conta</b> (o alvo) e <b>Mínimo</b>, a situação e a frase do caso. Sem custo e
/// sem margem (CA 20). <c>State</c>: <c>Unlinked</c>, <c>Off</c> (chave desligada: "Seria publicado"), <c>Pending</c>, <c>InSync</c>, <c>Held</c>, <c>Failed</c>,
/// <c>Rejected</c>, <c>BelowMinimum</c>, <c>NoMinimum</c>, <c>NoPrice</c>, <c>LinkIssue</c> e <c>Discarded</c>.
/// </summary>
public sealed record PublishedPriceLineDto(
    Guid ListingId, Guid? VariationId, string? Variation, Guid? LinkId, Guid? ProductId, string? ProductCode, string? ProductName, int UnitsPerSale, decimal? Published,
    DateTimeOffset? PublishedAt, decimal? Target, decimal? Minimum, string? PriceListName, decimal? ChannelPrice, string State, string? Message, string? HeldCause,
    bool Exercised);

/// <summary>O chip do preço na lista de anúncios (CA 21): a situação gravada e os três valores. Sem custo nem margem.</summary>
public sealed record PublishedPriceChipDto(string State, decimal? Published, decimal? Target, decimal? Minimum);

/// <summary>
/// Um preço retido (CA 17): "De R$ 89,90 para R$ 61,00 (−32%)", o mínimo e a causa. <c>PeakPublished</c> (MKT-00h2): o maior publicado das últimas 24 h, só quando
/// passa do publicado agora; aí a variação é medida contra ele (quedas seguidas somam).
/// </summary>
public sealed record HeldPriceDto(
    Guid AccountId, string AccountName, Guid LinkId, Guid ListingId, Guid? VariationId, string ExternalId, string Title, decimal? Published, decimal? Target,
    decimal? ChangePercent, decimal? Minimum, string Cause, string CauseLabel, DateTimeOffset? HeldAt, string? Kind = null, bool FromPromotion = false,
    decimal? PeakPublished = null);

public sealed record HeldPricePageDto(IReadOnlyList<HeldPriceDto> Items, int Total, bool CanApprove, DateTimeOffset? LatestHeldAt);

/// <summary>Uma conta que usa a tabela (a tela de tabelas mostra "Usada por: {contas}").</summary>
public sealed record PriceListAccountDto(Guid AccountId, string Name, bool PublishPriceEnabled);

/// <summary>
/// Preço publicado (MKT-00h): a tabela da conta (uma fonte só, <c>channel_accounts.price_list_id</c>, conferida pelo contrato do Catálogo), a prévia e a chave
/// "Enviar preço", o limite de queda, o preço por anúncio, "Reenviar preço" e os retidos de preço. A conta vem do id da URL, no banco do tenant: de outra empresa ou
/// inexistente, 404; vínculo e anúncio só valem na conta da rota (IDOR). <b>Nada aqui chama o canal</b> e nada cria efeito fiscal, financeiro ou de estoque.
/// </summary>
public sealed class PublishedPriceService(
    IMarketplacesDb db, ConnectorResolver connectors, PublishedPriceCalculator calculator, PriceSendSupport support, PriceSignals signals, IPriceLists priceLists,
    ISyncQueue queue, IChannelHealth health, ICurrentUser currentUser, IPermissionChecker permissions, IAuditWriter audit, IOptions<PublishedStockOptions> options,
    TimeProvider clock, PublishedStateStore store)
{
    public const string AuditEntity = "PublishedPrice";
    public const string PreviewStaleMessage = "Os preços mudaram desde a prévia. Confira de novo.";
    public const string PriceListInvalidMessage = "Escolha uma tabela de preço.";

    public static class Groups
    {
        public const string Drop = "Drop";
        public const string Rise = "Rise";
        public const string Unread = "Unread";
        public const string BelowMinimum = "BelowMinimum";
        public const string NoMinimum = "NoMinimum";
        public const string NoPrice = "NoPrice";
        public const string Same = "Same";
        public const string Excluded = "Excluded";

        public static IReadOnlyList<string> All { get; } = [Drop, Rise, Unread, BelowMinimum, NoMinimum, NoPrice, Same, Excluded];

        public static string Label(string key) => key switch
        {
            Drop => "caem",
            Rise => "sobem",
            Unread => "sem preço lido no canal, serão publicados",
            BelowMinimum => "abaixo do mínimo, não serão atualizados",
            NoMinimum => "sem preço mínimo, não serão publicados",
            NoPrice => "sem preço na tabela, não serão publicados",
            Same => "ficam iguais",
            _ => "com pendência no vínculo",
        };
    }

    private PublishedStockOptions Options => options.Value;

    private async Task<bool> CanApproveAsync(CancellationToken ct) => await permissions.HasPermissionAsync("marketplaces", "approve", ct);

    // ---------- tabela da conta e chave ----------

    public async Task<Result<AccountPriceDto>> AccountAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        return account is null ? AccountNotFound() : await ToDtoAsync(account, cancellationToken);
    }

    /// <summary>"Tabela de preço" da conta (CA 4, <c>marketplaces.edit</c>): só tabela ativa do canal Marketplace ou a padrão, conferida pelo contrato do Catálogo.</summary>
    public async Task<Result<AccountPriceDto>> SetPriceListAsync(Guid accountId, AccountPriceListInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadForChangeAsync(accountId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        if (input.PriceListId is { } listId)
        {
            // CA 19: não confia no id enviado. Inexistente, inativa, de outra empresa (não existe neste banco) ou de outro canal: 422.
            var found = await priceLists.FindAsync([listId], cancellationToken);
            var list = found.Count > 0 ? found[0] : null;
            if (list is null || !(list.IsDefault || list.IsMarketplace) || !await calculator.IsListAvailableAsync(listId, cancellationToken))
            {
                // Revisão A3: só tabela ativa e vigente hoje.
                return Error.Validation(Error.Codes.Validation, PriceListInvalidMessage, new Dictionary<string, string[]> { ["priceListId"] = [PriceListInvalidMessage] });
            }
        }

        Built? seen = null;
        if (account.PublishPriceEnabled && input.PriceListId is { } next && next != account.PriceListId)
        {
            // Revisão M1: com a chave ligada, trocar a tabela publica na hora: só com a prévia simulada dessa tabela vista e ainda atual.
            if (string.IsNullOrEmpty(input.PreviewId))
            {
                return Error.Conflict(PublishedStockService.PreviewRequiredCode, "Confira os preços da tabela nova antes de trocar.");
            }

            seen = await BuildAsync(account, next, cancellationToken);
            if (!string.Equals(input.PreviewId, seen.Token, StringComparison.Ordinal))
            {
                return Error.Conflict(PublishedStockService.PreviewStaleCode, PreviewStaleMessage);
            }
        }

        var previous = account.PriceListId;
        var changed = account.SetPriceList(input.PriceListId);
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        if (changed.Value)
        {
            db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
            await db.SaveChangesAsync(cancellationToken);
            if (previous is { } old)
            {
                await health.ResolveAsync(account.Id, HealthKinds.PriceListDeactivated, old.ToString("N"), cancellationToken);
            }

            if (account.PublishPriceEnabled)
            {
                // A troca da tabela é uma causa só: acima do lote da conta, as quedas ficam retidas (CA 17). Quem tem marketplaces.approve aprova o que viu na
                // prévia; sem a ação, toda queda por esta causa fica retida (revisão M1).
                if (seen is not null && currentUser.UserId is { } me && await CanApproveAsync(cancellationToken))
                {
                    await PreApproveAsync(seen, me, clock.GetUtcNow(), cancellationToken);
                }

                await signals.EnqueueSweepAsync(account.Id, PriceCauses.Parameters, cancellationToken);
            }
        }

        return await ToDtoAsync(account, cancellationToken);
    }

    /// <summary>
    /// "Enviar preço" (CA 7, <c>marketplaces.edit</c>): ligar exige tabela escolhida e a prévia vista (409 <c>preview_stale</c> se mudou). Quem confirma com
    /// <c>marketplaces.approve</c> aprova as mudanças da prévia; sem a ação, o disjuntor retém as quedas acima do limite e o lote acima de N.
    /// </summary>
    public async Task<Result<AccountPriceDto>> SetPublishPriceAsync(Guid accountId, PublishPriceInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para mudar o envio de preço.");
        }

        var loaded = await LoadForChangeAsync(accountId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        var now = clock.GetUtcNow();
        if (!input.Enabled)
        {
            if (account.TurnOffPublishPrice())
            {
                db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
                await db.SaveChangesAsync(cancellationToken);
                // Revisão B3: desligar apaga as aprovações; ligar de novo pede nova conferência.
                await support.ForgetApprovalsAsync(account.Id, cancellationToken);
            }

            return await ToDtoAsync(account, cancellationToken);
        }

        if (account.PublishPriceEnabled)
        {
            return await ToDtoAsync(account, cancellationToken);
        }

        if (account.CanTurnOnPublishPrice() is { } refused)
        {
            return refused;
        }

        if (string.IsNullOrEmpty(input.PreviewId))
        {
            return Error.Conflict(PublishedStockService.PreviewRequiredCode, "Confira os preços antes de ligar \"Enviar preço\".");
        }

        var built = await BuildAsync(account, null, cancellationToken);
        if (!string.Equals(input.PreviewId, built.Token, StringComparison.Ordinal))
        {
            return Error.Conflict(PublishedStockService.PreviewStaleCode, PreviewStaleMessage);
        }

        var turned = account.TurnOnPublishPrice(me, now);
        if (turned.IsFailure)
        {
            return turned.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        var approved = await CanApproveAsync(cancellationToken) ? await PreApproveAsync(built, me, now, cancellationToken) : 0;
        await audit.RecordEventAsync(AuditEntity, account.Id.ToString(), "PublishPriceOn",
            new Dictionary<string, object?> { ["accountId"] = account.Id, ["priceListId"] = account.PriceListId, ["changed"] = built.Changed, ["approved"] = approved }, cancellationToken);
        await signals.EnqueueSweepAsync(account.Id, PriceCauses.Parameters, cancellationToken);
        return await ToDtoAsync(account, cancellationToken);
    }

    /// <summary>Limite de queda do disjuntor (CA 19, <c>marketplaces.approve</c>): de 1% ao teto, nunca desliga; auditado (a conta é auditada).</summary>
    public async Task<Result<AccountPriceDto>> SetBreakerAsync(Guid accountId, PriceBreakerInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadForChangeAsync(accountId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        var changed = account.SetPriceDropLimit(input.PriceDropLimitPercent, Options.PriceDropLimitCeiling);
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(account, cancellationToken);
    }

    /// <summary>As contas que usam a tabela (a tela de tabelas do Catálogo mostra "Usada por").</summary>
    public async Task<IReadOnlyList<PriceListAccountDto>> AccountsUsingAsync(Guid priceListId, CancellationToken cancellationToken = default)
    {
        var rows = await db.ChannelAccounts.AsNoTracking().Where(a => a.PriceListId == priceListId && a.Status != ChannelAccountStatus.Disconnected).ToListAsync(cancellationToken);
        return rows.OrderBy(a => a.DisplayName, StringComparer.CurrentCulture).Select(a => new PriceListAccountDto(a.Id, a.DisplayName, a.PublishPriceEnabled)).ToList();
    }

    // ---------- prévia ----------

    /// <summary>A prévia agrupada (CA 7), com a tabela da conta ou, em simulação, com <paramref name="priceListId"/> (a mesma conferência da escolha da tabela).</summary>
    public async Task<Result<PricePreviewDto>> PreviewAsync(Guid accountId, string? group, int page, int pageSize, Guid? priceListId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (priceListId is { } simulated)
        {
            var found = await priceLists.FindAsync([simulated], cancellationToken);
            var list = found.Count > 0 ? found[0] : null;
            if (list is null || !list.IsActive || !(list.IsDefault || list.IsMarketplace))
            {
                return Error.Validation(Error.Codes.Validation, PriceListInvalidMessage, new Dictionary<string, string[]> { ["priceListId"] = [PriceListInvalidMessage] });
            }
        }
        else if (account.PriceListId is null)
        {
            return Error.Validation(Error.Codes.Validation, ChannelAccount.PriceListRequiredMessage,
                new Dictionary<string, string[]> { ["priceListId"] = [ChannelAccount.PriceListRequiredMessage] });
        }

        var built = await BuildAsync(account, priceListId, cancellationToken);
        var counts = built.Entries.GroupBy(e => e.Group).ToDictionary(g => g.Key, g => g.Count());
        var groups = Groups.All.Where(counts.ContainsKey).Select(k => new PricePreviewGroupDto(k, Groups.Label(k), counts[k])).ToList();
        var open = group is not null && Groups.All.Contains(group) ? group : groups.FirstOrDefault()?.Key ?? Groups.Same;
        var size = Math.Clamp(pageSize <= 0 ? 50 : pageSize, 1, Options.MaxPageSize);
        var inGroup = built.Entries.Where(e => e.Group == open).ToList();
        var items = inGroup.Skip((Math.Max(1, page) - 1) * size).Take(size).Select(e => new PricePreviewLineDto(e.Line.ListingId, e.Line.VariationId, e.Line.LinkId,
            e.Line.ListingExternalId, e.Line.Title, e.Line.Variation, e.Line.ProductCode, e.Line.ProductName, e.Shown, e.Line.Target,
            e.Line.Minimum is { } m ? PublishedPriceMath.MinimumShown(m) : null, e.Group, PublishedPriceMath.ChangePercent(e.From, e.Line.Target), e.Line.FromPromotion,
            e.Peak)).ToList();
        var drops = built.Entries.Count(e => e.Group == Groups.Drop && PriceBreaker.IsDropHeld(e.From!.Value, e.Line.Target!.Value, account.PriceDropLimitPercent));
        return new PricePreviewDto(built.Token, groups, open, items, Math.Max(1, page), size, inGroup.Count, built.Changed, account.PublishBatchLimit, drops,
            await CanApproveAsync(cancellationToken));
    }

    /// <summary>
    /// Uma linha da prévia: <c>From</c> é a base da variação (para queda, o maior entre o publicado, o lido e o maior publicado das 24 h, revisão M4 da MKT-00h2),
    /// <c>Shown</c> o que está no canal (o maior entre o publicado e o lido) e <c>Peak</c> o maior publicado das 24 h quando passa do que está no canal.
    /// </summary>
    private sealed record Entry(PriceTargetLine Line, decimal? From, string Group, decimal? Shown = null, decimal? Peak = null);

    private sealed record Built(Guid AccountId, IReadOnlyList<Entry> Entries, string Token, int Changed);

    private async Task<Built> BuildAsync(ChannelAccount account, Guid? priceListId, CancellationToken cancellationToken)
    {
        var lines = await calculator.TargetsAsync(account, null, priceListId, cancellationToken);
        var ids = lines.Select(l => l.LinkId).ToList();
        var states = await db.PublishedStates.AsNoTracking().Where(s => ids.Contains(s.LinkId)).ToDictionaryAsync(s => s.LinkId, cancellationToken);
        var now = clock.GetUtcNow();
        var entries = lines.Select(l =>
        {
            // Revisão M3: "No canal" é o maior entre o publicado e o lido. MKT-00h2 (revisão M4): a queda é medida como no envio, com o maior publicado das 24 h.
            var state = states.GetValueOrDefault(l.LinkId);
            var mine = state?.PricePublished;
            decimal? shown = mine is { } p && l.ChannelPriceRead is { } r ? Math.Max(p, r) : mine ?? l.ChannelPriceRead;
            var reference = state?.PriceReference(l.ChannelPriceRead, now) ?? shown;
            decimal? peak = reference is { } rf && (shown is not { } sh || rf > sh) ? rf : null;
            var group = l.Outcome switch
            {
                PriceLineOutcome.BelowMinimum => Groups.BelowMinimum,
                PriceLineOutcome.Skipped => l.SkipReason switch
                {
                    PriceSkipReasons.NoMinimumPrice => Groups.NoMinimum,
                    PriceSkipReasons.NoPrice => Groups.NoPrice,
                    _ => Groups.Excluded,
                },
                _ => shown is null ? Groups.Unread : l.Target == shown ? Groups.Same : l.Target < shown ? Groups.Drop : Groups.Rise,
            };
            return new Entry(l, group == Groups.Drop ? reference : shown, group, shown, group == Groups.Drop ? peak : null);
        }).ToList();
        var token = StockPreviewGroups.Token(account.Id, "price|" + (priceListId ?? account.PriceListId)?.ToString("N"),
            entries.Select(e => (e.Line.LinkId.ToString("N"), e.Group, e.Line.Target, e.From)));
        return new Built(account.Id, entries, token, entries.Count(e => e.Group is Groups.Drop or Groups.Rise or Groups.Unread));
    }

    // ---------- preço do anúncio ----------

    /// <summary>
    /// O preço publicado de um anúncio (CA 21), calculado agora: os três valores lado a lado e a situação. Anúncio de outra conta ou de outra empresa: 404 (CA 19).
    /// </summary>
    public async Task<Result<IReadOnlyList<PublishedPriceLineDto>>> ListingAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listing = account is null ? null : await db.Listings.AsNoTracking().Include(l => l.Variations)
            .FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        if (account is null || listing is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado.");
        }

        var links = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && k.ListingId == listingId && k.Status == ListingLinkStatus.Confirmed)
            .Select(k => k.Id).ToListAsync(cancellationToken);
        var lines = links.Count == 0 ? [] : await calculator.TargetsAsync(account, links, cancellationToken: cancellationToken);
        var states = await db.PublishedStates.AsNoTracking().Where(s => links.Contains(s.LinkId)).ToDictionaryAsync(s => s.LinkId, cancellationToken);
        var exercised = account.Status == ChannelAccountStatus.Connected && connectors.IsChannelReleased(account.Channel);
        var keyOn = account.PublishPriceEnabled && account.PriceListId is not null;
        var result = new List<PublishedPriceLineDto>();
        var slots = listing.HasVariations
            ? listing.Variations.Where(v => v.RemovedAt == null).OrderBy(v => v.ExternalId, StringComparer.Ordinal)
                .Select(v => ((Guid?)v.Id, (string?)PublishedStockService.VariationLabel(v.Attributes, v.ExternalId), v.ChannelPrice)).ToList()
            : [((Guid?)null, (string?)null, listing.ChannelPrice)];
        foreach (var (variationId, variation, channelPrice) in slots)
        {
            var line = lines.FirstOrDefault(l => l.VariationId == variationId);
            if (line is null)
            {
                result.Add(new PublishedPriceLineDto(listing.Id, variationId, variation, null, null, null, null, 1, null, null, null, null, null, channelPrice, "Unlinked",
                    null, null, exercised));
                continue;
            }

            var state = states.GetValueOrDefault(line.LinkId);
            var (code, message) = Describe(line, state, keyOn);
            result.Add(new PublishedPriceLineDto(listing.Id, variationId, variation, line.LinkId, line.ProductId, line.ProductCode, line.ProductName, line.UnitsPerSale,
                state?.PricePublished, state?.PricePublishedAt, line.Target, line.Minimum is { } m ? PublishedPriceMath.MinimumShown(m) : null, line.PriceListName,
                line.ChannelPriceRead, code, message, code == "Held" ? PriceCauses.Label(state?.PriceHeldCause) : null, exercised));
        }

        return result;
    }

    /// <summary>A situação e a frase do caso (CA 21).</summary>
    private static (string Code, string? Message) Describe(PriceTargetLine line, PublishedState? state, bool keyOn)
    {
        var channel = state?.PricePublished ?? line.ChannelPriceRead;
        var keep = channel is { } c ? $" O canal continua com {Money(c)}." : string.Empty;
        if (line.Outcome == PriceLineOutcome.BelowMinimum)
        {
            return ("BelowMinimum", $"O preço da tabela ({Money(line.Target!.Value)}) está abaixo do mínimo ({Money(PublishedPriceMath.MinimumShown(line.Minimum!.Value))})." + keep);
        }

        if (line.Outcome == PriceLineOutcome.Skipped)
        {
            return line.SkipReason switch
            {
                PriceSkipReasons.NoMinimumPrice => ("NoMinimum", "Este produto não tem preço mínimo. Defina o mínimo para o sistema publicar o preço."),
                PriceSkipReasons.NoPrice => ("NoPrice", "Este produto não tem preço na tabela da conta nem na padrão."),
                _ => ("LinkIssue", "O vínculo tem pendência: o preço não é enviado até ela ser resolvida."),
            };
        }

        if (!keyOn)
        {
            return ("Off", null);
        }

        return state?.PriceStatus switch
        {
            PublishedPriceStatus.Held => ("Held", null),
            PublishedPriceStatus.Failed => ("Failed", state.PriceMessage),
            PublishedPriceStatus.RejectedByChannel when state.PriceTarget == line.Target => ("Rejected", state.PriceMessage),
            PublishedPriceStatus.Skipped when state.PriceSkipReason == PriceSkipReasons.Discarded && state.PriceTarget == line.Target =>
                ("Discarded", "O envio foi descartado em \"Retidos\": o canal fica com o preço publicado até a tabela mudar."),
            _ when state?.PricePublished is { } p && p == line.Target => ("InSync", null),
            _ => ("Pending", null),
        };
    }

    /// <summary>O chip da lista de anúncios (CA 21), lido do estado gravado (sem recalcular a página inteira).</summary>
    public async Task<IReadOnlyDictionary<Guid, PublishedPriceChipDto>> ChipsAsync(ChannelAccount account, IReadOnlyCollection<Guid> linkIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (linkIds.Count == 0)
        {
            return new Dictionary<Guid, PublishedPriceChipDto>();
        }

        var keyOn = account.PublishPriceEnabled && account.PriceListId is not null;
        var states = await db.PublishedStates.AsNoTracking().Where(s => linkIds.Contains(s.LinkId) && s.PriceStatus != null).ToListAsync(cancellationToken);
        return states.ToDictionary(s => s.LinkId, s => new PublishedPriceChipDto(ChipState(s, keyOn), s.PricePublished, s.PriceTarget, s.PriceMinimum));
    }

    private static string ChipState(PublishedState s, bool keyOn) => s.PriceStatus switch
    {
        PublishedPriceStatus.BelowMinimum => "BelowMinimum",
        PublishedPriceStatus.Skipped => s.PriceSkipReason switch
        {
            PriceSkipReasons.NoMinimumPrice => "NoMinimum",
            PriceSkipReasons.NoPrice => "NoPrice",
            PriceSkipReasons.Discarded => "Discarded",
            _ => "LinkIssue",
        },
        _ when !keyOn => "Off",
        PublishedPriceStatus.Held => "Held",
        PublishedPriceStatus.Failed => "Failed",
        PublishedPriceStatus.RejectedByChannel => "Rejected",
        PublishedPriceStatus.InSync => "InSync",
        _ => "Pending",
    };

    /// <summary>"Reenviar preço" (CA 18, <c>marketplaces.edit</c>): sai do erro ou da recusa e volta para a fila, que recalcula e confere o mínimo. Retido só sai por aprovação.</summary>
    public async Task<Result> ResendAsync(Guid accountId, Guid linkId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var link = account is null ? null : await db.ListingLinks.AsNoTracking()
            .FirstOrDefaultAsync(k => k.Id == linkId && k.AccountId == accountId && k.Status == ListingLinkStatus.Confirmed, cancellationToken);
        if (account is null || link is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Vínculo não encontrado.");
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (!account.PublishPriceEnabled)
        {
            return Error.Conflict("publish_price_off", "\"Enviar preço\" está desligada nesta conta: nada a reenviar.");
        }

        var state = await db.PublishedStates.FirstOrDefaultAsync(s => s.LinkId == linkId, cancellationToken);
        if (state?.PriceStatus == PublishedPriceStatus.Held)
        {
            return Error.Conflict("price_held", "Este preço está retido: ele sai quando alguém com a permissão de aprovar conferir em \"Retidos\".");
        }

        if (state?.PriceStatus == PublishedPriceStatus.Skipped && state.PriceSkipReason == PriceSkipReasons.Discarded)
        {
            // Revisão A2: o descartado só volta ao envio quando o alvo mudar; reenviar passaria por cima da decisão de quem descartou.
            return Error.Conflict("price_discarded", "Este preço foi descartado em \"Retidos\": ele volta ao envio quando o preço da tabela mudar.");
        }

        if (state is not null)
        {
            state.PriceResend();
            db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, linkId, clock.GetUtcNow(), StockSendOutcomes.Resent, PriceCauses.Manual, state.PricePublished, state.PriceTarget,
                currentUser.UserId));
            await db.SaveChangesAsync(cancellationToken);
        }

        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, PriceSyncKinds.Publish, PriceSyncKinds.KeyOf(linkId), SyncRequestOrigin.Manual,
            new Dictionary<string, string> { [PriceSyncKinds.CauseKey] = PriceCauses.Manual }), cancellationToken);
        return queued.IsSuccess ? Result.Success() : queued.Error!;
    }

    // ---------- retidos ----------

    /// <summary>Os preços retidos (CA 17), de uma conta ou de todas, os mais antigos primeiro.</summary>
    public async Task<Result<HeldPricePageDto>> HeldAsync(Guid? accountId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        if (accountId is { } only && !await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == only, cancellationToken))
        {
            return AccountNotFound();
        }

        var query = from s in db.PublishedStates.AsNoTracking()
                    join k in db.ListingLinks.AsNoTracking() on s.LinkId equals k.Id
                    join a in db.ChannelAccounts.AsNoTracking() on k.AccountId equals a.Id
                    join l in db.Listings.AsNoTracking() on k.ListingId equals l.Id
                    where s.PriceStatus == PublishedPriceStatus.Held && (accountId == null || k.AccountId == accountId)
                    select new { s, k, a, l };
        var total = await query.CountAsync(cancellationToken);
        var latest = total == 0 ? null : await query.MaxAsync(x => x.s.PriceHeldAt, cancellationToken);
        var size = Math.Clamp(pageSize <= 0 ? 50 : pageSize, 1, Options.MaxPageSize);
        var rows = await query.OrderBy(x => x.s.PriceHeldAt).ThenBy(x => x.s.LinkId).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(cancellationToken);
        // Revisão B4: a base é a que o disjuntor gravou no histórico ao reter (com o maior publicado das 24 h), não recalculada depois que a memória venceu.
        var pageLinks = rows.Select(x => x.k.Id).ToList();
        var heldLogs = await db.StockSendLogs.AsNoTracking()
            .Where(l => pageLinks.Contains(l.LinkId) && l.Kind == SendLogKinds.Price && l.Outcome == StockSendOutcomes.Held)
            .Select(l => new { l.LinkId, l.At, l.FromQuantity }).ToListAsync(cancellationToken);
        var heldFrom = heldLogs.GroupBy(l => l.LinkId).ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.At).First().FromQuantity);
        var items = rows.Select(x =>
        {
            // MKT-00h2: com quedas seguidas nas últimas 24 h, a variação mostrada é a somada (contra o maior publicado da janela), a mesma que o disjuntor mediu.
            var from = heldFrom.GetValueOrDefault(x.k.Id) ?? x.s.PricePublished;
            var peak = from is { } f && (x.s.PricePublished is not { } pub || f > pub) ? f : (decimal?)null;
            return new HeldPriceDto(x.a.Id, x.a.DisplayName, x.k.Id, x.l.Id, x.k.VariationId, x.l.ExternalId, x.l.Title, x.s.PricePublished, x.s.PriceTarget,
                PublishedPriceMath.ChangePercent(peak ?? x.s.PricePublished, x.s.PriceTarget), x.s.PriceMinimum, x.s.PriceHeldCause ?? PriceCauses.Event,
                PriceCauses.Label(x.s.PriceHeldCause), x.s.PriceHeldAt, x.s.PriceHeldKind, x.s.PriceFromPromotion, peak);
        }).ToList();
        return new HeldPricePageDto(items, total, await CanApproveAsync(cancellationToken), latest);
    }

    /// <summary>"Aprovar" (um, vários ou todos, CA 17): a fila recalcula o alvo e confere o mínimo de novo antes de enviar. Auditado com quem, quando e os valores.</summary>
    public Task<Result<HeldStockDecisionDto>> ApproveAsync(Guid accountId, HeldStockDecisionInput input, CancellationToken cancellationToken = default) =>
        DecideAsync(accountId, input, approve: true, cancellationToken);

    /// <summary>"Descartar": o anúncio fica com o publicado até o alvo mudar. Auditado.</summary>
    public Task<Result<HeldStockDecisionDto>> DiscardAsync(Guid accountId, HeldStockDecisionInput input, CancellationToken cancellationToken = default) =>
        DecideAsync(accountId, input, approve: false, cancellationToken);

    private async Task<Result<HeldStockDecisionDto>> DecideAsync(Guid accountId, HeldStockDecisionInput input, bool approve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para conferir os preços retidos.");
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        var items = input.Items?.GroupBy(i => i.LinkId).Select(g => g.First()).ToList() ?? [];
        var requested = items.Select(i => i.LinkId).ToList();
        if (!input.All && (requested.Count == 0 || requested.Count > Options.MaxPageSize * 10))
        {
            return Error.Validation(Error.Codes.Validation, "Escolha os preços retidos.", new Dictionary<string, string[]> { ["items"] = ["Escolha ao menos um preço retido."] });
        }

        if (input.All && input.HeldUntil is null)
        {
            return Error.Validation(Error.Codes.Validation, "Recarregue a lista de retidos antes de decidir todos.",
                new Dictionary<string, string[]> { ["heldUntil"] = ["Recarregue a lista de retidos antes de decidir todos."] });
        }

        var accountLinks = db.ListingLinks.Where(k => k.AccountId == accountId).Select(k => k.Id);
        var query = db.PublishedStates.Where(s => accountLinks.Contains(s.LinkId) && s.PriceStatus == PublishedPriceStatus.Held);
        if (input.All)
        {
            var cut = input.HeldUntil!.Value;
            if (await query.AnyAsync(s => s.PriceHeldAt == null || s.PriceHeldAt > cut, cancellationToken))
            {
                return Error.Conflict(StockSendService.HeldChangedCode, "Há preços retidos novos desde que você abriu a lista. Recarregue e confira antes de decidir todos.");
            }
        }
        else
        {
            query = query.Where(s => requested.Contains(s.LinkId));
        }

        var states = await query.ToListAsync(cancellationToken);
        if (!input.All && states.Count != requested.Count)
        {
            // Vínculo de outra conta, de outra empresa, inexistente ou que não está retido: 404 igual (IDOR).
            return Error.NotFound(Error.Codes.NotFound, "Preço retido não encontrado. Recarregue a lista.");
        }

        if (!input.All && items.Any(i => states.First(s => s.LinkId == i.LinkId).PriceTarget != i.Target))
        {
            // Revisão A1: a aprovação fica presa ao valor que a pessoa viu; o alvo mudou desde a lista: ela confere de novo.
            return Error.Conflict(StockSendService.HeldChangedCode, "O valor de um preço retido mudou desde que você abriu a lista. Recarregue e confira antes de decidir.");
        }

        var now = clock.GetUtcNow();
        foreach (var state in states)
        {
            var details = new Dictionary<string, object?>
            {
                ["accountId"] = accountId, ["linkId"] = state.LinkId, ["published"] = state.PricePublished, ["target"] = state.PriceTarget, ["minimum"] = state.PriceMinimum,
                ["cause"] = state.PriceHeldCause,
            };
            if (approve)
            {
                state.PriceApprove(me, now, state.PriceTarget);
                db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, state.LinkId, now, StockSendOutcomes.Approved, PriceCauses.Manual, state.PricePublished, state.PriceTarget, me));
            }
            else
            {
                state.PriceDiscard();
                db.StockSendLogs.Add(StockSendLog.OfPrice(accountId, state.LinkId, now, StockSendOutcomes.Discarded, PriceCauses.Manual, state.PricePublished, state.PriceTarget, me));
            }

            await audit.RecordEventAsync(AuditEntity, state.LinkId.ToString(), approve ? "PriceHeldApproved" : "PriceHeldDiscarded", details, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (approve)
        {
            foreach (var state in states)
            {
                await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, PriceSyncKinds.Publish, PriceSyncKinds.KeyOf(state.LinkId), SyncRequestOrigin.Manual,
                    new Dictionary<string, string> { [PriceSyncKinds.CauseKey] = PriceCauses.Manual }), cancellationToken);
            }
        }

        await support.HeldChangedAsync(account, cancellationToken);
        return new HeldStockDecisionDto(states.Count);
    }

    // ---------- apoio ----------

    /// <summary>
    /// A prévia confirmada por quem tem <c>marketplaces.approve</c> conta como aprovação das mudanças que ela mostrou (queda, alta e sem leitura), até o alvo que
    /// a pessoa viu (revisão A1). Retido, erro e recusa nunca são aprovados por aqui. Cada aprovação fica no histórico e na auditoria.
    /// </summary>
    private async Task<int> PreApproveAsync(Built built, Guid me, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var changes = built.Entries.Where(e => e.Group is Groups.Drop or Groups.Rise or Groups.Unread && e.Line.Target is not null).ToList();
        var states = await store.EnsureAsync(changes.Select(e => e.Line.LinkId).ToList(), cancellationToken);
        var approved = 0;
        foreach (var entry in changes)
        {
            var state = states[entry.Line.LinkId];
            if (state.PriceStatus is PublishedPriceStatus.Held or PublishedPriceStatus.Failed or PublishedPriceStatus.RejectedByChannel)
            {
                continue;
            }

            state.PriceApprove(me, now, entry.Line.Target);
            db.StockSendLogs.Add(StockSendLog.OfPrice(built.AccountId, entry.Line.LinkId, now, StockSendOutcomes.Approved, PriceCauses.Parameters, entry.From,
                entry.Line.Target, me));
            await audit.RecordEventAsync(AuditEntity, entry.Line.LinkId.ToString(), "PricePreviewApproved", new Dictionary<string, object?>
            {
                ["accountId"] = built.AccountId, ["linkId"] = entry.Line.LinkId, ["from"] = entry.From, ["target"] = entry.Line.Target,
            }, cancellationToken);
            approved++;
        }

        await store.SaveAsync(cancellationToken);
        return approved;
    }


    private async Task<AccountPriceDto> ToDtoAsync(ChannelAccount account, CancellationToken cancellationToken)
    {
        var options = await priceLists.ForMarketplaceAsync(cancellationToken);
        PriceListOption? current = null;
        if (account.PriceListId is { } id)
        {
            var found = options.FirstOrDefault(o => o.Id == id) is { } option ? [option] : await priceLists.FindAsync([id], cancellationToken);
            current = found.Count > 0 ? found[0] : null;
        }

        var missing = account.PriceListId is not null && (current is null || !current.IsActive);
        return new AccountPriceDto(account.PriceListId, current?.Name, missing, options.Select(o => new AccountPriceListOptionDto(o.Id, o.Name, o.IsDefault)).ToList(),
            account.PublishPriceEnabled, account.PriceDropLimitPercent, Options.PriceDropLimitCeiling, account.PublishBatchLimit, await CanApproveAsync(cancellationToken),
            account.Version);
    }

    private async Task<Result<ChannelAccount>> LoadForChangeAsync(Guid id, uint version, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        return account;
    }

    private static string Money(decimal value) => value.ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")).Replace(' ', ' ');

    private static Error AccountNotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
