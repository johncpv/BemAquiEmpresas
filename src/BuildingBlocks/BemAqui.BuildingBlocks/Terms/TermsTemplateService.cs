using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Terms;

public sealed record TermsFieldView(string Code, string Label, string Example);

public sealed record TermsDocumentTypeView(string Code, string Label, string Section, IReadOnlyList<TermsFieldView> Fields);

public sealed record TermsProfileOption(string Code, string Name);

/// <summary>Tipos, campos e perfis do tenant para o editor.</summary>
public sealed record TermsCatalogView(IReadOnlyList<TermsDocumentTypeView> Types, IReadOnlyList<TermsProfileOption> Profiles);

public sealed record TermsTemplateSummary(
    Guid Id, string DocumentType, string DocumentTypeLabel, string Name, string? Profile, bool IsDefault, int Revision, DateTimeOffset UpdatedAt, uint Version);

public sealed record TermsTemplateDetail(
    Guid Id, string DocumentType, string DocumentTypeLabel, string Name, string? Profile, bool IsDefault, int Revision, string Text, DateTimeOffset UpdatedAt, uint Version);

public sealed record TermsTemplateInput(string DocumentType, string Name, string? Profile, string? Text, bool IsDefault);

public sealed record TermsTemplateUpdate(string Name, string? Profile, string? Text, uint Version);

public sealed record TermsTemplateVersionInput(uint Version);

public sealed record TermsPreviewInput(string DocumentType, string? Text);

/// <summary>Prévia do texto: os blocos montados, os problemas (vazio = válido) e os campos sem valor.</summary>
public sealed record TermsPreview(IReadOnlyList<TermsBlock> Blocks, IReadOnlyList<TermsIssue> Issues, IReadOnlyList<string> MissingFields);

public sealed record TermsSuggestionView(string Key, string Profile, string ProfileName, string DocumentType, string DocumentTypeLabel, string Name, string Text);

/// <summary>Modelo oferecido no documento (o padrão vem marcado).</summary>
public sealed record TermsTemplateOption(Guid Id, string Name, string? Profile, bool IsDefault, int Revision);

/// <summary>
/// Modelos de termos e condições (COM-10a): cadastro em Configurações e a leitura pelos módulos. Os módulos só usam este serviço
/// (<see cref="OptionsAsync"/>, <see cref="DefaultAsync"/>, <see cref="FindForDocumentAsync"/>), nunca a tabela; cada documento guarda a própria cópia do texto.
/// </summary>
public sealed class TermsTemplateService(BemAquiDbContext db, TenantContextHolder tenant, ICurrentUser currentUser, TimeProvider clock)
{
    public const int NameMaxLength = 120;
    public const string DefaultIndex = "ux_terms_templates_default";

    private DbSet<TermsTemplate> Templates => db.Set<TermsTemplate>();

    private IReadOnlySet<string> Profiles => tenant.Resolved?.Profiles ?? new HashSet<string>(StringComparer.Ordinal);

    public TermsCatalogView Catalog() => new(
        TermsDocumentTypes.All.Where(t => t.Module is null || tenant.Resolved?.IsHidden(t.Module) != true).Select(t => new TermsDocumentTypeView(t.Code, t.Label, t.Section, t.Fields.Select(f => new TermsFieldView(f.Code, f.Label, f.Example)).ToList())).ToList(),
        BusinessProfileCatalog.All.Where(p => Profiles.Contains(p.Code)).Select(p => new TermsProfileOption(p.Code, p.Name)).ToList());

    public async Task<IReadOnlyList<TermsTemplateSummary>> ListAsync(string? documentType, CancellationToken cancellationToken = default)
    {
        var query = Templates.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(documentType))
        {
            query = query.Where(t => t.DocumentType == documentType);
        }

        var rows = await query.OrderBy(t => t.DocumentType).ThenByDescending(t => t.IsDefault).ThenBy(t => t.Name).ToListAsync(cancellationToken);
        return rows.Select(t => new TermsTemplateSummary(t.Id, t.DocumentType, Label(t.DocumentType), t.Name, t.Profile, t.IsDefault, t.Revision, t.UpdatedAt, t.Version)).ToList();
    }

    public async Task<Result<TermsTemplateDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken) is { } t ? Detail(t) : NotFound();

    /// <summary>Sugestões dos perfis do tenant (CA 4); nenhuma é gravada.</summary>
    public IReadOnlyList<TermsSuggestionView> Suggestions() => TermsSuggestions.All.Where(s => Profiles.Contains(s.Profile))
        .Select(s => new TermsSuggestionView(s.Key, s.Profile, BusinessProfileCatalog.All.First(p => p.Code == s.Profile).Name, s.DocumentType, Label(s.DocumentType), s.Name, s.Text))
        .ToList();

    /// <summary>Prévia com os dados de exemplo do tipo (Configurações, CA 10).</summary>
    public static Result<TermsPreview> Preview(TermsPreviewInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return TermsDocumentTypes.Find(input.DocumentType) is { } type ? PreviewOf(type, input.Text, type.Examples) : InvalidType();
    }

    /// <summary>
    /// Prévia de um texto com os valores do documento (o módulo monta os valores). Texto montado grande demais (revisão de segurança B4 da COM-10b):
    /// 422, como o texto grande demais na entrada.
    /// </summary>
    public static Result<TermsPreview> PreviewOf(TermsDocumentType type, string? text, IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(type);
        var issues = TermsMarkup.Validate(text, type.FieldCodes);
        if (issues.Count > 0)
        {
            return new TermsPreview([], issues, []);
        }

        var rendered = TermsMarkup.Render(text, type.FieldCodes, values);
        return rendered.TooLong ? RenderedTooLong() : new TermsPreview(rendered.Blocks, [], rendered.MissingFields);
    }

    /// <summary>422 do texto montado acima de <see cref="TermsMarkup.MaxRenderedLength"/> (revisão de segurança B4 da COM-10b).</summary>
    public static Error RenderedTooLong(string field = "text") =>
        Error.Validation("terms_too_long", TermsMarkup.RenderedTooLongMessage, new Dictionary<string, string[]> { [field] = [TermsMarkup.RenderedTooLongMessage] });

    /// <summary>
    /// Corte barato antes de normalizar (revisão de segurança M1 da COM-10b): texto com mais do dobro do limite nem é lido. O limite exato vem depois,
    /// no <see cref="TextError"/>.
    /// </summary>
    public static Error? OversizedInput(string? text, string field = "text")
    {
        if (text is null || text.Length <= TermsMarkup.MaxLength * 2)
        {
            return null;
        }

        var message = $"O texto passa do limite de {TermsMarkup.MaxLength.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))} caracteres.";
        return Error.Validation("terms_invalid", message, new Dictionary<string, string[]> { [field] = [message] });
    }

    /// <summary>Valida o texto de um documento ou modelo (CA 8): 422 com a primeira mensagem e todas no campo <paramref name="field"/>.</summary>
    public static Error? TextError(TermsDocumentType type, string? text, string field = "text")
    {
        ArgumentNullException.ThrowIfNull(type);
        var issues = TermsMarkup.Validate(text, type.FieldCodes);
        return issues.Count == 0
            ? null
            : Error.Validation("terms_invalid", issues[0].Message, new Dictionary<string, string[]> { [field] = issues.Select(i => i.Message).ToArray() });
    }

    public async Task<Result<TermsTemplateDetail>> CreateAsync(TermsTemplateInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (TermsDocumentTypes.Find(input.DocumentType) is not { } type)
        {
            return InvalidType();
        }

        var text = TermsMarkup.Normalize(input.Text);
        if (await InvalidAsync(type, null, input.Name, input.Profile, text, cancellationToken) is { } error)
        {
            return error;
        }

        var now = clock.GetUtcNow();
        var template = new TermsTemplate
        {
            DocumentType = type.Code, Name = input.Name.Trim(), Profile = Blank(input.Profile), Text = text!, CreatedAt = now, CreatedBy = currentUser.UserId, UpdatedAt = now,
        };
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (input.IsDefault)
        {
            await ClearDefaultAsync(type.Code, cancellationToken);
            template.IsDefault = true;
        }

        Templates.Add(template);
        var saved = await SaveAsync(template, cancellationToken);
        if (saved.IsSuccess)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return saved;
    }

    public async Task<Result<TermsTemplateDetail>> UpdateAsync(Guid id, TermsTemplateUpdate input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await TrackedAsync(id, input.Version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var template = found.Value;
        var type = TermsDocumentTypes.Find(template.DocumentType)!;
        var text = TermsMarkup.Normalize(input.Text);
        if (await InvalidAsync(type, id, input.Name, input.Profile, text, cancellationToken) is { } error)
        {
            return error;
        }

        var name = input.Name.Trim();
        if (template.Name != name || template.Text != text)
        {
            template.Revision++;
        }

        template.Name = name;
        template.Profile = Blank(input.Profile);
        template.Text = text!;
        template.UpdatedAt = clock.GetUtcNow();
        return await SaveAsync(template, cancellationToken);
    }

    /// <summary>Um padrão por tipo (CA 2): o anterior deixa de ser, na mesma transação.</summary>
    public async Task<Result<TermsTemplateDetail>> SetDefaultAsync(Guid id, TermsTemplateVersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await TrackedAsync(id, input.Version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var template = found.Value;
        if (template.IsDefault)
        {
            return Detail(template);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await ClearDefaultAsync(template.DocumentType, cancellationToken);
        template.IsDefault = true;
        template.UpdatedAt = clock.GetUtcNow();
        var saved = await SaveAsync(template, cancellationToken);
        if (saved.IsSuccess)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return saved;
    }

    /// <summary>Exclusão lógica (CA 3): os documentos que copiaram o texto não mudam.</summary>
    public async Task<Result> DeleteAsync(Guid id, uint version, CancellationToken cancellationToken = default)
    {
        var found = await TrackedAsync(id, version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var template = found.Value;
        template.IsDefault = false;
        template.MarkDeleted(clock.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Stale();
        }

        return Result.Success();
    }

    /// <summary>Modelos do tipo para o documento escolher (o padrão primeiro).</summary>
    public async Task<IReadOnlyList<TermsTemplateOption>> OptionsAsync(string documentType, CancellationToken cancellationToken = default) =>
        await Templates.AsNoTracking().Where(t => t.DocumentType == documentType).OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name)
            .Select(t => new TermsTemplateOption(t.Id, t.Name, t.Profile, t.IsDefault, t.Revision)).ToListAsync(cancellationToken);

    /// <summary>Padrão do tipo (CA 11); nulo sem padrão (a Konebras hoje).</summary>
    public Task<TermsTemplateDetail?> DefaultAsync(string documentType, CancellationToken cancellationToken = default) =>
        Templates.AsNoTracking().Where(t => t.DocumentType == documentType && t.IsDefault)
            .Select(t => new TermsTemplateDetail(t.Id, t.DocumentType, string.Empty, t.Name, t.Profile, t.IsDefault, t.Revision, t.Text, t.UpdatedAt, t.Version))
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>Modelo ativo do tipo pedido (CA 18): excluído, inexistente ou de outro tipo = nulo.</summary>
    public Task<TermsTemplateDetail?> FindForDocumentAsync(Guid id, string documentType, CancellationToken cancellationToken = default) =>
        Templates.AsNoTracking().Where(t => t.Id == id && t.DocumentType == documentType)
            .Select(t => new TermsTemplateDetail(t.Id, t.DocumentType, string.Empty, t.Name, t.Profile, t.IsDefault, t.Revision, t.Text, t.UpdatedAt, t.Version))
            .FirstOrDefaultAsync(cancellationToken);

    internal static Error NotFound() => Error.NotFound("terms_template_not_found", "Modelo de termos não encontrado.");

    private static Error Stale() => Error.Conflict("concurrency_conflict", "O modelo de termos mudou desde que você abriu. Recarregue.");

    private static Error InvalidType() => Invalid("documentType", "Escolha um tipo de documento da lista.");

    private static Error Invalid(string field, string message) => Error.Validation("validation", message, new Dictionary<string, string[]> { [field] = [message] });

    private static string Label(string code) => TermsDocumentTypes.Find(code)?.Label ?? code;

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static TermsTemplateDetail Detail(TermsTemplate t) =>
        new(t.Id, t.DocumentType, Label(t.DocumentType), t.Name, t.Profile, t.IsDefault, t.Revision, t.Text, t.UpdatedAt, t.Version);

    private async Task<Error?> InvalidAsync(TermsDocumentType type, Guid? id, string? name, string? profile, string? text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > NameMaxLength)
        {
            return Invalid("name", $"Dê um nome ao modelo, com até {NameMaxLength} caracteres.");
        }

        if (Blank(profile) is { } p && !Profiles.Contains(p))
        {
            return Invalid("profile", "Escolha um perfil de negócio da empresa ou deixe em branco (todos).");
        }

        if (text is null)
        {
            return Invalid("text", "Escreva o texto do modelo.");
        }

        if (TextError(type, text) is { } textError)
        {
            return textError;
        }

        var trimmed = name.Trim();
        return await Templates.AnyAsync(t => t.DocumentType == type.Code && t.Name == trimmed && t.Id != id, ct)
            ? Invalid("name", "Já existe um modelo com este nome para este tipo de documento.")
            : null;
    }

    private async Task<Result<TermsTemplate>> TrackedAsync(Guid id, uint version, CancellationToken ct)
    {
        var template = await Templates.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (template is null)
        {
            return NotFound();
        }

        if (template.Version != version)
        {
            return Stale();
        }

        db.Entry(template).Property(x => x.Version).OriginalValue = version;
        return template;
    }

    private async Task ClearDefaultAsync(string documentType, CancellationToken ct)
    {
        var current = await Templates.Where(t => t.DocumentType == documentType && t.IsDefault).ToListAsync(ct);
        if (current.Count == 0)
        {
            return;
        }

        foreach (var t in current)
        {
            t.IsDefault = false;
            t.UpdatedAt = clock.GetUtcNow();
        }

        // O índice único parcial exige que o padrão anterior saia antes de o novo entrar.
        await db.SaveChangesAsync(ct);
    }

    private async Task<Result<TermsTemplateDetail>> SaveAsync(TermsTemplate template, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Stale();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, DefaultIndex))
        {
            return Stale();
        }

        return Detail(template);
    }
}
