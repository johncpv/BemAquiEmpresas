using BemAqui.BuildingBlocks.Pdf;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Terms;

/// <summary>
/// Aba "Termos" de um documento (COM-10b): o modelo escolhido, o texto ajustável, a prévia montada com os dados reais, os modelos do tipo (só quando
/// dá para editar), os campos e se o texto está congelado.
/// </summary>
public sealed record DocumentTermsView(
    string DocumentType, string Section, Guid? TemplateId, string? TemplateName, int? TemplateRevision, string? Text, IReadOnlyList<TermsBlock> Blocks,
    IReadOnlyList<string> MissingFields, bool Frozen, bool Editable, IReadOnlyList<TermsTemplateOption> Options, IReadOnlyList<TermsFieldView> Fields, uint Version);

/// <summary>
/// Trocar o modelo ou salvar o texto (COM-10b, mesma regra do orçamento): <see cref="TemplateId"/> diferente do atual copia o texto do modelo quando
/// <see cref="Text"/> é nulo; mesmo modelo grava <see cref="Text"/>; sem modelo e sem texto, o documento fica sem termos.
/// </summary>
public sealed record DocumentTermsInput(Guid? TemplateId, string? Text, uint Version);

public sealed record DocumentTermsPreviewInput(string? Text);

/// <summary>Blocos do PDF depois do congelamento na primeira geração (nulo = o PDF sai sem a seção).</summary>
public sealed record TermsForPdf(IReadOnlyList<TermsBlock>? Blocks);

/// <summary>
/// Termos de um documento de qualquer módulo (COM-10b): o módulo diz como achar o documento (com o escopo da URL, contra IDOR), quando dá para editar,
/// os valores dos campos e como gravar; o resto (modelo ativo do tipo, validação, prévia, congelamento, PDF) é igual para todos e mora aqui. O modelo é
/// lido só pelo <see cref="TermsTemplateService"/>; o texto é a cópia do documento, na tabela do módulo.
/// </summary>
public abstract class DocumentTermsHandler<TDoc, TKey>(TermsTemplateService templates, IPdfCompanySource company)
    where TDoc : class, ITermsDocument, IConcurrencyVersioned
{
    protected abstract string DocumentType { get; }

    /// <summary>Mensagem do 409 quando o documento já não aceita mudança nos termos.</summary>
    protected abstract string NotEditableMessage { get; }

    protected TermsDocumentType Type => TermsDocumentTypes.Find(DocumentType)!;

    public async Task<Result<DocumentTermsView>> GetAsync(TKey key, CancellationToken cancellationToken = default) =>
        await LoadAsync(key, false, cancellationToken) is { } doc ? await ViewAsync(doc, cancellationToken) : NotFound();

    public async Task<Result<DocumentTermsView>> UpdateAsync(TKey key, DocumentTermsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (TermsTemplateService.OversizedInput(input.Text) is { } oversized)
        {
            return oversized;
        }

        if (await LoadAsync(key, true, cancellationToken) is not { } doc)
        {
            return NotFound();
        }

        if (!await CanEditAsync(doc, cancellationToken))
        {
            return Error.Conflict("terms_not_editable", NotEditableMessage);
        }

        if (doc.Version != input.Version)
        {
            return Stale();
        }

        var applied = await ApplyAsync(doc, input.TemplateId, input.Text, cancellationToken);
        if (applied is not null)
        {
            return applied;
        }

        try
        {
            await SaveAsync(doc, input.Version, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Stale();
        }

        return await ViewAsync(doc, cancellationToken);
    }

    /// <summary>Prévia ao vivo com os dados reais do documento; não grava nada.</summary>
    public async Task<Result<TermsPreview>> PreviewAsync(TKey key, DocumentTermsPreviewInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (TermsTemplateService.OversizedInput(input.Text) is { } oversized)
        {
            return oversized;
        }

        return await LoadAsync(key, false, cancellationToken) is { } doc
            ? TermsTemplateService.PreviewOf(Type, input.Text, await AllValuesAsync(doc, display: true, cancellationToken))
            : NotFound();
    }

    /// <summary>Documento novo nasce com o texto do modelo padrão do tipo; sem padrão (a Konebras hoje), nada muda.</summary>
    public async Task PrefillAsync(TDoc doc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.TermsText is not null || await templates.DefaultAsync(DocumentType, cancellationToken) is not { } template)
        {
            return;
        }

        (doc.TermsTemplateId, doc.TermsTemplateRevision, doc.TermsText) = (template.Id, template.Revision, template.Text);
    }

    /// <summary>
    /// Congela o texto no momento do documento (aprovação, confirmação, primeira resposta, início da OS), na transação de quem chama: monta com os
    /// dados daquele instante e não muda mais. Sem texto ou já congelado: nada é lido nem gravado.
    /// </summary>
    public async Task FreezeAsync(TDoc doc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.TermsText is null || doc.TermsFrozen is not null)
        {
            return;
        }

        doc.TermsFrozen = TermsMarkup.Serialize(TermsMarkup.Render(doc.TermsText, Type.FieldCodes, await AllValuesAsync(doc, cancellationToken)).Blocks);
    }

    /// <summary>Blocos para o PDF: os congelados ou montados agora; nulo sem termos (o PDF não muda).</summary>
    public async Task<IReadOnlyList<TermsBlock>?> BlocksAsync(TDoc doc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.TermsFrozen is not null)
        {
            return TermsMarkup.Deserialize(doc.TermsFrozen) is { Count: > 0 } frozen ? frozen : null;
        }

        if (doc.TermsText is null)
        {
            return null;
        }

        return TermsMarkup.Render(doc.TermsText, Type.FieldCodes, await AllValuesAsync(doc, cancellationToken)).Blocks is { Count: > 0 } blocks ? blocks : null;
    }

    /// <summary>Blocos para o PDF pela chave (o documento lido sem rastreio); nulo sem termos ou sem documento.</summary>
    public async Task<IReadOnlyList<TermsBlock>?> BlocksForAsync(TKey key, CancellationToken cancellationToken = default) =>
        await LoadAsync(key, false, cancellationToken) is { } doc ? await BlocksAsync(doc, cancellationToken) : null;

    /// <summary>
    /// Blocos para o PDF que vai a um terceiro antes do congelamento do fluxo (revisão de segurança M2 da COM-10b: pedido de cotação e OS de
    /// instalação): a primeira geração congela o texto e grava, na transação de quem chama; daí em diante a aba devolve 409 <c>terms_not_editable</c>
    /// e o terceiro e o sistema veem o mesmo texto. Sem texto, nada é gravado. Quem mudou o documento no meio: 409 de concorrência.
    /// </summary>
    public async Task<Result<TermsForPdf>> FreezeForPdfAsync(TKey key, CancellationToken cancellationToken = default)
    {
        if (await LoadAsync(key, true, cancellationToken) is not { } doc)
        {
            return NotFound();
        }

        if (doc.TermsText is not null && doc.TermsFrozen is null)
        {
            await FreezeAsync(doc, cancellationToken);
            try
            {
                await SaveAsync(doc, doc.Version, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Stale();
            }
        }

        return new TermsForPdf(await BlocksAsync(doc, cancellationToken));
    }

    /// <summary>Título da seção do PDF e da aba.</summary>
    public string Section => Type.Section;

    /// <summary>Documento pelo escopo da URL (outro escopo ou outro tenant = nulo, vira 404).</summary>
    protected abstract Task<TDoc?> LoadAsync(TKey key, bool tracking, CancellationToken ct);

    /// <summary>Situação em que o texto ainda pode mudar (além de não estar congelado).</summary>
    protected abstract bool IsEditable(TDoc doc);

    /// <summary>Valores dos campos do tipo, só texto; o <see cref="TermsMarkup"/> nunca relê o valor como marcação.</summary>
    protected abstract Task<IReadOnlyDictionary<string, string?>> ValuesAsync(TDoc doc, CancellationToken ct);

    /// <summary>
    /// Valores para o que é mostrado a quem chama (prévia e aba): por padrão, os mesmos de <see cref="ValuesAsync"/>. MKT-00o (revisão 2): o texto congelado e
    /// o PDF usam sempre o dado inteiro; a resposta mascara o comprador do canal para quem não tem a ação.
    /// </summary>
    protected virtual Task<IReadOnlyDictionary<string, string?>> DisplayValuesAsync(TDoc doc, CancellationToken ct) => ValuesAsync(doc, ct);

    /// <summary>Texto congelado como sai na resposta da aba (por padrão, como foi gravado; ver <see cref="DisplayValuesAsync"/>).</summary>
    protected virtual Task<IReadOnlyList<TermsBlock>> DisplayFrozenAsync(TDoc doc, IReadOnlyList<TermsBlock> blocks, CancellationToken ct) => Task.FromResult(blocks);

    /// <summary>Grava com a versão lida (concorrência otimista pelo <c>xmin</c>).</summary>
    protected abstract Task SaveAsync(TDoc doc, uint version, CancellationToken ct);

    protected abstract Error NotFound();

    protected virtual Error Stale() => Error.Conflict("concurrency_conflict", "O documento mudou desde que você abriu. Recarregue.");

    /// <summary>Regra extra que precisa do banco (ex.: a cotação já respondida); por padrão, nenhuma.</summary>
    protected virtual Task<bool> IsEditableAsync(TDoc doc, CancellationToken ct) => Task.FromResult(true);

    private async Task<bool> CanEditAsync(TDoc doc, CancellationToken ct) => doc.TermsFrozen is null && IsEditable(doc) && await IsEditableAsync(doc, ct);

    private async Task<Error?> ApplyAsync(TDoc doc, Guid? templateId, string? text, CancellationToken ct)
    {
        var revision = doc.TermsTemplateRevision;
        // Revisão de segurança B5: o mesmo modelo sem texto não apaga o texto (só "Remover texto", sem modelo, deixa o documento sem termos).
        if (templateId is not null && templateId == doc.TermsTemplateId && text is null)
        {
            return Error.Validation("validation", "Escreva o texto ou escolha outro modelo.", new Dictionary<string, string[]> { ["text"] = ["Escreva o texto ou escolha outro modelo."] });
        }

        if (templateId is { } id && id != doc.TermsTemplateId)
        {
            // Modelo do tenant, ativo e do mesmo tipo (COM-10a CA 18); o texto é copiado.
            if (await templates.FindForDocumentAsync(id, DocumentType, ct) is not { } template)
            {
                return Error.Validation("validation", "Escolha um modelo de termos ativo.", new Dictionary<string, string[]> { ["templateId"] = ["Escolha um modelo de termos ativo."] });
            }

            revision = template.Revision;
            text ??= template.Text;
        }
        else if (templateId is null)
        {
            revision = null;
        }

        text = TermsMarkup.Normalize(text);
        if (TermsTemplateService.TextError(Type, text) is { } error)
        {
            return error;
        }

        // Revisão de segurança B4: o texto que monta grande demais com os dados do documento não é gravado.
        if (text is not null && TermsMarkup.Render(text, Type.FieldCodes, await AllValuesAsync(doc, ct)).TooLong)
        {
            return TermsTemplateService.RenderedTooLong();
        }

        (doc.TermsTemplateId, doc.TermsTemplateRevision, doc.TermsText) = (templateId, revision, text);
        return null;
    }

    private Task<IReadOnlyDictionary<string, string?>> AllValuesAsync(TDoc doc, CancellationToken ct) => AllValuesAsync(doc, display: false, ct);

    private async Task<IReadOnlyDictionary<string, string?>> AllValuesAsync(TDoc doc, bool display, CancellationToken ct)
    {
        var values = new Dictionary<string, string?>(display ? await DisplayValuesAsync(doc, ct) : await ValuesAsync(doc, ct), StringComparer.Ordinal);
        if (Type.FieldCodes.Contains("empresa") && !values.ContainsKey("empresa"))
        {
            values["empresa"] = (await company.GetAsync(ct)).LegalName;
        }

        return values;
    }

    private async Task<DocumentTermsView> ViewAsync(TDoc doc, CancellationToken ct)
    {
        var type = Type;
        var editable = await CanEditAsync(doc, ct);
        var options = editable ? await templates.OptionsAsync(DocumentType, ct) : [];
        var name = doc.TermsTemplateId is { } id ? (options.FirstOrDefault(o => o.Id == id)?.Name ?? (await templates.FindForDocumentAsync(id, DocumentType, ct))?.Name) : null;
        var fields = type.Fields.Select(f => new TermsFieldView(f.Code, f.Label, f.Example)).ToList();
        if (doc.TermsFrozen is not null)
        {
            return new DocumentTermsView(type.Code, type.Section, doc.TermsTemplateId, name, doc.TermsTemplateRevision, doc.TermsText,
                await DisplayFrozenAsync(doc, TermsMarkup.Deserialize(doc.TermsFrozen), ct), [], true, false, options,
                fields, doc.Version);
        }

        var rendered = doc.TermsText is null ? new TermsRendered([], []) : TermsMarkup.Render(doc.TermsText, type.FieldCodes, await AllValuesAsync(doc, display: true, ct));
        return new DocumentTermsView(type.Code, type.Section, doc.TermsTemplateId, name, doc.TermsTemplateRevision, doc.TermsText, rendered.Blocks, rendered.MissingFields, false, editable,
            options, fields, doc.Version);
    }
}
