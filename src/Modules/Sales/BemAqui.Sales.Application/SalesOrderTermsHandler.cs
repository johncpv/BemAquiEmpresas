using System.Globalization;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Parties.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Sales.Application;

/// <summary>
/// Termos do pedido de venda (COM-10b): editáveis no rascunho; congelados na confirmação (na transação da confirmação). O pedido de venda ainda não
/// tem PDF: os termos ficam na aba do pedido e entram no PDF quando ele existir.
/// </summary>
public sealed class SalesOrderTermsHandler(ISalesDb db, IParties parties, TermsTemplateService templates, IPdfCompanySource company, TimeProvider clock)
    : DocumentTermsHandler<SalesOrder, Guid>(templates, company)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    protected override string DocumentType => TermsDocumentTypes.SalesOrder;

    protected override string NotEditableMessage => "Os termos só mudam no pedido em rascunho.";

    protected override async Task<SalesOrder?> LoadAsync(Guid key, bool tracking, CancellationToken ct) =>
        await (tracking ? db.SalesOrders : db.SalesOrders.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == key, ct);

    protected override bool IsEditable(SalesOrder doc) => doc.Status == SalesOrderStatus.Draft;

    protected override async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(SalesOrder doc, CancellationToken ct)
    {
        // MKT-00o (revisão A1): o resumo do contrato já vem mascarado para quem não vê o comprador do canal (prévia, termos e o texto congelado).
        var party = await parties.FindAsync(doc.CustomerId, ct);
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["cliente"] = party?.LegalName,
            ["cnpj"] = party?.Document is { Length: > 0 } d ? (party.ChannelBuyer && d.Contains('•', StringComparison.Ordinal) ? d : BrazilianDocuments.Format(d)) : null,
            ["pedido"] = doc.Number,
            ["valor"] = doc.Total > 0 ? doc.Total.ToString("C2", PtBr) : null,
            ["data_pedido"] = BusinessTime.ToBusiness(doc.CreatedAt).ToString("dd/MM/yyyy", PtBr),
        };
    }

    protected override async Task SaveAsync(SalesOrder doc, uint version, CancellationToken ct)
    {
        db.Entry(doc).Property(o => o.Version).OriginalValue = version;
        doc.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    protected override Error NotFound() => SalesOrderService.NotFound();

    protected override Error Stale() => Error.Conflict("concurrency_conflict", "O pedido mudou desde que você abriu. Recarregue.");
}
