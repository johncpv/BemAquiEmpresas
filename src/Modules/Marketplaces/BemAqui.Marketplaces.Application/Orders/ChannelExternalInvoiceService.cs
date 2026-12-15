using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Results;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Seção <c>Marketplaces:ExternalInvoice</c> (MKT-00p3 CA 19): a tolerância entre o total da nota de fora e o total do pedido.</summary>
public sealed class ExternalInvoiceOptions
{
    public const string Section = "Marketplaces:ExternalInvoice";

    /// <summary>Diferença de valor aceita sem confirmação (em reais). Padrão: R$ 0,01 (só arredondamento).</summary>
    public decimal TotalTolerance { get; set; } = 0.01m;
}

/// <summary>"Enviar o XML da nota": o arquivo, a confirmação da diferença e o motivo (troca do XML ou diferença com o pedido).</summary>
public sealed record ChannelExternalInvoiceInput(string FileName, byte[] Content, bool Confirm, string? Reason);

/// <summary>
/// MKT-00p3 (U-8, CA 17 a 21): o XML da nota emitida por fora pelo lojista. O arquivo é <b>entrada não confiável</b>: passa primeiro pela triagem do anexo (tipo pelo
/// conteúdo, antivírus, teto, dono), depois pela leitura conferida do Fiscal (<see cref="IOutsideInvoiceReader"/>: sem DTD, esquema, protocolo 100 ou 150, chave,
/// produção, emitente igual à empresa, assinatura) e, por fim, pela conferência com o pedido (destinatário, valor e quantidades). Diferença não encaminha: pede a
/// confirmação com motivo de quem tem <c>fiscal.create</c>. Aceito, o XML vira anexo do pedido (dado pessoal, leitura auditada, eliminado com o dado do comprador),
/// o espelho grava a chave, os tributos e quem enviou, e a entrega entra na fila (<c>orders.invoice</c>), como a nota do sistema. Nada do conteúdo vai a mensagem
/// ou log. O mesmo XML (hash) não é encaminhado de novo; nota do sistema no pedido recusa o XML de fora, e o XML de fora recusa a emissão do sistema.
/// </summary>
public sealed class ChannelExternalInvoiceService(
    IMarketplacesDb db, IOutsideInvoiceReader reader, IOutgoingInvoices invoices, ISalesOrderLookup salesOrders, AttachmentService attachments, ConnectorResolver connectors,
    ISyncQueue queue, IPermissionChecker permissions, ICurrentUser currentUser, TenantContextHolder tenant, IOptions<ExternalInvoiceOptions> options, TimeProvider clock)
{
    /// <summary>Dono do anexo: lido só pela fila (auditado) e pela exportação do titular; gravado só por esta rota.</summary>
    public const string AttachmentOwner = "ChannelExternalInvoice";

    public const string PurgedMarker = "XML da nota de fora eliminado com o dado do comprador";
    public const string ReplacedMarker = "XML da nota de fora substituído";

    public const string CancelledRefusal = "O pedido foi cancelado ou devolvido no canal: a nota não é enviada.";
    public const string ChannelFulfillmentRefusal = "Pedido despachado pelo centro do canal: a nota é do canal.";
    public const string NotImportedRefusal = "O pedido ainda não virou pedido de venda.";
    public const string SalesCancelledRefusal = "O pedido de venda foi cancelado: a nota não é enviada.";
    public const string SystemInvoiceRefusal = "Este pedido já tem nota emitida pelo sistema: o XML de fora não é aceito. Cancele a nota do sistema antes, se for o caso.";
    public const string PurgedRefusal = "O dado do comprador deste pedido já foi eliminado: o XML da nota não é mais aceito.";
    public const string OtherOrderRefusal = "Esta nota já foi enviada em outro pedido.";
    public const string DiffersMessage = "A nota não confere com o pedido. Confira as diferenças; para encaminhar mesmo assim, confirme com o motivo.";
    public const string ConfirmForbidden = "Só quem pode emitir notas no Fiscal confirma uma nota diferente do pedido. Corrija a nota e envie de novo.";

    private bool FiscalReleased => tenant.Resolved?.IsReleased(ChannelInvoiceService.FiscalModule) == true;

    public async Task<Result<bool>> SubmitAsync(Guid channelOrderId, ChannelExternalInvoiceInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var order = await db.ChannelOrders.Include(o => o.Lines).Include(o => o.Pendings).FirstOrDefaultAsync(o => o.Id == channelOrderId, cancellationToken);
        if (order is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Pedido do canal não encontrado.");
        }

        if (!connectors.IsChannelReleased(order.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        // CA 19: marketplaces.edit (na rota) e fiscal.create quando o módulo fiscal está liberado.
        var canIssue = FiscalReleased && await permissions.HasPermissionAsync(ChannelInvoiceService.FiscalModule, StandardActions.Create, cancellationToken);
        if (FiscalReleased && !canIssue)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Você precisa da permissão de emitir notas no Fiscal para enviar o XML da nota.");
        }

        if (await OrderRefusalAsync(order, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (input.Content.Length == 0 || input.Content.Length > IOutsideInvoiceReader.MaxBytes)
        {
            return Refused("external_invoice_size", "O arquivo precisa ter até 2 MB e não pode estar vazio.");
        }

        // 1. Triagem do anexo antes de qualquer leitura (tipo pelo conteúdo, antivírus com falha fechada, teto, permissão de gravar do dono).
        var screened = await attachments.ScreenCheckedAsync(AttachmentOwner, input.FileName, input.Content, cancellationToken);
        if (screened.IsFailure)
        {
            return screened.Error!;
        }

        if (order.IsSameExternalInvoice(screened.Value.Sha256))
        {
            return true; // o mesmo XML já é o deste pedido: nada muda e nada vai de novo ao canal.
        }

        // 2. A leitura conferida do Fiscal (CA 18).
        var read = await reader.ReadAsync(input.Content, cancellationToken);
        if (read.IsFailure)
        {
            return read.Error!;
        }

        var nfe = read.Value;
        if (await db.ChannelOrders.AsNoTracking().AnyAsync(o => o.Id != order.Id && o.InvoiceAccessKey == nfe.AccessKey, cancellationToken))
        {
            return Refused("external_invoice_other_order", OtherOrderRefusal);
        }

        // 3. Conferência com o pedido (CA 19): diferença não encaminha sem a confirmação com motivo de quem emite notas.
        var differences = Differences(order, nfe, options.Value.TotalTolerance);
        var reason = input.Reason?.Trim();
        if (differences.Count > 0)
        {
            if (!input.Confirm)
            {
                return Error.Validation("external_invoice_differs", DiffersMessage, new Dictionary<string, string[]> { ["differences"] = [.. differences] });
            }

            if (!canIssue)
            {
                return Error.Forbidden(Error.Codes.Forbidden, ConfirmForbidden);
            }

            if (reason is not { Length: >= ChannelOrder.ExternalInvoiceReasonMin and <= ChannelOrder.ExternalInvoiceReasonMax })
            {
                return Error.Validation("external_invoice_reason", ChannelOrder.ExternalReasonMessage, new Dictionary<string, string[]> { ["reason"] = [ChannelOrder.ExternalReasonMessage] });
            }
        }

        var deliver = connectors.ReceivesInvoice(order.Channel);
        var now = clock.GetUtcNow();
        var previousAttachment = order.ExternalInvoiceAttachmentId;
        var taxes = nfe.Taxes.Select(t => new { tax = t.Tax, amount = t.Amount }).ToList();
        var tax = ChannelResultRules.InvoiceTax([.. nfe.Taxes.Select(t => (t.Tax, t.Amount))]);
        Attachment? stored = null;
        try
        {
            stored = await attachments.StoreScreenedAsync(AttachmentOwner, order.Id, screened.Value with { FileName = "nota-" + nfe.AccessKey[^8..] + ".xml" },
                tenant.Tenant?.Id.ToString("N"), AttachmentOrigin.System, cancellationToken);
            var recorded = order.RecordExternalInvoice(new ChannelExternalInvoice(nfe.AccessKey, stored.Id, screened.Value.Sha256, JsonSerializer.Serialize(taxes), tax,
                currentUser.UserId, reason, deliver, now));
            if (recorded.IsFailure)
            {
                await attachments.DiscardUncommittedAsync(stored, CancellationToken.None);
                return recorded.Error!;
            }

            order.ResolvePendings(kind => kind is not (ChannelOrderPendingKinds.InvoiceBlocked or ChannelOrderPendingKinds.InvoiceNotSent), now);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ChannelOrder.ExternalInvoiceKeyIndex))
        {
            await attachments.DiscardUncommittedAsync(stored!, CancellationToken.None);
            return Refused("external_invoice_other_order", OtherOrderRefusal);
        }
        catch (DbUpdateConcurrencyException)
        {
            await attachments.DiscardUncommittedAsync(stored!, CancellationToken.None);
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O pedido mudou enquanto o XML era conferido. Recarregue e envie de novo.");
        }
        catch
        {
            if (stored is not null)
            {
                await attachments.DiscardUncommittedAsync(stored, CancellationToken.None);
            }

            throw;
        }

        // O XML substituído é dado pessoal sem uso: sai do storage depois do commit (a linha fica com o marcador).
        if (previousAttachment is { } previous && await attachments.RemoveContentAsync(AttachmentOwner, order.Id, previous, ReplacedMarker, CancellationToken.None))
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }

        if (deliver)
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(order.AccountId, OrderSyncKinds.Invoice, order.ExternalId, SyncRequestOrigin.Manual), cancellationToken);
            if (queued.IsFailure)
            {
                return queued.Error!;
            }
        }

        return true;
    }

    /// <summary>O XML de fora vale só no espelho vigente do pedido de venda, com o pedido vivo no canal e no ERP, sem nota do sistema.</summary>
    private async Task<Error?> OrderRefusalAsync(ChannelOrder order, CancellationToken ct)
    {
        if (order.ImportState != ChannelOrderImportState.Imported || order.SalesOrderId is not { } salesOrderId)
        {
            return Refused("external_invoice_not_imported", NotImportedRefusal);
        }

        if (order.CancelledInChannel)
        {
            return Refused("external_invoice_cancelled", CancelledRefusal);
        }

        // Revisão M1: depois da eliminação do dado do comprador, o XML (que tem nome, documento e endereço) ficaria guardado sem prazo.
        if (order.BuyerDataPurgedAt is not null)
        {
            return Refused("external_invoice_purged", PurgedRefusal);
        }

        if (order.Fulfillment != ChannelOrderFulfillment.Seller)
        {
            return Refused("external_invoice_channel_fulfillment", ChannelFulfillmentRefusal);
        }

        var current = await ChannelMirrors.Current(db, db.ChannelOrders.AsNoTracking().Where(o => o.SalesOrderId == salesOrderId)).Select(o => o.Id).FirstOrDefaultAsync(ct);
        if (current != order.Id)
        {
            return Refused("external_invoice_not_current", ChannelInvoiceService.NotCurrentRefusal);
        }

        var sales = await salesOrders.FindAsync(salesOrderId, ct);
        if (sales is null || sales.Status == SalesOrderStatus.Cancelled)
        {
            return Refused("external_invoice_sales_cancelled", SalesCancelledRefusal);
        }

        // Nota do sistema que conta (em processamento, contingência ou autorizada, inclusive a informada por fora no Vendas): o XML de fora não entra.
        if (order.HasSystemInvoice || await invoices.ForSalesOrderAsync(salesOrderId, cancellationToken: ct) is { Status: "Processing" or "ContingencyPending" or "Authorized" })
        {
            return Error.Conflict("external_invoice_system_invoice", SystemInvoiceRefusal);
        }

        return null;
    }

    /// <summary>
    /// CA 19: o que difere do pedido, em texto seguro (nunca o nome nem o documento do comprador): destinatário, total acima da tolerância e a soma das quantidades.
    /// </summary>
    public static IReadOnlyList<string> Differences(ChannelOrder order, OutsideInvoiceRead nfe, decimal tolerance)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(nfe);
        var differences = new List<string>();
        var buyer = Digits(order.BuyerDocument);
        var recipient = Digits(nfe.RecipientDocument);
        if (buyer is null)
        {
            differences.Add("O pedido não tem o documento do comprador: não dá para conferir o destinatário da nota.");
        }
        else if (!string.Equals(buyer, recipient, StringComparison.Ordinal))
        {
            differences.Add("O destinatário da nota não é o comprador do pedido.");
        }

        if (Math.Abs(nfe.Total - order.Total) > Math.Max(0m, tolerance))
        {
            differences.Add($"O valor da nota ({Money(nfe.Total)}) é diferente do total do pedido ({Money(order.Total)}).");
        }

        // Revisão B5: com unidades por venda em alguma linha, a nota fala em unidades; sem nenhuma, na quantidade vendida.
        var expected = order.Lines.Any(l => l.UnitsPerSale is not null) ? order.Lines.Sum(l => l.Quantity * (l.UnitsPerSale ?? 1)) : order.Lines.Sum(l => l.Quantity);
        if (order.Lines.Count > 0 && nfe.ItemsQuantity != expected)
        {
            differences.Add($"A nota tem {Number(nfe.ItemsQuantity)} unidades nos itens e o pedido, {Number(expected)}.");
        }

        return differences;
    }

    private static string? Digits(string? value) => value is null ? null : new string(value.Where(char.IsAsciiDigit).ToArray()) is { Length: > 0 } d ? d : null;

    private static string Money(decimal value) => value.ToString("C2", CultureInfo.GetCultureInfo("pt-BR"));

    private static string Number(decimal value) => value.ToString("0.####", CultureInfo.GetCultureInfo("pt-BR"));

    private static Error Refused(string code, string message) => Error.Validation(code, message, new Dictionary<string, string[]> { ["file"] = [message] });
}
