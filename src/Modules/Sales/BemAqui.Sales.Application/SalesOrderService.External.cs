using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Catalog.Contracts;
using BemAqui.Finance.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace BemAqui.Sales.Application;

/// <summary>
/// MKT-00i1: o <b>pedido pago fora</b> (contrato neutro <see cref="IExternallyPaidOrders"/>, A-5). Nasce aberto (com a reserva de hoje, tudo ou nada) ou pago
/// (direto em <c>Paid</c>, virando venda com a forma de sistema "Pago fora"), com o preço praticado lá, sem título do ERP, sem boleto e sem conferir o cliente
/// cobrável. O resolvedor só informa o preço de tabela (<c>list_price</c>); abaixo do mínimo, só a marca (D-08). Tudo que chega é tratado como não confiável.
/// </summary>
public sealed partial class SalesOrderService
{
    public const string ExternalReadonlyCode = "external_order_readonly";
    public const string ExternalReadonlyMessage = "Este pedido foi pago fora do sistema e não pode ser alterado aqui.";
    public const int ExternalSourceMax = 40;
    public const int ExternalNumberMax = 40;
    public const int ExternalKeyMax = 80;
    public const decimal ExternalMaxQuantity = 999_999m;

    /// <summary>Teto do preço unitário de fora (o mesmo valor máximo do caixa).</summary>
    public const decimal ExternalMaxUnitPrice = 9_999_999.99m;

    /// <summary>MKT-00i2: tamanhos das colunas do endereço de entrega (o texto de fora é cortado, nunca recusado por tamanho).</summary>
    public const int ShipToNameMax = 120;
    public const int ShipToTextMax = 200;
    public const int ShipToShortMax = 80;

    /// <summary>
    /// MKT-00i2 CA 15: o prazo de despacho vai até 120 dias à frente. Revisão M3: o prazo já vencido (pedido que chegou atrasado) é aceito e aparece como
    /// atrasado; nunca é recusado.
    /// </summary>
    public const int ShipByFutureDays = 120;

    /// <summary>
    /// Revisão M1: o pedido enviado pelo canal (sem movimento de estoque) fica em <c>Paid</c> até a MKT-00k trazer o estado do canal; a entrega dele só muda
    /// até este número de dias depois do pagamento.
    /// </summary>
    public const int ChannelDeliveryUpdateDays = 30;

    public const string DeliveryClosedCode = "order_delivery_closed";
    public const string DeliveryClosedMessage = "Este pedido é enviado pelo canal e foi pago há mais de 30 dias: a entrega não muda mais aqui.";

    public const string OrderAlreadyShippedCode = "order_already_shipped";
    public const string OrderAlreadyShippedMessage = "O pedido já foi enviado: a entrega não muda mais aqui.";

    /// <summary>UFs aceitas no endereço de entrega (27), com o código IBGE da UF (os 2 primeiros dígitos do código do município, revisão B5).</summary>
    public static readonly IReadOnlyDictionary<string, string> StateCodes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["RO"] = "11", ["AC"] = "12", ["AM"] = "13", ["RR"] = "14", ["PA"] = "15", ["AP"] = "16", ["TO"] = "17", ["MA"] = "21", ["PI"] = "22", ["CE"] = "23", ["RN"] = "24",
        ["PB"] = "25", ["PE"] = "26", ["AL"] = "27", ["SE"] = "28", ["BA"] = "29", ["MG"] = "31", ["ES"] = "32", ["RJ"] = "33", ["SP"] = "35", ["PR"] = "41", ["SC"] = "42",
        ["RS"] = "43", ["MS"] = "50", ["MT"] = "51", ["GO"] = "52", ["DF"] = "53",
    };

    public const string ExternalCancelCode = "external_order_cancel_in_channel";
    public const string ExternalCancelMessage = "Este pedido veio de um canal de venda: o cancelamento vem do canal.";

    /// <summary>Origens que o contrato aceita: hoje só a do módulo de canais (A-4). Pedido de pessoa e de aplicativo nunca entra por aqui.</summary>
    public static readonly IReadOnlySet<SalesOrderOrigin> ExternalOrigins = new HashSet<SalesOrderOrigin> { SalesOrderOrigin.Marketplace };

    /// <summary>Canais de venda que o contrato aceita (sem caixa).</summary>
    public static readonly IReadOnlySet<SaleChannel> ExternalSaleChannels = new HashSet<SaleChannel> { SaleChannel.Marketplace, SaleChannel.Online };

    internal static Error ExternalReadonly() => Error.Conflict(ExternalReadonlyCode, ExternalReadonlyMessage);

    /// <summary>O bloco do pedido pago fora no detalhe; nulo nos outros pedidos.</summary>
    private static SalesOrderExternalView? ExternalView(SalesOrder order) => order.ExternalSource is { } source
        ? new SalesOrderExternalView(source, order.ExternalNumber, order.PaymentKind == SalesOrderPaymentKind.PaidExternally, order.PaidAt, order.SaleChannel ?? SaleChannel.Online,
            order.BelowMinimumExternal)
        : null;

    /// <summary>
    /// Próximo passo: o pedido pago fora ainda aberto espera o pagamento lá (nada de "Gerar cobrança"); pago, "Separar", como os outros. MKT-00i2: o pago sem
    /// movimento de estoque (despachado pelo centro de quem vendeu) não é separado aqui: nenhum passo.
    /// </summary>
    public static SalesOrderNextStep NextStepOf(SalesOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.IsExternallyPaid && order.Status == SalesOrderStatus.Open)
        {
            return SalesOrderNextStep.AwaitPayment;
        }

        return order.WithoutStockMovement && order.Status == SalesOrderStatus.Paid ? SalesOrderNextStep.None : NextStep(order.Status);
    }

    /// <summary>
    /// MKT-00i2 (aba Envio): frete, forma de envio, prazo de despacho, cidade e UF (o endereço completo é dado pessoal: só a MKT-00o o mostra, com permissão),
    /// se a fonte mandou o endereço, "Vendido sem saldo" e "Enviado pelo canal". Nulo nos pedidos que não são pagos fora.
    /// </summary>
    private static SalesOrderDeliveryView? DeliveryView(SalesOrder order) => order.IsExternallyPaid
        ? new SalesOrderDeliveryView(order.ShippingAmount, order.ShippingMethod, ShipByShown(order), order.ShipToCity, order.ShipToState, order.HasShipTo, order.SoldWithoutStock,
            order.WithoutStockMovement, order.ShippingAboveItems)
        : null;

    /// <summary>
    /// "Despachar até" na tela: só enquanto o pedido ainda sai daqui (pago, separado ou faturado). Revisão M1: o pedido enviado pelo canal não mostra prazo nem
    /// "Atrasado" (o estado dele vem do canal na MKT-00k).
    /// </summary>
    public static DateTimeOffset? ShipByShown(SalesOrder order) =>
        order is not null && !order.WithoutStockMovement && order.Status is SalesOrderStatus.Open or SalesOrderStatus.Paid or SalesOrderStatus.Picked or SalesOrderStatus.Invoiced ? order.ShipBy : null;

    /// <summary>
    /// Importa o pedido pago fora (CA 5 a 17): valida, devolve o existente na reentrega, reserva e, pago, vira venda. Grava na transação de quem chama
    /// (num savepoint) ou numa própria; quem chama não pode ter alteração pendente no contexto. No caminho de erro, nada do comando fica rastreado.
    /// </summary>
    public async Task<Result<ExternallyPaidOrderImported>> ImportExternalAsync(ExternallyPaidOrderImport input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var mark = TrackerMark.Take(db.ChangeTracker);
        var header = ExternalHeader(input);
        if (header.IsFailure)
        {
            return header.Error!;
        }

        var (key, source, number, label, note) = header.Value;
        if (ExternalLinesError(input) is { } linesError)
        {
            return linesError;
        }

        // MKT-00i2 CA 15: frete e modo de estoque (entram no hash) validados antes de tudo; a entrega, só para o pedido novo (revisão M3).
        if (input.ShippingAmount < 0 || input.ShippingAmount > ExternalMaxUnitPrice || SaleRules.Money(input.ShippingAmount) != input.ShippingAmount)
        {
            return Field("shippingAmount", "O frete não pode ser negativo, tem 2 casas decimais e vai até " + ExternalMaxUnitPrice.ToString("N2", CultureInfo.GetCultureInfo("pt-BR")) + ".");
        }

        if (!Enum.IsDefined(input.StockHandling))
        {
            return Field("stockHandling", "Modo de estoque não aceito.");
        }

        var hash = ExternalHash(input);
        var existing = await ExternalExistingAsync(input.Origin, key, cancellationToken);
        if (existing is not null)
        {
            // Revisão de segurança (item 4): o pedido aberto chega de novo já pago: segue pelo MarkPaid (a divergência compara com o pedido como ele foi gravado).
            if (existing.ExternalSource is not null && existing.Status == SalesOrderStatus.Open && input.Paid)
            {
                var diverged = existing.ExternalHash != ExternalHash(input with { Paid = false, HoldUntil = existing.HoldUntil });
                var marked = await MarkPaidExternalAsync(input.Origin, key, label, cancellationToken);
                return marked.IsFailure ? marked.Error! : marked.Value with { Diverged = diverged };
            }

            return await ExternalReplayOfAsync(existing, hash, cancellationToken);
        }

        // Revisão M3: a entrega (endereço, prazo, forma) só é validada no pedido novo; na reentrega ela não conta (muda pelo UpdateDeliveryAsync).
        var delivery = ExternalDelivery(input.ShipTo, input.ShipBy, input.ShippingMethod, clock.GetUtcNow());
        if (delivery.IsFailure)
        {
            return delivery.Error!;
        }

        // MKT-00j2 (S-8): o comprador do canal pode ser um terceiro que já existia, referenciado sem ganhar papel nenhum; o pedido pago fora aceita o terceiro ativo.
        // Revisão B4: só no pedido do canal (origem Marketplace); as outras origens seguem exigindo o papel Cliente.
        if (await CustomerErrorAsync(input.CustomerId, cancellationToken, requireCustomerRole: input.Origin != SalesOrderOrigin.Marketplace) is { } customerError)
        {
            return customerError;
        }

        if (input.StoreId is { } storeId && !(await stores.ListStoresAsync(cancellationToken)).Any(s => s.Id == storeId && s.IsActive))
        {
            return Field("storeId", "Loja não encontrada ou inativa.");
        }

        var location = await LocationAsync(input.StockLocationId, cancellationToken);
        if (location.IsFailure)
        {
            return location.Error!;
        }

        var now = clock.GetUtcNow();
        if (!input.Paid && (input.HoldUntil is not { } hold || hold <= now || hold > now.AddDays(30)))
        {
            return Field("holdUntil", "O pedido ainda não pago precisa do prazo da reserva (no futuro, até 30 dias).");
        }

        var id = Guid.CreateVersion7();
        var built = await ExternalLinesAsync(id, input, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var lines = built.Value;
        var actor = new SalesOrderActor(input.Origin, null);
        await using var scope = await ExternalScope.BeginAsync(db.Database, cancellationToken);
        async Task<Result<ExternallyPaidOrderImported>> UndoAsync(Result<ExternallyPaidOrderImported> result)
        {
            await RollbackAsync();
            return result;
        }

        async Task RollbackAsync()
        {
            await scope.RollbackAsync(cancellationToken);
            await mark.UndoAsync(cancellationToken);
        }

        PaymentMethodInfo? method = null;
        if (input.Paid)
        {
            // Dentro da transação do pedido (revisão, item 3): a primeira vez cria a forma de sistema; a corrida entre duas primeiras vendas é resolvida lá.
            var ensured = await paidExternallyMethod.EnsureAsync(cancellationToken);
            if (ensured.IsFailure)
            {
                return await UndoAsync(ensured.Error!);
            }

            method = ensured.Value;
        }

        var order = SalesOrder.ImportExternal(id, await numbers.NextAsync(SalesOrderRules.DocType, cancellationToken), input.Origin, key, hash, source, input.ExternalAccountRef, number,
            input.SaleChannel, BelowLines(lines, SaleRules.Money(input.OrderDiscount)).Count > 0, input.CustomerId, input.StoreId, location.Value, note, input.Paid, input.HoldUntil, now,
            input.StockHandling == ExternallyPaidStockHandling.NoMovement ? SalesOrderStockHandling.NoMovement : null);
        // MKT-00i2 CA 11 e 12: o frete soma no total (fora da base de desconto e do mínimo); a entrega é cópia no documento (o cadastro do cliente não muda).
        order.SetShipping(input.ShippingAmount);
        order.SetDelivery(delivery.Value, input.ShipBy, input.ShippingMethod, now);
        order.ApplyTotals(lines, input.OrderDiscount);
        db.SalesOrders.Add(order);
        db.SalesOrderLines.AddRange(lines);
        Record(order, null, "import", actor, "Pedido " + (number ?? key) + " de " + source, now, label);
        events.Publish(new OrderCreated(order.Id, order.Number, order.Origin, null, null, order.Status, order.Total, now));
        events.Publish(new OrderConfirmed(order.Id, order.Number, order.Origin, null, null, order.Status, order.Total, now));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ExternalIndex))
        {
            // CA 12: dois envios ao mesmo tempo; o outro gravou primeiro (o índice único de hoje decide). Pedido, linhas, eventos e auditoria saem do contexto.
            await RollbackAsync();
            return await ExternalExistingAsync(input.Origin, key, cancellationToken) is { } other
                ? await ExternalReplayOfAsync(other, hash, cancellationToken)
                : Error.Conflict("external_id_conflict", "Esta chave externa já é de outro pedido.");
        }

        // MKT-00i2 CA 3 a 6 (D-07): reserva o que houver (kit pelos componentes) e nunca recusa por saldo; com falta, o pedido entra marcado "Vendido sem saldo"
        // e as faltas voltam por item. Sem movimento de estoque (CA 9), nada é reservado.
        List<ExternallyPaidStockShortage> shortages = order.WithoutStockMovement ? [] : await ExternalReserveAsync(order, lines, cancellationToken);
        if (shortages.Count > 0)
        {
            order.MarkSoldWithoutStock();
        }

        if (method is not null && await PayExternallyAsync(order, lines, method, actor, label, now, cancellationToken) is { } paidError)
        {
            return await UndoAsync(paidError);
        }

        await db.SaveChangesAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return Imported(order, ExternallyPaidOrderOutcome.Imported, diverged: false) with { Shortages = shortages };
    }

    /// <summary>
    /// CA 6: o pedido aberto foi pago lá: vira venda uma vez só (a trava do pedido põe em fila a segunda chamada, que devolve o mesmo). Falhou a venda (ex.:
    /// produto inativado depois da importação), o pedido continua aberto e nada do comando fica no contexto.
    /// </summary>
    public async Task<Result<ExternallyPaidOrderImported>> MarkPaidExternalAsync(SalesOrderOrigin origin, string externalKey, string actorLabel, CancellationToken cancellationToken = default)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        var key = externalKey?.Trim();
        if (string.IsNullOrEmpty(key) || key.Length > ExternalKeyMax)
        {
            return NotFound();
        }

        var found = await db.SalesOrders.AsNoTracking()
            .Where(o => o.Origin == origin && o.SourceAppId == null && o.ExternalId == key && o.ExternalSource != null).Select(o => new { o.Id, o.Status }).FirstOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return NotFound();
        }

        if (found.Status == SalesOrderStatus.Cancelled)
        {
            return Error.Conflict(TransitionCode, SalesOrderRules.TransitionMessage(SalesOrderStatus.Cancelled, SalesOrderAction.Pay));
        }

        if (found.Status != SalesOrderStatus.Open)
        {
            return await ExternalViewAsync(found.Id, ExternallyPaidOrderOutcome.Replayed, false, cancellationToken);
        }

        var label = Plain(actorLabel, 120);
        await using var scope = await ExternalScope.BeginAsync(db.Database, cancellationToken);
        async Task<Result<ExternallyPaidOrderImported>> UndoAsync(Result<ExternallyPaidOrderImported> result)
        {
            await RollbackAsync();
            return result;
        }

        async Task RollbackAsync()
        {
            await scope.RollbackAsync(cancellationToken);
            await mark.UndoAsync(cancellationToken);
        }

        await LockOrderAsync(found.Id, cancellationToken);
        var order = await db.SalesOrders.FirstAsync(o => o.Id == found.Id, cancellationToken);
        if (order.Status != SalesOrderStatus.Open)
        {
            return await UndoAsync(order.Status == SalesOrderStatus.Cancelled
                ? Error.Conflict(TransitionCode, SalesOrderRules.TransitionMessage(order.Status, SalesOrderAction.Pay))
                : Imported(order, ExternallyPaidOrderOutcome.Replayed, false));
        }

        var ensured = await paidExternallyMethod.EnsureAsync(cancellationToken);
        if (ensured.IsFailure)
        {
            return await UndoAsync(ensured.Error!);
        }

        var now = clock.GetUtcNow();
        var lines = await db.SalesOrderLines.Where(l => l.OrderId == order.Id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        if (await PayExternallyAsync(order, lines, ensured.Value, new SalesOrderActor(origin, null), label, now, cancellationToken) is { } error)
        {
            return await UndoAsync(error);
        }

        await db.SaveChangesAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return Imported(order, ExternallyPaidOrderOutcome.Imported, diverged: false);
    }

    /// <summary>
    /// CA 10: no pedido pago fora, a edição só muda a observação (e só onde a máquina deixa editar); linhas, cliente, local, desconto ou preço diferentes do
    /// gravado respondem 409 <see cref="ExternalReadonlyCode"/>.
    /// </summary>
    private async Task<Result<SalesOrderDetail>> UpdateExternalNoteAsync(SalesOrder order, SalesOrderEditInput input, SalesOrderActor actor, CancellationToken ct)
    {
        var current = await db.SalesOrderLines.AsNoTracking().Where(l => l.OrderId == order.Id).OrderBy(l => l.LineNumber).ToListAsync(ct);
        var same = input.CustomerId == order.CustomerId && (input.StockLocationId ?? order.StockLocationId) == order.StockLocationId
            && SaleRules.Money(input.OrderDiscount) == order.OrderDiscount && input.Lines is not null && input.Lines.Count == current.Count
            && input.Lines.Zip(current).All(p => p.First.ProductId == p.Second.ProductId && SaleRules.Quantity(p.First.Quantity) == p.Second.Quantity
                && SaleRules.Money(p.First.Discount) == p.Second.Discount && (p.First.UnitPrice is null || SaleRules.Money(p.First.UnitPrice.Value) == p.Second.UnitPrice));
        if (!same)
        {
            return ExternalReadonly();
        }

        if (!SalesOrderRules.Can(order.Status, SalesOrderAction.Edit))
        {
            return InvalidTransition(order, SalesOrderAction.Edit);
        }

        if (Clean(input.Note) is { Length: > 500 })
        {
            return Field("note", "A observação tem até 500 caracteres.");
        }

        return await InTransactionAsync(order.Id, async () =>
        {
            var now = clock.GetUtcNow();
            order.Note = Clean(input.Note);
            order.UpdatedAt = now;
            Record(order, order.Status, "edit", actor, null, now);
            await db.SaveChangesAsync(ct);
            return Result.Success(order.Id);
        }, ct);
    }

    /// <summary>Pago fora vira venda (CA 9): canal informado, um pagamento capturado na forma "Pago fora", sem título (o consumidor de recebíveis a ignora).</summary>
    private async Task<Error?> PayExternallyAsync(SalesOrder order, IReadOnlyList<SalesOrderLine> lines, PaymentMethodInfo method, SalesOrderActor actor, string? label,
        DateTimeOffset now, CancellationToken ct)
    {
        // Revisão de segurança (item 1): a venda primeiro; só com ela feita o pedido muda (falhou, o pedido segue como estava).
        var from = order.Status;
        var ingested = await sales.IngestAsync(new SaleIngestionRequest(order.SaleId!.Value, order.SaleChannel ?? SaleChannel.Online, order.Number, SalesOrderRules.SourceType, order.Id, now,
            SaleLines(order, lines), [new SalePaymentInput(Guid.CreateVersion7(), method.Id, order.Total, SalePaymentStatus.Captured, PaymentIntegration.Manual)],
            StoreId: order.StoreId, StockLocationId: order.StockLocationId, CustomerId: order.CustomerId, SellerUserId: null, ShippingAmount: order.ShippingAmount), ct);
        if (ingested.IsFailure)
        {
            return ingested.Error!;
        }

        if (order.WithoutStockMovement && !ingested.Value.Replayed)
        {
            // MKT-00i2 CA 9: a venda nasce sem movimento de estoque, na mesma transação, antes da baixa (o consumidor do estoque só a lê depois do commit).
            var sale = await db.Sales.FirstAsync(s => s.Id == order.SaleId, ct);
            sale.MarkWithoutStockMovement();
        }

        order.Pay(SalesOrderPaymentKind.PaidExternally, now);
        await reservations.SetExpiryAsync(SalesOrderRules.SourceType, order.Id, null, ct);
        Record(order, from, "pay", actor, "Pago no canal", now, label);
        events.Publish(new OrderPaid(order.Id, order.Number, order.Origin, null, null, order.Status, order.Total, now, order.SaleId!.Value));
        return null;
    }


    /// <summary>MKT-00i2: reserva do disponível (kit pelos componentes); devolve só os itens com falta (pedido e reservado).</summary>
    private async Task<List<ExternallyPaidStockShortage>> ExternalReserveAsync(SalesOrder order, IReadOnlyList<SalesOrderLine> lines, CancellationToken ct)
    {
        var kitOf = await kits.ForItemsAsync(lines.Select(l => l.ItemId).Distinct().ToList(), ct);
        var demand = lines.SelectMany(l => kitOf.TryGetValue(l.ItemId, out var kit) ? KitStock.Explode(l.Quantity, kit.Components) : [(l.ItemId, l.Quantity)]).ToList();
        // MKT-00j2 (produto genérico): item do tipo serviço não tem estoque; não reserva nem falta (a baixa da venda também o ignora, SaleStockConsumer).
        var services = (await items.FindAsync(demand.Select(d => d.Item1).Distinct().ToList(), ct)).Where(i => i.Type == ItemType.Service).Select(i => i.Id).ToHashSet();
        demand = demand.Where(d => !services.Contains(d.Item1)).ToList();
        var gaps = await reservations.ReserveAvailableAsync(new SourceReservationRequest(SalesOrderRules.SourceType, order.Id, order.StockLocationId,
            demand.GroupBy(d => d.Item1).Select(g => new SourceReservationLine(g.Key, g.Sum(d => d.Item2))).ToList(), order.HoldUntil, "Pedido " + order.Number), ct);
        return gaps.Where(g => g.Missing > 0).Select(g => new ExternallyPaidStockShortage(g.ItemId, g.Requested, g.Reserved)).ToList();
    }

    /// <summary>
    /// MKT-00j2 CA 11: completa a reserva do pedido aberto que entrou sem saldo, com o disponível de agora (idempotente; trava do pedido). O pago já é venda: a
    /// conferência olha a baixa dela (falta aberta no Estoque = ainda incompleto). Sem movimento de estoque, cancelado ou já despachado: nada a esperar.
    /// </summary>
    public async Task<Result<ExternallyPaidStockCheck>> CompleteReservationExternalAsync(SalesOrderOrigin origin, string externalKey, string externalSource, Guid? externalAccountRef,
        CancellationToken cancellationToken = default)
    {
        var mark = TrackerMark.Take(db.ChangeTracker);
        var key = externalKey?.Trim();
        if (string.IsNullOrEmpty(key) || key.Length > ExternalKeyMax)
        {
            return Error.NotFound(Error.Codes.NotFound, "Pedido não encontrado.");
        }

        var source = Plain(externalSource, ExternalSourceMax);
        var found = await db.SalesOrders.AsNoTracking()
            .Where(o => o.Origin == origin && o.SourceAppId == null && o.ExternalId == key && o.ExternalSource != null && o.ExternalSource == source && o.ExternalAccountRef == externalAccountRef)
            .Select(o => new { o.Id, o.Status, o.WithoutStockMovement, o.SaleId }).FirstOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Pedido não encontrado.");
        }

        if (found.WithoutStockMovement || found.Status is SalesOrderStatus.Cancelled or SalesOrderStatus.Shipped or SalesOrderStatus.Delivered)
        {
            return new ExternallyPaidStockCheck(true, []);
        }

        if (found.Status != SalesOrderStatus.Open)
        {
            var stock = found.SaleId is { } saleId
                ? await db.Sales.AsNoTracking().Where(s => s.Id == saleId).Select(s => (SaleStockStatus?)s.StockStatus).FirstOrDefaultAsync(cancellationToken)
                : null;
            return new ExternallyPaidStockCheck(stock is SaleStockStatus.Posted or SaleStockStatus.NotRequired, []);
        }

        await using var scope = await ExternalScope.BeginAsync(db.Database, cancellationToken);
        try
        {
            await LockOrderAsync(found.Id, cancellationToken);
            var order = await db.SalesOrders.FirstAsync(o => o.Id == found.Id, cancellationToken);
            if (order.Status != SalesOrderStatus.Open)
            {
                await scope.RollbackAsync(cancellationToken);
                await mark.UndoAsync(cancellationToken);
                return new ExternallyPaidStockCheck(false, []);
            }

            var lines = await db.SalesOrderLines.Where(l => l.OrderId == order.Id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
            var shortages = await ExternalReserveAsync(order, lines, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await scope.CommitAsync(cancellationToken);
            return new ExternallyPaidStockCheck(shortages.Count == 0, shortages);
        }
        catch
        {
            await scope.RollbackAsync(CancellationToken.None);
            await mark.UndoAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// MKT-00i2 CA 13: muda só a entrega antes do envio; a linha do tempo diz quem mudou (sistema ou pessoa), sem o endereço; a auditoria grava mascarado
    /// (<c>[PersonalData]</c>). Enviado ou entregue: 409 <see cref="OrderAlreadyShippedCode"/>; cancelado: a transição recusada.
    /// </summary>
    public async Task<Result<ExternallyPaidOrderImported>> UpdateDeliveryExternalAsync(SalesOrderOrigin origin, string externalKey, ExternallyPaidDeliveryUpdate update, string actorLabel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        var mark = TrackerMark.Take(db.ChangeTracker);
        var key = externalKey?.Trim();
        if (string.IsNullOrEmpty(key) || key.Length > ExternalKeyMax)
        {
            return NotFound();
        }

        var now = clock.GetUtcNow();
        var delivery = ExternalDelivery(update.ShipTo, update.ShipBy, update.ShippingMethod, now);
        if (delivery.IsFailure)
        {
            return delivery.Error!;
        }

        // Revisão B10: a chave, a fonte e a conta (as mesmas da importação); outra fonte ou outra conta não acha o pedido.
        var source = Plain(update.ExternalSource, ExternalSourceMax);
        var account = update.ExternalAccountRef;
        var found = await db.SalesOrders.AsNoTracking()
            .Where(o => o.Origin == origin && o.SourceAppId == null && o.ExternalId == key && o.ExternalSource != null && o.ExternalSource == source && o.ExternalAccountRef == account)
            .Select(o => o.Id).FirstOrDefaultAsync(cancellationToken);
        if (found == Guid.Empty)
        {
            return NotFound();
        }

        var label = Plain(actorLabel, 120);
        await using var scope = await ExternalScope.BeginAsync(db.Database, cancellationToken);
        await LockOrderAsync(found, cancellationToken);
        var order = await db.SalesOrders.FirstAsync(o => o.Id == found, cancellationToken);
        Error? refused = order.Status switch
        {
            SalesOrderStatus.Shipped or SalesOrderStatus.Delivered => Error.Conflict(OrderAlreadyShippedCode, OrderAlreadyShippedMessage),
            SalesOrderStatus.Cancelled => Error.Conflict(TransitionCode, SalesOrderRules.TransitionMessage(order.Status, SalesOrderAction.Edit)),
            _ when order.WithoutStockMovement && order.PaidAt is { } paidAt && paidAt.AddDays(ChannelDeliveryUpdateDays) < now =>
                Error.Conflict(DeliveryClosedCode, DeliveryClosedMessage),
            _ => null,
        };
        if (refused is not null)
        {
            await scope.RollbackAsync(cancellationToken);
            await mark.UndoAsync(cancellationToken);
            return refused;
        }

        // Revisão M2b: igual ao que está gravado, nada muda (nem linha do tempo, nem auditoria); senão, só o que mudou, em palavras, sem o endereço (CA 13 e 14).
        var changed = order.SetDelivery(delivery.Value, update.ShipBy, update.ShippingMethod, now);
        if (changed.Count == 0)
        {
            await scope.RollbackAsync(cancellationToken);
            await mark.UndoAsync(cancellationToken);
            return Imported(order, ExternallyPaidOrderOutcome.Replayed, diverged: false);
        }

        Record(order, order.Status, "delivery", new SalesOrderActor(origin, update.ActorUserId), "Entrega atualizada: " + string.Join(", ", changed), now,
            update.ActorUserId is null ? label ?? "Integração" : null);
        await db.SaveChangesAsync(cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return Imported(order, ExternallyPaidOrderOutcome.Imported, diverged: false);
    }

    /// <summary>
    /// MKT-00i2 CA 15: endereço, prazo e forma de envio de fora, como não confiáveis: textos sem HTML e cortados no tamanho da coluna, CEP com 8 dígitos, UF
    /// válida, município IBGE com 7 dígitos e da mesma UF, prazo até <see cref="ShipByFutureDays"/> dias à frente (o vencido é aceito), forma conhecida.
    /// Sem endereço (nulo) devolve nulo.
    /// </summary>
    private static Result<SalesOrderShipTo?> ExternalDelivery(ExternallyPaidShipTo? shipTo, DateTimeOffset? shipBy, SalesOrderShippingMethod? method, DateTimeOffset now)
    {
        if (shipBy is { } by && by > now.AddDays(ShipByFutureDays))
        {
            return Field("shipBy", $"O prazo de despacho vai até {ShipByFutureDays} dias à frente.");
        }

        if (method is { } m && !Enum.IsDefined(m))
        {
            return Field("shippingMethod", "Forma de envio não aceita.");
        }

        if (shipTo is null)
        {
            return (SalesOrderShipTo?)null;
        }

        var zip = Digits(shipTo.Zip);
        if (zip is not null && zip.Length != 8)
        {
            return Field("shipTo.zip", "O CEP tem 8 dígitos.");
        }

        var state = shipTo.State?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(state))
        {
            state = null;
        }
        else if (!StateCodes.ContainsKey(state))
        {
            return Field("shipTo.state", "UF inválida.");
        }

        var ibge = Digits(shipTo.IbgeCode);
        if (ibge is not null && ibge.Length != 7)
        {
            return Field("shipTo.ibgeCode", "O código do município (IBGE) tem 7 dígitos.");
        }

        if (ibge is not null && state is not null && !ibge.StartsWith(StateCodes[state], StringComparison.Ordinal))
        {
            return Field("shipTo.ibgeCode", "O código do município (IBGE) não é da UF informada.");
        }

        return new SalesOrderShipTo(Plain(shipTo.Name, ShipToNameMax), zip, Plain(shipTo.Street, ShipToTextMax), Plain(shipTo.Number, 20), Plain(shipTo.Complement, ShipToShortMax),
            Plain(shipTo.District, ShipToShortMax), Plain(shipTo.City, ShipToShortMax), ibge, state, Plain(shipTo.Notes, ShipToTextMax));
    }

    /// <summary>Só os dígitos (CEP, IBGE); texto com outra coisa além de dígitos, espaço, ponto e hífen fica com o que sobrar e cai na conferência do tamanho.</summary>
    private static string? Digits(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        return trimmed.All(c => char.IsAsciiDigit(c) || c is ' ' or '.' or '-') ? new string(trimmed.Where(char.IsAsciiDigit).ToArray()) : "x";
    }

    /// <summary>Textos do cabeçalho: a chave (recusada acima de 80, nunca cortada), a fonte, o número, o autor e a observação (sem HTML, no tamanho da coluna).</summary>
    private static Result<(string Key, string Source, string? Number, string Label, string? Note)> ExternalHeader(ExternallyPaidOrderImport input)
    {
        if (!ExternalOrigins.Contains(input.Origin))
        {
            return Field("origin", "Origem não aceita para pedido pago fora.");
        }

        if (!ExternalSaleChannels.Contains(input.SaleChannel))
        {
            return Field("saleChannel", "Canal de venda não aceito para pedido pago fora.");
        }

        var key = input.ExternalKey?.Trim();
        if (string.IsNullOrEmpty(key) || key.Length > ExternalKeyMax || key.Any(char.IsControl))
        {
            return Field("externalKey", $"A chave externa é obrigatória, tem até {ExternalKeyMax} caracteres e nenhum caractere de controle.");
        }

        var source = Plain(input.ExternalSource, ExternalSourceMax);
        if (source is null)
        {
            return Field("externalSource", "Informe a fonte do pedido.");
        }

        return (key, source, Plain(input.ExternalNumber, ExternalNumberMax), Plain(input.ActorLabel, 120) ?? "Integração " + source, Plain(input.Note, 500));
    }

    /// <summary>CA 16: até 200 linhas, quantidade maior que zero e dentro do teto, preço e desconto não negativos e com 2 casas, desconto que cabe na linha.</summary>
    private static Error? ExternalLinesError(ExternallyPaidOrderImport input)
    {
        if (input.Lines is null || input.Lines.Count == 0 || input.Lines.Count > SalesOrderRules.MaxLines)
        {
            return Field("lines", $"O pedido precisa de 1 a {SalesOrderRules.MaxLines} linhas.");
        }

        foreach (var line in input.Lines)
        {
            if (line is null || line.Quantity <= 0 || line.Quantity > ExternalMaxQuantity || SaleRules.Quantity(line.Quantity) != line.Quantity)
            {
                return Field("lines", "Cada linha precisa de quantidade maior que zero, até " + ExternalMaxQuantity.ToString("N0", CultureInfo.GetCultureInfo("pt-BR")) + ".");
            }

            if (line.UnitPrice < 0 || line.UnitPrice > ExternalMaxUnitPrice || SaleRules.Money(line.UnitPrice) != line.UnitPrice || line.Discount < 0 || SaleRules.Money(line.Discount) != line.Discount)
            {
                return Field("lines", "Preço e desconto de cada linha não podem ser negativos, têm 2 casas decimais e o preço vai até " + ExternalMaxUnitPrice.ToString("N2", CultureInfo.GetCultureInfo("pt-BR")) + ".");
            }

            if (line.Discount > SaleRules.Money(line.Quantity * line.UnitPrice))
            {
                return Field("lines", "O desconto de uma linha passa do valor dela.");
            }
        }

        var net = input.Lines.Sum(l => SaleRules.Money(l.Quantity * l.UnitPrice) - l.Discount);
        if (input.OrderDiscount < 0 || SaleRules.Money(input.OrderDiscount) != input.OrderDiscount || input.OrderDiscount > net)
        {
            return Field("orderDiscount", "O desconto do pedido não pode ser negativo, tem 2 casas e não passa do total das linhas.");
        }

        return net - input.OrderDiscount <= 0 ? Field("lines", "O total do pedido pago fora precisa ser maior que zero.") : null;
    }

    /// <summary>CA 7: o preço praticado na linha; o de tabela (o que o resolvedor daria, sem sobrescrever) e o mínimo do momento ao lado.</summary>
    private async Task<Result<List<SalesOrderLine>>> ExternalLinesAsync(Guid orderId, ExternallyPaidOrderImport input, CancellationToken ct)
    {
        var byId = (await products.FindManyAsync(input.Lines.Select(l => l.ProductId).Distinct().ToList(), ct)).ToDictionary(p => p.ProductId);
        if (input.Lines.FirstOrDefault(l => !byId.TryGetValue(l.ProductId, out var p) || !p.IsActive) is { } unknown)
        {
            return Field("lines", "Produto não encontrado ou inativo: " + unknown.ProductId + ".");
        }

        var channel = input.SaleChannel == SaleChannel.Marketplace ? SalesChannel.Marketplace : SalesChannel.Online;
        var listed = await resolver.ResolveAsync(byId.Keys.ToList(), new PriceContext(channel, input.CustomerId), ct);
        var lines = input.Lines.Select((l, i) =>
        {
            var product = byId[l.ProductId];
            var resolved = listed.TryGetValue(product.ProductId, out var r) ? r : null;
            var line = SalesOrderLine.Create(orderId, i + 1, product.ProductId, product.ItemId, Cut(product.Description, 200)!, Cut(product.UnitCode, 10)!, l.Quantity, l.UnitPrice, l.Discount,
                resolved?.PriceListVersion ?? 0, resolved?.PriceListId, resolved is null ? null : ListName(resolved));
            line.ListPrice = resolved is null ? null : SaleRules.Money(resolved.Price);
            return line;
        }).ToList();
        await ApplyMinimumsAsync(lines, ct);
        return lines;
    }

    private sealed record ExternalExisting(Guid Id, string? ExternalHash, string? ExternalSource, SalesOrderStatus Status, DateTimeOffset? HoldUntil);

    /// <summary>O pedido que já tem esta chave (de qualquer forma de entrada), ou nulo.</summary>
    private Task<ExternalExisting?> ExternalExistingAsync(SalesOrderOrigin origin, string key, CancellationToken ct) =>
        db.SalesOrders.AsNoTracking().Where(o => o.Origin == origin && o.SourceAppId == null && o.ExternalId == key)
            .Select(o => new ExternalExisting(o.Id, o.ExternalHash, o.ExternalSource, o.Status, o.HoldUntil)).FirstOrDefaultAsync(ct);

    /// <summary>CA 12 e 14: a reentrega devolve o existente (<c>Replayed</c>); com linhas ou valores diferentes, também, com a marca de divergência e sem editar.</summary>
    private async Task<Result<ExternallyPaidOrderImported>> ExternalReplayOfAsync(ExternalExisting existing, string hash, CancellationToken ct) =>
        existing.ExternalSource is null
            ? Error.Conflict("external_id_conflict", "Esta chave externa já é de outro pedido.")
            : await ExternalViewAsync(existing.Id, ExternallyPaidOrderOutcome.Replayed, existing.ExternalHash != hash, ct);

    private async Task<Result<ExternallyPaidOrderImported>> ExternalViewAsync(Guid id, ExternallyPaidOrderOutcome outcome, bool diverged, CancellationToken ct)
    {
        var order = await db.SalesOrders.AsNoTracking().FirstAsync(o => o.Id == id, ct);
        return Imported(order, outcome, diverged);
    }

    private static ExternallyPaidOrderImported Imported(SalesOrder order, ExternallyPaidOrderOutcome outcome, bool diverged) =>
        new(outcome, order.Id, order.Number, order.Status, order.Status is SalesOrderStatus.Open or SalesOrderStatus.Cancelled ? null : order.SaleId,
            outcome == ExternallyPaidOrderOutcome.Replayed, diverged, [], order.SoldWithoutStock);

    /// <summary>Hash do pedido de fora (cliente, loja, local, canal, pago, prazo, número, observação, linhas com preço praticado e descontos): a reentrega diferente vira divergência, nunca edição.</summary>
    private static string ExternalHash(ExternallyPaidOrderImport input)
    {
        var normalized = new
        {
            input.CustomerId, input.StockLocationId, input.StoreId, input.SaleChannel, OrderDiscount = SaleRules.Money(input.OrderDiscount), input.Paid,
            // Microssegundos, como o banco grava: o prazo relido do pedido dá o mesmo hash.
            HoldUntil = input.HoldUntil is { } hold ? hold.UtcTicks / 10 : (long?)null,
            Number = Plain(input.ExternalNumber, ExternalNumberMax), Note = Plain(input.Note, 500),
            // MKT-00i2: frete e modo de estoque; o endereço, o prazo e a forma de envio mudam pelo UpdateDeliveryAsync, então ficam fora (não são divergência,
            // revisão B1).
            ShippingAmount = SaleRules.Money(input.ShippingAmount), input.StockHandling,
            Lines = input.Lines.Select(l => new { l.ProductId, Quantity = SaleRules.Quantity(l.Quantity), UnitPrice = SaleRules.Money(l.UnitPrice), Discount = SaleRules.Money(l.Discount) }),
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized))));
    }

    /// <summary>Texto de fora: sem marcação HTML nem caractere de controle, aparado e cortado no tamanho da coluna; vazio vira nulo.</summary>
    public static string? Plain(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var plain = new string(MarkupPattern().Replace(text, " ").Where(c => !char.IsControl(c) && c is not ('<' or '>')).ToArray()).Trim();
        return plain.Length == 0 ? null : Cut(plain, max);
    }

    /// <summary>
    /// Revisão de segurança (item 3): grava na transação de quem chama, num savepoint (desfaz só o comando), ou numa transação própria quando não há uma.
    /// </summary>
    private sealed class ExternalScope : IAsyncDisposable
    {
        private const string Savepoint = "mkt_external_order";
        private readonly IDbContextTransaction? _owned;
        private readonly IDbContextTransaction? _outer;

        private ExternalScope(IDbContextTransaction? owned, IDbContextTransaction? outer)
        {
            _owned = owned;
            _outer = outer;
        }

        public static async Task<ExternalScope> BeginAsync(DatabaseFacade database, CancellationToken ct)
        {
            if (database.CurrentTransaction is { } current)
            {
                await current.CreateSavepointAsync(Savepoint, ct);
                return new ExternalScope(null, current);
            }

            return new ExternalScope(await database.BeginTransactionAsync(ct), null);
        }

        public Task CommitAsync(CancellationToken ct) => _owned is not null ? _owned.CommitAsync(ct) : _outer!.ReleaseSavepointAsync(Savepoint, ct);

        public Task RollbackAsync(CancellationToken ct) => _owned is not null ? _owned.RollbackAsync(ct) : _outer!.RollbackToSavepointAsync(Savepoint, ct);

        public ValueTask DisposeAsync() => _owned?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>
    /// MKT-00o CA 5: a entrega gravada do pedido pago fora (chave, fonte e conta, como no <see cref="UpdateDeliveryExternalAsync"/>). Só leitura: a máscara e o
    /// registro da leitura são de quem chama. <c>CanChange</c> repete as recusas da correção (enviado, entregue, cancelado ou fora do prazo do canal).
    /// </summary>
    public async Task<Result<ExternallyPaidDelivery>> GetDeliveryExternalAsync(SalesOrderOrigin origin, string externalKey, string externalSource, Guid? externalAccountRef,
        CancellationToken cancellationToken = default)
    {
        var key = externalKey?.Trim();
        var source = Plain(externalSource, ExternalSourceMax);
        if (string.IsNullOrEmpty(key) || key.Length > ExternalKeyMax || source is null)
        {
            return NotFound();
        }

        var order = await db.SalesOrders.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Origin == origin && o.SourceAppId == null && o.ExternalId == key && o.ExternalSource == source && o.ExternalAccountRef == externalAccountRef,
                cancellationToken);
        if (order is null)
        {
            return NotFound();
        }

        var now = clock.GetUtcNow();
        var canChange = order.Status is not (SalesOrderStatus.Shipped or SalesOrderStatus.Delivered or SalesOrderStatus.Cancelled)
            && !(order.WithoutStockMovement && order.PaidAt is { } paidAt && paidAt.AddDays(ChannelDeliveryUpdateDays) < now);
        var shipTo = order.HasShipTo
            ? new ExternallyPaidShipTo(order.ShipToName, order.ShipToZip, order.ShipToStreet, order.ShipToNumber, order.ShipToComplement, order.ShipToDistrict, order.ShipToCity,
                order.ShipToIbge, order.ShipToState, order.ShipToNotes)
            : null;
        return new ExternallyPaidDelivery(shipTo, order.ShipBy, order.ShippingMethod, order.Status, canChange);
    }

    /// <summary>
    /// MKT-00o CA 8: apaga o endereço de entrega dos pedidos pagos fora (ficam cidade e UF). A auditoria grava os valores mascarados (<c>[PersonalData]</c>) e a
    /// linha do tempo não muda (nenhum dado pessoal nela). Situação, valores, nota, título e estoque ficam como estão.
    /// </summary>
    public async Task<int> PurgeDeliveryDataExternalAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderIds);
        if (orderIds.Count == 0)
        {
            return 0;
        }

        var ids = orderIds.Distinct().ToList();
        var orders = await db.SalesOrders.Where(o => ids.Contains(o.Id) && o.ExternalSource != null
            && (o.ShipToName != null || o.ShipToZip != null || o.ShipToStreet != null || o.ShipToNumber != null || o.ShipToComplement != null || o.ShipToDistrict != null
                || o.ShipToNotes != null || o.ShipToIbge != null)).ToListAsync(cancellationToken);
        foreach (var order in orders)
        {
            order.ClearShipToAddress();
        }

        if (orders.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return orders.Count;
    }

    /// <summary>MKT-00o CA 9: clientes com pedido de outra origem ou com venda que não veio de pedido da origem dada (venda do caixa, por exemplo).</summary>
    public async Task<IReadOnlySet<Guid>> CustomersWithOtherSalesAsync(IReadOnlyCollection<Guid> customerIds, SalesOrderOrigin origin, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customerIds);
        if (customerIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = customerIds.Distinct().ToList();
        var byOrder = await db.SalesOrders.AsNoTracking().Where(o => ids.Contains(o.CustomerId) && o.Origin != origin).Select(o => o.CustomerId).Distinct().ToListAsync(cancellationToken);
        var bySale = await db.Sales.AsNoTracking()
            .Where(s => s.CustomerId != null && ids.Contains(s.CustomerId.Value) && !db.SalesOrders.Any(o => o.SaleId == s.Id && o.Origin == origin))
            .Select(s => s.CustomerId!.Value).Distinct().ToListAsync(cancellationToken);
        return byOrder.Concat(bySale).ToHashSet();
    }

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex MarkupPattern();
}
