using System.Security.Cryptography;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Fiscal.Application.Invoices;

/// <summary>
/// MKT-00p: a emissão em conjunto das notas de pedidos de venda (genérica: nada de canal). A prévia não emite nada: acha (ou cria) o rascunho de cada pedido e
/// confere as pré-condições da FIS-03a com o cálculo de agora. A execução chama o mesmo <see cref="OutgoingInvoiceService.IssueAsync"/> da tela da nota, uma a
/// uma, com a versão do rascunho que a tela abriu: a falha de uma não impede as outras; a que já saiu não sai de novo (a versão mudou); emissor ou SEFAZ sem
/// resposta param o conjunto e as restantes ficam como "não tentadas" (a sem resposta segue a regra da FIS-03a, nunca vira chave nova).
/// </summary>
public sealed partial class SalesOrderInvoicing(
    IFiscalDb db, OutgoingInvoiceService invoices, ISalesOrderLookup orders, AttachmentService attachments, IFileStorage storage, ILogger<SalesOrderInvoicing> logger)
    : ISalesOrderInvoicing
{
    /// <summary>Pré-condições que não são do pedido: sem elas, nenhuma nota do conjunto sai (a emissão para).</summary>
    public static readonly IReadOnlySet<string> Systemic = new HashSet<string>(StringComparer.Ordinal) { "integration", "settings", "certificate" };

    /// <summary>Teto do XML lido para a entrega (a NF-e autorizada fica bem abaixo disso).</summary>
    public const int MaxXmlBytes = 2 * 1024 * 1024;

    public async Task<SalesInvoicePreview> PreviewAsync(IReadOnlyList<Guid> salesOrderIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(salesOrderIds);
        var items = new List<SalesInvoicePreviewItem>();
        string? stop = null;
        foreach (var orderId in salesOrderIds.Distinct().Take(ISalesOrderInvoicing.MaxBatch))
        {
            try
            {
                var (item, systemic) = await PreviewOneAsync(orderId, cancellationToken);
                items.Add(item);
                stop ??= systemic;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Revisão: um pedido com erro não derruba a prévia do conjunto; só ele fica de fora, com o motivo genérico (nada do erro vai à tela).
                LogPreviewFailed(logger, ex, orderId);
                db.ChangeTracker.Clear();
                items.Add(Refused(orderId, null, null, 0, 0m, "Não foi possível conferir a nota deste pedido. Tente de novo.", null, null));
            }
        }

        var ready = items.Where(i => i.Ok).ToList();
        return new SalesInvoicePreview(items, stop is null ? ready.Count : 0, stop is null ? ready.Sum(i => i.Total) : 0m, stop is not null, stop);
    }

    private async Task<(SalesInvoicePreviewItem Item, string? Systemic)> PreviewOneAsync(Guid orderId, CancellationToken ct)
    {
        var order = await orders.FindAsync(orderId, ct);
        if (order is null)
        {
            return (Refused(orderId, null, null, 0, 0m, "Pedido não encontrado.", null, null), null);
        }

        if (order.Status == SalesOrderStatus.Cancelled)
        {
            return (Refused(orderId, order.Number, null, 0, 0m, SaleInvoiceRules.OrderCancelledMessage, null, null), null);
        }

        if (order.SaleId is not { } saleId)
        {
            return (Refused(orderId, order.Number, null, 0, 0m, "O pedido ainda não foi pago: a nota nasce da venda.", null, null), null);
        }

        var current = await db.OutgoingInvoices.AsNoTracking().Where(i => i.SaleId == saleId && i.DiscardedAt == null && !OutgoingInvoice.InactiveStatuses.Contains(i.Status))
            .OrderByDescending(i => i.CreatedAt).FirstOrDefaultAsync(ct);
        if (current is null)
        {
            // O rascunho nasce do pedido pago (VND-02b-2 CA 1); o que não nasceu sozinho (venda despachada pelo centro do canal) nasce aqui, sem emitir.
            var created = await invoices.CreateForSaleAsync(orderId, notify: false, ct);
            if (created.IsFailure)
            {
                return (Refused(orderId, order.Number, null, 0, 0m, created.Error!.Message, null, null), null);
            }

            current = await db.OutgoingInvoices.AsNoTracking().FirstAsync(i => i.Id == created.Value, ct);
        }

        if (!current.IsEditableDraft)
        {
            var text = current.Status switch
            {
                OutgoingInvoiceStatus.Authorized => "A nota do pedido já foi emitida.",
                OutgoingInvoiceStatus.Rejected => "A nota foi rejeitada: corrija e emita de novo na nota.",
                _ => "A nota do pedido está em processamento.",
            };
            return (Refused(orderId, order.Number, current.Id, current.Version, current.TotalAmount, text, null, OutgoingInvoiceEffects.Link(current.Id)), null);
        }

        var check = await invoices.IssueCheckAsync(current.Id, ct);
        if (check.IsFailure)
        {
            return (Refused(orderId, order.Number, current.Id, current.Version, current.TotalAmount, check.Error!.Message, null, null), null);
        }

        var failed = check.Value.Preconditions.Where(p => !p.Ok).ToList();
        var systemic = failed.FirstOrDefault(p => Systemic.Contains(p.Key));
        var first = failed.FirstOrDefault(p => !Systemic.Contains(p.Key)) ?? systemic;
        return first is null
            ? (new SalesInvoicePreviewItem(orderId, order.Number, current.Id, check.Value.Version, check.Value.TotalAmount, true, null, null, null, false), null)
            : (Refused(orderId, order.Number, current.Id, check.Value.Version, check.Value.TotalAmount, first.Text, ActionFor(first.Key), first.Link, first.Key == "difal"),
                systemic?.Text);
    }

    /// <summary>A ação que resolve o motivo (o texto do botão); o link vem da pré-condição.</summary>
    public static string? ActionFor(string key) => key switch
    {
        "recipientDocument" or "recipientAddress" => "Completar o cadastro do comprador",
        "rules" => "Cadastrar a regra fiscal do item",
        "difal" => "Emitir por fora e informar a nota",
        "order" => "Separar o pedido",
        "intermediary" => "Informar o intermediador na conta do canal",
        OutgoingInvoiceService.ChannelKey => "Trocar o produto genérico pelo real",
        "integration" or "settings" or "certificate" => "Abrir a configuração fiscal",
        _ => "Abrir a nota",
    };

    private static SalesInvoicePreviewItem Refused(Guid orderId, string? number, Guid? invoiceId, uint version, decimal total, string reason, string? action, string? link,
        bool blocked = false) => new(orderId, number, invoiceId, version, total, false, reason, action, link, blocked);

    public async Task<SalesInvoiceBatchResult> IssueAsync(IReadOnlyList<SalesInvoiceIssueItem> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        var results = new List<SalesInvoiceIssueResult>();
        string? stop = null;
        foreach (var item in items.Take(ISalesOrderInvoicing.MaxBatch))
        {
            if (stop is not null)
            {
                results.Add(new SalesInvoiceIssueResult(item.SalesOrderId, item.InvoiceId, SalesInvoiceIssueOutcome.NotTried, null, "Não tentada: a emissão parou."));
                continue;
            }

            // IDOR: a nota tem de ser da venda deste pedido; senão, a mesma resposta de "não encontrada".
            var owned = await db.OutgoingInvoices.AsNoTracking().AnyAsync(i => i.Id == item.InvoiceId && i.SalesOrderId == item.SalesOrderId && i.DiscardedAt == null, cancellationToken);
            if (!owned)
            {
                results.Add(new SalesInvoiceIssueResult(item.SalesOrderId, item.InvoiceId, SalesInvoiceIssueOutcome.Failed, null, "Nota não encontrada."));
                continue;
            }

            Result<IssueResultView> issued;
            try
            {
                issued = await invoices.IssueAsync(item.InvoiceId, new OutgoingInvoiceVersionRequest(item.Version), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Revisão: o erro de uma nota não derruba o lote. A situação dela fica incerta (pode ter ido ao Emissor): o resto não é tentado e a pessoa
                // confere a nota antes de tentar de novo; a conferência de pendentes da FIS-03a resolve a que ficou em processamento.
                LogIssueFailed(logger, ex, item.InvoiceId, item.SalesOrderId);
                db.ChangeTracker.Clear();
                results.Add(new SalesInvoiceIssueResult(item.SalesOrderId, item.InvoiceId, SalesInvoiceIssueOutcome.Failed, null,
                    "Não foi possível concluir esta nota. Abra a nota e confira antes de tentar de novo."));
                stop = "A emissão parou: houve um erro inesperado numa nota.";
                continue;
            }

            if (issued.IsFailure)
            {
                var error = issued.Error!;
                if (IsSystemic(error))
                {
                    stop = "A emissão parou: o Emissor Fiscal ou a SEFAZ não respondeu. " + error.Message;
                }

                results.Add(new SalesInvoiceIssueResult(item.SalesOrderId, item.InvoiceId, SalesInvoiceIssueOutcome.Failed, null, error.Message));
                continue;
            }

            var value = issued.Value;
            var outcome = value.Status switch
            {
                OutgoingInvoiceStatus.Authorized => SalesInvoiceIssueOutcome.Authorized,
                OutgoingInvoiceStatus.Rejected or OutgoingInvoiceStatus.Denied => SalesInvoiceIssueOutcome.Rejected,
                _ => SalesInvoiceIssueOutcome.Processing,
            };
            results.Add(new SalesInvoiceIssueResult(item.SalesOrderId, item.InvoiceId, outcome, value.Invoice.Number is { } n ? $"NF-e {value.Invoice.Series}/{n}" : null, value.Message));
            if (invoices.LastOutcome == SubmissionOutcome.Uncertain)
            {
                stop = "A emissão parou: a SEFAZ não respondeu.";
            }
        }

        return new SalesInvoiceBatchResult(results, stop is not null, stop);
    }

    /// <summary>Falha que não é do pedido: emissor fora, chave recusada, limite, ou a pré-condição do emissor, da configuração ou do certificado.</summary>
    private static bool IsSystemic(Error error) =>
        error.Code is FiscalErrorCodes.Unavailable or FiscalErrorCodes.IntegrationMisconfigured or FiscalErrorCodes.RateLimited
        || (error.Code == FiscalErrorCodes.IssueBlocked && error.Data?.GetValueOrDefault("preconditions") is IEnumerable<string> keys && keys.Any(Systemic.Contains));

    public async Task<AuthorizedInvoiceXml?> AuthorizedXmlAsync(Guid salesOrderId, Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var invoice = await db.OutgoingInvoices.AsNoTracking().Where(i => i.SalesOrderId == salesOrderId && i.DiscardedAt == null)
            .OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id).FirstOrDefaultAsync(cancellationToken);
        if (invoice is null || invoice.Id != invoiceId || invoice.Status != OutgoingInvoiceStatus.Authorized || invoice.Environment != FiscalEnvironment.Production
            || invoice.IssuedOutside || invoice.AccessKey is null || invoice.XmlAttachmentId is not { } attachmentId || invoice.XmlSha256 is null)
        {
            return null;
        }

        var attachment = await attachments.FindAsync(attachmentId, cancellationToken);
        if (attachment is null || attachment.OwnerType != OutgoingInvoiceReconciler.AttachmentOwner || attachment.OwnerId != invoice.Id || attachment.ScanStatus != ScanStatus.Clean)
        {
            return null;
        }

        await using var stream = await storage.OpenReadAsync(attachment.StoragePath, cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxXmlBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        var content = buffer.ToArray();
        return string.Equals(Convert.ToHexStringLower(SHA256.HashData(content)), invoice.XmlSha256, StringComparison.Ordinal)
            ? new AuthorizedInvoiceXml(invoice.Id, invoice.AccessKey, content)
            : null;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Prévia da nota do pedido {OrderId} falhou.")]
    private static partial void LogPreviewFailed(ILogger logger, Exception exception, Guid orderId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Emissão da nota {InvoiceId} do pedido {OrderId} falhou.")]
    private static partial void LogIssueFailed(ILogger logger, Exception exception, Guid invoiceId, Guid orderId);
}
