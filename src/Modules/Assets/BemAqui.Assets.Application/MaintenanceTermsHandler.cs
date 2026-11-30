using System.Globalization;
using BemAqui.Assets.Contracts;
using BemAqui.Assets.Domain;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Assets.Application;

/// <summary>
/// Termos da OS de manutenção (COM-10b): editáveis na OS aberta; congelados no início; saem no PDF da OS. Sem o valor combinado (na OS ele só aparece
/// para quem vê custo, e o texto congelado é o mesmo para todos).
/// </summary>
public sealed class MaintenanceTermsHandler(IAssetsDb db, IParties parties, TermsTemplateService templates, IPdfCompanySource company)
    : DocumentTermsHandler<MaintenanceOrder, Guid>(templates, company)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    protected override string DocumentType => TermsDocumentTypes.MaintenanceOrder;

    protected override string NotEditableMessage => "Os termos só mudam na OS aberta, antes de iniciar.";

    protected override async Task<MaintenanceOrder?> LoadAsync(Guid key, bool tracking, CancellationToken ct) =>
        await (tracking ? db.MaintenanceOrders : db.MaintenanceOrders.AsNoTracking()).FirstOrDefaultAsync(o => o.Id == key, ct);

    protected override bool IsEditable(MaintenanceOrder doc) => doc.Status == MaintenanceOrderStatus.Open;

    protected override async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(MaintenanceOrder doc, CancellationToken ct)
    {
        var party = doc.SupplierPartyId is { } supplier ? await parties.FindAsync(supplier, ct) : null;
        var asset = await db.Assets.AsNoTracking().Where(a => a.Id == doc.AssetId).Select(a => new { a.Tag, a.Name }).FirstOrDefaultAsync(ct);
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["prestador"] = party?.LegalName,
            ["cnpj"] = party?.Document is { Length: > 0 } d ? BrazilianDocuments.Format(d) : null,
            ["os"] = doc.Number,
            ["bem"] = asset is null ? null : $"{asset.Tag} · {asset.Name}",
            ["data_agendada"] = doc.ScheduledOn.ToString("dd/MM/yyyy", PtBr),
        };
    }

    protected override async Task SaveAsync(MaintenanceOrder doc, uint version, CancellationToken ct)
    {
        db.Entry(doc).Property(o => o.Version).OriginalValue = version;
        await db.SaveChangesAsync(ct);
    }

    protected override Error NotFound() => Error.NotFound(MaintenanceService.OrderNotFoundCode, "OS de manutenção não encontrada.");

    protected override Error Stale() => Error.Conflict("concurrency_conflict", "A OS mudou desde que você abriu. Recarregue.");
}
