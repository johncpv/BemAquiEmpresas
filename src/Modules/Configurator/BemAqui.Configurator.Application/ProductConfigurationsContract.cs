using System.Text.Json;
using BemAqui.BuildingBlocks.Web;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Implementação de <see cref="IProductConfigurations"/> (CFG-03a, A-8). O módulo desligado fecha: leitura vazia, escrita recusada com
/// <c>module_not_released</c>. A origem é a gravada no memorial: o <c>quoteItemId</c> do chamador só serve para conferir, nunca para achar outro memorial.
/// </summary>
public sealed class ProductConfigurationsContract(
    ConfigurationService service, IConfiguratorDb db, IItems items, TenantContextHolder tenant, TimeProvider clock, BemAqui.BuildingBlocks.Identity.IUserDirectory users,
    IProjectItemOrigins projectOrigins) : IProductConfigurations
{
    private const string Module = "configurator";

    private bool Released => tenant.Resolved?.IsReleased(Module) == true;

    private static Error NotReleased() => Error.Forbidden(Error.Codes.ModuleNotReleased, ModuleEndpoints.NotReleasedMessage);

    public async Task<Result<ConfigurationSummary>> CalculateAsync(Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        // B-2: as linhas saem do resultado bruto do motor (com a perda), como no aplicar; nunca da tela mascarada (S-1 da CFG-03a).
        var calculated = await service.CalculateTransientAsync(configuratorId, answers, cancellationToken);
        if (calculated.IsFailure)
        {
            return calculated.Error!;
        }

        var (transient, lines, checks) = calculated.Value;
        return await SummaryOfAsync(transient, lines, checks, saved: false, cancellationToken);
    }

    public async Task<Result<ConfigurationSummary>> SaveAsync(
        Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, ConfigurationSource source, Guid? quoteItemId, Guid? projectId = null, Guid? projectItemId = null,
        CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        if (source == ConfigurationSource.Project)
        {
            // CFG-03d: o memorial de projeto só nasce para um item de projeto que existe e é daquele projeto; o motivo da recusa não distingue projeto de item (IDOR).
            if (quoteItemId is not null)
            {
                return ConfigurationRules.Invalid("quoteItemId", "Memorial pelo projeto não leva item do orçamento.");
            }

            if (projectId is not { } project || project == Guid.Empty || projectItemId is not { } projectItem || projectItem == Guid.Empty)
            {
                return ConfigurationRules.Invalid("projectItemId", "Informe o projeto e o item do projeto.");
            }

            if (!await projectOrigins.ExistsAsync(project, projectItem, cancellationToken))
            {
                return ConfigurationRules.Invalid("projectItemId", "Item do projeto não encontrado em um projeto ativo.");
            }

            var fromProject = await service.CreateAsync(configuratorId, answers, ConfigurationOrigin.Project, null, cancellationToken, project, projectItem);
            return fromProject.IsFailure ? fromProject.Error! : await SummaryAsync(fromProject.Value, cancellationToken);
        }

        if (projectId is not null || projectItemId is not null)
        {
            return ConfigurationRules.Invalid("projectId", "Memorial pelo orçamento não leva projeto.");
        }

        if (quoteItemId is not { } item || item == Guid.Empty)
        {
            return ConfigurationRules.Invalid("quoteItemId", "Informe o item do orçamento.");
        }

        var created = await service.UpsertForQuoteItemAsync(configuratorId, answers, item, null, false, cancellationToken);
        return created.IsFailure ? created.Error! : await SummaryAsync(created.Value, cancellationToken);
    }

    public async Task<Result<ConfigurationSummary>> ApplyToQuoteItemAsync(
        Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, Guid quoteItemId, Guid? rootId, bool discardAdjustments, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        var applied = await service.UpsertForQuoteItemAsync(configuratorId, answers, quoteItemId, rootId, discardAdjustments, cancellationToken);
        return applied.IsFailure ? applied.Error! : await SummaryAsync(applied.Value, cancellationToken);
    }

    public async Task<IReadOnlyList<ConfiguratorOption>> ConfiguratorsAsync(CancellationToken cancellationToken = default) =>
        Released ? (await service.FormsAsync(null, cancellationToken)).Select(f => new ConfiguratorOption(f.Id, f.Code, f.Name)).ToList() : [];

    public async Task<Result<ConfiguratorQuestions>> QuestionsAsync(Guid configuratorId, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        var form = await service.FormAsync(configuratorId, cancellationToken);
        return form.IsFailure
            ? form.Error!
            : new ConfiguratorQuestions(form.Value.Id, form.Value.Code, form.Value.Name, form.Value.Revision, form.Value.Questions.Select(q => new ConfigurationQuestion(
                q.Key, q.Label, q.Kind.ToString(), q.UnitLabel, q.IsRequired, q.Min, q.Max, (q.Options ?? []).Select(o => new ConfigurationOption(o.Value, o.Label)).ToList(),
                q.DefaultValue, q.GroupName, q.AnsweredBy == AnsweredBy.Engineering, q.HelpText)).ToList());
    }

    public async Task<Result<ConfigurationSummary>> CloneAsync(Guid rootId, Guid fromQuoteItemId, Guid toQuoteItemId, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        var cloned = await service.CloneForQuoteItemAsync(rootId, fromQuoteItemId, toQuoteItemId, cancellationToken);
        return cloned.IsFailure ? cloned.Error! : await SummaryAsync(cloned.Value, cancellationToken);
    }

    public async Task<Result> RebindQuoteItemAsync(Guid rootId, Guid fromQuoteItemId, Guid toQuoteItemId, CancellationToken cancellationToken = default) =>
        Released ? await service.RebindAsync(rootId, fromQuoteItemId, toQuoteItemId, cancellationToken) : NotReleased();

    public async Task<Result> RequestValidationAsync(Guid rootId, Guid quoteItemId, CancellationToken cancellationToken = default) =>
        Released ? await service.RequestValidationForQuoteItemAsync(rootId, quoteItemId, cancellationToken) : NotReleased();

    public async Task<ConfigurationSummary?> GetAsync(Guid rootId, Guid quoteItemId, int? revision = null, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return null;
        }

        // M4 (A-8): a origem é sempre conferida pela gravada; memorial sem item do orçamento (o do módulo) não sai pelo contrato.
        var query = db.Configurations.AsNoTracking().Where(c => c.RootId == rootId && c.QuoteItemId == quoteItemId);
        var configuration = revision is { } r
            ? await query.FirstOrDefaultAsync(c => c.Revision == r, cancellationToken)
            : await query.FirstOrDefaultAsync(c => c.IsCurrent, cancellationToken);
        if (configuration is null)
        {
            return null;
        }

        return await SummaryAsync(configuration, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, ConfigurationSummary>> AppliedForQuoteItemsAsync(IReadOnlyCollection<QuoteItemMemorial> wanted, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        if (wanted.Count == 0 || !Released)
        {
            return new Dictionary<Guid, ConfigurationSummary>();
        }

        var roots = wanted.Select(w => w.RootId).Distinct().ToList();
        var rows = await db.Configurations.AsNoTracking().Where(c => roots.Contains(c.RootId)).ToListAsync(cancellationToken);
        var picks = wanted
            .Select(w => (w.QuoteItemId, Config: rows.FirstOrDefault(c => c.RootId == w.RootId && c.Revision == w.Revision && c.QuoteItemId == w.QuoteItemId)))
            .Where(x => x.Config is not null).ToList();
        var configIds = picks.Select(p => p.Config!.Id).Distinct().ToList();
        var lines = (await db.ConfigurationLines.AsNoTracking().Where(l => configIds.Contains(l.ConfigurationId)).ToListAsync(cancellationToken)).ToLookup(l => l.ConfigurationId);
        var checks = (await db.ConfigurationChecks.AsNoTracking().Where(k => configIds.Contains(k.ConfigurationId)).ToListAsync(cancellationToken)).ToLookup(k => k.ConfigurationId);
        var found = await FoundAsync(picks.SelectMany(p => lines[p.Config!.Id].Where(l => !l.IsRemoved && l.ItemId is not null).Select(l => l.ItemId!.Value)
            .Concat(p.Config!.ProductItemId is { } prod ? [prod] : [])), cancellationToken);
        return picks.ToDictionary(p => p.QuoteItemId, p => SummaryOf(p.Config!, lines[p.Config!.Id].OrderBy(l => l.Sequence).ToList(), checks[p.Config!.Id].ToList(), saved: true, found));
    }

    public async Task<IReadOnlyDictionary<Guid, ConfigurationGate>> ForQuoteItemsAsync(IReadOnlyCollection<Guid> quoteItemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quoteItemIds);
        var ids = quoteItemIds.Distinct().ToList();
        if (ids.Count == 0 || !Released)
        {
            return new Dictionary<Guid, ConfigurationGate>();
        }

        var rows = await db.Configurations.AsNoTracking().Where(c => c.QuoteItemId != null && ids.Contains(c.QuoteItemId.Value) && c.Status != ConfigurationStatus.Cancelled)
            .ToListAsync(cancellationToken);
        var byItem = rows.GroupBy(c => c.QuoteItemId!.Value).ToDictionary(g => g.Key, g =>
        {
            // O item tem uma raiz: a do memorial gravado mais recentemente.
            var root = g.OrderByDescending(c => c.CreatedAt).First().RootId;
            return g.Where(c => c.RootId == root).ToList();
        });
        var picks = byItem.ToDictionary(kv => kv.Key, kv =>
        {
            var current = kv.Value.FirstOrDefault(c => c.IsCurrent) ?? kv.Value.OrderByDescending(c => c.Revision).First();
            var latest = kv.Value.Where(c => c.Status is ConfigurationStatus.Suggested or ConfigurationStatus.Validated).OrderByDescending(c => c.Revision).FirstOrDefault() ?? current;
            return (Current: current, Latest: latest);
        });
        var wanted = picks.Values.SelectMany(p => new[] { p.Current.Id, p.Latest.Id }).Distinct().ToList();
        var lines = (await db.ConfigurationLines.AsNoTracking().Where(l => wanted.Contains(l.ConfigurationId)).ToListAsync(cancellationToken)).ToLookup(l => l.ConfigurationId);
        var people = await users.DisplayNamesAsync(
            picks.Values.SelectMany(p => new[] { p.Current.ValidatedBy, p.Latest.ValidatedBy }).Where(i => i is not null).Select(i => i!.Value).Distinct().ToList(), cancellationToken);

        string? Who(Configuration c) => c.ValidatedBy is { } id ? people.GetValueOrDefault(id) : null;
        var result = new Dictionary<Guid, ConfigurationGate>();
        foreach (var (item, (current, latest)) in picks)
        {
            result[item] = new ConfigurationGate(current.RootId, current.Number, current.Revision, current.Status.ToString(), current.Status == ConfigurationStatus.Validated, current.ResultHash,
                current.ValidatedHash, current.ValidationRequestedAt is not null, Who(current), MemorialRules.ValidatedHash(current, lines[current.Id]), latest.Revision, latest.Status.ToString(),
                latest.ResultHash, MemorialRules.ValidatedHash(latest, lines[latest.Id]), latest.HasPending, latest.ProductItemId is null, latest.ValidationRequestedAt is not null, Who(latest),
                latest.ConfiguratorId);
        }

        return result;
    }

    public async Task<Result> CancelAsync(Guid rootId, Guid quoteItemId, string reason, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        var configuration = await db.Configurations.Where(c => c.RootId == rootId && c.QuoteItemId == quoteItemId)
            .OrderByDescending(c => c.Revision).FirstOrDefaultAsync(cancellationToken);
        if (configuration is null)
        {
            return ConfigurationRules.NotFound();
        }

        if (!configuration.IsSuggested)
        {
            // Validado é documento: não é cancelado nem pelo contrato (imutabilidade); o Comercial desfaz só o vínculo dele.
            return configuration.Status == ConfigurationStatus.Validated ? ConfigurationRules.Validated() : ConfigurationRules.Closed();
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return ConfigurationRules.Invalid("reason", "Informe o motivo.");
        }

        var text = reason.Trim();
        configuration.Cancel(text.Length > Configuration.ReasonMax ? text[..Configuration.ReasonMax] : text, clock.GetUtcNow(), null);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // M3: alguém mudou o memorial entre a leitura e a gravação (xmin): 409, sem exceção para quem chama.
            return ConfigurationRules.Stale();
        }

        return Result.Success();
    }

    public async Task<ConfigurationSummary?> GetForProjectItemAsync(Guid rootId, Guid projectItemId, int? revision = null, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return null;
        }

        var query = db.Configurations.AsNoTracking().Where(c => c.RootId == rootId && c.ProjectItemId == projectItemId && c.Origin == ConfigurationOrigin.Project);
        var configuration = revision is { } r
            ? await query.FirstOrDefaultAsync(c => c.Revision == r, cancellationToken)
            : await query.FirstOrDefaultAsync(c => c.IsCurrent, cancellationToken);
        return configuration is null ? null : await SummaryAsync(configuration, cancellationToken);
    }

    public async Task<ConfigurationSpecification?> SpecificationAsync(Guid rootId, Guid quoteItemId, int revision, CancellationToken cancellationToken = default) =>
        (await SpecificationsAsync([new QuoteItemMemorial(quoteItemId, rootId, revision)], cancellationToken)).GetValueOrDefault(quoteItemId);

    public async Task<IReadOnlyDictionary<Guid, ConfigurationSpecification>> SpecificationsAsync(IReadOnlyCollection<QuoteItemMemorial> wanted, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        if (wanted.Count == 0 || !Released)
        {
            return new Dictionary<Guid, ConfigurationSpecification>();
        }

        var roots = wanted.Select(w => w.RootId).Distinct().ToList();
        var rows = await db.Configurations.AsNoTracking().Where(c => roots.Contains(c.RootId)).ToListAsync(cancellationToken);
        var picks = wanted.Select(w => (w.QuoteItemId, Config: rows.FirstOrDefault(c => c.RootId == w.RootId && c.Revision == w.Revision && c.QuoteItemId == w.QuoteItemId)))
            .Where(x => x.Config is not null).ToList();
        if (picks.Count == 0)
        {
            return new Dictionary<Guid, ConfigurationSpecification>();
        }

        var revisionIds = picks.Select(p => p.Config!.ConfiguratorRevisionId).Distinct().ToList();
        var notices = await db.ConfiguratorRevisions.AsNoTracking().Where(r => revisionIds.Contains(r.Id)).Select(r => new { r.Id, r.ResponsibilityNoticeAccepted }).ToListAsync(cancellationToken);
        var configuratorIds = picks.Select(p => p.Config!.ConfiguratorId).Distinct().ToList();
        var defaults = await db.Configurators.IgnoreQueryFilters().AsNoTracking().Where(c => configuratorIds.Contains(c.Id)).Select(c => new { c.Id, c.ResponsibilityNotice }).ToListAsync(cancellationToken);
        var people = await users.DisplayNamesAsync(picks.Select(p => p.Config!.ValidatedBy).Where(i => i is not null).Select(i => i!.Value).Distinct().ToList(), cancellationToken);
        return picks.ToDictionary(p => p.QuoteItemId, p =>
        {
            var c = p.Config!;
            var notice = notices.FirstOrDefault(n => n.Id == c.ConfiguratorRevisionId)?.ResponsibilityNoticeAccepted ?? defaults.FirstOrDefault(d => d.Id == c.ConfiguratorId)?.ResponsibilityNotice ?? string.Empty;
            var validated = c.Status == ConfigurationStatus.Validated;
            return new ConfigurationSpecification(c.RootId, c.Number, c.Revision, c.ConfiguratorRevision, c.Status.ToString(), c.ResultHash, c.ValidatedHash, DocumentSpec(c.Specification),
                validated && c.ValidatedBy is { } by ? people.GetValueOrDefault(by) : null, validated ? c.ValidatedAt : null, validated ? c.ResponsibleRegister : null, notice);
        });
    }

    /// <summary>A especificação para documento entregue ao cliente: sem id de explicação; pendência vira "A definir pela Engenharia" (nunca o motivo do motor).</summary>
    private static List<ConfigurationSpecSummary> DocumentSpec(string json) =>
        (JsonSerializer.Deserialize<List<ConfigurationSpecLine>>(json, ConfiguratorRevisionService.Json) ?? [])
        .Select(l => new ConfigurationSpecSummary(l.Label, l.Pending == PendingKind.None ? l.Value : PendingValue, l.Unit, l.Estimated && l.Pending == PendingKind.None)).ToList();

    public const string PendingValue = "A definir pela Engenharia";

    public async Task<Result> AttachProjectAsync(Guid rootId, Guid quoteItemId, Guid projectId, Guid projectItemId, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        if (projectId == Guid.Empty || projectItemId == Guid.Empty)
        {
            return ConfigurationRules.Invalid("projectItemId", "Informe o projeto e o item do projeto.");
        }

        // A origem gravada no memorial é a que vale: o id de memorial que o chamador passa nunca acha memorial de outro item (A-8, IDOR).
        var rows = await db.Configurations.Where(c => c.RootId == rootId && c.QuoteItemId == quoteItemId && c.Status != ConfigurationStatus.Cancelled).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return ConfigurationRules.Invalid("quoteItemId", "O memorial não é deste item do orçamento.");
        }

        if (rows.Any(c => (c.ProjectId is not null && c.ProjectId != projectId) || (c.ProjectItemId is not null && c.ProjectItemId != projectItemId)))
        {
            return Error.Conflict("configuration_project_linked", "Este memorial já está vinculado a outro item de projeto.");
        }

        foreach (var row in rows)
        {
            row.ProjectId = projectId;
            row.ProjectItemId = projectItemId;
        }

        return Result.Success();
    }

    public async Task<ValidatedMemorial?> ValidatedForProjectItemAsync(Guid projectItemId, CancellationToken cancellationToken = default)
    {
        if (!Released || projectItemId == Guid.Empty)
        {
            return null;
        }

        // A-4: o item do projeto gravado no memorial (pela aprovação, CFG-03d, ou na origem projeto) acha a raiz; vale a revisão validada e vigente. Duas
        // raízes no mesmo item (orçamento e projeto): a validada mais recente.
        var configuration = await db.Configurations.AsNoTracking()
            .Where(c => c.ProjectItemId == projectItemId && c.Status == ConfigurationStatus.Validated && c.IsCurrent)
            .OrderByDescending(c => c.ValidatedAt).ThenByDescending(c => c.Id).FirstOrDefaultAsync(cancellationToken);
        if (configuration is null)
        {
            return null;
        }

        var lines = await db.ConfigurationLines.AsNoTracking().Where(l => l.ConfigurationId == configuration.Id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        var name = configuration.ValidatedBy is { } by ? (await users.DisplayNamesAsync([by], cancellationToken)).GetValueOrDefault(by) : null;
        return new ValidatedMemorial(configuration.Id, configuration.RootId, configuration.Number, configuration.Revision, configuration.ValidatedHash!, configuration.ValidatedAt!.Value,
            name, configuration.ProductItemId, configuration.CommercialChanged,
            lines.Where(l => !l.IsRemoved && l.ItemId is not null && l.Quantity is not null && l.Pending == PendingKind.None)
                .Select(l => new ValidatedMemorialLine(l.Sequence, l.ItemId!.Value, l.Quantity!.Value, l.UnitId, l.ScrapPct, l.IsAdjusted, l.IsAdjusted ? l.OverrideReason : null)).ToList(),
            await QualityChecksAsync(configuration, cancellationToken));
    }

    /// <summary>
    /// CFG-04c: os itens de conferência da Qualidade (texto gravado na especificação; só rótulo, valor e unidade). Memorial revisado depois do contrato
    /// (<c>commercial_changed</c>): o item cujo valor difere da especificação da revisão vendida ou que não existia nela leva a marca "difere do contrato".
    /// </summary>
    private async Task<IReadOnlyList<ValidatedMemorialCheck>> QualityChecksAsync(Configuration configuration, CancellationToken cancellationToken)
    {
        var spec = (JsonSerializer.Deserialize<List<ConfigurationSpecLine>>(configuration.Specification, ConfiguratorRevisionService.Json) ?? [])
            .Where(l => !string.IsNullOrWhiteSpace(l.CheckText) && l.Pending == PendingKind.None).ToList();
        if (spec.Count == 0)
        {
            return [];
        }

        Dictionary<string, string>? sold = null;
        if (configuration.CommercialChanged)
        {
            var original = await SoldSpecificationAsync(configuration, cancellationToken);
            sold = (original is null ? [] : JsonSerializer.Deserialize<List<ConfigurationSpecLine>>(original, ConfiguratorRevisionService.Json) ?? [])
                .GroupBy(l => l.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        }

        return spec.Select(l => new ValidatedMemorialCheck(l.CheckText!, sold is not null && (!sold.TryGetValue(l.Key, out var was) || !string.Equals(was, l.Value, StringComparison.Ordinal)))).ToList();
    }

    /// <summary>
    /// A especificação do que foi vendido, na mesma noção do CFG-04b: a marca <c>commercial_changed</c> é persistente na cadeia, então o vendido é a última
    /// revisão validada sem a marca da mesma raiz (a do snapshot do contrato: rev 0, ou a revisão do orçamento que foi aprovada). Raiz nova pelo projeto que
    /// já nasceu marcada (CFG-04a I-2) compara com o último memorial validado sem a marca do mesmo item do projeto. <c>null</c> quando não há nenhum.
    /// </summary>
    private async Task<string?> SoldSpecificationAsync(Configuration configuration, CancellationToken cancellationToken)
    {
        var validatedUnmarked = db.Configurations.AsNoTracking().Where(c => c.Id != configuration.Id && c.ValidatedAt != null && !c.CommercialChanged);
        var sameRoot = await validatedUnmarked.Where(c => c.RootId == configuration.RootId && c.Revision < configuration.Revision)
            .OrderByDescending(c => c.Revision).Select(c => c.Specification).FirstOrDefaultAsync(cancellationToken);
        if (sameRoot is not null || configuration.ProjectItemId is not { } projectItem)
        {
            return sameRoot;
        }

        return await validatedUnmarked.Where(c => c.ProjectItemId == projectItem && c.RootId != configuration.RootId)
            .OrderByDescending(c => c.ValidatedAt).Select(c => c.Specification).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, MemorialOrigin>> OriginsAsync(IReadOnlyCollection<Guid> configurationIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configurationIds);
        var ids = configurationIds.Distinct().ToList();
        if (ids.Count == 0 || !Released)
        {
            return new Dictionary<Guid, MemorialOrigin>();
        }

        var rows = await db.Configurations.AsNoTracking().Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.Number, c.Revision, c.ValidatedBy, c.ValidatedAt }).ToListAsync(cancellationToken);
        var people = await users.DisplayNamesAsync(rows.Where(r => r.ValidatedBy is not null).Select(r => r.ValidatedBy!.Value).Distinct().ToList(), cancellationToken);
        return rows.ToDictionary(r => r.Id, r => new MemorialOrigin(r.Id, r.Number, r.Revision, r.ValidatedBy is { } by ? people.GetValueOrDefault(by) : null, r.ValidatedAt));
    }

    private async Task<ConfigurationSummary> SummaryAsync(Configuration c, CancellationToken cancellationToken)
    {
        var all = await db.ConfigurationLines.AsNoTracking().Where(l => l.ConfigurationId == c.Id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        var checks = await db.ConfigurationChecks.AsNoTracking().Where(k => k.ConfigurationId == c.Id).ToListAsync(cancellationToken);
        return await SummaryOfAsync(c, all, checks, saved: true, cancellationToken);
    }

    /// <summary>
    /// O resumo para outro módulo, gravado ou transitório, sempre pelas linhas brutas (quantidade e perda). Motivos de pendência saem em texto fixo por tipo
    /// (I-1): nunca o motivo do motor (nome de tabela, faixa, erro de fórmula) nem rótulo de verificação.
    /// </summary>
    private async Task<ConfigurationSummary> SummaryOfAsync(Configuration c, IReadOnlyList<ConfigurationLine> all, IReadOnlyList<ConfigurationCheck> checks, bool saved,
        CancellationToken cancellationToken)
    {
        var ids = all.Where(l => !l.IsRemoved && l.ItemId is not null).Select(l => l.ItemId!.Value).Concat(c.ProductItemId is { } p ? [p] : []).ToList();
        return SummaryOf(c, all, checks, saved, await FoundAsync(ids, cancellationToken));
    }

    private async Task<Dictionary<Guid, ItemSummary>> FoundAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : (await items.FindAsync(list, cancellationToken)).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
    }

    private static ConfigurationSummary SummaryOf(
        Configuration c, IReadOnlyList<ConfigurationLine> all, IReadOnlyList<ConfigurationCheck> checks, bool saved, IReadOnlyDictionary<Guid, ItemSummary> found)
    {
        var lines = all.Where(l => !l.IsRemoved).OrderBy(l => l.Sequence).ToList();
        var spec = (JsonSerializer.Deserialize<List<ConfigurationSpecLine>>(c.Specification, ConfiguratorRevisionService.Json) ?? []).Select(MemorialRedaction.Spec).ToList();
        PendingKind? productPending = c.ProductItemId is null ? (c.ProductPending == PendingKind.None ? PendingKind.Consult : c.ProductPending) : null;
        var issues = IssuesOf(checks.Select(k => (k.Severity, k.State, MemorialRedaction.CheckMessage(k, canSee: false))), productPending, lines.Where(l => l.Pending != PendingKind.None).Select(l => l.Pending), c.HasPending);
        return new ConfigurationSummary(saved ? c.Id : null, saved ? c.RootId : null, saved ? c.Number : null, c.Revision, c.Status.ToString(), c.ConfiguratorId, c.ConfiguratorRevision,
            c.ProductItemId, c.ProductItemId is { } pid ? found.GetValueOrDefault(pid)?.Code : null, c.HasPending, c.Blocked, issues.Select(i => i.Message).ToList(),
            spec.Select(s => new ConfigurationSpecSummary(s.Label, s.Value, s.Unit, s.Estimated)).ToList(),
            lines.Select(l =>
            {
                var item = l.ItemId is { } id ? found.GetValueOrDefault(id) : null;
                return new ConfigurationLineSummary(l.Sequence, l.GroupName, l.ItemId, item?.Code, item?.Name, l.Quantity, item?.UnitCode, l.Pending != PendingKind.None,
                    l.Pending == PendingKind.None ? null : MemorialRedaction.SalesReason(l.Pending), l.ScrapPct);
            }).ToList(),
            c.ResultHash, c.ValidatedHash, c.ProductItemId is { } prod ? found.GetValueOrDefault(prod)?.Name : null, productPending is { } kind ? MemorialRedaction.SalesProductReason(kind) : null, issues,
            saved ? MemorialRules.ValidatedHash(c, all) : null);
    }

    /// <summary>Os problemas para quem orça: só a mensagem do autor da verificação (nunca rótulo, fórmula ou constante, S-1) e as pendências em texto fixo (I-1).</summary>
    private static List<ConfigurationProblem> IssuesOf(
        IEnumerable<(CheckSeverity Severity, CheckState State, string? Message)> checks, PendingKind? product, IEnumerable<PendingKind> pendingLines, bool hasPending)
    {
        var list = new List<ConfigurationProblem>();
        foreach (var (severity, state, message) in checks.Where(k => k.State != CheckState.Passed))
        {
            if (state == CheckState.Pending)
            {
                list.Add(new ConfigurationProblem("pending", "Depende da Engenharia: uma verificação ainda não pôde ser feita."));
            }
            else
            {
                list.Add(new ConfigurationProblem(severity == CheckSeverity.Block ? "blocked" : "alert", message ?? (severity == CheckSeverity.Block ? "Uma verificação do configurador não passou." : "Confira esta medida.")));
            }
        }

        if (product is { } kind)
        {
            list.Add(new ConfigurationProblem("pending", MemorialRedaction.SalesProductReason(kind)));
        }

        list.AddRange(pendingLines.Select(MemorialRedaction.SalesReason).Select(t => new ConfigurationProblem("pending", t)));
        if (hasPending && !list.Any(i => i.Kind == "pending"))
        {
            list.Add(new ConfigurationProblem("pending", "Depende da Engenharia: há valores que a Engenharia ainda precisa informar."));
        }

        return list.Distinct().ToList();
    }
}
