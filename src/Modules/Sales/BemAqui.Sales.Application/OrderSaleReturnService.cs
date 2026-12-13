using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Fiscal.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// MKT-00k2: devolução de venda de pedido pago fora, pelo backoffice. Não é a devolução do caixa (<see cref="SaleReturnService"/>, que não muda): sem loja,
/// caixa, aparelho, sessão, supervisor por PIN, prazo de troca e sem dinheiro (o reembolso é de fora e o acerto chega pelo repasse). Reaproveita a entidade
/// <see cref="SaleReturn"/>, a regra do que pode voltar (<see cref="ReturnRules"/>), a trava por venda (a mesma chave do caixa) e a entrada de devolução no
/// motor de estoque. Registrar não muda nada; só "Dar entrada", confirmado por uma pessoa com <c>sales.approve</c>, conclui: a venda muda de situação, o estoque
/// recebe a entrada (ou a perda do que não volta) no local escolhido e o <see cref="OrderSaleReturnCompleted"/> vai no outbox. Nenhuma nota nasce aqui.
/// A origem "fora do caixa" é do serviço, nunca do corpo; o caixa não enxerga venda de pedido (filtra pelo canal <c>Pos</c>).
/// </summary>
public sealed class OrderSaleReturnService(
    ISalesDb db,
    IStockMovements movements,
    IItems items,
    IItemCosts costs,
    ILocations locations,
    IOutgoingInvoices invoices,
    INumberSequence numbers,
    IEventPublisher events,
    BemAqui.Catalog.Contracts.IKits kits,
    IPermissionChecker permissions,
    ICurrentUser currentUser,
    TimeProvider clock)
{
    public const string NotAvailableCode = "return_not_available";
    public const string NotAvailableMessage = "Esta venda é devolvida pelo caixa ou pelo cancelamento do pedido.";
    public const string CancelledMessage = "A venda foi cancelada: não há o que devolver.";
    public const string NotShippedMessage = "O pedido ainda não foi enviado: para desfazer a venda, cancele o pedido.";
    public const string RefundNotice = "O reembolso é feito pelo canal. O efeito no dinheiro aparece no próximo repasse.";
    public const string WithoutStockNotice = "Este pedido foi enviado pelo canal: a mercadoria não volta para o seu estoque por aqui.";
    public const string PersonOnlyMessage = "Só uma pessoa registra a devolução, com o login dela.";
    public const string InProgressCode = "return_in_progress";
    public const string EntryDoneMessage = "Entrada feita";
    public const string RegisteredMessage = "Devolução registrada";
    public const string IssueInvoiceStep = "issue_return_invoice";
    public const string ViewPayoutsStep = "view_payouts";
    public const int MaxNoteLength = 100;

    private const string AuthorizedInvoice = "Authorized";
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly SaleReturnStatus[] Visible = [SaleReturnStatus.Requested, SaleReturnStatus.Completed];

    /// <summary>A tela e a aba Devoluções (CA 3, 10, 13 e 18). Pedido de outra empresa ou inexistente: null (404 igual).</summary>
    public async Task<OrderReturnsView?> GetAsync(Guid orderId, CancellationToken cancellationToken = default)
    {
        var order = await db.SalesOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var sale = order.SaleId is { } saleId ? await db.Sales.AsNoTracking().FirstOrDefaultAsync(s => s.Id == saleId, cancellationToken) : null;
        var unavailable = Unavailable(order, sale)?.Message;
        var lines = new List<OrderReturnSaleLine>();
        if (sale is not null && unavailable is null)
        {
            var saleLines = await db.SaleLines.AsNoTracking().Where(l => l.SaleId == sale.Id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
            var returned = await ReturnedAsync(sale.Id, cancellationToken);
            var parts = await PartsAsync(saleLines, cancellationToken);
            var info = await ItemsAsync(saleLines.Where(l => l.ItemId is not null).Select(l => l.ItemId!.Value)
                .Concat(parts.Values.Where(p => p is not null).SelectMany(p => p!).Select(p => p.ItemId)), cancellationToken);
            lines = [.. saleLines.Select(l =>
            {
                var already = returned.GetValueOrDefault(l.Id).Quantity;
                var kit = parts.GetValueOrDefault(l.Id)?.Select(p => new OrderReturnKitPart(p.ItemId, info.GetValueOrDefault(p.ItemId)?.Name ?? "Componente", p.Quantity,
                    Handling(info.GetValueOrDefault(p.ItemId)))).ToList();
                var handling = kit is not null ? OrderReturnStockHandling.Stock : Handling(l.ItemId is { } itemId ? info.GetValueOrDefault(itemId) : null);
                return new OrderReturnSaleLine(l.Id, l.Description, l.UnitCode, l.Quantity, already, ReturnRules.Returnable(l.Quantity, already),
                    l.Quantity > 0 ? SaleRules.Money(l.Total / l.Quantity) : 0m, kit, handling);
            })];
        }

        var active = await locations.ActiveAsync(cancellationToken);
        var defaultLocation = active.Any(l => l.Id == order.StockLocationId) ? order.StockLocationId : active.FirstOrDefault(l => l.IsDefault)?.Id;
        var options = active.Select(l => new OrderReturnLocationOption(l.Id, l.Name, l.Id == order.StockLocationId)).ToList();
        var views = await ViewsAsync(order.Id, cancellationToken);
        var withoutStock = sale?.WithoutStockMovement ?? order.WithoutStockMovement;
        return new OrderReturnsView(order.Id, order.Number, sale?.Id, sale?.Number, unavailable is null, unavailable, withoutStock, withoutStock ? WithoutStockNotice : null,
            withoutStock ? null : defaultLocation, withoutStock ? [] : options, lines, await InvoiceStepAsync(order.Id, views.Any(v => v.Status == SaleReturnStatus.Completed), cancellationToken),
            views.FirstOrDefault(v => v.Status == SaleReturnStatus.Requested), [.. views.Where(v => v.Status == SaleReturnStatus.Completed)], RefundNotice);
    }

    /// <summary>
    /// Registrar (passo "O que voltou", CA 3 e 4): valida as linhas e quantidades e grava a devolução em registro. Nada muda no estoque nem na venda (CA 7).
    /// Uma em registro por venda de cada vez (índice único parcial): a segunda responde 409 com a que existe.
    /// </summary>
    public async Task<Result<OrderReturnView>> RegisterAsync(Guid orderId, OrderReturnRegisterInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Person() is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, PersonOnlyMessage);
        }

        var order = await db.SalesOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return OrderNotFound();
        }

        var sale = order.SaleId is { } saleId ? await db.Sales.AsNoTracking().FirstOrDefaultAsync(s => s.Id == saleId, cancellationToken) : null;
        if (Unavailable(order, sale) is { } refused)
        {
            return refused;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // A mesma trava da devolução do caixa: uma devolução por venda de cada vez, seja qual for a origem.
        await LockAsync(sale!.Id, cancellationToken);
        if (await db.SaleReturns.AsNoTracking().Where(r => r.SaleId == sale.Id && r.Origin == SaleReturnOrigin.Order && r.Status == SaleReturnStatus.Requested)
                .Select(r => r.Number).FirstOrDefaultAsync(cancellationToken) is { } open)
        {
            return Error.Conflict(InProgressCode, $"A devolução {open} deste pedido está em registro: continue ou descarte antes de registrar outra.");
        }

        var built = await BuildLinesAsync(sale.Id, input.Lines ?? [], cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var (lines, total) = built.Value;
        var id = Guid.CreateVersion7();
        var request = SaleReturn.RequestFromOrder(id, await numbers.NextAsync(SaleReturn.DocType, cancellationToken), sale.Id, order.Id, total, me, BusinessTime.Today(clock),
            clock.GetUtcNow());
        db.SaleReturns.Add(request);
        db.SaleReturnLines.AddRange(lines.Select(l => SaleReturnLine.Create(id, l.Line, l.Quantity, l.Amount, ReturnDestination.Restock, string.Empty)));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return (await ViewsAsync(order.Id, cancellationToken)).First(v => v.Id == id);
    }

    /// <summary>
    /// "Dar entrada" (CA 5, 7 a 12): sob a trava da venda, confere de novo o que pode voltar, grava o destino de cada linha, faz a entrada de devolução pelo
    /// motor (custo da saída original, no local escolhido) e a perda do que não volta, muda a situação da venda e publica o evento. Nenhum dinheiro e nenhuma
    /// nota. Venda sem movimento de estoque: só conclui (CA 10). Confirmar de novo devolve a concluída, sem segunda entrada.
    /// </summary>
    public async Task<Result<OrderReturnCompleted>> CompleteAsync(Guid orderId, Guid returnId, OrderReturnCompleteInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Person() is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, PersonOnlyMessage);
        }

        var key = await db.SaleReturns.AsNoTracking().Where(r => r.Id == returnId && r.Origin == SaleReturnOrigin.Order && r.SalesOrderId == orderId)
            .Select(r => new { r.SaleId }).FirstOrDefaultAsync(cancellationToken);
        if (key is null)
        {
            return ReturnNotFound();
        }

        var order = await db.SalesOrders.AsNoTracking().FirstAsync(o => o.Id == orderId, cancellationToken);
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockAsync(key.SaleId, cancellationToken);
        var request = await db.SaleReturns.FirstAsync(r => r.Id == returnId, cancellationToken);
        if (request.Status == SaleReturnStatus.Completed)
        {
            var done = (await ViewsAsync(orderId, cancellationToken)).First(v => v.Id == returnId);
            return new OrderReturnCompleted(done, request.StockLocationId is null ? RegisteredMessage : EntryDoneMessage, await NextStepAsync(orderId, cancellationToken));
        }

        if (request.Status != SaleReturnStatus.Requested)
        {
            return Error.Conflict("return_not_requested", "Esta devolução foi descartada. Registre outra.");
        }

        var sale = await db.Sales.FirstAsync(s => s.Id == request.SaleId, cancellationToken);
        if (Unavailable(order, sale) is { } refused)
        {
            return refused;
        }

        var lines = await db.SaleReturnLines.Where(l => l.ReturnId == request.Id).OrderBy(l => l.Id).ToListAsync(cancellationToken);
        var saleLines = await db.SaleLines.AsNoTracking().Where(l => l.SaleId == sale.Id).ToListAsync(cancellationToken);
        var returned = await ReturnedAsync(sale.Id, cancellationToken);
        foreach (var line in lines)
        {
            var saleLine = saleLines.First(l => l.Id == line.SaleLineId);
            if (line.Quantity > ReturnRules.Returnable(saleLine.Quantity, returned.GetValueOrDefault(saleLine.Id).Quantity))
            {
                return SaleReturnService.Field("lines", $"{saleLine.Description}: a quantidade passa do que ainda pode voltar (vendido menos o já devolvido).");
            }
        }

        var now = clock.GetUtcNow();
        var today = BusinessTime.Today(clock);
        Guid? locationId = null;
        string summary;
        if (sale.WithoutStockMovement)
        {
            // CA 10 (A-6): enviado pelo canal, nada entra no estoque da empresa; a devolução só reduz a venda.
            foreach (var line in lines)
            {
                line.Decide(ReturnDestination.Restock, null, "Enviado pelo canal: sem entrada no estoque", null);
                line.StockNote = "Enviado pelo canal: sem entrada no estoque.";
                line.RestockedCost = 0m;
            }

            summary = "Pedido enviado pelo canal: nada entrou no seu estoque. A venda foi reduzida em " + request.Total.ToString("C", PtBr) + ".";
        }
        else
        {
            if (sale.StockStatus == SaleStockStatus.Pending)
            {
                return Error.Conflict("sale_stock_pending", "A baixa da venda no estoque ainda não foi feita. Tente de novo em instantes.");
            }

            var location = await LocationAsync(input.LocationId ?? order.StockLocationId, cancellationToken);
            if (location.IsFailure)
            {
                return location.Error!;
            }

            var parts = await PartsAsync(saleLines.Where(s => lines.Any(l => l.SaleLineId == s.Id)).ToList(), cancellationToken);
            var decided = Decide(lines, saleLines, parts, input.Lines ?? []);
            if (decided is not null)
            {
                return decided;
            }

            locationId = location.Value.Id;
            var effects = new List<ReturnEffect>();
            var stock = await PostStockAsync(request, lines, saleLines, parts, location.Value.Id, now, effects, cancellationToken);
            if (stock is not null)
            {
                return stock;
            }

            summary = Summary(effects, location.Value.Name);
        }

        request.CompleteFromOrder(me, locationId, summary, now, today);
        var after = saleLines.Select(l => (l.Quantity, returned.GetValueOrDefault(l.Id).Quantity + lines.Where(r => r.SaleLineId == l.Id).Sum(r => r.Quantity)));
        sale.MarkReturned(ReturnRules.StatusAfter(after));
        events.Publish(new OrderSaleReturnCompleted(request.Id, sale.Id, order.Id, me, now,
            [.. lines.Select(l => new OrderSaleReturnLineRef(l.SaleLineId, l.ProductId, l.Quantity, l.Destination == ReturnDestination.Restock && l.StockMovementId is not null ? l.Quantity : 0m))]));
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        var view = (await ViewsAsync(orderId, cancellationToken)).First(v => v.Id == returnId);
        return new OrderReturnCompleted(view, locationId is null ? RegisteredMessage : EntryDoneMessage, await NextStepAsync(orderId, cancellationToken));
    }

    /// <summary>Descarta a devolução em registro (ainda sem efeito). Nunca apagada; a concluída não se descarta (documento de estoque).</summary>
    public async Task<Result<OrderReturnView>> DiscardAsync(Guid orderId, Guid returnId, CancellationToken cancellationToken = default)
    {
        if (Person() is null)
        {
            return Error.Forbidden(Error.Codes.Forbidden, PersonOnlyMessage);
        }

        var request = await db.SaleReturns.FirstOrDefaultAsync(r => r.Id == returnId && r.Origin == SaleReturnOrigin.Order && r.SalesOrderId == orderId, cancellationToken);
        if (request is null)
        {
            return ReturnNotFound();
        }

        if (request.Status != SaleReturnStatus.Requested)
        {
            return Error.Conflict("return_not_requested", "Só a devolução em registro pode ser descartada.");
        }

        request.Discard();
        await db.SaveChangesAsync(cancellationToken);
        var lines = await db.SaleReturnLines.AsNoTracking().Where(l => l.ReturnId == request.Id).OrderBy(l => l.Id).ToListAsync(cancellationToken);
        return View(request, null, lines);
    }

    /// <summary>CA 6: só venda de pedido pago fora, concluída e não cancelada; o resto responde 409 <c>return_not_available</c>.</summary>
    private static Error? Unavailable(SalesOrder order, Sale? sale)
    {
        if (!order.IsExternallyPaid || sale is null || sale.Channel == SaleChannel.Pos || sale.SourceType != SalesOrderRules.SourceType || sale.SourceId != order.Id)
        {
            return Error.Conflict(NotAvailableCode, NotAvailableMessage);
        }

        if (!ReturnRules.Done.Contains(sale.Status))
        {
            return Error.Conflict(NotAvailableCode, CancelledMessage);
        }

        // Revisão A1: só pedido enviado ou entregue. O pago e ainda não enviado se desfaz pelo cancelamento (a devolução bloquearia o cancelamento e o pedido
        // seguiria para o envio sem baixa). Exceção: o enviado pelo centro do canal, que fica em Pago (sem movimento de estoque).
        return order.WithoutStockMovement || SalesOrderRules.AlreadyShipped(order.Status) ? null : Error.Conflict(NotAvailableCode, NotShippedMessage);
    }

    private Guid? Person() => currentUser.UserId is { } me && currentUser.ConnectionId is null ? me : null;

    /// <summary>O local de destino: ativo, desta empresa. Outro id (de outra empresa ou inexistente) responde 404 igual; inativo, 422.</summary>
    private async Task<Result<LocationOption>> LocationAsync(Guid locationId, CancellationToken ct)
    {
        var found = await locations.FindAsync([locationId], ct) is { Count: > 0 } list ? list[0] : null;
        if (found is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Local de estoque não encontrado.");
        }

        return found.IsActive ? found : SaleReturnService.Field("locationId", "Escolha um local de estoque ativo.");
    }

    /// <summary>CA 7 e 9: o destino de cada linha (todas decididas), o motivo da lista fixa e o texto curto sem HTML; no kit, por componente.</summary>
    private static Error? Decide(List<SaleReturnLine> lines, List<SaleLine> saleLines, Dictionary<Guid, List<SaleLineKitComponent>?> parts,
        IReadOnlyList<OrderReturnLineDecision> decisions)
    {
        if (decisions.Select(d => d.SaleLineId).Distinct().Count() != decisions.Count)
        {
            return SaleReturnService.Field("lines", "Escolha o destino de cada item uma vez.");
        }

        foreach (var line in lines)
        {
            var description = saleLines.First(s => s.Id == line.SaleLineId).Description;
            if (decisions.FirstOrDefault(d => d.SaleLineId == line.SaleLineId) is not { } decision)
            {
                return SaleReturnService.Field("lines", $"{description}: escolha \"Volta ao estoque\" ou \"Não volta\".");
            }

            var note = Clean(decision.Note);
            if (note is not null && (note.Length > MaxNoteLength || note.IndexOfAny(['<', '>']) >= 0 || SaleRules.LooksLikeCardNumber(note)))
            {
                return SaleReturnService.Field("lines", $"{description}: escreva o motivo em até {MaxNoteLength} caracteres, sem < nem >.");
            }

            List<ReturnComponentOutcome>? outcomes = null;
            var kit = parts.GetValueOrDefault(line.SaleLineId);
            if (kit is not null)
            {
                var given = decision.Components ?? [];
                if (given.Any(c => kit.All(p => p.ItemId != c.ItemId)) || given.Select(c => c.ItemId).Distinct().Count() != given.Count)
                {
                    return SaleReturnService.Field("lines", $"{description}: componente que não é deste kit.");
                }

                outcomes = [];
                foreach (var part in kit)
                {
                    var c = given.FirstOrDefault(g => g.ItemId == part.ItemId);
                    var restock = c?.Restock ?? decision.Restock;
                    var reason = restock ? null : c?.LossReason ?? decision.LossReason;
                    if (!restock && !ReturnLossReasons.IsKnown(reason))
                    {
                        return SaleReturnService.Field("lines", $"{description}: escolha o motivo de cada componente que não volta.");
                    }

                    outcomes.Add(new ReturnComponentOutcome(part.ItemId, restock, reason));
                }
            }

            // Revisão M1: o kit "volta" quando algum componente volta (o que não volta fica por componente, em ComponentOutcomes); "não volta" só se nenhum voltar.
            var lineRestock = outcomes is null ? decision.Restock : outcomes.Any(o => o.Restock);
            var lineReason = lineRestock ? null : outcomes is null ? decision.LossReason : outcomes.First(o => !o.Restock).LossReason;
            if (!lineRestock && !ReturnLossReasons.IsKnown(lineReason))
            {
                return SaleReturnService.Field("lines", $"{description}: escolha o motivo de \"Não volta\".");
            }

            var other = outcomes is null ? lineReason == ReturnLossReasons.Other : outcomes.Any(o => !o.Restock && o.LossReason == ReturnLossReasons.Other);
            if (other && note is null)
            {
                return SaleReturnService.Field("lines", $"{description}: escreva o motivo de \"Não volta\".");
            }

            var mixed = outcomes is not null && lineRestock && outcomes.Any(o => !o.Restock);
            var text = mixed ? "Volta em parte (componente que não volta)" + (note is null ? string.Empty : ": " + note)
                : lineRestock ? note ?? "Volta ao estoque" : ReturnLossReasons.Label(lineReason) + (note is null ? string.Empty : ": " + note);
            line.Decide(lineRestock ? ReturnDestination.Restock : ReturnDestination.Damaged, lineReason, Cut(text, SaleReturnLine.MaxReasonLength), outcomes);
        }

        return null;
    }

    /// <summary>
    /// CA 8 e 9: a entrada de devolução pelo motor, ao custo da saída original (o da linha da venda; no kit, o da baixa do componente), no local escolhido; o que
    /// não volta entra e sai como perda da devolução, com o motivo. Serviço não mexe; item com lote ou série fica para o estoquista. As mesmas pernas do caixa.
    /// </summary>
    private async Task<Error?> PostStockAsync(SaleReturn request, List<SaleReturnLine> lines, List<SaleLine> saleLines, Dictionary<Guid, List<SaleLineKitComponent>?> parts,
        Guid locationId, DateTimeOffset now, List<ReturnEffect> effects, CancellationToken ct)
    {
        var itemIds = lines.Where(l => l.ItemId is not null).Select(l => l.ItemId!.Value)
            .Concat(parts.Values.Where(p => p is not null).SelectMany(p => p!).Select(p => p.ItemId)).Distinct().ToList();
        var info = (await items.FindAsync(itemIds, ct)).ToDictionary(i => i.Id);
        var averages = await costs.AverageCostsAsync(itemIds, ct);
        var saleId = request.SaleId;
        var issued = parts.Values.Any(p => p is not null)
            ? await db.SaleStockPostings.AsNoTracking().Where(p => p.SaleId == saleId && p.UnitCost != null).ToDictionaryAsync(p => p.ItemId, p => p.UnitCost!.Value, ct)
            : new Dictionary<Guid, decimal>();
        var entries = new List<(SaleReturnLine Line, StockPosting Posting)>();
        var losses = new List<(SaleReturnLine Line, StockPosting Posting)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (parts.GetValueOrDefault(line.SaleLineId) is { } kit)
            {
                var kitCost = 0m;
                var manual = false;
                for (var j = 0; j < kit.Count; j++)
                {
                    var part = kit[j];
                    var quantity = SaleRules.Quantity(line.Quantity * part.Quantity);
                    var handling = Handling(info.GetValueOrDefault(part.ItemId));
                    if (handling != OrderReturnStockHandling.Stock)
                    {
                        if (handling == OrderReturnStockHandling.Manual)
                        {
                            manual = true;
                            effects.Add(new ReturnEffect(quantity, ReturnEffectKind.Manual, null));
                        }

                        continue;
                    }

                    var cost = issued.TryGetValue(part.ItemId, out var known) ? known : averages.GetValueOrDefault(part.ItemId);
                    var leg = 100_000 + (i * 1_000) + (j * 2) + 1;
                    entries.Add((line, new StockPosting(StockMovementType.Adjustment, part.ItemId, locationId, null, quantity, cost > 0 ? Math.Round(cost, 6) : null,
                        StockSources.SaleReturn, request.Id, leg, At: now, Reason: Cut($"Devolução {request.Number}: {line.Reason}", 200), SourceNumber: request.Number)));
                    if (line.ComponentOutcomes?.FirstOrDefault(o => o.ItemId == part.ItemId) is { Restock: false } lost)
                    {
                        losses.Add((line, Loss(request, part.ItemId, locationId, quantity, leg + 1, lost.LossReason, now)));
                        effects.Add(new ReturnEffect(quantity, ReturnEffectKind.Lost, lost.LossReason));
                    }
                    else
                    {
                        kitCost += Math.Max(cost, 0m) * quantity;
                        effects.Add(new ReturnEffect(quantity, ReturnEffectKind.Back, null));
                    }
                }

                line.RestockedCost = SaleRules.Money(kitCost);
                line.StockNote = manual ? "Kit: voltam os componentes; o de lote ou série fica para o estoquista." : "Kit: voltam os componentes.";
                continue;
            }

            if (line.ItemId is not { } itemId || Handling(info.GetValueOrDefault(itemId)) == OrderReturnStockHandling.None)
            {
                line.RestockedCost = 0m;
                line.StockNote = "Serviço: sem estoque.";
                continue;
            }

            if (Handling(info[itemId]) == OrderReturnStockHandling.Manual)
            {
                // Revisão M2: nada entra por aqui; não conta como entrada (resumo, quantidade do evento e margem).
                line.RestockedCost = 0m;
                line.StockNote = "Item com controle de lote ou série: lance a devolução pelo estoque.";
                effects.Add(new ReturnEffect(line.Quantity, ReturnEffectKind.Manual, null));
                continue;
            }

            var unitCost = saleLines.First(l => l.Id == line.SaleLineId).UnitCost ?? averages.GetValueOrDefault(itemId);
            var reason = Cut($"Devolução {request.Number}: {line.Reason}", 200);
            var lineLeg = (i * 2) + 1;
            entries.Add((line, unitCost > 0
                ? new StockPosting(StockMovementType.Return, itemId, locationId, null, line.Quantity, Math.Round(unitCost, 6), StockSources.SaleReturn, request.Id, lineLeg, At: now,
                    Reason: reason, SourceNumber: request.Number)
                : new StockPosting(StockMovementType.Adjustment, itemId, locationId, null, line.Quantity, null, StockSources.SaleReturn, request.Id, lineLeg, At: now,
                    Reason: reason, SourceNumber: request.Number)));
            if (line.Destination == ReturnDestination.Damaged)
            {
                losses.Add((line, Loss(request, itemId, locationId, line.Quantity, lineLeg + 1, line.LossReason, now)));
                line.RestockedCost = 0m;
                effects.Add(new ReturnEffect(line.Quantity, ReturnEffectKind.Lost, line.LossReason));
            }
            else
            {
                line.RestockedCost = SaleRules.Money(Math.Max(unitCost, 0m) * line.Quantity);
                effects.Add(new ReturnEffect(line.Quantity, ReturnEffectKind.Back, null));
            }
        }

        // Primeiro as entradas, depois as perdas: a perda sai do que acabou de entrar.
        return await PostBatchAsync(entries, (l, m) => l.StockMovementId ??= m, ct) ?? await PostBatchAsync(losses, (l, m) => l.LossMovementId ??= m, ct);
    }

    private static StockPosting Loss(SaleReturn request, Guid itemId, Guid locationId, decimal quantity, int leg, string? reason, DateTimeOffset now) =>
        new(StockMovementType.Adjustment, itemId, locationId, null, -quantity, null, StockSources.SaleReturn, request.Id, leg, At: now,
            Reason: Cut($"Perda da devolução {request.Number}: não volta ({ReturnLossReasons.Label(reason)})", 200), SourceNumber: request.Number);

    private async Task<Error?> PostBatchAsync(List<(SaleReturnLine Line, StockPosting Posting)> batch, Action<SaleReturnLine, Guid> setter, CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return null;
        }

        var posted = await movements.PostManyAsync([.. batch.Select(b => b.Posting)], ct);
        if (posted.IsFailure)
        {
            return posted.Error!;
        }

        for (var i = 0; i < batch.Count; i++)
        {
            setter(batch[i].Line, posted.Value[i].MovementId);
        }

        return null;
    }

    /// <summary>
    /// "3 unidades voltam ao estoque do Depósito. 1 não volta: avariada. 1 fica para o estoquista (lote ou série)." (CA 7 e 18), pelo que de fato entrou: no kit,
    /// componente a componente (revisão M1); item com lote ou série não conta como entrada (revisão M2); serviço não aparece. O mesmo texto da tela
    /// (<c>effectSummary</c> em <c>returns.ts</c>).
    /// </summary>
    public static string Summary(IEnumerable<ReturnEffect> effects, string locationName)
    {
        ArgumentNullException.ThrowIfNull(effects);
        var list = effects.ToList();
        var parts = new List<string>();
        var back = list.Where(e => e.Kind == ReturnEffectKind.Back).Sum(e => e.Quantity);
        if (back > 0)
        {
            parts.Add($"{Qty(back)} {(back == 1 ? "unidade volta" : "unidades voltam")} ao estoque do {locationName}.");
        }

        foreach (var group in list.Where(e => e.Kind == ReturnEffectKind.Lost).GroupBy(e => e.LossReason))
        {
            var lost = group.Sum(e => e.Quantity);
            parts.Add($"{Qty(lost)} não {(lost == 1 ? "volta" : "voltam")}: {ReturnLossReasons.Label(group.Key)}.");
        }

        var manual = list.Where(e => e.Kind == ReturnEffectKind.Manual).Sum(e => e.Quantity);
        if (manual > 0)
        {
            parts.Add($"{Qty(manual)} {(manual == 1 ? "fica" : "ficam")} para o estoquista lançar (lote ou série).");
        }

        return parts.Count == 0 ? "Nada entra no estoque." : string.Join(' ', parts);
    }

    private static string Qty(decimal value) => value.ToString("0.####", PtBr);

    /// <summary>Linhas pedidas (CA 4): da venda, sem repetir, quantidade até o que pode voltar (422 com o nome do item); o valor é o praticado (rateado).</summary>
    private async Task<Result<(List<(SaleLine Line, decimal Quantity, decimal Amount)> Lines, decimal Total)>> BuildLinesAsync(Guid saleId, IReadOnlyList<OrderReturnLineInput> inputs,
        CancellationToken ct)
    {
        if (inputs.Count == 0 || inputs.Count > SaleRules.MaxLines || inputs.Select(l => l.SaleLineId).Distinct().Count() != inputs.Count)
        {
            return SaleReturnService.Field("lines", "Escolha os itens que voltaram, cada um uma vez.");
        }

        var saleLines = await db.SaleLines.AsNoTracking().Where(l => l.SaleId == saleId).ToDictionaryAsync(l => l.Id, ct);
        var returned = await ReturnedAsync(saleId, ct);
        var result = new List<(SaleLine, decimal, decimal)>();
        foreach (var input in inputs)
        {
            if (!saleLines.TryGetValue(input.SaleLineId, out var line))
            {
                return SaleReturnService.Field("lines", "Item que não é desta venda.");
            }

            var quantity = SaleRules.Quantity(input.Quantity);
            var already = returned.GetValueOrDefault(line.Id);
            var returnable = ReturnRules.Returnable(line.Quantity, already.Quantity);
            if (quantity <= 0 || quantity != input.Quantity || quantity > returnable)
            {
                return SaleReturnService.Field("lines", $"{line.Description}: devolva até {Qty(returnable)} (vendido menos o já devolvido).");
            }

            result.Add((line, quantity, ReturnRules.Amount(line.Total, line.Quantity, quantity, already.Quantity, already.Amount)));
        }

        var total = SaleRules.Money(result.Sum(r => r.Item3));
        // Revisão B2: total zero vale quando algum item é de estoque (brinde que volta); sem item de estoque, precisa de valor.
        return total <= 0 && !result.Any(r => r.Item1.ItemId is not null)
            ? SaleReturnService.Field("lines", "A devolução precisa de valor maior que zero ou de um item de estoque.")
            : (result, total);
    }

    /// <summary>CAT-09: a composição do kit de cada linha (a gravada na venda; sem ela, a atual do Catálogo, só os componentes de estoque). Null fora de kit.</summary>
    private async Task<Dictionary<Guid, List<SaleLineKitComponent>?>> PartsAsync(List<SaleLine> saleLines, CancellationToken ct)
    {
        var itemIds = saleLines.Where(l => l.KitComponents is null && l.ItemId is not null).Select(l => l.ItemId!.Value).Distinct().ToList();
        var current = itemIds.Count == 0 ? new Dictionary<Guid, BemAqui.Catalog.Contracts.KitComposition>() : (await kits.ForItemsAsync(itemIds, ct)).ToDictionary(k => k.Key, k => k.Value);
        return saleLines.ToDictionary(l => l.Id, l => l.KitComponents
            ?? (l.ItemId is { } kid && current.TryGetValue(kid, out var kit)
                ? kit.Components.Where(c => c.Stock).Select(c => new SaleLineKitComponent(c.ItemId, c.Quantity)).ToList()
                : null));
    }

    private async Task<Dictionary<Guid, ItemSummary>> ItemsAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : (await items.FindAsync(list, ct)).ToDictionary(i => i.Id);
    }

    /// <summary>Revisão M2: o que o motor faz com o item: entra (<c>Stock</c>), fica para o estoquista (lote ou série) ou não mexe (serviço, item que não é de estoque).</summary>
    private static string Handling(ItemSummary? item) =>
        item is null || item.Type == ItemType.Service ? OrderReturnStockHandling.None
        : item.TracksLot || item.TracksSerial ? OrderReturnStockHandling.Manual
        : OrderReturnStockHandling.Stock;

    /// <summary>Quantidade e valor já devolvidos por linha da venda (só devoluções concluídas, do caixa ou de fora).</summary>
    private async Task<Dictionary<Guid, (decimal Quantity, decimal Amount)>> ReturnedAsync(Guid saleId, CancellationToken ct) =>
        (await db.SaleReturnLines.AsNoTracking()
            .Join(db.SaleReturns.AsNoTracking().Where(r => r.SaleId == saleId && r.Status == SaleReturnStatus.Completed), l => l.ReturnId, r => r.Id, (l, r) => l)
            .GroupBy(l => l.SaleLineId).Select(g => new { g.Key, Quantity = g.Sum(l => l.Quantity), Amount = g.Sum(l => l.Amount) })
            .ToListAsync(ct))
        .ToDictionary(g => g.Key, g => (g.Quantity, g.Amount));

    /// <summary>CA 13: com nota autorizada da venda, o passo "Nota de devolução" (só depois da entrada; esta história não emite nem cancela nota).</summary>
    private async Task<OrderReturnInvoiceStep> InvoiceStepAsync(Guid orderId, bool anyCompleted, CancellationToken ct)
    {
        var invoice = await invoices.ForSalesOrderAsync(orderId, ct);
        if (invoice is null || invoice.Status != AuthorizedInvoice)
        {
            return new OrderReturnInvoiceStep(false, "NotRequired", "Sem nota autorizada: não há nota de devolução a emitir.", null, false);
        }

        var canIssue = await permissions.HasPermissionAsync("fiscal", "approve", ct);
        // Revisão M3: o passo só vale depois da entrada; esta história não lê a nota de devolução emitida, então a tela leva ao Fiscal para conferir ou emitir
        // (a MKT-00p garante uma nota por devolução).
        return new OrderReturnInvoiceStep(true, anyCompleted ? "Pending" : "Waiting", anyCompleted ? "Emita ou confira no Fiscal" : "Depois da entrada",
            canIssue ? invoice.Id : null, canIssue);
    }

    private async Task<string> NextStepAsync(Guid orderId, CancellationToken ct) =>
        (await invoices.ForSalesOrderAsync(orderId, ct))?.Status == AuthorizedInvoice ? IssueInvoiceStep : ViewPayoutsStep;

    private async Task<List<OrderReturnView>> ViewsAsync(Guid orderId, CancellationToken ct)
    {
        var returns = await db.SaleReturns.AsNoTracking().Where(r => r.SalesOrderId == orderId && r.Origin == SaleReturnOrigin.Order && Visible.Contains(r.Status))
            .OrderByDescending(r => r.RequestedAt).Take(200).ToListAsync(ct);
        if (returns.Count == 0)
        {
            return [];
        }

        var ids = returns.Select(r => r.Id).ToList();
        var lines = (await db.SaleReturnLines.AsNoTracking().Where(l => ids.Contains(l.ReturnId)).OrderBy(l => l.Id).ToListAsync(ct)).ToLookup(l => l.ReturnId);
        var locationIds = returns.Where(r => r.StockLocationId is not null).Select(r => r.StockLocationId!.Value).Distinct().ToList();
        var names = locationIds.Count == 0 ? [] : (await locations.FindAsync(locationIds, ct)).ToDictionary(l => l.Id, l => l.Name);
        return [.. returns.Select(r => View(r, r.StockLocationId is { } l ? names.GetValueOrDefault(l) : null, [.. lines[r.Id]]))];
    }

    private static OrderReturnView View(SaleReturn r, string? locationName, List<SaleReturnLine> lines) =>
        new(r.Id, r.Number, r.Status, r.Total, r.StockLocationId, locationName, r.EffectSummary, r.RequestedAt, r.CompletedAt,
            [.. lines.Select(l => new OrderReturnLineView(l.Id, l.SaleLineId, l.Description, l.Quantity, l.Amount, l.Destination, l.LossReason,
                l.LossReason is null ? null : ReturnLossReasons.Label(l.LossReason), r.Status == SaleReturnStatus.Completed ? l.Reason : null, l.StockNote, l.ComponentOutcomes))]);

    private async Task LockAsync(Guid saleId, CancellationToken ct) =>
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({"sales.return:" + saleId.ToString("N")}, 0))) AS l").ToListAsync(ct);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    private static Error OrderNotFound() => Error.NotFound(Error.Codes.NotFound, "Pedido não encontrado.");

    private static Error ReturnNotFound() => Error.NotFound(Error.Codes.NotFound, "Devolução não encontrada neste pedido.");
}

/// <summary>Revisão M1/M2: o efeito de uma linha (ou, no kit, de um componente) no estoque, para o resumo.</summary>
public enum ReturnEffectKind
{
    Back,
    Lost,
    Manual,
}

/// <summary>Quantidade e efeito (volta, não volta com o motivo, ou fica para o estoquista) de uma linha ou componente da devolução.</summary>
public sealed record ReturnEffect(decimal Quantity, ReturnEffectKind Kind, string? LossReason);
