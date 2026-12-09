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

    /// <summary>
    /// MKT-00o (revisão 2): o texto congelado na confirmação leva o dado inteiro do cliente; a prévia e a aba mostram o comprador do canal mascarado para quem
    /// não tem <c>marketplaces.view_buyer_data</c> (a máscara fica só na resposta).
    /// </summary>
    protected override async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(SalesOrder doc, CancellationToken ct) =>
        Values(doc, await parties.FindUnmaskedAsync(doc.CustomerId, ct));

    protected override async Task<IReadOnlyDictionary<string, string?>> DisplayValuesAsync(SalesOrder doc, CancellationToken ct) =>
        Values(doc, await parties.FindAsync(doc.CustomerId, ct));

    protected override async Task<IReadOnlyList<TermsBlock>> DisplayFrozenAsync(SalesOrder doc, IReadOnlyList<TermsBlock> blocks, CancellationToken ct)
    {
        var json = TermsMarkup.Serialize(blocks);
        var shown = await parties.RedactForCallerAsync(doc.CustomerId, json, ct);
        return shown == json ? blocks : TermsMarkup.Deserialize(shown);
    }

    private static Dictionary<string, string?> Values(SalesOrder doc, PartySummary? party) => new(StringComparer.Ordinal)
    {
        ["cliente"] = party?.LegalName,
        ["cnpj"] = party?.Document is { Length: > 0 } d ? (d.Contains('•', StringComparison.Ordinal) ? d : BrazilianDocuments.Format(d)) : null,
        ["pedido"] = doc.Number,
        ["valor"] = doc.Total > 0 ? doc.Total.ToString("C2", PtBr) : null,
        ["data_pedido"] = BusinessTime.ToBusiness(doc.CreatedAt).ToString("dd/MM/yyyy", PtBr),
    };

    protected override async Task SaveAsync(SalesOrder doc, uint version, CancellationToken ct)
    {
        db.Entry(doc).Property(o => o.Version).OriginalValue = version;
        doc.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    protected override Error NotFound() => SalesOrderService.NotFound();

    protected override Error Stale() => Error.Conflict("concurrency_conflict", "O pedido mudou desde que você abriu. Recarregue.");
}
