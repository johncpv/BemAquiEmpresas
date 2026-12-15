using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Quantos pedidos em cada etapa da lista (MKT-00p CA 3): "A separar", "Emitir nota (N)", "Aguardando o canal aceitar a nota (N)" e "Imprimir etiqueta".</summary>
public sealed record ChannelOrderStageCounts(int ToPick, int ToInvoice, int AwaitingChannel, int ToLabel, int Blocked, int Max);

/// <summary>Uma linha da prévia (CA 5): só o número do pedido no canal, o valor e o motivo (nunca dado do comprador).</summary>
public sealed record ChannelInvoicePreviewLine(
    Guid ChannelOrderId, string ExternalId, Guid? InvoiceId, uint Version, decimal Total, bool Ok, string? Reason, string? Action, string? Link);

/// <summary>A prévia do conjunto: as que saem (quantas e o total) e, separadas, as que não saem; parada quando o emissor, a configuração ou o certificado faltam.</summary>
public sealed record ChannelInvoicePreview(IReadOnlyList<ChannelInvoicePreviewLine> Items, int ReadyCount, decimal ReadyTotal, bool Stopped, string? StopReason, int Max);

/// <summary>O que emitir: o pedido do canal, a nota e a versão do rascunho que a prévia mostrou.</summary>
public sealed record ChannelInvoiceIssueLine(Guid ChannelOrderId, Guid InvoiceId, uint Version);

/// <summary>Resultado de uma nota do conjunto (CA 8).</summary>
public sealed record ChannelInvoiceIssueOutcome(Guid ChannelOrderId, string ExternalId, string Outcome, string? Label, string Message);

/// <summary>Resultado do conjunto (CA 7 e 8): cada nota com o seu resultado e a parada, quando houve.</summary>
public sealed record ChannelInvoiceIssueResult(IReadOnlyList<ChannelInvoiceIssueOutcome> Items, int Authorized, int Processing, int Failed, bool Stopped, string? StopReason);

/// <summary>Parâmetros da nota da conta (CA 4 e intermediador).</summary>
public sealed record ChannelInvoiceParameters(string InvoiceFrom, string? IntermediaryCnpj, string SellerId, uint Version, bool CanEditIntermediary);

public sealed record ChannelInvoiceParametersInput(string InvoiceFrom, string? IntermediaryCnpj, uint Version);

/// <summary>
/// MKT-00p: a nota do pedido do canal na lista de pedidos (a única fila do auxiliar, U-7). A etapa vem do pedido do canal, do pedido de venda (pelo contrato do Vendas)
/// e da nota (pelo contrato do Fiscal). "Emitir todas (N)": a prévia e a execução são do Fiscal (<see cref="ISalesOrderInvoicing"/>); este módulo só tira do
/// conjunto o que é do canal (pedido do centro do canal, linha com produto genérico, sem o módulo fiscal) e grava a pendência <c>InvoiceBlocked</c> com o texto do
/// Fiscal. Nunca chama o emissor nem cria nota.
/// </summary>
public sealed class ChannelInvoiceService(
    IMarketplacesDb db, ISalesOrderLookup salesOrders, IServiceProvider services, ConnectorResolver connectors, ISyncQueue queue,
    TenantContextHolder tenant, TimeProvider clock, BemAqui.BuildingBlocks.Authorization.IPermissionChecker permissions)
{
    public const string FiscalModule = "fiscal";

    /// <summary>Teto de pedidos lidos para as etapas (os abertos; o resto fica para depois de despachar).</summary>
    public const int StageScanMax = 500;

    public const string GenericLineRefusal = "Troque o produto genérico pelo real antes de emitir a nota.";

    public const string ChannelFulfillmentRefusal = "Pedido despachado pelo centro do canal: a nota é do canal.";

    public const string CancelledRefusal = "O pedido foi cancelado no canal: a nota não é emitida.";

    public const string DuplicateSalesOrderRefusal = "O mesmo pedido de venda já está neste conjunto.";

    public const string NotCurrentRefusal = "Há um espelho mais recente deste pedido (de outra conta): emita pelo pedido da conta conectada.";

    public const string NoFiscalRefusal = "O módulo fiscal não está liberado: emita a nota por fora e envie o XML da nota no pedido.";

    /// <summary>MKT-00p3: o pedido já tem o XML da nota emitida por fora; o sistema não emite outra.</summary>
    public const string ExternalInvoiceRefusal = "O XML da nota emitida por fora já foi enviado neste pedido: o sistema não emite outra nota.";

    private bool FiscalReleased => tenant.Resolved?.IsReleased(FiscalModule) == true;

    /// <summary>A etapa do pedido (CA 3 e 4). Fora da lista de trabalho (não importado, do centro do canal, enviado, cancelado): nulo.</summary>
    public static ChannelOrderStage? StageOf(ChannelOrder order, SalesOrderStatus? sales, ChannelInvoiceFrom from)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.ImportState != ChannelOrderImportState.Imported || order.SalesOrderId is null || order.Fulfillment != ChannelOrderFulfillment.Seller
            || order.Status is not (ChannelOrderStatus.Paid or ChannelOrderStatus.ReadyToShip) || sales is null or SalesOrderStatus.Cancelled)
        {
            return null;
        }

        return order.InvoiceSendStatus switch
        {
            ChannelInvoiceSendStatus.Pending or ChannelInvoiceSendStatus.Sent or ChannelInvoiceSendStatus.Failed or ChannelInvoiceSendStatus.InChannel
                => ChannelOrderStage.AwaitingChannel,
            // MKT-00p3: com o XML de fora aceito (ou sem precisar), o pedido segue para a etiqueta sem nota do sistema (o pedido de venda não passa a faturado).
            ChannelInvoiceSendStatus.Accepted or ChannelInvoiceSendStatus.NotRequired when sales is SalesOrderStatus.Invoiced || order.HasExternalInvoice => ChannelOrderStage.ToLabel,
            _ => sales switch
            {
                SalesOrderStatus.Paid => from == ChannelInvoiceFrom.Picked ? ChannelOrderStage.ToPick : ChannelOrderStage.ToInvoice,
                SalesOrderStatus.Picked => ChannelOrderStage.ToInvoice,
                SalesOrderStatus.Invoiced => ChannelOrderStage.AwaitingChannel,
                _ => null,
            },
        };
    }

    /// <summary>Os pedidos abertos com a etapa, ordenados por "Despachar até" (sem prazo no fim).</summary>
    internal async Task<List<(ChannelOrder Order, ChannelOrderStage Stage)>> StagedAsync(Guid? accountId, CancellationToken ct)
    {
        var query = db.ChannelOrders.AsNoTracking().Where(o => o.ImportState == ChannelOrderImportState.Imported && o.SalesOrderId != null
            && o.Fulfillment == ChannelOrderFulfillment.Seller && (o.Status == ChannelOrderStatus.Paid || o.Status == ChannelOrderStatus.ReadyToShip));
        if (accountId is { } account)
        {
            query = query.Where(o => o.AccountId == account);
        }

        var orders = await query.OrderBy(o => o.ShipBy == null).ThenBy(o => o.ShipBy).ThenBy(o => o.Id).Take(StageScanMax)
            .Include(o => o.Pendings).Include(o => o.Members).Include(o => o.Lines).AsSplitQuery().ToListAsync(ct);
        var froms = await db.ChannelAccounts.AsNoTracking().Select(a => new { a.Id, a.InvoiceFrom }).ToDictionaryAsync(a => a.Id, a => a.InvoiceFrom, ct);
        var current = await CurrentMirrorsAsync([.. orders.Select(o => o.SalesOrderId!.Value)], ct);
        var staged = new List<(ChannelOrder, ChannelOrderStage)>(orders.Count);
        foreach (var order in orders.Where(o => current.GetValueOrDefault(o.SalesOrderId!.Value) == o.Id))
        {
            var sales = await salesOrders.FindAsync(order.SalesOrderId!.Value, ct);
            if (StageOf(order, sales?.Status, froms.GetValueOrDefault(order.AccountId)) is { } stage)
            {
                staged.Add((order, stage));
            }
        }

        return staged;
    }

    public async Task<ChannelOrderStageCounts> CountsAsync(Guid? accountId, CancellationToken cancellationToken = default)
    {
        var staged = await StagedAsync(accountId, cancellationToken);
        int Count(ChannelOrderStage s) => staged.Count(x => x.Stage == s);
        var blocked = staged.Count(x => x.Stage == ChannelOrderStage.ToInvoice && x.Order.Pendings.Any(p => p.ResolvedAt == null
            && p.Kind is ChannelOrderPendingKinds.GenericLine or ChannelOrderPendingKinds.InvoiceBlocked));
        return new ChannelOrderStageCounts(Count(ChannelOrderStage.ToPick), Count(ChannelOrderStage.ToInvoice), Count(ChannelOrderStage.AwaitingChannel), Count(ChannelOrderStage.ToLabel),
            blocked, ISalesOrderInvoicing.MaxBatch);
    }

    /// <summary>A página de uma etapa (CA 3): os pedidos da etapa, por "Despachar até".</summary>
    public async Task<(IReadOnlyList<(ChannelOrder Order, ChannelOrderStage Stage)> Items, int Total)> StagePageAsync(
        Guid? accountId, ChannelOrderStage stage, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var request = page.Normalize();
        var staged = (await StagedAsync(accountId, cancellationToken)).Where(x => x.Stage == stage).ToList();
        return (staged.Skip(request.Skip).Take(request.PageSize).ToList(), staged.Count);
    }

    /// <summary>
    /// "Emitir todas (N)" e a emissão uma a uma (CA 5, 17 e 21): a prévia sem emitir nada. Id repetido ou acima do teto: 422; pedido que não existe no tenant ou que
    /// não é de canal: 404, o mesmo para todos.
    /// </summary>
    public async Task<Result<ChannelInvoicePreview>> PreviewAsync(IReadOnlyList<Guid> channelOrderIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channelOrderIds);
        if (Validate(channelOrderIds) is { } invalid)
        {
            return invalid;
        }

        var orders = await LoadAsync(channelOrderIds, cancellationToken);
        if (orders is null)
        {
            return NotFound();
        }

        var lines = new Dictionary<Guid, ChannelInvoicePreviewLine>();
        var toFiscal = new List<ChannelOrder>();
        var now = clock.GetUtcNow();
        var current = await CurrentMirrorsAsync([.. orders.Where(o => o.SalesOrderId is not null).Select(o => o.SalesOrderId!.Value)], cancellationToken);
        var seen = new HashSet<Guid>();
        foreach (var order in channelOrderIds.Select(id => orders.Single(o => o.Id == id)))
        {
            if ((ChannelRefusal(order) ?? SetRefusal(order, current, seen)) is { } refusal)
            {
                lines[order.Id] = Refused(order, refusal);
                if (refusal == NoFiscalRefusal)
                {
                    order.OpenPending(ChannelOrderPendingKinds.InvoiceBlocked, refusal, null, now);
                }
            }
            else
            {
                toFiscal.Add(order);
            }
        }

        SalesInvoicePreview? preview = null;
        if (toFiscal.Count > 0)
        {
            preview = await Fiscal().PreviewAsync([.. toFiscal.Select(o => o.SalesOrderId!.Value)], cancellationToken);
            // Um resultado por pedido, na mesma ordem (o conjunto não repete pedido de venda: SetRefusal tirou o repetido).
            for (var index = 0; index < toFiscal.Count; index++)
            {
                var order = toFiscal[index];
                var item = index < preview.Items.Count && preview.Items[index].SalesOrderId == order.SalesOrderId ? preview.Items[index] : null;
                lines[order.Id] = item is null ? Refused(order, "Pedido não encontrado.")
                    : new ChannelInvoicePreviewLine(order.Id, order.ExternalId, item.InvoiceId, item.Version, item.Total, item.Ok && !preview.Stopped, item.Reason, item.Action, item.Link);
                // CA 17: o bloqueio do Fiscal (DIFAL) vira pendência com o texto dele; liberado, a pendência fecha e o pedido volta a "Emitir nota".
                if (item?.BlockedByFiscal == true)
                {
                    order.OpenPending(ChannelOrderPendingKinds.InvoiceBlocked, item.Reason, null, now);
                }
                else if (item is not null)
                {
                    order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.InvoiceBlocked, now);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        var items = channelOrderIds.Select(id => lines[id]).ToList();
        var ready = items.Where(i => i.Ok).ToList();
        return new ChannelInvoicePreview(items, ready.Count, ready.Sum(i => i.Total), preview?.Stopped == true, preview?.StopReason, ISalesOrderInvoicing.MaxBatch);
    }

    /// <summary>
    /// A execução depois da <b>uma</b> confirmação (CA 6 e 7): cada nota pelo fluxo da FIS-03a, com a versão que a prévia mostrou. O que é do canal é conferido de
    /// novo (o produto genérico pode ter entrado no meio). A nota tem de ser do pedido (o Fiscal confere: senão, "não encontrada").
    /// </summary>
    public async Task<Result<ChannelInvoiceIssueResult>> IssueAsync(IReadOnlyList<ChannelInvoiceIssueLine> lines, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (Validate([.. lines.Select(l => l.ChannelOrderId)]) is { } invalid)
        {
            return invalid;
        }

        var orders = await LoadAsync([.. lines.Select(l => l.ChannelOrderId)], cancellationToken);
        if (orders is null)
        {
            return NotFound();
        }

        if (lines.Select(l => l.InvoiceId).Distinct().Count() != lines.Count)
        {
            return Error.Validation(Error.Codes.Validation, "A mesma nota aparece duas vezes.", new Dictionary<string, string[]> { ["items"] = ["A mesma nota aparece duas vezes."] });
        }

        var byId = orders.ToDictionary(o => o.Id);
        var outcomes = new Dictionary<Guid, ChannelInvoiceIssueOutcome>();
        var toFiscal = new List<SalesInvoiceIssueItem>();
        var fiscalOrders = new List<ChannelOrder>();
        var current = await CurrentMirrorsAsync([.. orders.Where(o => o.SalesOrderId is not null).Select(o => o.SalesOrderId!.Value)], cancellationToken);
        var seen = new HashSet<Guid>();
        foreach (var line in lines)
        {
            var order = byId[line.ChannelOrderId];
            if ((ChannelRefusal(order) ?? SetRefusal(order, current, seen)) is { } refusal)
            {
                outcomes[order.Id] = new ChannelInvoiceIssueOutcome(order.Id, order.ExternalId, nameof(SalesInvoiceIssueOutcome.Failed), null, refusal);
            }
            else
            {
                toFiscal.Add(new SalesInvoiceIssueItem(order.SalesOrderId!.Value, line.InvoiceId, line.Version));
                fiscalOrders.Add(order);
            }
        }

        SalesInvoiceBatchResult? batch = null;
        if (toFiscal.Count > 0)
        {
            batch = await Fiscal().IssueAsync(toFiscal, cancellationToken);
            // Um resultado por item, na ordem enviada (sem dicionário por pedido de venda: nada se perde nem quebra com chave repetida).
            for (var index = 0; index < fiscalOrders.Count && index < batch.Items.Count; index++)
            {
                var order = fiscalOrders[index];
                var result = batch.Items[index];
                outcomes[order.Id] = new ChannelInvoiceIssueOutcome(order.Id, order.ExternalId, result.Outcome.ToString(), result.Label, result.Message);
            }
        }

        var items = lines.Select(l => outcomes.GetValueOrDefault(l.ChannelOrderId)
            ?? new ChannelInvoiceIssueOutcome(l.ChannelOrderId, byId[l.ChannelOrderId].ExternalId, nameof(SalesInvoiceIssueOutcome.NotTried), null, "Não tentada.")).ToList();
        return new ChannelInvoiceIssueResult(items, items.Count(i => i.Outcome == nameof(SalesInvoiceIssueOutcome.Authorized)),
            items.Count(i => i.Outcome == nameof(SalesInvoiceIssueOutcome.Processing)),
            items.Count(i => i.Outcome is nameof(SalesInvoiceIssueOutcome.Failed) or nameof(SalesInvoiceIssueOutcome.Rejected)), batch?.Stopped == true, batch?.StopReason);
    }

    /// <summary>"Reenviar nota" (CA 14, <c>marketplaces.edit</c>): só a nota que falhou volta à fila.</summary>
    public async Task<Result<bool>> ResendAsync(Guid channelOrderId, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.Id == channelOrderId, cancellationToken);
        if (order is null)
        {
            return NotFound();
        }

        if (!connectors.IsChannelReleased(order.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (!order.RetryInvoice())
        {
            return Error.Conflict("invoice_not_resendable", "Só a nota que não chegou ao canal é reenviada.");
        }

        order.ResolvePendings(kind => kind != ChannelOrderPendingKinds.InvoiceNotSent, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(order.AccountId, OrderSyncKinds.Invoice, order.ExternalId, SyncRequestOrigin.Manual), cancellationToken);
        return queued.IsFailure ? queued.Error! : true;
    }

    public async Task<Result<ChannelInvoiceParameters>> GetParametersAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        return account is null ? Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.") : Parameters(account, await CanEditIntermediaryAsync(cancellationToken));
    }

    /// <summary>"Emitir a nota a partir de" e o CNPJ do intermediador (CA 4): <c>marketplaces.edit</c> na rota, auditado pela conta; vale para os pedidos sem nota.</summary>
    public async Task<Result<ChannelInvoiceParameters>> SetParametersAsync(Guid accountId, ChannelInvoiceParametersInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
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

        if (!Enum.TryParse<ChannelInvoiceFrom>(input.InvoiceFrom, false, out var from) || !Enum.IsDefined(from))
        {
            const string Message = "Escolha \"pago no canal\" ou \"separado\".";
            return Error.Validation(Error.Codes.Validation, Message, new Dictionary<string, string[]> { ["invoiceFrom"] = [Message] });
        }

        // Revisão: o CNPJ do intermediador vai na NF-e; mudá-lo exige também fiscal.edit.
        var digits = new string((input.IntermediaryCnpj ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        var canEditIntermediary = await CanEditIntermediaryAsync(cancellationToken);
        if (!string.Equals(digits.Length == 0 ? null : digits, account.IntermediaryCnpj, StringComparison.Ordinal) && !canEditIntermediary)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Você precisa da permissão de editar o Fiscal para mudar o CNPJ do intermediador.");
        }

        var set = account.SetInvoiceParameters(from, input.IntermediaryCnpj, BrazilianDocuments.IsValidCnpj);
        if (set.IsFailure)
        {
            return set.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        return Parameters(account, canEditIntermediary);
    }

    private async Task<bool> CanEditIntermediaryAsync(CancellationToken ct) => await permissions.HasPermissionAsync("fiscal", "edit", ct);

    private static ChannelInvoiceParameters Parameters(ChannelAccount a, bool canEditIntermediary) =>
        new(a.InvoiceFrom.ToString(), a.IntermediaryCnpj, ChannelSaleIntermediaries.SellerIdOf(a), a.Version, canEditIntermediary);

    /// <summary>O que o canal segura antes do Fiscal: centro do canal, linha com produto genérico (revisão M5) e tenant sem o módulo fiscal.</summary>
    private string? ChannelRefusal(ChannelOrder order)
    {
        if (order.SalesOrderId is null || order.ImportState != ChannelOrderImportState.Imported)
        {
            return "O pedido ainda não virou pedido de venda.";
        }

        if (order.Fulfillment != ChannelOrderFulfillment.Seller)
        {
            return ChannelFulfillmentRefusal;
        }

        if (order.CancelledInChannel)
        {
            return CancelledRefusal;
        }

        if (order.HasExternalInvoice)
        {
            return ExternalInvoiceRefusal;
        }

        if (order.Lines.Any(l => l.IsGeneric) || order.Pendings.Any(p => p.ResolvedAt == null && p.Kind == ChannelOrderPendingKinds.GenericLine))
        {
            return GenericLineRefusal;
        }

        return FiscalReleased ? null : NoFiscalRefusal;
    }

    /// <summary>O que o conjunto segura: espelho que não é o vigente do pedido de venda e o mesmo pedido de venda duas vezes.</summary>
    private static string? SetRefusal(ChannelOrder order, IReadOnlyDictionary<Guid, Guid> current, HashSet<Guid> seen)
    {
        var sales = order.SalesOrderId!.Value;
        if (current.GetValueOrDefault(sales) != order.Id)
        {
            return NotCurrentRefusal;
        }

        return seen.Add(sales) ? null : DuplicateSalesOrderRefusal;
    }

    /// <summary>O espelho vigente de cada pedido de venda (conta conectada primeiro, depois o lido por último).</summary>
    private async Task<IReadOnlyDictionary<Guid, Guid>> CurrentMirrorsAsync(IReadOnlyCollection<Guid> salesOrderIds, CancellationToken ct)
    {
        if (salesOrderIds.Count == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        var ids = salesOrderIds.Distinct().ToList();
        var rows = await ChannelMirrors.Current(db, db.ChannelOrders.AsNoTracking().Where(o => o.SalesOrderId != null && ids.Contains(o.SalesOrderId.Value)))
            .Select(o => new { SalesOrderId = o.SalesOrderId!.Value, o.Id }).ToListAsync(ct);
        var current = new Dictionary<Guid, Guid>();
        foreach (var row in rows)
        {
            current.TryAdd(row.SalesOrderId, row.Id);
        }

        return current;
    }

    private static ChannelInvoicePreviewLine Refused(ChannelOrder order, string reason) =>
        new(order.Id, order.ExternalId, null, 0, order.Total, false, reason, reason == GenericLineRefusal ? "Trocar o produto genérico pelo real" : null, null);

    private static Error? Validate(IReadOnlyList<Guid> ids)
    {
        if (ids.Count == 0)
        {
            return Error.Validation(Error.Codes.Validation, "Escolha ao menos um pedido.", new Dictionary<string, string[]> { ["orderIds"] = ["Escolha ao menos um pedido."] });
        }

        if (ids.Count > ISalesOrderInvoicing.MaxBatch)
        {
            var message = $"Escolha até {ISalesOrderInvoicing.MaxBatch} pedidos de cada vez: divida o conjunto.";
            return Error.Validation("invoice_batch_too_large", message, new Dictionary<string, string[]> { ["orderIds"] = [message] });
        }

        return ids.Distinct().Count() != ids.Count
            ? Error.Validation(Error.Codes.Validation, "O mesmo pedido aparece duas vezes.", new Dictionary<string, string[]> { ["orderIds"] = ["O mesmo pedido aparece duas vezes."] })
            : null;
    }

    /// <summary>Todos os pedidos pedidos, do tenant (o banco é dele), com linhas e pendências; faltou um: null (404 igual para todos).</summary>
    private async Task<List<ChannelOrder>?> LoadAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var list = ids.ToList();
        var orders = await db.ChannelOrders.Where(o => list.Contains(o.Id)).Include(o => o.Lines).Include(o => o.Pendings).AsSplitQuery().ToListAsync(ct);
        return orders.Count == list.Count ? orders : null;
    }

    private ISalesOrderInvoicing Fiscal() => (ISalesOrderInvoicing?)services.GetService(typeof(ISalesOrderInvoicing))
        ?? throw new InvalidOperationException("O contrato da emissão em conjunto do Fiscal não está registrado.");

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Pedido do canal não encontrado.");
}
