using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Linha da lista "Pedidos do canal" (MKT-00j1 CA 14 e 20): o que veio do canal e a situação da importação. Comprador sempre mascarado (CA 18).</summary>
public sealed record ChannelOrderListItem(
    Guid Id, Guid AccountId, string AccountName, string Channel, string ChannelName, string ExternalId, string Status, bool PaidInChannel, decimal Total,
    DateTimeOffset OrderedAt, string ImportState, IReadOnlyList<string> Reasons, Guid? SalesOrderId, string? Buyer, IReadOnlyList<string> PendingKinds, bool SalesOrderPaid,
    bool CanRetry, string Fulfillment, DateTimeOffset? ShipBy, int CartSize, string? BuyerCity, string? BuyerState, bool HasGenericLine, bool Critical,
    string? Stage = null, string? InvoiceSendStatus = null, DateTimeOffset? InvoiceSentAt = null, string? ChannelShortName = null, string? ChannelNumber = null);

public sealed record ChannelOrderLineView(int LineNumber, string ListingExternalId, string? VariationExternalId, string? Title, decimal Quantity, decimal UnitPrice,
    decimal LineTotal, Guid? ProductId, int? UnitsPerSale, bool IsGeneric);

public sealed record ChannelOrderPendingView(
    Guid Id, string Kind, string Reason, string? Detail, decimal? Amount, DateTimeOffset OpenedAt, DateTimeOffset? ResolvedAt, bool AwaitingChannel, DateTimeOffset? SeenAt)
{
    /// <summary>MKT-00k1, revisão B1: a pendência da nota vista por quem não tem <c>fiscal.approve</c> mostra só o aviso, sem detalhe nem valor.</summary>
    public ChannelOrderPendingView MaskFiscal(bool canFiscal) => canFiscal || !ChannelOrderPendingKinds.FiscalOnly.Contains(Kind)
        ? this
        : this with { Reason = ChannelIncidentService.RestrictedNotice, Detail = null, Amount = null };
}

/// <summary>Detalhe do espelho (somente leitura): o pedido como veio do canal, as linhas, as pendências e o pedido de venda, se houver.</summary>
public sealed record ChannelOrderDetail(
    Guid Id, Guid AccountId, string AccountName, string Channel, string ChannelName, string ExternalId, string Status, string Fulfillment, bool PaidInChannel,
    decimal ItemsTotal, decimal ShippingAmount, decimal Total, DateTimeOffset OrderedAt, DateTimeOffset? PaidAt, DateTimeOffset? ShipBy, string ImportState,
    IReadOnlyList<string> Reasons, Guid? SalesOrderId, string? Buyer, string? ShipmentMode, string? ShipmentStatus, DateTimeOffset LastFetchedAt,
    IReadOnlyList<ChannelOrderLineView> Lines, IReadOnlyList<ChannelOrderPendingView> Pendings, int CartSize, IReadOnlyList<string> CartMembers, string? BuyerCity,
    string? BuyerState, bool BuyerDiffersFromRegistry, bool HasBuyerDocument, IReadOnlyList<ChannelShortageView> Shortages, string? PanelUrl,
    DateTimeOffset? GenericProductAt, DateTimeOffset? BuyerDataPurgedAt = null, bool BuyerDataFiscalKept = false, DateOnly? BuyerDataPurgeAfter = null,
    ChannelOrderInvoiceView? Invoice = null, string? ChannelShortName = null, string? ChannelNumber = null, string? ShipmentModeName = null);

/// <summary>Aba Nota do pedido do canal (MKT-00p): a nota (só id e chave) e a entrega ao canal, com a mensagem segura do conector quando falhou.</summary>
/// <remarks>MKT-00p3: <c>External</c> diz que a nota é a emitida por fora (o XML que o lojista enviou), com quando; <c>CanSendExternal</c>, se o pedido aceita "Enviar o
/// XML da nota" agora (sem nota do sistema, não aceita pelo canal, pedido vivo no canal e despachado pela loja). O XML nunca sai por aqui.</remarks>
public sealed record ChannelOrderInvoiceView(
    Guid? InvoiceId, string? AccessKey, string? SendStatus, DateTimeOffset? SentAt, DateTimeOffset? AcceptedAt, string? SendError, bool ReceivesInvoice,
    bool External = false, DateTimeOffset? ExternalAt = null, bool CanSendExternal = false);

public sealed record ChannelOrderFetchInput(Guid AccountId, string Number);

public sealed record ChannelOrderFetchResult(Guid AccountId, string Number, bool Queued);

public sealed record ChannelAccountImportOrdersInput(bool Enabled, uint Version);

/// <summary>Filtros da lista: conta e situação da importação (texto do enum).</summary>
public sealed record ChannelOrderFilter(Guid? AccountId = null, string? ImportState = null, string? Search = null, string? PendingKind = null);

/// <summary>
/// Casos de uso da tela "Pedidos do canal" (MKT-00j1 CA 2, 17 e 20). O banco é por tenant: id de outra empresa nem chega aqui (404). Id de pedido ou de conta
/// que não existe e de outra conta respondem o mesmo 404. "Buscar pedido" só pede a releitura com a credencial da conta da rota (o executor relê pela fila).
/// </summary>
public sealed class ChannelOrderService(
    IMarketplacesDb db, ConnectorResolver connectors, ISyncQueue queue, IChannelHealth health, ICurrentUser currentUser,
    BemAqui.BuildingBlocks.Authorization.IPermissionChecker permissions, TimeProvider clock)
{
    public async Task<PagedList<ChannelOrderListItem>> ListAsync(ChannelOrderFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        var request = page.Normalize();
        var query = db.ChannelOrders.AsNoTracking();
        if (filter.AccountId is { } accountId)
        {
            query = query.Where(o => o.AccountId == accountId);
        }

        if (Enum.TryParse<ChannelOrderImportState>(filter.ImportState, true, out var state))
        {
            query = query.Where(o => o.ImportState == state);
        }

        if (ChannelOrderPendingKinds.IsKnown(filter.PendingKind))
        {
            var kind = filter.PendingKind!;
            query = query.Where(o => o.Pendings.Any(p => p.Kind == kind && p.ResolvedAt == null));
        }

        if (!string.IsNullOrWhiteSpace(filter.Search) && filter.Search.Trim() is { Length: <= ChannelOrder.ExternalIdMax } search)
        {
            query = query.Where(o => o.ExternalId.StartsWith(search));
        }

        var total = await query.CountAsync(cancellationToken);
        var orders = await query.OrderByDescending(o => o.OrderedAt).ThenBy(o => o.Id).Skip(request.Skip).Take(request.PageSize)
            .Include(o => o.Pendings).Include(o => o.Members).Include(o => o.Lines).AsSplitQuery().ToListAsync(cancellationToken);
        return new PagedList<ChannelOrderListItem>(await ItemsAsync([.. orders.Select(o => (o, (ChannelOrderStage?)null))], cancellationToken), request.Page, request.PageSize, total);
    }

    /// <summary>As linhas da lista (MKT-00p: também a etapa e a entrega da nota, na lista por etapa).</summary>
    public async Task<IReadOnlyList<ChannelOrderListItem>> ItemsAsync(IReadOnlyList<(ChannelOrder Order, ChannelOrderStage? Stage)> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var orders = rows.Select(r => r.Order).ToList();
        var stages = rows.ToDictionary(r => r.Order.Id, r => r.Stage);
        var names = await AccountNamesAsync(orders.Select(o => o.AccountId), cancellationToken);
        var warning = TimeSpan.FromHours(await db.ChannelOrderSettings.AsNoTracking().Select(x => (int?)x.DeadlineWarningHours).FirstOrDefaultAsync(cancellationToken)
            ?? ChannelOrderSettings.DefaultDeadlineWarningHours);
        var now = clock.GetUtcNow();
        var items = orders.Select(o => new ChannelOrderListItem(
            o.Id, o.AccountId, names.GetValueOrDefault(o.AccountId, "Conta"), o.Channel, connectors.NameOf(o.Channel), o.ExternalId, o.Status.ToString(), o.IsPaid, o.Total,
            o.OrderedAt, o.ImportState.ToString(), Reasons(o), o.SalesOrderId, MaskNickname(o.BuyerNickname), o.OpenPendingKinds(), o.SalesOrderPaid, CanRetry(o),
            o.Fulfillment.ToString(), o.ShipBy, Math.Max(1, o.Members.Count), o.BuyerAddressCity, o.BuyerAddressState, o.Lines.Any(l => l.IsGeneric), IsCritical(o, now, warning),
            stages[o.Id]?.ToString(), o.InvoiceSendStatus?.ToString(), o.InvoiceSentAt, connectors.ShortNameOf(o.Channel),
            connectors.DisplayOrderNumberOf(o.Channel, o.ExternalId))).ToList();
        return items;
    }

    public async Task<Result<ChannelOrderDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await LoadAsync(o => o.Id == id, cancellationToken);
        return order is null ? NotFound() : await ToDetailAsync(order, cancellationToken);
    }

    /// <summary>A aba do canal no pedido de venda (Resumo): o espelho que gerou o pedido; pedido de venda sem espelho responde 404.</summary>
    public async Task<Result<ChannelOrderDetail>> GetBySalesOrderAsync(Guid salesOrderId, CancellationToken cancellationToken = default)
    {
        // Revisão B7: a conta reconectada (mesmo vendedor) pode ter um segundo espelho do mesmo pedido de venda; vale o da conta conectada, depois o mais recente.
        var chosen = await db.ChannelOrders.AsNoTracking().Where(o => o.SalesOrderId == salesOrderId)
            .Join(db.ChannelAccounts.AsNoTracking(), o => o.AccountId, a => a.Id, (o, a) => new { o.Id, Connected = a.Status == ChannelAccountStatus.Connected, o.LastFetchedAt })
            .OrderByDescending(x => x.Connected).ThenByDescending(x => x.LastFetchedAt).ThenBy(x => x.Id)
            .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(cancellationToken);
        var order = chosen is { } id ? await LoadAsync(o => o.Id == id, cancellationToken) : null;
        return order is null ? NotFound() : await ToDetailAsync(order, cancellationToken);
    }

    /// <summary>"Buscar pedido" pelo número do canal (CA 5 e 17): só enfileira a releitura com a credencial da conta da rota.</summary>
    public async Task<Result<ChannelOrderFetchResult>> FetchAsync(ChannelOrderFetchInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == input.AccountId)
            .Select(a => new { a.Id, a.Channel, a.Status, a.ImportOrdersEnabled }).FirstOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        var number = input.Number?.Trim();
        if (!ChannelValues.IsExternalId(number))
        {
            return Error.Validation(Error.Codes.Validation, "Informe o número do pedido como aparece no canal.",
                new Dictionary<string, string[]> { ["number"] = ["Informe o número do pedido como aparece no canal."] });
        }

        if (account.Status != ChannelAccountStatus.Connected || !account.ImportOrdersEnabled)
        {
            return Error.Conflict("import_orders_disabled", "Ligue \"Importar pedidos\" na conta (e deixe a conta conectada) para buscar pedidos.");
        }

        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Fetch, number!, SyncRequestOrigin.Manual), cancellationToken);
        return queued.IsFailure ? queued.Error! : new ChannelOrderFetchResult(account.Id, number!, true);
    }

    /// <summary>"Tentar de novo" (CA 16): o espelho com falha (ou só no espelho) volta a pendente e a releitura entra na fila.</summary>
    public async Task<Result<ChannelOrderDetail>> RetryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.Include(o => o.Members).FirstOrDefaultAsync(o => o.Id == id, cancellationToken);
        if (order is null)
        {
            return NotFound();
        }

        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == order.AccountId).Select(a => new { a.Channel, a.Status, a.ImportOrdersEnabled })
            .FirstAsync(cancellationToken);
        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Status != ChannelAccountStatus.Connected || !account.ImportOrdersEnabled)
        {
            return Error.Conflict("import_orders_disabled", "Ligue \"Importar pedidos\" na conta (e deixe a conta conectada) para tentar de novo.");
        }

        if (!CanRetry(order))
        {
            return Error.Conflict("channel_order_not_retryable", "Este pedido não tem o que tentar de novo.");
        }

        order.Retry();
        await db.SaveChangesAsync(cancellationToken);
        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(order.AccountId, OrderSyncKinds.Fetch, order.FetchKey(), SyncRequestOrigin.Manual), cancellationToken);
        if (queued.IsFailure)
        {
            return queued.Error!;
        }

        await health.ResolveAsync(order.AccountId, HealthKinds.OrderImportFailed, order.ExternalId, cancellationToken);
        var reloaded = await LoadAsync(o => o.Id == id, cancellationToken);
        return await ToDetailAsync(reloaded!, cancellationToken);
    }

    /// <summary>
    /// Chave "Importar pedidos" (CA 2 e 3): exige <c>marketplaces.edit</c> (na rota) e é auditada pela conta. Ligar guarda o momento e pede a varredura de
    /// pedidos; desligar com "Enviar estoque" ligado é recusado.
    /// </summary>
    public async Task<Result<bool>> SetImportOrdersAsync(Guid accountId, ChannelAccountImportOrdersInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para mudar a importação de pedidos.");
        }

        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Version != input.Version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        var changed = account.SetImportOrders(input.Enabled, me, clock.GetUtcNow());
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        if (!changed.Value)
        {
            return false;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        if (input.Enabled && account.Status == ChannelAccountStatus.Connected)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Sweep, OrderSyncKinds.SweepKey, SyncRequestOrigin.System), cancellationToken);
        }

        return true;
    }

    /// <summary>Apelido mascarado para todos (CA 18, até a MKT-00o): duas primeiras letras e asteriscos.</summary>
    public static string? MaskNickname(string? nickname) => string.IsNullOrEmpty(nickname) ? null : (nickname.Length <= 2 ? nickname[..1] : nickname[..2]) + "***";

    /// <summary>Crítico (CA 10 e 11): vendido sem saldo, ou aguardando vínculo a menos do aviso configurado do prazo de despacho.</summary>
    public static bool IsCritical(ChannelOrder order, DateTimeOffset now, TimeSpan warning) =>
        order.Pendings.Any(p => p.ResolvedAt is null && (p.Kind == ChannelOrderPendingKinds.SoldWithoutStock
            || (p.Kind == ChannelOrderPendingKinds.AwaitingLink && order.ShipBy is { } due && due - now <= warning)));

    private static IReadOnlyList<string> Reasons(ChannelOrder order) =>
        [.. order.Pendings.Where(p => p.ResolvedAt is null).OrderBy(p => p.OpenedAt).Select(p => ChannelOrderPendingKinds.Describe(p.Kind, p.Detail))];

    /// <summary>"Tentar de novo" (CA 16 e revisão B4): o que não virou pedido de venda, ou o importado que foi pago no canal e não foi marcado pago.</summary>
    public static bool CanRetry(ChannelOrder order) =>
        order.ImportState is ChannelOrderImportState.Failed or ChannelOrderImportState.MirrorOnly or ChannelOrderImportState.Pending
        || (order.ImportState == ChannelOrderImportState.Imported && ChannelOrderImporter.NeedsMarkPaid(order));

    private Task<ChannelOrder?> LoadAsync(System.Linq.Expressions.Expression<Func<ChannelOrder, bool>> predicate, CancellationToken cancellationToken) =>
        db.ChannelOrders.AsNoTracking().Include(o => o.Lines).Include(o => o.Pendings).Include(o => o.Shipment).Include(o => o.Members).Include(o => o.Shortages).AsSplitQuery()
            .FirstOrDefaultAsync(predicate, cancellationToken);

    private async Task<Dictionary<Guid, string>> AccountNamesAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.Distinct().ToList();
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => distinct.Contains(a.Id)).ToListAsync(cancellationToken);
        return accounts.ToDictionary(a => a.Id, a => a.DisplayName);
    }

    private async Task<ChannelOrderDetail> ToDetailAsync(ChannelOrder o, CancellationToken cancellationToken)
    {
        var names = await AccountNamesAsync([o.AccountId], cancellationToken);
        var canFiscal = !o.Pendings.Any(p => ChannelOrderPendingKinds.FiscalOnly.Contains(p.Kind)) || await permissions.HasPermissionAsync("fiscal", "approve", cancellationToken);
        return new ChannelOrderDetail(
            o.Id, o.AccountId, names.GetValueOrDefault(o.AccountId, "Conta"), o.Channel, connectors.NameOf(o.Channel), o.ExternalId, o.Status.ToString(), o.Fulfillment.ToString(),
            o.IsPaid, o.ItemsTotal, o.ShippingAmount, o.Total, o.OrderedAt, o.PaidAt, o.ShipBy, o.ImportState.ToString(), Reasons(o), o.SalesOrderId,
            MaskNickname(o.BuyerNickname), o.Shipment?.Mode, o.Shipment?.Status, o.LastFetchedAt,
            [.. o.Lines.OrderBy(l => l.LineNumber).Select(l => new ChannelOrderLineView(
                l.LineNumber, l.ListingExternalId, l.VariationExternalId, l.Title, l.Quantity, l.UnitPrice, l.LineTotal, l.ProductId, l.UnitsPerSale, l.IsGeneric))],
            [.. o.Pendings.OrderBy(p => p.OpenedAt).Select(p => new ChannelOrderPendingView(
                p.Id, p.Kind, ChannelOrderPendingKinds.Describe(p.Kind), p.Detail, p.Amount, p.OpenedAt, p.ResolvedAt, p.AwaitingChannel, p.SeenAt).MaskFiscal(canFiscal))],
            Math.Max(1, o.Members.Count), [.. o.Members.Select(m => m.ExternalId).Order(StringComparer.Ordinal)], o.BuyerAddressCity, o.BuyerAddressState,
            o.BuyerDiffersFromRegistry, o.BuyerDocument is not null,
            [.. o.Shortages.OrderBy(s => s.Description, StringComparer.CurrentCulture).Select(s => new ChannelShortageView(s.ItemId, s.Description, s.Requested, s.Reserved, s.Missing))],
            connectors.OrderPanelUrlOf(o.Channel, o.ExternalId, o.FetchKey()), o.GenericProductAt, o.BuyerDataPurgedAt, o.BuyerDataFiscalKept, o.BuyerDataPurgeAfter,
            new ChannelOrderInvoiceView(o.InvoiceId, o.InvoiceAccessKey, o.InvoiceSendStatus?.ToString(), o.InvoiceSentAt, o.InvoiceAcceptedAt, o.InvoiceSendError,
                connectors.ReceivesInvoice(o.Channel), o.HasExternalInvoice, o.ExternalInvoiceAt,
                o.ImportState == ChannelOrderImportState.Imported && o.SalesOrderId is not null && o.Fulfillment == ChannelOrderFulfillment.Seller && !o.CancelledInChannel
                && !o.HasSystemInvoice && o.InvoiceSendStatus != ChannelInvoiceSendStatus.Accepted),
            connectors.ShortNameOf(o.Channel), connectors.DisplayOrderNumberOf(o.Channel, o.ExternalId), connectors.ShipmentModeNameOf(o.Channel, o.Shipment?.Mode));
    }

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Pedido do canal não encontrado.");
}

/// <summary>
/// Conta voltou a "Conectada" (retomar ou reautorizar, CA 4): com "Importar pedidos" ligada, pede a varredura de pedidos para recuperar o intervalo em que os
/// avisos foram ignorados. Só enfileira; a fila chama o canal.
/// </summary>
public sealed class OrdersSweepOnStatusConsumer(IMarketplacesDb db, ISyncQueue queue) : IIntegrationEventConsumer<ChannelAccountStatusChanged>
{
    public async Task HandleAsync(ChannelAccountStatusChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.Status != nameof(ChannelAccountStatus.Connected))
        {
            return;
        }

        var enabled = await db.ChannelAccounts.AsNoTracking()
            .AnyAsync(a => a.Id == integrationEvent.AccountId && a.Status == ChannelAccountStatus.Connected && a.ImportOrdersEnabled, cancellationToken);
        if (enabled)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(integrationEvent.AccountId, OrderSyncKinds.Sweep, OrderSyncKinds.SweepKey, SyncRequestOrigin.System), cancellationToken);
        }
    }
}
