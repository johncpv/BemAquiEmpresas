using BemAqui.BuildingBlocks.Time;
using System.Globalization;
using BemAqui.Fiscal.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application.Invoices;

/// <summary>"Nota informada por fora" (VND-02b-2 CA 17): número, série, chave de acesso (44 dígitos) e a data da nota autorizada em outro emissor.</summary>
public sealed record RegisterOutsideInvoiceRequest(int Series, long Number, string? AccessKey, DateOnly IssuedOn);

/// <summary>"Desfazer registro" da nota informada por fora (VND-02b-2 M3): o motivo (15 a 255) e a versão lida.</summary>
public sealed record UndoOutsideInvoiceRequest(string? Reason, uint Version);

/// <summary>
/// Nota da venda (VND-02b-2): o rascunho nasce do pedido pago (CA 1), nunca é emitido sozinho; "Emitir nota" é de uma pessoa com <c>fiscal.create</c>,
/// com o pedido separado (M2) e os itens iguais aos da venda (M1). "Nova nota" depois da cancelada (M4) e "Nota informada por fora" (CA 17).
/// </summary>
public sealed partial class OutgoingInvoiceService
{
    public const string SaleDraftReadyType = "fiscal.sale_invoice_ready";
    public const string SaleInvoiceExistsMessage = "Há uma nota deste pedido: cancele ou conclua a nota antes.";

    /// <summary>
    /// CA 1: o rascunho da nota a partir da venda do pedido. Idempotente: com nota ativa (rascunho, processando, contingência ou autorizada) devolve a
    /// existente; o índice único parcial <c>ux_outgoing_invoices_active_sale</c> segura dois rascunhos ao mesmo tempo. Pedido cancelado não ganha nota.
    /// Pendência de cadastro (endereço, NCM, regra) não impede o rascunho: fica nas pré-condições e no cálculo.
    /// </summary>
    public async Task<Result<Guid>> CreateForSaleAsync(Guid orderId, bool notify, CancellationToken cancellationToken = default)
    {
        var order = await orders.FindAsync(orderId, cancellationToken);
        if (order is null)
        {
            return Error.NotFound(FiscalErrorCodes.NotFound, "Pedido não encontrado.");
        }

        if (order.Status == SalesOrderStatus.Cancelled)
        {
            return Error.Conflict(FiscalErrorCodes.SalesOrderCancelled, SaleInvoiceRules.OrderCancelledMessage);
        }

        if (order.SaleId is not { } saleId)
        {
            return Error.Conflict(FiscalErrorCodes.SalesOrderNotPicked, "O pedido ainda não foi pago: a nota nasce da venda.");
        }

        if (await ActiveForSaleAsync(saleId, cancellationToken) is { } existing)
        {
            return existing.Id;
        }

        var sale = await sales.FindAsync(saleId, cancellationToken);
        if (sale is null)
        {
            return Error.NotFound(FiscalErrorCodes.NotFound, "Venda do pedido não encontrada.");
        }

        // VND-02b-2 CA 2 e MKT-00i2: o pedido despachado pelo centro de quem vendeu (venda sem movimento de estoque) não ganha rascunho sozinho.
        if (notify && sale.WithoutStockMovement)
        {
            return Error.Conflict(FiscalErrorCodes.NothingToInvoice, "Pedido despachado pelo centro de distribuição de quem vendeu: a nota não nasce sozinha.");
        }

        var lines = InvoiceLines(sale);
        if (lines.Count == 0)
        {
            return Error.Conflict(FiscalErrorCodes.NothingToInvoice, "A venda não tem item de mercadoria para a NF-e.");
        }

        var current = await settings.CurrentAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var attempt = await db.OutgoingInvoices.CountAsync(i => i.SaleId == saleId, cancellationToken) + 1;
        var invoice = OutgoingInvoice.NewSaleDraft(saleId, order.Id, order.Number, order.CustomerId, attempt, currentUser.UserId, now);
        await FillRecipientAsync(parties, invoice, order.CustomerId, cancellationToken);
        invoice.Environment = current.Environment;
        invoice.FreightMode = SaleInvoiceRules.FreightModeFor(order.ShippingMethod?.ToString(), current.FreightMode);
        invoice.VolumeSpecies = current.VolumeSpecies;
        // CA 27 (vFrete): o frete cobrado do comprador (MKT-00i2) vai como frete da nota; a soma continua igual ao total da venda. Revisão B6: com frete
        // cobrado, "sem frete" (9) não vale: fica por conta do emitente até a pessoa escolher.
        invoice.Freight = sale.ShippingAmount;
        if (SaleInvoiceRules.FreightModeConflict(invoice.Freight, invoice.FreightMode) is not null)
        {
            invoice.FreightMode = SaleInvoiceRules.FreightIssuer;
        }
        // B6: a taxa de serviço da venda vai em "outras despesas", para a soma da nota fechar com o total da venda.
        invoice.OtherExpenses = sale.ServiceFee;
        var summaries = (await catalog.FindAsync(lines.Select(l => l.ItemId!.Value).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id);
        var items = new List<OutgoingInvoiceItem>();
        var sequence = 0;
        foreach (var line in lines)
        {
            summaries.TryGetValue(line.ItemId!.Value, out var summary);
            var ncm = summary?.Ncm is { } n ? new string(n.Where(char.IsAsciiDigit).ToArray()) : null;
            // M1: a alíquota do IPI não é herdada de outra nota com o mesmo NCM; vale a regra fiscal do item (a TIPI, se a regra pedir, é informada na nota).
            items.Add(new OutgoingInvoiceItem
            {
                InvoiceId = invoice.Id, Sequence = ++sequence, SaleLineId = line.Id, ItemId = line.ItemId!.Value, Code = summary?.Code ?? string.Empty,
                Description = NfeTextRules.Clean(summary?.Name ?? line.Description) ?? line.Description, Ncm = ncm, Cest = summary?.Cest, Origin = summary?.Origin ?? 0,
                Unit = string.IsNullOrEmpty(summary?.UnitCode) ? (string.IsNullOrEmpty(line.UnitCode) ? "UN" : line.UnitCode) : summary.UnitCode,
                QuoteItemKind = "Product", Operation = OutgoingInvoiceRules.OperationFor("Product", summary?.Type is ItemType.Finished or ItemType.Component),
                ShippedQuantity = line.Quantity, Quantity = line.Quantity, UnitPrice = line.UnitPrice, Discount = line.Discount, IpiRate = null,
            });
        }

        await calculator.RecalculateAsync(invoice, items, cancellationToken);
        db.OutgoingInvoices.Add(invoice);
        db.OutgoingInvoiceItems.AddRange(items);
        if (notify)
        {
            await NotifySaleDraftAsync(invoice, cancellationToken);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains(ActiveSaleIndex, StringComparison.Ordinal) == true)
        {
            // Dois rascunhos da mesma venda ao mesmo tempo (o aviso entregue duas vezes, "Nova nota" com dois cliques): o índice deixa só um.
            db.ChangeTracker.Clear();
            return await ActiveForSaleAsync(saleId, cancellationToken) is { } winner
                ? winner.Id
                : Error.Conflict(FiscalErrorCodes.InvoiceExists, "O pedido já tem nota.");
        }

        // B2: o pedido pode ter sido cancelado enquanto o rascunho nascia; relido depois de gravar, o rascunho sai. (O OrderCancelled também descarta.)
        if ((await orders.FindAsync(orderId, cancellationToken))?.Status == SalesOrderStatus.Cancelled)
        {
            await DiscardForCancelledOrderAsync(orderId, cancellationToken);
            return Error.Conflict(FiscalErrorCodes.SalesOrderCancelled, SaleInvoiceRules.OrderCancelledMessage);
        }

        return invoice.Id;
    }

    /// <summary>
    /// B2: pedido cancelado não fica com rascunho da nota. Chamado depois do rascunho gravado e pelo consumidor do <see cref="OrderCancelled"/>; só o
    /// rascunho sem número sai (nota em processamento ou autorizada segue o caminho dela e vira alerta no pedido).
    /// </summary>
    public async Task DiscardForCancelledOrderAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var drafts = await db.OutgoingInvoices.Where(i => i.SalesOrderId == orderId && i.DiscardedAt == null && i.Status == OutgoingInvoiceStatus.Draft).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var changed = false;
        foreach (var draft in drafts.Where(d => d.IsEditableDraft))
        {
            changed |= draft.Discard(currentUser.UserId, now) is null;
        }

        if (changed)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Outro caminho mexeu no rascunho agora (o cancelamento já descartou, ou a emissão começou): o estado dele vale.
                Clear();
            }
        }
    }

    /// <summary>
    /// "Nova nota" (M4): só com o pedido separado e a última nota cancelada (ou denegada, ou nenhuma). A tentativa sobe; a chave de idempotência do envio é
    /// a de cada nota (<c>nfe-{id}-{tentativa}</c>), então a nova nunca colide com a cancelada.
    /// </summary>
    public async Task<Result<OutgoingInvoiceView>> NewForSaleAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await orders.FindAsync(orderId, cancellationToken);
        if (order is null)
        {
            return Error.NotFound(FiscalErrorCodes.NotFound, "Pedido não encontrado.");
        }

        if (order.Status != SalesOrderStatus.Picked)
        {
            return Error.Conflict(FiscalErrorCodes.SalesOrderNotPicked, order.Status == SalesOrderStatus.Cancelled ? SaleInvoiceRules.OrderCancelledMessage : SaleInvoiceRules.NotPickedMessage);
        }

        var latest = await db.OutgoingInvoices.AsNoTracking().Where(i => i.SalesOrderId == orderId && i.DiscardedAt == null).OrderByDescending(i => i.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        if (latest is not null && latest.Status is not (OutgoingInvoiceStatus.Cancelled or OutgoingInvoiceStatus.Denied))
        {
            return new Error(FiscalErrorCodes.InvoiceExists, $"O pedido já tem a nota {(latest.Number is null ? "em rascunho" : OutgoingInvoiceEffects.Label(latest))}.", ErrorType.Conflict)
            {
                Data = new Dictionary<string, object?> { ["invoiceId"] = latest.Id, ["link"] = OutgoingInvoiceEffects.Link(latest.Id) },
            };
        }

        var created = await CreateForSaleAsync(orderId, notify: false, cancellationToken);
        return created.IsFailure ? created.Error! : await GetAsync(created.Value, cancellationToken);
    }

    /// <summary>
    /// "Nota informada por fora" (CA 17): a nota já autorizada em outro emissor (ou pelo marketplace) é registrada com número, série, chave e data; o
    /// rascunho, se houver, é descartado. Nunca vai ao Emissor, não baixa estoque e não entra na receita por nota. O pedido vira faturado pelo
    /// <see cref="InvoiceAuthorized"/> (com a venda), como na nota emitida aqui. M2: a chave é conferida por inteiro (dígito, modelo 55, CNPJ da empresa,
    /// série, número e mês) e cada registro avisa os Proprietários (o endpoint exige <c>fiscal.approve</c>). B1: o pedido fica travado durante o registro,
    /// então o cancelamento do pedido não grava ao mesmo tempo.
    /// </summary>
    public async Task<Result<OutgoingInvoiceView>> RegisterOutsideAsync(Guid orderId, RegisterOutsideInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = new string((request.AccessKey ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).Select(char.ToUpperInvariant).ToArray());
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (request.Series is < 0 or > 999)
        {
            errors["series"] = ["A série vai de 0 a 999."];
        }

        if (request.Number is < 1 or > 999_999_999)
        {
            errors["number"] = ["O número vai de 1 a 999.999.999."];
        }

        if (request.IssuedOn > BusinessTime.Today(clock))
        {
            errors["issuedOn"] = ["A data da nota não pode ser futura."];
        }

        if (errors.Count == 0)
        {
            var profile = await company.GetFiscalProfileAsync(cancellationToken);
            if (SaleInvoiceRules.AccessKeyError(key, profile.Document, request.Series, request.Number, request.IssuedOn) is { } keyError)
            {
                errors[keyError.Field] = [keyError.Message];
            }
        }
        else if (!SaleInvoiceRules.IsAccessKey(key))
        {
            errors["accessKey"] = ["A chave de acesso tem 44 dígitos."];
        }

        if (errors.Count > 0)
        {
            return Error.Validation(FiscalErrorCodes.InvalidAccessKey, errors.First().Value[0], errors);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = await orders.LockAsync(orderId, cancellationToken);
        if (order is null)
        {
            return Error.NotFound(FiscalErrorCodes.NotFound, "Pedido não encontrado.");
        }

        if (order.Status != SalesOrderStatus.Picked || order.SaleId is not { } saleId)
        {
            return Error.Conflict(FiscalErrorCodes.SalesOrderNotPicked, order.Status == SalesOrderStatus.Cancelled ? SaleInvoiceRules.OrderCancelledMessage
                : "Separe o pedido antes de informar a nota.");
        }

        if (await db.OutgoingInvoices.AsNoTracking().AnyAsync(i => i.AccessKey == key, cancellationToken))
        {
            return Error.Conflict(FiscalErrorCodes.AccessKeyExists, "Essa chave de acesso já está registrada em outra nota.");
        }

        var active = await db.OutgoingInvoices.FirstOrDefaultAsync(
            i => i.SaleId == saleId && i.DiscardedAt == null && !OutgoingInvoice.InactiveStatuses.Contains(i.Status), cancellationToken);
        var now = clock.GetUtcNow();
        if (active is not null)
        {
            if (!active.IsEditableDraft || active.Discard(currentUser.UserId, now) is not null)
            {
                Clear();
                return Error.Conflict(FiscalErrorCodes.SaleInvoiceActive, SaleInvoiceExistsMessage);
            }
        }

        var sale = await sales.FindAsync(saleId, cancellationToken);
        var attempt = await db.OutgoingInvoices.CountAsync(i => i.SaleId == saleId, cancellationToken) + 1;
        var invoice = OutgoingInvoice.RegisteredOutside(saleId, order.Id, order.Number, order.CustomerId, attempt, request.Series, request.Number, key, request.IssuedOn,
            sale?.Total ?? order.Total, currentUser.UserId, now);
        db.OutgoingInvoices.Add(invoice);
        await effects.PublishAuthorizedAsync(invoice, request.IssuedOn, cancellationToken);
        await NotifyOwnersAsync(OutsideRegisteredType, string.Create(CultureInfo.InvariantCulture,
            $"Nota informada por fora no pedido {order.Number}: NF-e {request.Series}/{request.Number}"), invoice.Id, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            Clear();
            return Error.Conflict("concurrency_conflict", "A nota do pedido mudou agora (outra emissão começou). Recarregue.");
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains(ActiveSaleIndex, StringComparison.Ordinal) == true)
        {
            Clear();
            return Error.Conflict(FiscalErrorCodes.SaleInvoiceActive, SaleInvoiceExistsMessage);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("access_key", StringComparison.Ordinal) == true)
        {
            Clear();
            return Error.Conflict(FiscalErrorCodes.AccessKeyExists, "Essa chave de acesso já está registrada em outra nota.");
        }

        return await GetAsync(invoice.Id, cancellationToken);
    }

    public const string OutsideRegisteredType = "fiscal.outside_invoice_registered";
    public const string OutsideUndoneType = "fiscal.outside_invoice_undone";

    /// <summary>
    /// M3: "Desfazer registro" da nota informada por fora (registro errado): motivo de 15 a 255, a nota passa a cancelada sem ir à SEFAZ, o
    /// <see cref="InvoiceCancelled"/> (com a venda) devolve o pedido a separado e os Proprietários são avisados. Auditado pela trilha da nota. O endpoint
    /// exige <c>fiscal.approve</c>.
    /// </summary>
    public async Task<Result<OutgoingInvoiceView>> UndoOutsideAsync(Guid id, UndoOutsideInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var invoice = await db.OutgoingInvoices.FirstOrDefaultAsync(i => i.Id == id && i.SaleId != null, cancellationToken);
        if (invoice is null)
        {
            return Error.NotFound(FiscalErrorCodes.NotFound, "Nota não encontrada.");
        }

        if (invoice.Version != request.Version)
        {
            Clear();
            return Error.Conflict("concurrency_conflict", "A nota mudou desde que você abriu. Recarregue.");
        }

        db.Entry(invoice).Property(i => i.Version).OriginalValue = request.Version;
        var (reason, invalid) = FiscalEventRules.Justification(request.Reason);
        if (invalid is not null)
        {
            Clear();
            return Error.Validation(FiscalErrorCodes.Validation, invalid, new Dictionary<string, string[]> { ["reason"] = [invalid] });
        }

        var now = clock.GetUtcNow();
        if (invoice.UndoOutside(reason!, currentUser.UserId, now) is { } refused)
        {
            Clear();
            return Error.Conflict(invoice.IssuedOutside ? FiscalErrorCodes.InvoiceExists : FiscalErrorCodes.NotIssuedOutside, refused);
        }

        await effects.PublishOutsideUndoneAsync(invoice, cancellationToken);
        await NotifyOwnersAsync(OutsideUndoneType, $"Registro da nota {OutgoingInvoiceEffects.Label(invoice)} desfeito (pedido {invoice.SalesOrderNumber}): {reason}", invoice.Id,
            cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            Clear();
            return Error.Conflict("concurrency_conflict", "A nota mudou desde que você abriu. Recarregue.");
        }

        return await GetAsync(invoice.Id, cancellationToken);
    }

    private async Task NotifyOwnersAsync(string type, string title, Guid invoiceId, CancellationToken ct)
    {
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            notifications.Notify(owner, type, title, OutgoingInvoiceEffects.Link(invoiceId));
        }
    }

    public const string ActiveSaleIndex = "ux_outgoing_invoices_active_sale";

    /// <summary>Pré-condição do total da nota igual ao da venda (M1, vNF).</summary>
    public const string SaleTotalKey = "sale_total";

    /// <summary>
    /// Linhas da venda que vão para a NF-e: todas as de item de estoque (A2: a variação da grade também; o <c>ParentProductId</c> é o pai da grade, e o kit
    /// é uma linha só, com o item dele). Linha sem item (serviço, taxa) fica fora e a trava recusa a nota (<see cref="SaleInvoiceRules.OutsideLinesMessage"/>).
    /// </summary>
    internal static List<SaleLineView> InvoiceLines(SaleView sale) =>
        sale.Lines.Where(l => l.ItemId is not null).OrderBy(l => l.LineNumber).ToList();

    /// <summary>
    /// M1 e M2 (emitir e conferir): o pedido separado e não cancelado, e cada item igual à linha da venda com a soma igual ao total da venda. Devolve as
    /// pré-condições da nota da venda (vazio para a nota do romaneio).
    /// </summary>
    private async Task<IReadOnlyList<IssuePrecondition>> SalePreconditionsAsync(OutgoingInvoice invoice, IReadOnlyList<OutgoingInvoiceItem> items, CancellationToken ct)
    {
        if (!invoice.IsSale || invoice.SalesOrderId is not { } orderId)
        {
            return [];
        }

        var orderLink = "/app/loja/pedidos/" + orderId.ToString();
        var order = await orders.FindAsync(orderId, ct);
        var list = new List<IssuePrecondition>
        {
            order?.Status == SalesOrderStatus.Cancelled
                ? new IssuePrecondition("order", false, SaleInvoiceRules.OrderCancelledMessage, orderLink)
                : new IssuePrecondition("order", order?.Status == SalesOrderStatus.Picked, order?.Status == SalesOrderStatus.Picked
                    ? "O pedido está separado." : SaleInvoiceRules.NotPickedMessage, orderLink),
        };
        // MKT-00p: o pedido de marketplace leva o intermediador (NT 2020.006); sem ele, não sai. O que segura a nota do lado do canal (produto genérico) também.
        var (intermediary, refusal) = await ChannelAsync(orderId, ct);
        if (order?.Origin == SalesOrderOrigin.Marketplace)
        {
            list.Add(new IssuePrecondition("intermediary", intermediary is not null, intermediary is null ? SaleInvoiceRules.MarketplaceIntermediaryMessage
                : "O intermediador da venda vai na nota.", orderLink));
        }

        if (refusal is not null)
        {
            list.Add(new IssuePrecondition(ChannelKey, false, refusal, orderLink));
        }

        var sale = await sales.FindAsync(invoice.SaleId!.Value, ct);
        var lines = sale is null ? [] : InvoiceLines(sale).Select(l => new SaleLineAmounts(l.Id, l.LineNumber, l.Quantity, l.UnitPrice, l.Discount, l.Total)).ToList();
        // A2: a venda inteira tem de caber na NF-e; linha sem item de estoque recusa, com o número da linha.
        var outside = sale is null ? null : SaleInvoiceRules.OutsideLinesMessage(sale.Lines.Where(l => l.ItemId is null).Select(l => l.LineNumber).ToList());
        (string Field, string Message)? divergence = outside is not null ? ("items", outside) : SaleInvoiceRules.Divergence(items.Select(i => (i.Sequence, i.SaleLineId, i.Quantity, i.UnitPrice, i.Discount)).ToList(),
            invoice.Freight, invoice.OtherExpenses, lines, sale?.Total ?? 0m);
        list.Add(new IssuePrecondition("sale", divergence is null, divergence?.Message ?? "Os itens e a soma são os da venda.", orderLink));
        if (SaleInvoiceRules.FreightModeConflict(invoice.Freight, invoice.FreightMode) is { } freightConflict)
        {
            list.Add(new IssuePrecondition("freight", false, freightConflict, null));
        }
        if (divergence is null && invoice.CalculationError is null)
        {
            // M1 (vNF): com o cálculo pronto, o total da nota (com os tributos que somam no total, como IPI e ICMS-ST) é o total da venda.
            var added = items.SelectMany(i => i.Taxes).Where(t => t.InInvoiceTotal).Select(t => (t.Code, t.Amount)).ToList();
            var total = SaleInvoiceRules.TotalDivergence(invoice.TotalAmount, sale?.Total ?? 0m, added);
            list.Add(new IssuePrecondition(SaleTotalKey, total is null, total ?? "O total da nota é o da venda.", orderLink));
        }

        return list;
    }

    /// <summary>
    /// M2 (CA 3): a nota da venda só é emitida com o pedido separado (409 "Separe o pedido antes de emitir a nota."); cancelado, 409 sem emitir. A corrida com
    /// o cancelamento (A3) fecha pela versão da nota: o cancelamento descarta o rascunho na mesma transação e o envio grava sobre a versão aberta.
    /// </summary>
    private async Task<Error?> SaleOrderBlockAsync(OutgoingInvoice invoice, CancellationToken ct)
    {
        if (!invoice.IsSale || invoice.SalesOrderId is not { } orderId)
        {
            return null;
        }

        var order = await orders.FindAsync(orderId, ct);
        if (order?.Status == SalesOrderStatus.Picked)
        {
            // MKT-00p: o intermediador fica gravado na nota que vai ao Emissor (a nova tentativa com a mesma chave leva o mesmo dado).
            var (intermediary, refusal) = await ChannelAsync(orderId, ct);
            if (refusal is not null)
            {
                return Error.Conflict(FiscalErrorCodes.SaleChannelRefused, refusal);
            }

            if (order.Origin == SalesOrderOrigin.Marketplace && intermediary is null)
            {
                return Error.Conflict(FiscalErrorCodes.MarketplaceIntermediary, SaleInvoiceRules.MarketplaceIntermediaryMessage);
            }

            invoice.SetIntermediary(order.Origin == SalesOrderOrigin.Marketplace ? intermediary!.Cnpj : null, intermediary?.SellerId);
        }

        return order?.Status switch
        {
            SalesOrderStatus.Picked => null,
            SalesOrderStatus.Cancelled or null => Error.Conflict(FiscalErrorCodes.SalesOrderCancelled, SaleInvoiceRules.OrderCancelledMessage),
            _ => Error.Conflict(FiscalErrorCodes.SalesOrderNotPicked, SaleInvoiceRules.NotPickedMessage),
        };
    }

    /// <summary>MKT-00p: pré-condição do que segura a nota do lado do canal.</summary>
    public const string ChannelKey = "channel";

    /// <summary>MKT-00p: o intermediador do pedido e o que segura a nota, pelos contratos de quem vendeu no canal (sem ninguém registrado, nada).</summary>
    private async Task<(BemAqui.Fiscal.Contracts.SaleIntermediary? Intermediary, string? Refusal)> ChannelAsync(Guid orderId, CancellationToken ct)
    {
        BemAqui.Fiscal.Contracts.SaleIntermediary? found = null;
        string? refusal = null;
        foreach (var source in intermediaries)
        {
            found ??= await source.ForSalesOrderAsync(orderId, ct);
            refusal ??= await source.InvoiceRefusalAsync(orderId, ct);
        }

        return (found is not null && SaleInvoiceRules.IsIntermediary(found.Cnpj, found.SellerId) ? found : null, refusal);
    }

    private Task<OutgoingInvoice?> ActiveForSaleAsync(Guid saleId, CancellationToken ct) =>
        db.OutgoingInvoices.AsNoTracking().FirstOrDefaultAsync(i => i.SaleId == saleId && i.DiscardedAt == null && !OutgoingInvoice.InactiveStatuses.Contains(i.Status), ct);

    /// <summary>CA 2: quem tem <c>fiscal.approve</c> (e os proprietários) recebe o aviso "Nota do pedido pronta para emitir", com o link da nota.</summary>
    private async Task NotifySaleDraftAsync(OutgoingInvoice invoice, CancellationToken ct)
    {
        var recipients = (await users.UsersWithPermissionAsync("fiscal.approve", ct)).Concat(await users.OwnerIdsAsync(ct)).Distinct().ToList();
        var title = string.Create(CultureInfo.InvariantCulture, $"Nota do pedido {invoice.SalesOrderNumber} pronta para emitir");
        foreach (var user in recipients)
        {
            notifications.Notify(user, SaleDraftReadyType, title, OutgoingInvoiceEffects.Link(invoice.Id));
        }
    }
}
