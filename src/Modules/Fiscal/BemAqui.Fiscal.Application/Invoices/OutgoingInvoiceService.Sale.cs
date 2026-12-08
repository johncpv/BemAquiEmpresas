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
        // CA 27 (vFrete): o pedido ainda não guarda o frete cobrado (MKT-00i2); a nota nasce com frete zero e a soma igual ao total da venda.
        invoice.Freight = 0m;
        var summaries = (await catalog.FindAsync(lines.Select(l => l.ItemId!.Value).Distinct().ToList(), cancellationToken)).ToDictionary(i => i.Id);
        var items = new List<OutgoingInvoiceItem>();
        var sequence = 0;
        foreach (var line in lines)
        {
            summaries.TryGetValue(line.ItemId!.Value, out var summary);
            var ncm = summary?.Ncm is { } n ? new string(n.Where(char.IsAsciiDigit).ToArray()) : null;
            var ipi = ncm is null ? null : await db.OutgoingInvoiceItems.AsNoTracking().Where(i => i.Ncm == ncm && i.IpiRate != null).OrderByDescending(i => i.Id)
                .Select(i => i.IpiRate).FirstOrDefaultAsync(cancellationToken);
            items.Add(new OutgoingInvoiceItem
            {
                InvoiceId = invoice.Id, Sequence = ++sequence, SaleLineId = line.Id, ItemId = line.ItemId!.Value, Code = summary?.Code ?? string.Empty,
                Description = NfeTextRules.Clean(summary?.Name ?? line.Description) ?? line.Description, Ncm = ncm, Cest = summary?.Cest, Origin = summary?.Origin ?? 0,
                Unit = string.IsNullOrEmpty(summary?.UnitCode) ? (string.IsNullOrEmpty(line.UnitCode) ? "UN" : line.UnitCode) : summary.UnitCode,
                QuoteItemKind = "Product", Operation = OutgoingInvoiceRules.OperationFor("Product", summary?.Type is ItemType.Finished or ItemType.Component),
                ShippedQuantity = line.Quantity, Quantity = line.Quantity, UnitPrice = line.UnitPrice, Discount = line.Discount, IpiRate = ipi,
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

        return invoice.Id;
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
    /// <see cref="InvoiceAuthorized"/> (com a venda), como na nota emitida aqui.
    /// </summary>
    public async Task<Result<OutgoingInvoiceView>> RegisterOutsideAsync(Guid orderId, RegisterOutsideInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var order = await orders.FindAsync(orderId, cancellationToken);
        if (order is null)
        {
            return Error.NotFound(FiscalErrorCodes.NotFound, "Pedido não encontrado.");
        }

        if (order.Status != SalesOrderStatus.Picked || order.SaleId is not { } saleId)
        {
            return Error.Conflict(FiscalErrorCodes.SalesOrderNotPicked, order.Status == SalesOrderStatus.Cancelled ? SaleInvoiceRules.OrderCancelledMessage
                : "Separe o pedido antes de informar a nota.");
        }

        var key = new string((request.AccessKey ?? string.Empty).Where(c => !char.IsWhiteSpace(c)).ToArray());
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!SaleInvoiceRules.IsAccessKey(key))
        {
            errors["accessKey"] = ["A chave de acesso tem 44 dígitos."];
        }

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

        if (errors.Count > 0)
        {
            return Error.Validation(FiscalErrorCodes.Validation, errors.First().Value[0], errors);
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
        try
        {
            await db.SaveChangesAsync(cancellationToken);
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

    public const string ActiveSaleIndex = "ux_outgoing_invoices_active_sale";

    /// <summary>Linhas da venda que vão para a NF-e: as de item de estoque; o componente do kit (com produto pai) fica fora (o kit sai pela linha dele).</summary>
    internal static List<SaleLineView> InvoiceLines(SaleView sale) =>
        sale.Lines.Where(l => l.ItemId is not null && l.ParentProductId is null).OrderBy(l => l.LineNumber).ToList();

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
        var sale = await sales.FindAsync(invoice.SaleId!.Value, ct);
        var lines = sale is null ? [] : InvoiceLines(sale).Select(l => new SaleLineAmounts(l.Id, l.LineNumber, l.Quantity, l.UnitPrice, l.Discount, l.Total)).ToList();
        var divergence = SaleInvoiceRules.Divergence(items.Select(i => (i.Sequence, i.SaleLineId, i.Quantity, i.UnitPrice, i.Discount)).ToList(), invoice.Freight,
            invoice.OtherExpenses, lines, sale?.Total ?? 0m);
        list.Add(new IssuePrecondition("sale", divergence is null, divergence?.Message ?? "Os itens e a soma são os da venda.", orderLink));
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
        return order?.Status switch
        {
            SalesOrderStatus.Picked => null,
            SalesOrderStatus.Cancelled or null => Error.Conflict(FiscalErrorCodes.SalesOrderCancelled, SaleInvoiceRules.OrderCancelledMessage),
            _ => Error.Conflict(FiscalErrorCodes.SalesOrderNotPicked, SaleInvoiceRules.NotPickedMessage),
        };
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
