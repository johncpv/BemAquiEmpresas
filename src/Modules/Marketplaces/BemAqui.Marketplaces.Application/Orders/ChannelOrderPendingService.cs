using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Falta de saldo por produto do "Vendido sem saldo" (CA 11).</summary>
public sealed record ChannelShortageView(Guid ItemId, string Description, decimal Requested, decimal Reserved, decimal Missing);

/// <summary>
/// Uma pendência de pedido do canal na fila de Pendências (MKT-00j2 CA 20): o problema, o efeito, o prazo e as saídas (códigos que a tela traduz). Nada do
/// comprador. <c>Actions</c>: <c>link</c>, <c>use_generic</c>, <c>adjust_stock</c>, <c>buy</c>, <c>reserve_other</c>, <c>cancel_in_channel</c>, <c>done</c>,
/// <c>mark_seen</c>, <c>price_table</c>, <c>complete_buyer</c>, <c>retry</c>, <c>view_order</c>.
/// </summary>
public sealed record ChannelPendingItem(
    Guid Id, Guid ChannelOrderId, Guid AccountId, string AccountName, string Channel, string ChannelName, string ExternalId, decimal Total, DateTimeOffset OpenedAt,
    DateTimeOffset? ShipBy, string Kind, string Title, string Effect, string? Detail, decimal? Amount, bool AwaitingChannel, DateTimeOffset? DoneAt, bool Critical,
    Guid? SalesOrderId, string? PanelUrl, Guid? StockLocationId, IReadOnlyList<ChannelShortageView> Shortages, IReadOnlyList<string> Actions);

public sealed record ChannelPendingKindCount(string Kind, int Count);

/// <summary>Contador do cabeçalho do módulo (CA 20): total aberto, quantos críticos e por tipo.</summary>
public sealed record ChannelPendingSummary(int Total, int Critical, IReadOnlyList<ChannelPendingKindCount> ByKind);

public sealed record ChannelPendingFilter(Guid? AccountId = null, string? Kind = null, Guid? ChannelOrderId = null, string? Channel = null);

/// <summary>A página de pendências e quantas ficaram de fora do teto da fila (revisão B3: "e mais N").</summary>
public sealed record ChannelPendingPage(PagedList<ChannelPendingItem> Page, int More);

/// <summary>"Vincular agora" a partir do pedido (CA 8): a linha é a do anúncio (e da variação) do pedido.</summary>
public sealed record ChannelOrderLinkInput(string ListingExternalId, string? VariationExternalId, Guid ProductId, string? UnitsPerSale);

/// <summary>O que a saída fez: o pedido entra na fila de reconsulta; "Ver o pedido" é o próximo passo.</summary>
public sealed record ChannelOrderActionResult(Guid ChannelOrderId, bool Queued, int StillUnlinked);

/// <summary>"Completar o cadastro do comprador" (CA 5): o dado fiscal informado pela pessoa.</summary>
public sealed record ChannelBuyerCompleteInput(
    string Name, string Document, string? Zip, string? Street, string? Number, string? Complement, string? District, string? City, string? State, string? IbgeCode);

public sealed record ChannelOrderSettingsDto(bool GenericProductEnabled, Guid? GenericProductId, string? GenericProductName, int DeadlineWarningHours, uint Version);

public sealed record ChannelOrderSettingsInput(bool GenericProductEnabled, Guid? GenericProductId, int DeadlineWarningHours, uint? Version);

/// <summary>
/// Pendências dos pedidos do canal e as saídas (MKT-00j2 CA 8, 9, 11 a 13, 18 e 20). Tudo pelo id da rota, no banco do tenant: pendência, pedido, conta, anúncio
/// ou terceiro de outra conta, de outra empresa ou inexistente é 404 igual. As saídas só pedem a reconsulta pela fila (o pedido de venda nasce na importação).
/// </summary>
public sealed class ChannelOrderPendingService(
    IMarketplacesDb db,
    ConnectorResolver connectors,
    ISyncQueue queue,
    ListingLinkService links,
    IChannelBuyers buyers,
    ISellableProducts products,
    IItems items,
    ICurrentUser currentUser,
    BemAqui.BuildingBlocks.Authorization.IPermissionChecker permissions,
    BemAqui.BuildingBlocks.Tenancy.TenantContextHolder tenant,
    TimeProvider clock)
{
    /// <summary>MKT-01f (revisão de segurança B6): "Já fiz" na nota enviada no canal pede a permissão de emitir notas, como o XML de fora.</summary>
    public const string InvoiceInChannelForbidden = "Você precisa da permissão de emitir notas no Fiscal para marcar a nota como enviada no canal.";

    public const string InvoiceInChannelClosed = "A nota deste pedido não está mais para enviar no canal (foi cancelada ou trocada). Confira o pedido.";

    public const string GenericOffCode = "generic_product_off";
    public const string GenericConfirmText =
        "O pedido entra agora com o produto genérico. O estoque do produto real não será baixado e a nota fiscal do pedido só poderá ser emitida depois de trocar o produto genérico pelo real.";
    private const int MaxOpen = 1000;

    public async Task<ChannelPendingPage> ListAsync(ChannelPendingFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        var request = page.Normalize();
        var all = await OpenAsync(filter, cancellationToken);
        var items = all.Skip(request.Skip).Take(request.PageSize).ToList();
        var more = all.Count < MaxOpen ? 0 : Math.Max(0, await Query(filter).CountAsync(cancellationToken) - all.Count);
        return new ChannelPendingPage(new PagedList<ChannelPendingItem>(items, request.Page, request.PageSize, all.Count), more);
    }

    public async Task<ChannelPendingSummary> SummaryAsync(CancellationToken cancellationToken = default)
    {
        var all = await OpenAsync(new ChannelPendingFilter(), cancellationToken);
        var byKind = all.GroupBy(p => p.Kind, StringComparer.Ordinal).Select(g => new ChannelPendingKindCount(g.Key, g.Count())).OrderBy(k => k.Kind, StringComparer.Ordinal).ToList();
        return new ChannelPendingSummary(all.Count, all.Count(p => p.Critical), byKind);
    }

    /// <summary>"Marcar como visto" (CA 12): só a pendência que informa; grava quem e quando e tira da fila.</summary>
    public async Task<Result<ChannelPendingItem>> MarkSeenAsync(Guid pendingId, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para marcar a pendência.");
        }

        var pending = await db.ChannelOrderPendings.FirstOrDefaultAsync(p => p.Id == pendingId, cancellationToken);
        if (pending is null)
        {
            return PendingNotFound();
        }

        if (await ReleasedAccountAsync(pending.ChannelOrderId, cancellationToken) is { } blocked)
        {
            return blocked;
        }

        if (!ChannelOrderPendingKinds.Informative.Contains(pending.Kind))
        {
            return Error.Conflict("pending_needs_action", "Esta pendência pede uma ação, não só ciência.");
        }

        if (pending.ResolvedAt is not null)
        {
            return Error.Conflict("pending_resolved", "Pendência resolvida.");
        }

        pending.MarkSeen(me, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return await ItemAsync(pending.Id, cancellationToken);
    }

    /// <summary>
    /// "Já fiz" (CA 13): a pessoa resolveu no painel do canal. Grava quem e quando, a pendência passa a "Aguardando o canal confirmar" e a reconsulta entra na
    /// fila (pelo primeiro membro, no carrinho); ela fecha ou reabre conforme o que o canal mostrar.
    /// </summary>
    public async Task<Result<ChannelPendingItem>> MarkDoneAsync(Guid pendingId, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para marcar a pendência.");
        }

        var pending = await db.ChannelOrderPendings.FirstOrDefaultAsync(p => p.Id == pendingId, cancellationToken);
        if (pending is null)
        {
            return PendingNotFound();
        }

        var order = await db.ChannelOrders.Include(o => o.Members).FirstAsync(o => o.Id == pending.ChannelOrderId, cancellationToken);
        var account = await WritableAccountAsync(order.AccountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        if (!ChannelOrderPendingKinds.ChannelExit.Contains(pending.Kind))
        {
            return Error.Conflict("pending_not_in_channel", "Esta pendência não se resolve no painel do canal.");
        }

        if (pending.ResolvedAt is not null)
        {
            return Error.Conflict("pending_resolved", "Pendência resolvida.");
        }

        if (pending.Kind == ChannelOrderPendingKinds.InvoiceInChannel)
        {
            // MKT-01f CA 8: a pessoa enviou a nota no painel do canal; "Já fiz" fecha e conta como aceita (o pedido segue para a etiqueta). Revisão B6: pede
            // fiscal.create (com o Fiscal liberado), e a nota cancelada ou trocada não fecha (422, nada gravado).
            if (tenant.Resolved?.IsReleased(ChannelInvoiceService.FiscalModule) == true
                && !await permissions.HasPermissionAsync(ChannelInvoiceService.FiscalModule, BemAqui.BuildingBlocks.Authorization.StandardActions.Create, cancellationToken))
            {
                return Error.Forbidden(Error.Codes.Forbidden, InvoiceInChannelForbidden);
            }

            if (!order.MarkInvoiceSentInChannel(clock.GetUtcNow()))
            {
                return Error.Validation("invoice_not_in_channel", InvoiceInChannelClosed);
            }

            pending.MarkDone(me, clock.GetUtcNow());
            pending.Resolve(clock.GetUtcNow(), me);
            await db.SaveChangesAsync(cancellationToken);
            return await ItemAsync(pending.Id, cancellationToken);
        }

        pending.MarkDone(me, clock.GetUtcNow());
        if (pending.Kind == ChannelOrderPendingKinds.InvoiceCancelled)
        {
            // MKT-00p CA 16: a conferência é da pessoa; "Já fiz" fecha (nada a reler no canal).
            pending.Resolve(clock.GetUtcNow(), me);
            await db.SaveChangesAsync(cancellationToken);
            return await ItemAsync(pending.Id, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(order.AccountId, OrderSyncKinds.Fetch, order.FetchKey(), SyncRequestOrigin.Manual), cancellationToken);
        return queued.IsFailure ? queued.Error! : await ItemAsync(pending.Id, cancellationToken);
    }

    /// <summary>
    /// "Vincular agora" (CA 8): vincula o anúncio da linha do pedido ao produto (as regras e a auditoria são as do vínculo, MKT-00e2) e pede a reconsulta. Na
    /// importação, a reserva do espelho sai e a do pedido de venda entra na mesma transação. Anúncio que não é linha deste pedido: 404.
    /// </summary>
    public async Task<Result<ChannelOrderActionResult>> LinkAsync(Guid orderId, ChannelOrderLinkInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var order = await db.ChannelOrders.Include(o => o.Lines).Include(o => o.Pendings).Include(o => o.Members).AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return OrderNotFound();
        }

        var account = await WritableAccountAsync(order.AccountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var line = order.Lines.FirstOrDefault(l => l.ProductId is null && !l.IsGeneric
            && string.Equals(l.ListingExternalId, input.ListingExternalId, StringComparison.Ordinal)
            && string.Equals(l.VariationExternalId, input.VariationExternalId, StringComparison.Ordinal));
        if (line is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Linha sem vínculo não encontrada neste pedido.");
        }

        var listing = await db.Listings.AsNoTracking().Where(l => l.AccountId == order.AccountId && l.ExternalId == line.ListingExternalId)
            .Select(l => new { l.Id }).FirstOrDefaultAsync(cancellationToken);
        if (listing is null)
        {
            return Error.Conflict("listing_not_imported", "O anúncio desta linha ainda não foi importado. Atualize os anúncios da conta e vincule pela tela de vínculos.");
        }

        Guid? variationId = null;
        if (line.VariationExternalId is not null)
        {
            variationId = await db.ListingVariations.AsNoTracking().Where(v => v.ListingId == listing.Id && v.ExternalId == line.VariationExternalId)
                .Select(v => (Guid?)v.Id).FirstOrDefaultAsync(cancellationToken);
            if (variationId is null)
            {
                return Error.Conflict("listing_not_imported", "A variação desta linha ainda não foi importada. Atualize os anúncios da conta e vincule pela tela de vínculos.");
            }
        }

        var linked = await links.LinkAsync(order.AccountId, new LinkItemInput(listing.Id, variationId, input.ProductId, input.UnitsPerSale), cancellationToken);
        if (linked.IsFailure && linked.Error!.Code != ListingLinkService.AlreadyLinkedCode)
        {
            return linked.Error!;
        }

        var still = order.Lines.Count(l => l.ProductId is null && !l.IsGeneric && !(l.ListingExternalId == line.ListingExternalId && l.VariationExternalId == line.VariationExternalId));
        return await RequeueAsync(order, still, cancellationToken);
    }

    /// <summary>
    /// "Usar produto genérico" (CA 9): só com o parâmetro ligado e o produto escolhido, e sempre pela pessoa (a tela confirma com <see cref="GenericConfirmText"/>).
    /// As linhas sem vínculo passam ao produto genérico (sem reserva e sem baixa: é serviço); a ação é auditada pelo espelho e a reconsulta leva o pedido ao Vendas.
    /// </summary>
    public async Task<Result<ChannelOrderActionResult>> UseGenericAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para usar o produto genérico.");
        }

        var order = await db.ChannelOrders.Include(o => o.Lines).Include(o => o.Pendings).Include(o => o.Members).AsSplitQuery()
            .FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return OrderNotFound();
        }

        var account = await WritableAccountAsync(order.AccountId, cancellationToken);
        if (account.IsFailure)
        {
            return account.Error!;
        }

        var settings = await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (settings is not { GenericProductEnabled: true, GenericProductId: { } productId })
        {
            return Error.Conflict(GenericOffCode, "Ligue \"Usar produto genérico em linha sem vínculo\" nos parâmetros dos pedidos para usar esta saída.");
        }

        if (!order.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.AwaitingLink && p.ResolvedAt is null))
        {
            return Error.Conflict("order_not_awaiting_link", "Este pedido não está aguardando vínculo.");
        }

        if (await GenericProductErrorAsync(productId, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        order.UseGenericProduct(productId, me, clock.GetUtcNow());
        return await RequeueAsync(order, 0, cancellationToken);
    }

    /// <summary>
    /// "Completar o cadastro do comprador" (CA 5 e 18): só com a pendência aberta e só no terceiro criado pelo módulo (o cadastro responde 404 para os outros). O
    /// dado vai ao cadastro e ao pedido (colunas marcadas); a pendência fecha com quem e quando.
    /// </summary>
    public async Task<Result<ChannelOrderActionResult>> CompleteBuyerAsync(Guid orderId, ChannelBuyerCompleteInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para completar o cadastro.");
        }

        var order = await db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return OrderNotFound();
        }

        if (await ReleasedAccountAsync(order.Id, cancellationToken) is { } blocked)
        {
            return blocked;
        }

        // Revisão M6: o dado vai ao cadastro de terceiros; quem completa precisa também poder editar terceiros.
        if (!await permissions.HasPermissionAsync("parties", "edit", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Você precisa da permissão de editar terceiros para completar o cadastro do comprador.");
        }

        var pending = order.Pendings.FirstOrDefault(p => p.Kind == ChannelOrderPendingKinds.BuyerDataMissing && p.ResolvedAt is null);
        if (pending is null || order.BuyerPartyId is not { } partyId || order.BuyerAnonymizedAt is not null)
        {
            return Error.Conflict("buyer_not_missing", "O comprador deste pedido não tem cadastro a completar.");
        }

        var fiscal = new ChannelBuyerFiscal(input.Name, input.Document, input.Zip, input.Street, input.Number, input.Complement, input.District, input.City, input.State,
            input.IbgeCode);
        var completed = await buyers.CompleteAsync(partyId, fiscal, cancellationToken);
        if (completed.IsFailure)
        {
            return completed.Error!;
        }

        var snapshot = ChannelOrderInput.Buyer(new ChannelBuyerSnapshot(input.Name, input.Document, input.Zip, input.Street, input.Number, input.Complement, input.District,
            input.City, input.State, input.IbgeCode));
        var now = clock.GetUtcNow();
        // Revisão M6: o mesmo comprador em outros pedidos: a pendência fecha em todos (o cadastro é um só).
        var sameBuyer = await db.ChannelOrders.Include(o => o.Pendings)
            .Where(o => o.BuyerPartyId == partyId && o.BuyerAnonymizedAt == null
                && o.Pendings.Any(p => p.Kind == ChannelOrderPendingKinds.BuyerDataMissing && p.ResolvedAt == null))
            .ToListAsync(cancellationToken);
        foreach (var other in sameBuyer.Append(order).DistinctBy(o => o.Id))
        {
            other.SetBuyerFiscal(snapshot);
            foreach (var open in other.Pendings.Where(p => p.Kind == ChannelOrderPendingKinds.BuyerDataMissing && p.ResolvedAt is null))
            {
                open.Resolve(now, me);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new ChannelOrderActionResult(order.Id, false, 0);
    }

    public async Task<ChannelOrderSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? ChannelOrderSettings.Default();
        return await ToDtoAsync(settings, cancellationToken);
    }

    /// <summary>Parâmetros dos pedidos (CA 9 e 10): o produto genérico tem de ser um serviço ativo e vendável (sem estoque); auditado com antes e depois.</summary>
    public async Task<Result<ChannelOrderSettingsDto>> SaveSettingsAsync(ChannelOrderSettingsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para mudar os parâmetros.");
        }

        if (input.GenericProductId is { } productId && await GenericProductErrorAsync(productId, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        var settings = await db.ChannelOrderSettings.FirstOrDefaultAsync(cancellationToken);
        var created = settings is null;
        settings ??= ChannelOrderSettings.Default();
        if (!created && input.Version is { } version && settings.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "Os parâmetros mudaram desde que você abriu. Recarregue.");
        }

        var updated = settings.Update(input.GenericProductEnabled, input.GenericProductId, input.DeadlineWarningHours, me, clock.GetUtcNow());
        if (updated.IsFailure)
        {
            return updated.Error!;
        }

        if (created)
        {
            db.ChannelOrderSettings.Add(settings);
        }
        else if (input.Version is { } original)
        {
            db.Entry(settings).Property(s => s.Version).OriginalValue = original;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (created)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "Os parâmetros mudaram desde que você abriu. Recarregue.");
        }

        return await ToDtoAsync(settings, cancellationToken);
    }

    private async Task<Error?> GenericProductErrorAsync(Guid productId, CancellationToken cancellationToken)
    {
        var product = await products.FindAsync(productId, cancellationToken);
        var item = product is null ? null : (await items.FindAsync([product.ItemId], cancellationToken)) is { Count: > 0 } found ? found[0] : null;
        if (product is not { IsActive: true } || item is not { Type: ItemType.Service, IsActive: true, IsDeleted: false })
        {
            return Error.Validation(Error.Codes.Validation, "Escolha um produto ativo do tipo serviço (sem estoque) como produto genérico.",
                new Dictionary<string, string[]> { ["genericProductId"] = ["Escolha um produto ativo do tipo serviço (sem estoque) como produto genérico."] });
        }

        return null;
    }

    private async Task<ChannelOrderSettingsDto> ToDtoAsync(ChannelOrderSettings settings, CancellationToken cancellationToken)
    {
        var name = settings.GenericProductId is { } id ? (await products.FindAsync(id, cancellationToken))?.Description : null;
        return new ChannelOrderSettingsDto(settings.GenericProductEnabled, settings.GenericProductId, name, settings.DeadlineWarningHours, settings.Version);
    }

    private async Task<Result<ChannelOrderActionResult>> RequeueAsync(ChannelOrder order, int stillUnlinked, CancellationToken cancellationToken)
    {
        if (stillUnlinked > 0)
        {
            return new ChannelOrderActionResult(order.Id, false, stillUnlinked);
        }

        order.Retry();
        await db.SaveChangesAsync(cancellationToken);

        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(order.AccountId, OrderSyncKinds.Fetch, order.FetchKey(), SyncRequestOrigin.Manual), cancellationToken);
        return queued.IsFailure ? queued.Error! : new ChannelOrderActionResult(order.Id, true, 0);
    }

    /// <summary>A conta do pedido com o canal liberado, conectada e com "Importar pedidos" ligada (as saídas pedem reconsulta).</summary>
    private async Task<Result> WritableAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => new { a.Channel, a.Status, a.ImportOrdersEnabled })
            .FirstAsync(cancellationToken);
        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Status != ChannelAccountStatus.Connected || !account.ImportOrdersEnabled)
        {
            return Error.Conflict("import_orders_disabled", "Ligue \"Importar pedidos\" na conta (e deixe a conta conectada) para resolver a pendência.");
        }

        return Result.Success();
    }

    private async Task<Error?> ReleasedAccountAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var channel = await db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.Channel).FirstAsync(cancellationToken);
        return connectors.IsChannelReleased(channel) ? null : Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
    }

    private async Task<Result<ChannelPendingItem>> ItemAsync(Guid pendingId, CancellationToken cancellationToken)
    {
        var pending = await db.ChannelOrderPendings.AsNoTracking().FirstAsync(p => p.Id == pendingId, cancellationToken);
        var list = await BuildAsync([pending], cancellationToken);
        return list[0];
    }

    private async Task<List<ChannelPendingItem>> OpenAsync(ChannelPendingFilter filter, CancellationToken cancellationToken)
    {
        var pendings = await Query(filter).OrderBy(p => p.OpenedAt).ThenBy(p => p.Id).Take(MaxOpen).ToListAsync(cancellationToken);
        var built = await BuildAsync(pendings, cancellationToken);
        return [.. built.OrderByDescending(p => p.Critical).ThenBy(p => p.AwaitingChannel).ThenBy(p => p.ShipBy ?? DateTimeOffset.MaxValue).ThenBy(p => p.OpenedAt).ThenBy(p => p.Id)];
    }

    private IQueryable<ChannelOrderPending> Query(ChannelPendingFilter filter)
    {
        var query = db.ChannelOrderPendings.AsNoTracking().Where(p => p.ResolvedAt == null);
        if (filter.Channel is { Length: > 0 } channel)
        {
            query = query.Where(p => db.ChannelOrders.Any(o => o.Id == p.ChannelOrderId && o.Channel == channel));
        }

        if (filter.Kind is { Length: > 0 } kind)
        {
            query = query.Where(p => p.Kind == kind);
        }

        if (filter.ChannelOrderId is { } orderId)
        {
            query = query.Where(p => p.ChannelOrderId == orderId);
        }

        if (filter.AccountId is { } accountId)
        {
            query = query.Where(p => db.ChannelOrders.Any(o => o.Id == p.ChannelOrderId && o.AccountId == accountId));
        }

        return query;
    }

    private async Task<List<ChannelPendingItem>> BuildAsync(List<ChannelOrderPending> pendings, CancellationToken cancellationToken)
    {
        if (pendings.Count == 0)
        {
            return [];
        }

        var orderIds = pendings.Select(p => p.ChannelOrderId).Distinct().ToList();
        var orders = await db.ChannelOrders.AsNoTracking().Where(o => orderIds.Contains(o.Id)).Include(o => o.Shortages).Include(o => o.Members).AsSplitQuery()
            .ToDictionaryAsync(o => o.Id, cancellationToken);
        var accountIds = orders.Values.Select(o => o.AccountId).Distinct().ToList();
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var settings = await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var genericOn = settings is { GenericProductEnabled: true, GenericProductId: not null };
        var warning = TimeSpan.FromHours(settings?.DeadlineWarningHours ?? ChannelOrderSettings.DefaultDeadlineWarningHours);
        var now = clock.GetUtcNow();
        // MKT-00k1 CA 19 (revisão §7): "Cancelar ou devolver a nota" só é vista por quem tem fiscal.approve; quem não tem vê o aviso, sem valor nem ações.
        var canFiscal = !pendings.Any(p => ChannelOrderPendingKinds.FiscalOnly.Contains(p.Kind)) || await permissions.HasPermissionAsync("fiscal", "approve", cancellationToken);
        return [.. pendings.Select(p =>
        {
            var order = orders[p.ChannelOrderId];
            var account = accounts[order.AccountId];
            var critical = p.Kind == ChannelOrderPendingKinds.SoldWithoutStock
                || (p.Kind == ChannelOrderPendingKinds.AwaitingLink && order.ShipBy is { } due && due - now <= warning);
            var masked = !canFiscal && ChannelOrderPendingKinds.FiscalOnly.Contains(p.Kind);
            return new ChannelPendingItem(
                p.Id, order.Id, order.AccountId, account.DisplayName, order.Channel, connectors.NameOf(order.Channel), order.ExternalId, order.Total, p.OpenedAt,
                order.ShipBy, p.Kind, Title(p.Kind), masked ? ChannelIncidentService.RestrictedNotice + "." : Effect(p.Kind), masked ? null : p.Detail, masked ? null : p.Amount, p.AwaitingChannel, p.DoneAt, critical, order.SalesOrderId,
                ChannelOrderPendingKinds.ChannelExit.Contains(p.Kind) ? connectors.OrderPanelUrlOf(order.Channel, order.ExternalId, order.FetchKey()) : null, account.StockLocationId,
                [.. order.Shortages.OrderBy(s => s.Description, StringComparer.CurrentCulture).Select(s => new ChannelShortageView(s.ItemId, s.Description, s.Requested, s.Reserved, s.Missing))],
                masked ? [] : Actions(p.Kind, genericOn, order.SalesOrderId is not null));
        })];
    }

    /// <summary>O nome da pendência, como a tela o mostra (texto de tela da história).</summary>
    public static string Title(string kind) => kind switch
    {
        ChannelOrderPendingKinds.AwaitingLink => "Aguardando vínculo",
        ChannelOrderPendingKinds.SoldWithoutStock => "Vendido sem saldo",
        ChannelOrderPendingKinds.SoldBelowMinimum => "Vendido abaixo do mínimo",
        ChannelOrderPendingKinds.BuyerDataMissing => "Comprador sem documento",
        ChannelOrderPendingKinds.CartChanged => "Carrinho mudou no canal",
        ChannelOrderPendingKinds.SalesDiverged => "Diferente do pedido de venda",
        ChannelOrderPendingKinds.CancelledInChannel => "Cancelado no canal",
        ChannelOrderPendingKinds.SalesRejected => "Recusado pelo pedido de venda",
        ChannelOrderPendingKinds.InputRejected => "Recusado",
        ChannelOrderPendingKinds.ExternalKeyTooLong => "Número do pedido fora do padrão",
        ChannelOrderPendingKinds.MixedFulfillment => "Carrinho com envio misto",
        ChannelOrderPendingKinds.GenericLine => "Linha com produto genérico",
        ChannelOrderPendingKinds.FeesChangedAfterSettlement => "Tarifa mudou depois da baixa",
        ChannelOrderPendingKinds.CancelledAfterSettlement => "Repasse a acertar",
        ChannelOrderPendingKinds.CancelOrReturnInvoice => "Cancelar ou devolver a nota",
        ChannelOrderPendingKinds.PartialCancellation => "Cancelamento parcial no canal",
        ChannelOrderPendingKinds.CancelInChannel => "Cancelar no canal",
        ChannelOrderPendingKinds.ConfirmCancellation => "Confirmar cancelamento / receber a devolução",
        ChannelOrderPendingKinds.InvoiceBlocked => "Nota bloqueada",
        ChannelOrderPendingKinds.InvoiceNotSent => "Nota não entregue ao canal",
        ChannelOrderPendingKinds.InvoiceCancelled => "Nota cancelada depois de entregue",
        ChannelOrderPendingKinds.InvoiceInChannel => "Enviar a nota no canal",
        ChannelOrderPendingKinds.PayoutRefund => "Estorno no repasse",
        ChannelOrderPendingKinds.DuplicateInvoice => "Nota do sistema a cancelar",
        _ => "Pendência",
    };

    /// <summary>O efeito da pendência para a loja (CA 20).</summary>
    public static string Effect(string kind) => kind switch
    {
        ChannelOrderPendingKinds.AwaitingLink => "O pedido de venda ainda não nasceu: as linhas vinculadas estão reservadas em nome do pedido do canal.",
        ChannelOrderPendingKinds.SoldWithoutStock => "Falta saldo para separar o pedido; entrando saldo, a reserva se completa sozinha.",
        ChannelOrderPendingKinds.SoldBelowMinimum => "A venda entrou abaixo do preço mínimo. Nada foi bloqueado.",
        ChannelOrderPendingKinds.BuyerDataMissing => "Sem documento, a nota do pedido não pode ser emitida.",
        ChannelOrderPendingKinds.CartChanged => "O pedido de venda não foi editado: confira os pedidos do carrinho com o canal. A pendência fecha quando o pedido de venda for cancelado.",
        ChannelOrderPendingKinds.SalesDiverged => "O pedido de venda não foi editado: confira as linhas com o canal. A pendência fecha quando o pedido de venda for cancelado.",
        ChannelOrderPendingKinds.MixedFulfillment => "O pedido não entrou: parte sai do centro do canal (sem baixa) e parte do seu estoque. Lance à mão só o que sai do seu estoque.",
        ChannelOrderPendingKinds.GenericLine => "O estoque do produto real não foi baixado e a nota fica bloqueada até trocar o produto genérico pelo real.",
        ChannelOrderPendingKinds.CancelledInChannel => "O pedido de venda continua aberto até você decidir.",
        ChannelOrderPendingKinds.FeesChangedAfterSettlement or ChannelOrderPendingKinds.CancelledAfterSettlement => "O título contra o canal já foi baixado: o repasse resolve a diferença.",
        ChannelOrderPendingKinds.CancelOrReturnInvoice => "O canal cancelou o pedido depois da nota: o pedido de venda fica como está até a nota ser cancelada ou devolvida no Fiscal.",
        ChannelOrderPendingKinds.PartialCancellation => "O pedido de venda não foi editado: decida o que fazer com a parte cancelada. O efeito no dinheiro aparece no próximo repasse.",
        ChannelOrderPendingKinds.CancelInChannel => "O pedido de venda foi cancelado aqui, mas o pedido continua ativo no canal: cancele no painel do canal.",
        ChannelOrderPendingKinds.ConfirmCancellation =>
            "O pedido já tinha saído quando o canal o cancelou ou devolveu: a venda continua de pé até você confirmar o cancelamento. Confirmado, a venda é estornada e a mercadoria volta ao estoque pelo estorno.",
        ChannelOrderPendingKinds.InvoiceBlocked => "A nota deste pedido não sai pelo sistema: emita por fora e envie o XML da nota no pedido.",
        ChannelOrderPendingKinds.InvoiceNotSent => "Sem a nota, o canal pode não liberar a etiqueta: reenvie a nota.",
        ChannelOrderPendingKinds.InvoiceCancelled => "A nota foi cancelada: confira o pedido no canal. O ERP não retira nada do canal sozinho.",
        ChannelOrderPendingKinds.InvoiceInChannel => "A nota não vai pelo sistema para este pedido: envie a nota no painel do canal e marque Já fiz. Depois disso o pedido segue para a etiqueta.",
        ChannelOrderPendingKinds.DuplicateInvoice => "O pedido tem duas notas autorizadas: a enviada por XML vale no canal. Cancele a nota do sistema no Fiscal e marque como visto.",
        ChannelOrderPendingKinds.PayoutRefund => "O canal estornou valor deste pedido no repasse. A venda não foi estornada e o título não mudou: confira o pedido.",
        _ => "O pedido ficou só no espelho, sem pedido de venda.",
    };

    public static IReadOnlyList<string> Actions(string kind, bool genericOn, bool hasSalesOrder) => kind switch
    {
        ChannelOrderPendingKinds.AwaitingLink => genericOn ? ["link", "use_generic"] : ["link"],
        ChannelOrderPendingKinds.SoldWithoutStock => ["adjust_stock", "buy", "reserve_other", "cancel_in_channel", "done", "view_order"],
        ChannelOrderPendingKinds.SoldBelowMinimum => ["mark_seen", "price_table", "view_order"],
        ChannelOrderPendingKinds.BuyerDataMissing => ["complete_buyer", "view_order"],
        ChannelOrderPendingKinds.CartChanged or ChannelOrderPendingKinds.SalesDiverged => ["view_order"],
        ChannelOrderPendingKinds.MixedFulfillment => ["new_sales_order", "view_order"],
        ChannelOrderPendingKinds.GenericLine => ["adjust_stock", "view_order"],
        ChannelOrderPendingKinds.CancelledInChannel when hasSalesOrder => ["view_order"],
        ChannelOrderPendingKinds.FeesChangedAfterSettlement or ChannelOrderPendingKinds.CancelledAfterSettlement => ["view_order"],
        ChannelOrderPendingKinds.CancelOrReturnInvoice or ChannelOrderPendingKinds.PartialCancellation => ["view_incidents", "view_order"],
        ChannelOrderPendingKinds.ConfirmCancellation => ["view_incidents", "view_order"],
        ChannelOrderPendingKinds.CancelInChannel => ["cancel_in_channel", "done", "view_order"],
        ChannelOrderPendingKinds.InvoiceBlocked => ["send_external_invoice", "view_order"],
        ChannelOrderPendingKinds.InvoiceNotSent => ["resend_invoice", "view_order"],
        ChannelOrderPendingKinds.InvoiceCancelled => ["done", "view_order"],
        ChannelOrderPendingKinds.InvoiceInChannel => ["send_invoice_in_channel", "done", "view_order"],
        ChannelOrderPendingKinds.PayoutRefund or ChannelOrderPendingKinds.DuplicateInvoice => ["mark_seen", "view_order"],
        _ => ["retry"],
    };

    private static Error PendingNotFound() => Error.NotFound(Error.Codes.NotFound, "Pendência não encontrada.");

    private static Error OrderNotFound() => Error.NotFound(Error.Codes.NotFound, "Pedido do canal não encontrado.");
}
