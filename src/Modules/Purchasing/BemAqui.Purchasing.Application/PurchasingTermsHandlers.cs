using System.Globalization;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.Purchasing.Contracts;
using BemAqui.Purchasing.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Purchasing.Application;

/// <summary>
/// Condições gerais de compra no pedido (COM-10b): editáveis no rascunho que nunca foi aprovado; congeladas na primeira aprovação (a reaprovação de
/// uma correção não muda o texto); saem no PDF enviado ao fornecedor.
/// </summary>
public sealed class PurchaseOrderTermsHandler(IPurchasingDb db, IParties parties, IPaymentTerms terms, TermsTemplateService templates, IPdfCompanySource company, TimeProvider clock)
    : DocumentTermsHandler<PurchaseOrder, Guid>(templates, company)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    protected override string DocumentType => TermsDocumentTypes.PurchaseOrder;

    protected override string NotEditableMessage => "Os termos só mudam no pedido em rascunho que ainda não foi aprovado.";

    protected override async Task<PurchaseOrder?> LoadAsync(Guid key, bool tracking, CancellationToken ct) =>
        await (tracking ? db.PurchaseOrders : db.PurchaseOrders.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == key, ct);

    protected override bool IsEditable(PurchaseOrder doc) => doc.Status == PurchaseOrderStatus.Draft && doc.ApprovedAt is null;

    /// <summary>MKT-00o (revisão 2): o texto congelado e o PDF levam o dado inteiro; a prévia e a aba mascaram o comprador do canal para quem não tem a ação.</summary>
    protected override Task<IReadOnlyDictionary<string, string?>> ValuesAsync(PurchaseOrder doc, CancellationToken ct) => ValuesAsync(doc, display: false, ct);

    protected override Task<IReadOnlyDictionary<string, string?>> DisplayValuesAsync(PurchaseOrder doc, CancellationToken ct) => ValuesAsync(doc, display: true, ct);

    private async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(PurchaseOrder doc, bool display, CancellationToken ct)
    {
        var party = (display ? await parties.FindAsync(doc.PartyId, ct) : await parties.FindUnmaskedAsync(doc.PartyId, ct));
        var term = await terms.FindAsync(doc.PaymentTermId, ct);
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["fornecedor"] = party?.LegalName,
            ["cnpj"] = party?.Document is { Length: > 0 } d ? (d.Contains('•', StringComparison.Ordinal) ? d : BrazilianDocuments.Format(d)) : null,
            ["pedido"] = doc.Number,
            ["valor"] = doc.Total > 0 ? doc.Total.ToString("C2", PtBr) : null,
            ["condicao_pagamento"] = term?.Name,
            ["entrega_prevista"] = doc.ExpectedDate.ToString("dd/MM/yyyy", PtBr),
        };
    }

    protected override async Task SaveAsync(PurchaseOrder doc, uint version, CancellationToken ct)
    {
        db.Entry(doc).Property(o => o.Version).OriginalValue = version;
        doc.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    protected override Error NotFound() => PurchaseOrderService.NotFound();

    protected override Error Stale() => Error.Conflict("concurrency_conflict", "O pedido mudou desde que você abriu. Recarregue.");
}

/// <summary>
/// Condições da cotação (COM-10b): o mesmo texto para todos os fornecedores (sem campo de fornecedor); editáveis na cotação aberta até a primeira
/// resposta e congeladas nela (quem respondeu cotou sob aquelas condições) ou no primeiro pedido de cotação em PDF (revisão de segurança M2: o
/// fornecedor que recebeu o PDF e o sistema ficam com o mesmo texto); saem no pedido de cotação de cada fornecedor.
/// </summary>
public sealed class RfqTermsHandler(IPurchasingDb db, TermsTemplateService templates, IPdfCompanySource company, TimeProvider clock)
    : DocumentTermsHandler<Rfq, Guid>(templates, company)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    protected override string DocumentType => TermsDocumentTypes.Rfq;

    protected override string NotEditableMessage => "Os termos só mudam na cotação aberta, antes do primeiro pedido de cotação em PDF e da primeira resposta de fornecedor.";

    protected override async Task<Rfq?> LoadAsync(Guid key, bool tracking, CancellationToken ct) =>
        await (tracking ? db.Rfqs : db.Rfqs.AsNoTracking()).FirstOrDefaultAsync(r => r.Id == key, ct);

    protected override bool IsEditable(Rfq doc) => doc.Status == RfqStatus.Open;

    protected override async Task<bool> IsEditableAsync(Rfq doc, CancellationToken ct) => !await db.RfqSuppliers.AnyAsync(s => s.RfqId == doc.Id && s.Responded, ct);

    protected override Task<IReadOnlyDictionary<string, string?>> ValuesAsync(Rfq doc, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["cotacao"] = doc.Number,
            ["data_cotacao"] = BusinessTime.ToBusiness(doc.CreatedAt).ToString("dd/MM/yyyy", PtBr),
        });

    protected override async Task SaveAsync(Rfq doc, uint version, CancellationToken ct)
    {
        db.Entry(doc).Property(r => r.Version).OriginalValue = version;
        doc.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    protected override Error NotFound() => RfqService.NotFound();

    protected override Error Stale() => Error.Conflict("concurrency_conflict", "A cotação mudou desde que você abriu. Recarregue.");
}
