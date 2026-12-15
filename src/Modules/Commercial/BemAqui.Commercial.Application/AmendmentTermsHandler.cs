using System.Globalization;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.Commercial.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Aditivo pela URL (COM-10b): o aditivo tem de ser do contrato da rota (IDOR: de outro contrato é 404).</summary>
public readonly record struct AmendmentKey(Guid ContractId, Guid Id);

/// <summary>
/// Termos do aditivo (COM-10b): editáveis no rascunho do aditivo de mudança; congelados na aprovação (na transação da aprovação); saem no PDF do
/// aditivo. O reajuste anual (REC-01d) já nasce aprovado e não leva termos.
/// </summary>
public sealed class AmendmentTermsHandler(ICommercialDb db, IParties parties, TermsTemplateService templates, IPdfCompanySource company)
    : DocumentTermsHandler<ContractAmendment, AmendmentKey>(templates, company)
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    protected override string DocumentType => TermsDocumentTypes.Amendment;

    protected override string NotEditableMessage => "Os termos só mudam no aditivo em rascunho.";

    protected override async Task<ContractAmendment?> LoadAsync(AmendmentKey key, bool tracking, CancellationToken ct) =>
        await (tracking ? db.ContractAmendments : db.ContractAmendments.AsNoTracking()).FirstOrDefaultAsync(a => a.Id == key.Id && a.ContractId == key.ContractId, ct);

    protected override bool IsEditable(ContractAmendment doc) => doc.Status == AmendmentStatus.Draft && doc.Kind == AmendmentKind.Change;

    /// <summary>MKT-00o (revisão 2): o texto congelado e o PDF levam o dado inteiro; a prévia e a aba mascaram o comprador do canal para quem não tem a ação.</summary>
    protected override Task<IReadOnlyDictionary<string, string?>> ValuesAsync(ContractAmendment doc, CancellationToken ct) => ValuesAsync(doc, display: false, ct);

    protected override Task<IReadOnlyDictionary<string, string?>> DisplayValuesAsync(ContractAmendment doc, CancellationToken ct) => ValuesAsync(doc, display: true, ct);

    protected override async Task<IReadOnlyList<TermsBlock>> DisplayFrozenAsync(ContractAmendment doc, IReadOnlyList<TermsBlock> blocks, CancellationToken ct)
    {
        var partyId = await db.Contracts.AsNoTracking().Where(c => c.Id == doc.ContractId).Select(c => c.PartyId).FirstAsync(ct);
        var json = TermsMarkup.Serialize(blocks);
        var shown = await parties.RedactForCallerAsync(partyId, json, ct);
        return shown == json ? blocks : TermsMarkup.Deserialize(shown);
    }

    private async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(ContractAmendment doc, bool display, CancellationToken ct)
    {
        var contract = await db.Contracts.AsNoTracking().Where(c => c.Id == doc.ContractId).Select(c => new { c.Number, c.PartyId }).FirstAsync(ct);
        var party = (display ? await parties.FindAsync(contract.PartyId, ct) : await parties.FindUnmaskedAsync(contract.PartyId, ct));
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["cliente"] = party?.LegalName,
            ["cnpj"] = party?.Document is { Length: > 0 } d ? (d.Contains('•', StringComparison.Ordinal) ? d : BrazilianDocuments.Format(d)) : null,
            ["contrato"] = contract.Number,
            ["aditivo"] = $"Aditivo {doc.Number}",
            ["variacao_valor"] = doc.ValueDelta == 0m ? null : doc.ValueDelta.ToString("C2", PtBr),
            ["variacao_prazo"] = doc.DaysDelta == 0 ? null : $"{doc.DaysDelta.ToString(PtBr)} {(Math.Abs(doc.DaysDelta) == 1 ? "dia" : "dias")}",
        };
    }

    protected override async Task SaveAsync(ContractAmendment doc, uint version, CancellationToken ct)
    {
        db.Entry(doc).Property(a => a.Version).OriginalValue = version;
        await db.SaveChangesAsync(ct);
    }

    protected override Error NotFound() => AmendmentService.NotFound();

    protected override Error Stale() => Error.Conflict("concurrency_conflict", "O aditivo mudou desde que você abriu. Recarregue.");
}
