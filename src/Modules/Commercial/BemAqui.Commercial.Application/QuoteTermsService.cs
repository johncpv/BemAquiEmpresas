using System.Globalization;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.Commercial.Domain;
using BemAqui.Identity.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Um dos dois textos do orçamento (COM-10a CA 12): <c>quote</c> = termos do orçamento; <c>contract</c> = cláusulas do contrato.</summary>
public sealed record QuoteTermsSection(
    string Kind, string Section, Guid? TemplateId, string? TemplateName, int? TemplateRevision, string? Text, IReadOnlyList<TermsBlock> Blocks, IReadOnlyList<string> MissingFields,
    bool Frozen, IReadOnlyList<TermsTemplateOption> Options);

/// <summary>Aba "Termos" do orçamento: os dois textos com a prévia montada com os dados reais, os campos e se dá para editar.</summary>
public sealed record QuoteTermsView(QuoteTermsSection Quote, QuoteTermsSection Contract, IReadOnlyList<TermsFieldView> Fields, bool Editable, uint Version);

/// <summary>
/// Trocar o modelo ou salvar o texto (CA 12). <see cref="TemplateId"/> diferente do atual: copia o texto do modelo quando <see cref="Text"/> é nulo.
/// Mesmo modelo: grava <see cref="Text"/>. Sem modelo e sem texto: o documento fica sem termos.
/// </summary>
public sealed record QuoteTermsInput(string Kind, Guid? TemplateId, string? Text, uint Version);

public sealed record QuoteTermsPreviewInput(string Kind, string? Text);

/// <summary>
/// Termos e cláusulas no orçamento (COM-10a): o modelo vem do <see cref="TermsTemplateService"/> (BuildingBlocks), o texto é a cópia do orçamento, os
/// valores dos campos saem dos dados do orçamento e o texto é congelado na aprovação (<see cref="FreezeAsync"/>).
/// </summary>
public sealed class QuoteTermsService(ICommercialDb db, QuoteService quotes, TermsTemplateService templates, IParties parties, ICompanyIdentity company)
{
    public const string QuoteKind = "quote";
    public const string ContractKind = "contract";

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    public async Task<Result<QuoteTermsView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(q => q.Id == id, cancellationToken);
        return quote is null ? QuoteService.NotFound() : await ViewAsync(quote, cancellationToken);
    }

    public async Task<Result<QuoteTermsView>> UpdateAsync(Guid id, QuoteTermsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Type(input.Kind) is not { } type)
        {
            return QuoteService.Invalid("kind", "Escolha os termos do orçamento ou as cláusulas do contrato.");
        }

        var editable = await quotes.EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        var isQuote = type.Code == TermsDocumentTypes.Quote;
        var currentTemplate = isQuote ? quote.TermsTemplateId : quote.ContractTermsTemplateId;
        var revision = isQuote ? quote.TermsTemplateRevision : quote.ContractTermsTemplateRevision;
        var text = input.Text;
        if (input.TemplateId is { } templateId && templateId != currentTemplate)
        {
            // CA 18: modelo do tenant, ativo e do mesmo tipo; o texto é copiado (o modelo pode mudar depois sem mexer no orçamento).
            if (await templates.FindForDocumentAsync(templateId, type.Code, cancellationToken) is not { } template)
            {
                return QuoteService.Invalid("templateId", "Escolha um modelo de termos ativo.");
            }

            revision = template.Revision;
            text ??= template.Text;
        }
        else if (input.TemplateId is null)
        {
            revision = null;
        }

        text = TermsMarkup.Normalize(text);
        if (TermsTemplateService.TextError(type, text) is { } error)
        {
            return error;
        }

        if (isQuote)
        {
            (quote.TermsTemplateId, quote.TermsTemplateRevision, quote.TermsText) = (input.TemplateId, revision, text);
        }
        else
        {
            (quote.ContractTermsTemplateId, quote.ContractTermsTemplateRevision, quote.ContractTermsText) = (input.TemplateId, revision, text);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "O orçamento mudou desde que você abriu. Recarregue.");
        }

        return await ViewAsync(quote, cancellationToken);
    }

    /// <summary>Prévia ao vivo com os dados reais do orçamento (CA 10); não grava nada.</summary>
    public async Task<Result<TermsPreview>> PreviewAsync(Guid id, QuoteTermsPreviewInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (Type(input.Kind) is not { } type)
        {
            return QuoteService.Invalid("kind", "Escolha os termos do orçamento ou as cláusulas do contrato.");
        }

        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(q => q.Id == id, cancellationToken);
        return quote is null ? QuoteService.NotFound() : TermsTemplateService.PreviewOf(type, input.Text, await ValuesAsync(quote, cancellationToken, display: true));
    }

    /// <summary>Os termos do orçamento para o PDF: os congelados (aprovado) ou montados agora; nulo sem termos (o PDF não muda).</summary>
    public async Task<IReadOnlyList<TermsBlock>?> QuoteBlocksAsync(Quote quote, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quote);
        if (quote.TermsFrozen is not null)
        {
            return TermsMarkup.Deserialize(quote.TermsFrozen) is { Count: > 0 } frozen ? frozen : null;
        }

        if (quote.TermsText is null)
        {
            return null;
        }

        var type = TermsDocumentTypes.Find(TermsDocumentTypes.Quote)!;
        return TermsMarkup.Render(quote.TermsText, type.FieldCodes, await ValuesAsync(quote, cancellationToken)).Blocks is { Count: > 0 } blocks ? blocks : null;
    }

    /// <summary>
    /// Congela na aprovação (CA 15), na transação da aprovação: os termos ficam no orçamento e as cláusulas voltam para o contrato. Sem texto, nada é
    /// lido nem gravado (CA 17, regressão da Konebras).
    /// </summary>
    public async Task<string?> FreezeAsync(Quote quote, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quote);
        if (quote.TermsText is null && quote.ContractTermsText is null)
        {
            return null;
        }

        var values = await ValuesAsync(quote, cancellationToken);
        var fields = TermsDocumentTypes.Find(TermsDocumentTypes.Quote)!.FieldCodes;
        if (quote.TermsText is not null)
        {
            quote.TermsFrozen = TermsMarkup.Serialize(TermsMarkup.Render(quote.TermsText, fields, values).Blocks);
        }

        return quote.ContractTermsText is null
            ? null
            : TermsMarkup.Serialize(TermsMarkup.Render(quote.ContractTermsText, TermsDocumentTypes.Find(TermsDocumentTypes.Contract)!.FieldCodes, values).Blocks);
    }

    /// <summary>Valores dos campos (Dev Notes): só texto; o <see cref="TermsMarkup"/> nunca relê o valor como marcação (CA 9).</summary>
    /// <remarks>
    /// MKT-00o (revisão 2): o congelamento e o PDF usam o dado inteiro do cliente; com <paramref name="display"/> (prévia e aba), o comprador do canal sai
    /// mascarado para quem não tem a ação.
    /// </remarks>
    internal async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(Quote quote, CancellationToken ct, bool display = false)
    {
        var party = display ? await parties.FindAsync(quote.PartyId, ct) : await parties.FindUnmaskedAsync(quote.PartyId, ct);
        var detail = (await quotes.GetAsync(quote.Id, ct)).Value;
        var conditions = (await quotes.ConditionsAsync(quote.Id, ct)).Value;
        var plans = await db.QuoteSubscriptions.AsNoTracking().Where(s => s.QuoteId == quote.Id).ToListAsync(ct);
        var names = detail.Items.ToDictionary(i => i.Id, i => i.Description);
        var ordered = plans.OrderBy(p => names.GetValueOrDefault(p.QuoteItemId), StringComparer.Ordinal).ToList();
        string Plan(QuoteSubscription p, string value) => ordered.Count > 1 ? $"{value} ({names.GetValueOrDefault(p.QuoteItemId)})" : value;
        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["cliente"] = party?.LegalName,
            ["cnpj"] = party?.Document is { Length: > 0 } doc ? (doc.Contains('•', StringComparison.Ordinal) ? doc : BrazilianDocuments.Format(doc)) : null,
            ["empresa"] = (await company.GetAsync(ct)).LegalName,
            ["valor"] = detail.TotalPrice > 0 ? Money(detail.TotalPrice) : null,
            ["marcos"] = conditions.Milestones.Count == 0
                ? null
                : string.Join("; ", conditions.Milestones.Select(m => $"{m.Percent.ToString("0.##", PtBr)}% ({Money(m.Amount)}) {Documents.QuoteDocumentService.When(m, detail.ExecutionKind)}")),
            ["mensalidade"] = ordered.Count == 0 ? null : string.Join("; ", ordered.Select(p => Plan(p, Money(p.MonthlyAmount)))),
            ["fidelidade"] = ordered.Count == 0 ? null : string.Join("; ", ordered.Select(p => Plan(p, p.FidelityMonths > 0 ? $"{p.FidelityMonths} meses" : "sem fidelidade"))),
            ["validade"] = quote.ValidUntil?.ToString("dd/MM/yyyy", PtBr),
            ["prazo_entrega"] = quote.DeliveryDays is { } d ? $"{d} dias corridos após a aprovação" : null,
        };
    }

    private static string Money(decimal value) => value.ToString("C2", PtBr);

    private static TermsDocumentType? Type(string? kind) => kind switch
    {
        QuoteKind => TermsDocumentTypes.Find(TermsDocumentTypes.Quote),
        ContractKind => TermsDocumentTypes.Find(TermsDocumentTypes.Contract),
        _ => null,
    };

    private async Task<QuoteTermsView> ViewAsync(Quote quote, CancellationToken ct)
    {
        var values = quote.TermsText is null && quote.ContractTermsText is null ? null : await ValuesAsync(quote, ct, display: true);
        var contractFrozen = quote.Status == QuoteStatus.Approved
            ? await parties.RedactForCallerAsync(quote.PartyId, await db.Contracts.AsNoTracking().Where(c => c.QuoteId == quote.Id).Select(c => c.Terms).FirstOrDefaultAsync(ct), ct)
            : null;
        var quoteFrozen = await parties.RedactForCallerAsync(quote.PartyId, quote.TermsFrozen, ct);
        var editable = quote.Status == QuoteStatus.Draft && quote.IsCurrent;
        var quoteSection = await SectionAsync(QuoteKind, TermsDocumentTypes.Quote, quote.TermsTemplateId, quote.TermsTemplateRevision, quote.TermsText, quoteFrozen, values, editable, ct);
        var contractSection = await SectionAsync(ContractKind, TermsDocumentTypes.Contract, quote.ContractTermsTemplateId, quote.ContractTermsTemplateRevision, quote.ContractTermsText,
            contractFrozen, values, editable, ct);
        var fields = TermsDocumentTypes.Find(TermsDocumentTypes.Quote)!.Fields.Select(f => new TermsFieldView(f.Code, f.Label, f.Example)).ToList();
        return new QuoteTermsView(quoteSection, contractSection, fields, editable, quote.Version);
    }

    private async Task<QuoteTermsSection> SectionAsync(
        string kind, string typeCode, Guid? templateId, int? revision, string? text, string? frozen, IReadOnlyDictionary<string, string?>? values, bool editable, CancellationToken ct)
    {
        var type = TermsDocumentTypes.Find(typeCode)!;
        var options = editable ? await templates.OptionsAsync(typeCode, ct) : [];
        var name = templateId is { } id ? (options.FirstOrDefault(o => o.Id == id)?.Name ?? (await templates.FindForDocumentAsync(id, typeCode, ct))?.Name) : null;
        if (frozen is not null)
        {
            return new QuoteTermsSection(kind, type.Section, templateId, name, revision, text, TermsMarkup.Deserialize(frozen), [], true, options);
        }

        var rendered = text is null || values is null ? new TermsRendered([], []) : TermsMarkup.Render(text, type.FieldCodes, values);
        return new QuoteTermsSection(kind, type.Section, templateId, name, revision, text, rendered.Blocks, rendered.MissingFields, false, options);
    }
}
