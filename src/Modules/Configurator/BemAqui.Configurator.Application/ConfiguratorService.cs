using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Cadastro do configurador (CFG-01b CA 3 a 6 e 32): lista, criar com a revisão 0 em rascunho, alterar o cabeçalho, inativar, ativar e excluir. O conteúdo
/// (perguntas, dados técnicos) e o ciclo da revisão são do <see cref="ConfiguratorRevisionService"/>.
/// </summary>
public sealed class ConfiguratorService(IConfiguratorDb db, IItems items, ICurrentUser currentUser, IUserDirectory users, TimeProvider clock)
{
    private const int SearchLimit = 20;
    public const int ResolveLimit = 100;
    public const int MinSearchLength = 2;

    /// <summary>Lista paginada no servidor (CA 3), com busca por código ou nome.</summary>
    public async Task<PagedList<ConfiguratorSummary>> ListAsync(string? q, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        var query = db.Configurators.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            term = "%" + Escape(term.Length > 100 ? term[..100] : term) + "%";
            query = query.Where(c => EF.Functions.ILike(c.Code, term, "\\") || EF.Functions.ILike(c.Name, term, "\\"));
        }

        var result = await query.OrderBy(c => c.Code).ToPagedListAsync(page, cancellationToken);
        var ids = result.Items.Select(c => c.Id).ToList();
        var revisions = ids.Count == 0
            ? []
            : await db.ConfiguratorRevisions.AsNoTracking().Where(r => ids.Contains(r.ConfiguratorId) && r.Status != RevisionStatus.Superseded)
                .Select(r => new { r.ConfiguratorId, r.Revision, r.Status, r.ReleasedAt, r.QuestionCount }).ToListAsync(cancellationToken);
        var byConfigurator = revisions.ToLookup(r => r.ConfiguratorId);
        var rows = result.Items.Select(c =>
        {
            var released = byConfigurator[c.Id].FirstOrDefault(r => r.Status == RevisionStatus.Released);
            var draft = byConfigurator[c.Id].FirstOrDefault(r => r.Status == RevisionStatus.Draft);
            return new ConfiguratorSummary(c.Id, c.Code, c.Name, c.IsActive, released?.Revision, released?.ReleasedAt, draft?.Revision, (draft ?? released)?.QuestionCount ?? 0);
        }).ToList();
        return new PagedList<ConfiguratorSummary>(rows, result.Page, result.PageSize, result.Total);
    }

    public async Task<Result<ConfiguratorDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var configurator = await db.Configurators.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        return configurator is null ? ConfiguratorRules.NotFound() : await DetailAsync(configurator, cancellationToken);
    }

    /// <summary>"Novo configurador" (CA 5): nasce com a revisão 0 em rascunho. Código repetido entre os não excluídos: 409.</summary>
    public async Task<Result<ConfiguratorDetail>> CreateAsync(ConfiguratorCreateInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var bag = new ValidationBag();
        var code = Code(bag, input.Code);
        var name = TextInput.Read(bag, "name", input.Name, RegistryLimits.NameMax, true, "o nome");
        var description = TextInput.Read(bag, "description", input.Description, RegistryLimits.DescriptionMax, false, "a descrição");
        var notice = TextInput.Read(bag, "responsibilityNotice", string.IsNullOrWhiteSpace(input.ResponsibilityNotice) ? ConfiguratorRules.DefaultNotice : input.ResponsibilityNotice,
            RegistryLimits.NoticeMax, true, "o aviso de responsabilidade");
        if (!bag.IsEmpty)
        {
            return Error.Validation("validation", bag.First!, bag.Fields);
        }

        if (await db.Configurators.AnyAsync(c => c.Code == code, cancellationToken))
        {
            return ConfiguratorRules.CodeExists();
        }

        var now = clock.GetUtcNow();
        var configurator = new ProductConfigurator { Code = code!, Name = name!, Description = description, ResponsibilityNotice = notice!, CreatedAt = now, CreatedBy = currentUser.UserId };
        var definition = DefinitionDoc.Empty;
        var revision = new ConfiguratorRevision { ConfiguratorId = configurator.Id, Revision = 0, CreatedAt = now, CreatedBy = currentUser.UserId };
        revision.Replace(definition, DefinitionHasher.Compute(definition, []), 0, null, now, currentUser.UserId);
        db.Configurators.Add(configurator);
        db.ConfiguratorRevisions.Add(revision);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfiguratorRules.CodeIndex))
        {
            return ConfiguratorRules.CodeExists();
        }

        return await DetailAsync(configurator, cancellationToken);
    }

    /// <summary>Altera nome, descrição e aviso (CA 6); o código não muda. Versão aberta: 409 <c>concurrency_conflict</c>.</summary>
    public async Task<Result<ConfiguratorDetail>> UpdateAsync(Guid id, ConfiguratorUpdateInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var configurator = await db.Configurators.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (configurator is null)
        {
            return ConfiguratorRules.NotFound();
        }

        var bag = new ValidationBag();
        var name = TextInput.Read(bag, "name", input.Name, RegistryLimits.NameMax, true, "o nome");
        var description = TextInput.Read(bag, "description", input.Description, RegistryLimits.DescriptionMax, false, "a descrição");
        var notice = TextInput.Read(bag, "responsibilityNotice", input.ResponsibilityNotice, RegistryLimits.NoticeMax, true, "o aviso de responsabilidade");
        if (!bag.IsEmpty)
        {
            return Error.Validation("validation", bag.First!, bag.Fields);
        }

        db.Entry(configurator).Property(c => c.Version).OriginalValue = input.Version;
        configurator.Name = name!;
        configurator.Description = description;
        configurator.ResponsibilityNotice = notice!;
        return await SaveAsync(configurator, cancellationToken);
    }

    /// <summary>Inativa (CA 32): some das escolhas novas e continua legível; vale com ou sem revisão liberada.</summary>
    public Task<Result<ConfiguratorDetail>> InactivateAsync(Guid id, uint version, CancellationToken cancellationToken = default) => SetActiveAsync(id, false, version, cancellationToken);

    public Task<Result<ConfiguratorDetail>> ActivateAsync(Guid id, uint version, CancellationToken cancellationToken = default) => SetActiveAsync(id, true, version, cancellationToken);

    /// <summary>Exclusão lógica (CA 32): só sem nenhuma revisão liberada; com liberada, só inativar.</summary>
    public async Task<Result> DeleteAsync(Guid id, uint version, CancellationToken cancellationToken = default)
    {
        var configurator = await db.Configurators.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (configurator is null)
        {
            return ConfiguratorRules.NotFound();
        }

        if (await db.ConfiguratorRevisions.AnyAsync(r => r.ConfiguratorId == id && r.Status != RevisionStatus.Draft, cancellationToken))
        {
            return Error.Conflict("configurator_released", "Este configurador já teve uma revisão liberada. Ele não é excluído; inative-o para sair das escolhas novas.");
        }

        db.Entry(configurator).Property(c => c.Version).OriginalValue = version;
        db.Configurators.Remove(configurator);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfiguratorRules.Stale();
        }

        return Result.Success();
    }

    /// <summary>Busca de item para a célula da tabela (CA 22): ativos, por código ou nome, até 20.</summary>
    public async Task<IReadOnlyList<ConfiguratorItemChoice>> ItemChoicesAsync(string? q, CancellationToken cancellationToken = default)
    {
        var term = q?.Trim();
        if (term is null || term.Length < MinSearchLength)
        {
            return [];
        }

        term = term.Length > 100 ? term[..100] : term;
        var found = await items.SearchAsync(null, term, SearchLimit * 2, cancellationToken);
        return found.Where(i => i.IsActive && !i.IsDeleted).Take(SearchLimit).Select(i => new ConfiguratorItemChoice(i.Id, i.Code, i.Name, i.UnitCode)).ToList();
    }

    /// <summary>
    /// Resolve códigos exatos em lote (colagem da planilha): até <see cref="ResolveLimit"/> códigos por chamada; devolve só os itens ativos que existem
    /// (o código que não volta é "não encontrado"). O código é o exato do cadastro de itens.
    /// </summary>
    public async Task<Result<IReadOnlyList<ConfiguratorItemChoice>>> ResolveItemsAsync(ResolveItemsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var codes = (input.Codes ?? []).Select(c => c?.Trim() ?? string.Empty).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (codes.Count == 0 || codes.Count > ResolveLimit || codes.Any(c => c.Length > 100))
        {
            return ConfiguratorRules.Invalid("codes", $"Envie de 1 a {ResolveLimit} códigos de até 100 caracteres.");
        }

        var found = await items.FindByCodesAsync(codes, cancellationToken);
        IReadOnlyList<ConfiguratorItemChoice> result = found.Where(i => i.IsActive && !i.IsDeleted).Select(i => new ConfiguratorItemChoice(i.Id, i.Code, i.Name, i.UnitCode)).ToList();
        return Result<IReadOnlyList<ConfiguratorItemChoice>>.Success(result);
    }

    internal static string? Code(ValidationBag bag, string? raw)
    {
        var code = raw?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > RegistryLimits.CodeMax || !code.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-') || code[0] == '-')
        {
            bag.Add("code", $"O código tem até {RegistryLimits.CodeMax} caracteres: letras maiúsculas, números e hífen.");
            return null;
        }

        return code;
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private async Task<Result<ConfiguratorDetail>> SetActiveAsync(Guid id, bool active, uint version, CancellationToken cancellationToken)
    {
        var configurator = await db.Configurators.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (configurator is null)
        {
            return ConfiguratorRules.NotFound();
        }

        db.Entry(configurator).Property(c => c.Version).OriginalValue = version;
        configurator.IsActive = active;
        return await SaveAsync(configurator, cancellationToken);
    }

    private async Task<Result<ConfiguratorDetail>> SaveAsync(ProductConfigurator configurator, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfiguratorRules.Stale();
        }

        return await DetailAsync(configurator, cancellationToken);
    }

    private async Task<ConfiguratorDetail> DetailAsync(ProductConfigurator configurator, CancellationToken cancellationToken)
    {
        var revisions = await db.ConfiguratorRevisions.AsNoTracking().Where(r => r.ConfiguratorId == configurator.Id).OrderByDescending(r => r.Revision).ToListAsync(cancellationToken);
        var names = new Dictionary<Guid, string?>();
        foreach (var userId in revisions.Where(r => r.ReleasedBy is not null).Select(r => r.ReleasedBy!.Value).Distinct())
        {
            names[userId] = await users.DisplayNameAsync(userId, cancellationToken);
        }

        var rows = revisions.Select(r => new RevisionSummary(r.Id, r.Revision, r.Status, r.CreatedAt, r.ReleasedAt, r.ReleasedBy is { } by ? names.GetValueOrDefault(by) : null,
            r.QuestionCount, r.ConstantCount, r.TableCount)).ToList();
        return new ConfiguratorDetail(configurator.Id, configurator.Code, configurator.Name, configurator.Description, configurator.ResponsibilityNotice, configurator.IsActive,
            configurator.Version, configurator.CreatedAt, revisions.FirstOrDefault(r => r.Status == RevisionStatus.Released)?.Id, revisions.FirstOrDefault(r => r.Status == RevisionStatus.Draft)?.Id,
            revisions.All(r => r.Status == RevisionStatus.Draft), rows);
    }
}
