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

    /// <summary>Próximo passo: o pedido pago fora ainda aberto espera o pagamento lá (nada de "Gerar cobrança"); pago, "Separar", como os outros.</summary>
    public static SalesOrderNextStep NextStepOf(SalesOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return order.IsExternallyPaid && order.Status == SalesOrderStatus.Open ? SalesOrderNextStep.AwaitPayment : NextStep(order.Status);
    }

    /// <summary>Importa o pedido pago fora (CA 5 a 17): valida, devolve o existente na reentrega, reserva e, pago, vira venda; tudo numa transação do Vendas.</summary>
    public async Task<Result<ExternallyPaidOrderImported>> ImportExternalAsync(ExternallyPaidOrderImport input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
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

        var hash = ExternalHash(input);
        if (await ExternalReplayAsync(input.Origin, key, hash, cancellationToken) is { } replay)
        {
            return replay;
        }

        if (await CustomerErrorAsync(input.CustomerId, cancellationToken) is { } customerError)
        {
            return customerError;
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
        PaymentMethodInfo? method = null;
        if (input.Paid)
        {
            // Fora da transação do pedido: a primeira vez cria a forma de sistema (corrida entre duas primeiras vendas é resolvida lá).
            var ensured = await paidExternallyMethod.EnsureAsync(cancellationToken);
            if (ensured.IsFailure)
            {
                return ensured.Error!;
            }

            method = ensured.Value;
        }

        var actor = new SalesOrderActor(input.Origin, null);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var order = SalesOrder.ImportExternal(id, await numbers.NextAsync(SalesOrderRules.DocType, cancellationToken), input.Origin, key, hash, source, input.ExternalAccountRef, number,
            input.SaleChannel, BelowLines(lines, SaleRules.Money(input.OrderDiscount)).Count > 0, input.CustomerId, input.StoreId, location.Value, note, input.Paid, input.HoldUntil, now);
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
            // CA 12: dois envios ao mesmo tempo; o outro gravou primeiro (o índice único de hoje decide).
            await transaction.RollbackAsync(cancellationToken);
            Forget(order, lines);
            return await ExternalReplayAsync(input.Origin, key, hash, cancellationToken) is { } again
                ? again
                : Error.Conflict("external_id_conflict", "Esta chave externa já é de outro pedido.");
        }

        // CA 11: a reserva de hoje (tudo ou nada, kit pelos componentes); faltou saldo, nada fica gravado e a falta volta como resultado.
        var shortages = await ExternalReserveAsync(order, lines, cancellationToken);
        if (shortages.Count > 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            Forget(order, lines);
            return new ExternallyPaidOrderImported(ExternallyPaidOrderOutcome.StockShortage, null, null, null, null, false, false, shortages);
        }

        if (method is not null)
        {
            var paid = await PayExternallyAsync(order, lines, method, actor, label, now, cancellationToken);
            if (paid is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                Forget(order, lines);
                return paid;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Imported(order, ExternallyPaidOrderOutcome.Imported, diverged: false);
    }

    /// <summary>CA 6: o pedido aberto foi pago lá: vira venda uma vez só (a trava do pedido põe em fila a segunda chamada, que devolve o mesmo).</summary>
    public async Task<Result<ExternallyPaidOrderImported>> MarkPaidExternalAsync(SalesOrderOrigin origin, string externalKey, string actorLabel, CancellationToken cancellationToken = default)
    {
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

        var ensured = await paidExternallyMethod.EnsureAsync(cancellationToken);
        if (ensured.IsFailure)
        {
            return ensured.Error!;
        }

        var label = Plain(actorLabel, 120);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockOrderAsync(found.Id, cancellationToken);
        var order = await db.SalesOrders.FirstAsync(o => o.Id == found.Id, cancellationToken);
        if (order.Status != SalesOrderStatus.Open)
        {
            await transaction.RollbackAsync(cancellationToken);
            return order.Status == SalesOrderStatus.Cancelled
                ? Error.Conflict(TransitionCode, SalesOrderRules.TransitionMessage(order.Status, SalesOrderAction.Pay))
                : await ExternalViewAsync(order.Id, ExternallyPaidOrderOutcome.Replayed, false, cancellationToken);
        }

        var now = clock.GetUtcNow();
        var lines = await db.SalesOrderLines.Where(l => l.OrderId == order.Id).OrderBy(l => l.LineNumber).ToListAsync(cancellationToken);
        if (await PayExternallyAsync(order, lines, ensured.Value, new SalesOrderActor(origin, null), label, now, cancellationToken) is { } error)
        {
            await transaction.RollbackAsync(cancellationToken);
            return error;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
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
        var from = order.Status;
        order.Pay(SalesOrderPaymentKind.PaidExternally, now);
        var ingested = await sales.IngestAsync(new SaleIngestionRequest(order.SaleId!.Value, order.SaleChannel ?? SaleChannel.Online, order.Number, SalesOrderRules.SourceType, order.Id, now,
            SaleLines(order, lines), [new SalePaymentInput(Guid.CreateVersion7(), method.Id, order.Total, SalePaymentStatus.Captured, PaymentIntegration.Manual)],
            StoreId: order.StoreId, StockLocationId: order.StockLocationId, CustomerId: order.CustomerId, SellerUserId: null), ct);
        if (ingested.IsFailure)
        {
            return ingested.Error!;
        }

        await reservations.SetExpiryAsync(SalesOrderRules.SourceType, order.Id, null, ct);
        Record(order, from, "pay", actor, "Pago no canal", now, label);
        events.Publish(new OrderPaid(order.Id, order.Number, order.Origin, null, null, order.Status, order.Total, now, order.SaleId!.Value));
        return null;
    }


    private async Task<List<ExternallyPaidStockShortage>> ExternalReserveAsync(SalesOrder order, IReadOnlyList<SalesOrderLine> lines, CancellationToken ct)
    {
        var kitOf = await kits.ForItemsAsync(lines.Select(l => l.ItemId).Distinct().ToList(), ct);
        var demand = lines.SelectMany(l => kitOf.TryGetValue(l.ItemId, out var kit) ? KitStock.Explode(l.Quantity, kit.Components) : [(l.ItemId, l.Quantity)]).ToList();
        var outcome = await reservations.ReserveAsync(new SourceReservationRequest(SalesOrderRules.SourceType, order.Id, order.StockLocationId,
            demand.GroupBy(d => d.Item1).Select(g => new SourceReservationLine(g.Key, g.Sum(d => d.Item2))).ToList(), order.HoldUntil, "Pedido " + order.Number), ct);
        return outcome.Shortages.Select(s => new ExternallyPaidStockShortage(s.ItemId, s.Requested, s.Available)).ToList();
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
        if (string.IsNullOrEmpty(key) || key.Length > ExternalKeyMax)
        {
            return Field("externalKey", $"A chave externa é obrigatória e tem até {ExternalKeyMax} caracteres.");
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

            if (line.UnitPrice < 0 || SaleRules.Money(line.UnitPrice) != line.UnitPrice || line.Discount < 0 || SaleRules.Money(line.Discount) != line.Discount)
            {
                return Field("lines", "Preço e desconto de cada linha não podem ser negativos e têm 2 casas decimais.");
            }

            if (line.Discount > SaleRules.Money(line.Quantity * line.UnitPrice))
            {
                return Field("lines", "O desconto de uma linha passa do valor dela.");
            }
        }

        var net = input.Lines.Sum(l => SaleRules.Money(l.Quantity * l.UnitPrice) - l.Discount);
        return input.OrderDiscount < 0 || SaleRules.Money(input.OrderDiscount) != input.OrderDiscount || input.OrderDiscount > net
            ? Field("orderDiscount", "O desconto do pedido não pode ser negativo, tem 2 casas e não passa do total das linhas.")
            : null;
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

    /// <summary>CA 12 e 14: a reentrega devolve o existente (<c>Replayed</c>); com linhas ou valores diferentes, também, com a marca de divergência e sem editar.</summary>
    private async Task<Result<ExternallyPaidOrderImported>?> ExternalReplayAsync(SalesOrderOrigin origin, string key, string hash, CancellationToken ct)
    {
        var existing = await db.SalesOrders.AsNoTracking().Where(o => o.Origin == origin && o.SourceAppId == null && o.ExternalId == key)
            .Select(o => new { o.Id, o.ExternalHash, o.ExternalSource }).FirstOrDefaultAsync(ct);
        if (existing is null)
        {
            return null;
        }

        return existing.ExternalSource is null
            ? Error.Conflict("external_id_conflict", "Esta chave externa já é de outro pedido.")
            : await ExternalViewAsync(existing.Id, ExternallyPaidOrderOutcome.Replayed, existing.ExternalHash != hash, ct);
    }

    private async Task<Result<ExternallyPaidOrderImported>> ExternalViewAsync(Guid id, ExternallyPaidOrderOutcome outcome, bool diverged, CancellationToken ct)
    {
        var order = await db.SalesOrders.AsNoTracking().FirstAsync(o => o.Id == id, ct);
        return Imported(order, outcome, diverged);
    }

    private static ExternallyPaidOrderImported Imported(SalesOrder order, ExternallyPaidOrderOutcome outcome, bool diverged) =>
        new(outcome, order.Id, order.Number, order.Status, order.Status is SalesOrderStatus.Open or SalesOrderStatus.Cancelled ? null : order.SaleId,
            outcome == ExternallyPaidOrderOutcome.Replayed, diverged, []);

    /// <summary>Hash do pedido de fora (cliente, local, linhas com preço praticado e descontos): a reentrega diferente vira divergência, nunca edição.</summary>
    private static string ExternalHash(ExternallyPaidOrderImport input)
    {
        var normalized = new
        {
            input.CustomerId, input.StockLocationId, input.SaleChannel, OrderDiscount = SaleRules.Money(input.OrderDiscount),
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

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex MarkupPattern();
}
