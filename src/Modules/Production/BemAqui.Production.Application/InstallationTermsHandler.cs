using System.Globalization;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.Parties.Contracts;
using BemAqui.Production.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Production.Application;

/// <summary>
/// Termos da OS de instalação (COM-10b): editáveis na OS aberta; congelados no primeiro PDF da OS ou no início (revisão de segurança M2: o que o
/// instalador recebeu não muda), o que vier antes; saem no PDF da OS. Só a OS de
/// instalação: o id de uma OS de fabricação é 404. Sem o valor combinado (o PDF não mostra o valor do instalador, EXP-04).
/// </summary>
public sealed class InstallationTermsHandler(IProductionDb db, IParties parties, TermsTemplateService templates, IPdfCompanySource company)
    : DocumentTermsHandler<ProductionOrder, Guid>(templates, company)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    protected override string DocumentType => TermsDocumentTypes.InstallationOrder;

    protected override string NotEditableMessage => "Os termos só mudam na OS aberta, antes do primeiro PDF e do início.";

    protected override async Task<ProductionOrder?> LoadAsync(Guid key, bool tracking, CancellationToken ct) =>
        await (tracking ? db.ProductionOrders : db.ProductionOrders.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == key && o.Type == ProductionOrderType.Installation, ct);

    protected override bool IsEditable(ProductionOrder doc) => doc.Status == ProductionOrderStatus.Open;

    /// <summary>MKT-00o (revisão 2): o texto congelado e o PDF levam o dado inteiro; a prévia e a aba mascaram o comprador do canal para quem não tem a ação.</summary>
    protected override Task<IReadOnlyDictionary<string, string?>> ValuesAsync(ProductionOrder doc, CancellationToken ct) => ValuesAsync(doc, display: false, ct);

    protected override Task<IReadOnlyDictionary<string, string?>> DisplayValuesAsync(ProductionOrder doc, CancellationToken ct) => ValuesAsync(doc, display: true, ct);

    private async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(ProductionOrder doc, bool display, CancellationToken ct)
    {
        var party = doc.InstallerId is { } installer ? (display ? await parties.FindAsync(installer, ct) : await parties.FindUnmaskedAsync(installer, ct)) : null;
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["instalador"] = party?.LegalName,
            ["cnpj"] = party?.Document is { Length: > 0 } d ? (d.Contains('•', StringComparison.Ordinal) ? d : BrazilianDocuments.Format(d)) : null,
            ["os"] = doc.Number,
            ["inicio_previsto"] = doc.PlannedStart?.ToString("dd/MM/yyyy", PtBr),
            ["fim_previsto"] = doc.PlannedEnd?.ToString("dd/MM/yyyy", PtBr),
        };
    }

    protected override async Task SaveAsync(ProductionOrder doc, uint version, CancellationToken ct)
    {
        db.Entry(doc).Property(o => o.Version).OriginalValue = version;
        await db.SaveChangesAsync(ct);
    }

    protected override Error NotFound() => InstallationOrderService.NotFound();

    protected override Error Stale() => InstallationOrderService.Stale();
}
