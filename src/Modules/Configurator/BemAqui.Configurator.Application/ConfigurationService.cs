using System.Text.Json;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Memorial de cálculo (CFG-03a): calcular sem gravar, salvar e numerar (sempre recalculando no servidor), ler, listar, recalcular, ajustar, definir o
/// produto, pedir validação, validar, revisar e cancelar. O cálculo passa pela porta de concorrência e pelo prazo do <see cref="ConfiguratorCalculator"/>
/// e usa sempre a revisão liberada vigente do configurador; o rascunho nunca é usado aqui (só no Simular). Nenhuma rota libera BOM, reserva estoque,
/// gera compra nem muda preço: o motor só sugere. Quem só tem <c>configurator.configure</c> lê só os memoriais que salvou, sem a explicação (S-1).
/// </summary>
public sealed partial class ConfigurationService(
    IConfiguratorDb db,
    ConfiguratorDefinitionLoader loader,
    ConfiguratorCalculator calculator,
    ConfiguratorInventoryPorts ports,
    IItems items,
    ICurrentUser currentUser,
    IUserDirectory users,
    IPermissionChecker permissions,
    INumberSequence numbers,
    IEventPublisher events,
    IAuditWriter audit,
    ITenantContext tenant,
    TimeProvider clock,
    ILogger<ConfigurationService> logger,
    BemAqui.Configurator.Contracts.IQuoteItemOrigins origins,
    BemAqui.Configurator.Contracts.IProjectItemOrigins projectOrigins,
    ConfigurationNotifier notifier)
{
    private static JsonSerializerOptions Json => ConfiguratorRevisionService.Json;

    /// <summary>Quem tem <c>configurator.view</c> lê todos os memoriais e o "Por quê?"; sem ela, só os próprios e sem a explicação (S-1, CA 36).</summary>
    public async Task<bool> CanSeeAllAsync(CancellationToken cancellationToken = default) => await permissions.HasPermissionAsync("configurator", "view", cancellationToken);

    // ---- calcular sem gravar (CA 1 a 5) ----

    /// <summary>"Calcular": o resultado com a revisão liberada vigente, sem gravar nada (nenhum memorial, número, evento ou auditoria).</summary>
    public async Task<Result<ConfigurationView>> CalculateAsync(CalculateConfigurationInput input, CancellationToken cancellationToken = default) =>
        await CalculateAsync(input, await CanSeeAllAsync(cancellationToken), cancellationToken);

    /// <summary>O mesmo cálculo com a visão escolhida por quem chama: o contrato (outros módulos) pede sempre a visão sem explicação (S-1).</summary>
    internal async Task<Result<ConfigurationView>> CalculateAsync(CalculateConfigurationInput input, bool canSee, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var computed = await ComputeAsync(input.ConfiguratorId, (doc, errors) => ConfiguratorSimulationService.FromJson(doc, input.Answers ?? new Dictionary<string, JsonElement>(), errors), cancellationToken);
        if (computed.IsFailure)
        {
            return computed.Error!;
        }

        var c = computed.Value;
        var transient = new Configuration { ConfiguratorId = c.Configurator.Id, Origin = ConfigurationOrigin.Standalone };
        var (calculation, lines, checks) = ToMemorial(c, transient.Id);
        transient.ApplyCalculation(calculation, clock.GetUtcNow(), currentUser.UserId);
        transient.Recount(lines);
        return await BuildViewAsync(transient, lines, checks, c.Configurator, c.Revision, canSee, saved: false, cancellationToken);
    }

    /// <summary>
    /// Calcular sem gravar, para o contrato (CFG-03b B-2): o memorial transitório com as linhas e verificações brutas do motor (com a perda), sem passar pela
    /// tela mascarada. Quem chama decide o que sai para o cliente.
    /// </summary>
    internal async Task<Result<(Configuration Configuration, List<ConfigurationLine> Lines, List<ConfigurationCheck> Checks)>> CalculateTransientAsync(
        Guid configuratorId, IReadOnlyDictionary<string, JsonElement>? answers, CancellationToken cancellationToken)
    {
        var computed = await ComputeAsync(configuratorId, (doc, errors) => ConfiguratorSimulationService.FromJson(doc, answers ?? new Dictionary<string, JsonElement>(), errors), cancellationToken);
        if (computed.IsFailure)
        {
            return computed.Error!;
        }

        var c = computed.Value;
        var transient = new Configuration { ConfiguratorId = c.Configurator.Id, Origin = ConfigurationOrigin.Standalone };
        var (calculation, lines, checks) = ToMemorial(c, transient.Id);
        transient.ApplyCalculation(calculation, clock.GetUtcNow(), currentUser.UserId);
        transient.Recount(lines);
        return (transient, lines, checks);
    }

    // ---- salvar (CA 6, 7) ----

    /// <summary>
    /// "Salvar memorial" (tela do módulo, origem <c>Standalone</c>): recalcula com as respostas recebidas e grava o memorial <c>CFG-AAAA-NNNN</c>, revisão 0,
    /// raiz própria, em sugestão. Linhas, valores ou hash vindos do cliente não existem no contrato da rota (são ignorados).
    /// </summary>
    public Task<Result<ConfigurationView>> SaveAsync(CalculateConfigurationInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return SaveAsync(input.ConfiguratorId, input.Answers, ConfigurationOrigin.Standalone, null, cancellationToken);
    }

    internal async Task<Result<ConfigurationView>> SaveAsync(Guid configuratorId, IReadOnlyDictionary<string, JsonElement>? answers, ConfigurationOrigin origin, Guid? quoteItemId,
        CancellationToken cancellationToken)
    {
        var created = await CreateAsync(configuratorId, answers, origin, quoteItemId, cancellationToken);
        if (created.IsFailure)
        {
            return created.Error!;
        }

        return await GetAsync(created.Value.Id, cancellationToken);
    }

    internal Task<Result<Configuration>> CreateAsync(Guid configuratorId, IReadOnlyDictionary<string, JsonElement>? answers, ConfigurationOrigin origin, Guid? quoteItemId,
        CancellationToken cancellationToken, Guid? projectId = null, Guid? projectItemId = null) =>
        CreateAsync(configuratorId, (doc, errors) => ConfiguratorSimulationService.FromJson(doc, answers ?? new Dictionary<string, JsonElement>(), errors), origin, quoteItemId, cancellationToken,
            projectId, projectItemId);

    internal async Task<Result<Configuration>> CreateAsync(
        Guid configuratorId, Func<DefinitionDoc, Dictionary<string, List<string>>, Dictionary<string, InputValue>> answers, ConfigurationOrigin origin, Guid? quoteItemId,
        CancellationToken cancellationToken, Guid? projectId = null, Guid? projectItemId = null)
    {
        var computed = await ComputeAsync(configuratorId, answers, cancellationToken);
        if (computed.IsFailure)
        {
            return computed.Error!;
        }

        var now = clock.GetUtcNow();
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var configuration = new Configuration
        {
            RootId = Guid.CreateVersion7(),
            Number = await numbers.NextAsync(ConfigurationRules.DocType, cancellationToken),
            Revision = 0,
            ConfiguratorId = configuratorId,
            Origin = origin,
            QuoteItemId = quoteItemId,
            ProjectId = projectId,
            ProjectItemId = projectItemId,
            CreatedAt = now,
            CreatedBy = currentUser.UserId,
        };
        var (calculation, lines, checks) = ToMemorial(computed.Value, configuration.Id);
        configuration.ApplyCalculation(calculation, now, currentUser.UserId);
        configuration.Recount(lines);
        if (origin == ConfigurationOrigin.Project && projectItemId is { } linkedItem)
        {
            // CFG-04a I-2 (CA 13): uma raiz nova pelo projeto não escapa da marca: se o item já tem memorial validado vigente e as respostas "muda o que foi
            // vendido" diferem das dele, nasce marcada. A exigência de configurator.approve fica com a story que expuser a rota (CFG-04b): o contrato não leva usuário.
            var validated = await db.Configurations.AsNoTracking().Where(c => c.ProjectItemId == linkedItem && c.Status == ConfigurationStatus.Validated && c.IsCurrent)
                .OrderByDescending(c => c.ValidatedAt).Select(c => new { c.Inputs, c.CommercialChanged }).FirstOrDefaultAsync(cancellationToken);
            if (validated is not null)
            {
                var keys = computed.Value.Revision.Definition.Questions.Where(q => q.IsCommercial).Select(q => q.Key).ToHashSet(StringComparer.Ordinal);
                configuration.CommercialChanged = validated.CommercialChanged || MemorialRules.CommercialChanged(validated.Inputs, configuration.Inputs, keys);
            }
        }

        db.Configurations.Add(configuration);
        db.ConfigurationLines.AddRange(lines);
        db.ConfigurationChecks.AddRange(checks);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return configuration;
    }

    // ---- ler e listar (CA 10 a 15, 34 a 36) ----

    public async Task<Result<ConfigurationView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var canSee = await CanSeeAllAsync(cancellationToken);
        var configuration = await VisibleAsync(id, canSee, tracked: false, cancellationToken);
        if (configuration is null)
        {
            return ConfigurationRules.NotFound();
        }

        return await ViewOfAsync(configuration, canSee, cancellationToken);
    }

    private async Task<Result<ConfigurationView>> ViewOfAsync(Configuration configuration, bool canSee, CancellationToken cancellationToken)
    {
        var lines = await db.ConfigurationLines.AsNoTracking().Where(l => l.ConfigurationId == configuration.Id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        var checks = await db.ConfigurationChecks.AsNoTracking().Where(c => c.ConfigurationId == configuration.Id).ToListAsync(cancellationToken);
        var configurator = await db.Configurators.IgnoreQueryFilters().AsNoTracking().FirstAsync(c => c.Id == configuration.ConfiguratorId, cancellationToken);
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstAsync(r => r.Id == configuration.ConfiguratorRevisionId, cancellationToken);
        return await BuildViewAsync(configuration, lines, checks, configurator, revision, canSee, saved: true, cancellationToken);
    }

    /// <summary>O memorial, se existe e se quem pede pode lê-lo (sem <c>configurator.view</c>, só o que ele mesmo salvou): senão, nulo (404, IDOR).</summary>
    private async Task<Configuration?> VisibleAsync(Guid id, bool canSee, bool tracked, CancellationToken cancellationToken)
    {
        var query = tracked ? db.Configurations : db.Configurations.AsNoTracking();
        var me = currentUser.UserId;
        return canSee
            ? await query.FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            : me is null ? null : await query.FirstOrDefaultAsync(c => c.Id == id && c.CreatedBy == me, cancellationToken);
    }

    /// <summary>Lista Memoriais (CA 34): abas A validar (padrão), Validados e Todos, filtro "Pedidas" e busca por número; paginação no servidor.</summary>
    public async Task<PagedList<ConfigurationRow>> ListAsync(ConfigurationFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        var query = db.Configurations.AsNoTracking();
        if (!await CanSeeAllAsync(cancellationToken))
        {
            var me = currentUser.UserId;
            query = query.Where(c => c.CreatedBy == me);
        }

        query = filter.Tab switch
        {
            "all" => query,
            "validated" => query.Where(c => c.Status == ConfigurationStatus.Validated),
            _ => query.Where(c => c.Status == ConfigurationStatus.Suggested),
        };
        if (filter.Requested)
        {
            query = query.Where(c => c.ValidationRequestedAt != null);
        }

        if (!string.IsNullOrWhiteSpace(filter.Q))
        {
            var term = filter.Q.Trim();
            term = "%" + Escape(term.Length > 40 ? term[..40] : term) + "%";
            query = query.Where(c => EF.Functions.ILike(c.Number, term, "\\"));
        }

        var result = await query.OrderByDescending(c => c.ValidationRequestedAt != null).ThenByDescending(c => c.CalculatedAt).ThenByDescending(c => c.Revision)
            .ToPagedListAsync(page, cancellationToken);
        var configuratorIds = result.Items.Select(c => c.ConfiguratorId).Distinct().ToList();
        var names = await db.Configurators.IgnoreQueryFilters().AsNoTracking().Where(c => configuratorIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var released = await ReleasedRevisionsAsync(configuratorIds, cancellationToken);
        var products = await ItemsAsync(result.Items.Where(c => c.ProductItemId is not null).Select(c => c.ProductItemId!.Value), cancellationToken);
        var people = await NamesAsync(result.Items.SelectMany(c => new[] { c.CalculatedBy, c.ValidationRequestedBy, c.ValidatedBy }), cancellationToken);
        var rows = result.Items.Select(c =>
        {
            var product = c.ProductItemId is { } pid ? products.GetValueOrDefault(pid) : null;
            return new ConfigurationRow(c.Id, c.RootId, c.Number, c.Revision, c.Status, names.GetValueOrDefault(c.ConfiguratorId) ?? string.Empty, product?.Code, product?.Name, c.Origin,
                c.QuoteItemId, Name(people, c.CalculatedBy), c.CalculatedAt, c.ValidationRequestedAt, Name(people, c.ValidationRequestedBy), c.ValidatedAt, Name(people, c.ValidatedBy),
                c.HasPending, c.UsesUnvalidated, IsOutdated(c, released), c.Blocked);
        }).ToList();
        return new PagedList<ConfigurationRow>(rows, result.Page, result.PageSize, result.Total);
    }

    private static string Escape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    private static bool IsOutdated(Configuration c, Dictionary<Guid, Guid> released) =>
        c.IsSuggested && released.TryGetValue(c.ConfiguratorId, out var current) && current != c.ConfiguratorRevisionId;

    private async Task<Dictionary<Guid, Guid>> ReleasedRevisionsAsync(List<Guid> configuratorIds, CancellationToken cancellationToken) =>
        configuratorIds.Count == 0
            ? []
            : await db.ConfiguratorRevisions.AsNoTracking().Where(r => configuratorIds.Contains(r.ConfiguratorId) && r.Status == RevisionStatus.Released)
                .ToDictionaryAsync(r => r.ConfiguratorId, r => r.Id, cancellationToken);

    private async Task<Dictionary<Guid, ItemSummary>> ItemsAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : (await items.FindAsync(list, cancellationToken)).Where(i => !i.IsDeleted).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>Nomes de quem calculou, pediu e validou: uma consulta só para a página inteira (M7).</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return list.Count == 0 ? new Dictionary<Guid, string>() : await users.DisplayNamesAsync(list, cancellationToken);
    }

    private static string? Name(IReadOnlyDictionary<Guid, string> people, Guid? id) => id is { } value ? people.GetValueOrDefault(value) : null;

    // ---- cálculo ----

    internal sealed record Computed(
        ProductConfigurator Configurator,
        ConfiguratorRevision Revision,
        Dictionary<string, InputValue> Inputs,
        List<string> Estimated,
        SimulationView Sim,
        CalculationOutput Output);

    /// <summary>
    /// Calcula com a revisão liberada vigente: configurador inexistente (ou de outro tenant) é 404; excluído, inativo ou sem revisão liberada é 409
    /// <c>configurator_not_released</c> (CA 4). As respostas são conferidas por chave (422 no campo <c>inputs.chave</c>, CA 3) e as de Engenharia sem valor
    /// recebem o valor inicial, marcadas "Estimado" (S-7). A montagem e o cálculo rodam dentro da porta (semáforos e prazo, CA 5).
    /// </summary>
    internal async Task<Result<Computed>> ComputeAsync(
        Guid configuratorId,
        Func<DefinitionDoc, Dictionary<string, List<string>>, Dictionary<string, InputValue>> answers,
        CancellationToken cancellationToken)
    {
        var configurator = await db.Configurators.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(c => c.Id == configuratorId, cancellationToken);
        if (configurator is null)
        {
            return ConfigurationRules.ConfiguratorNotFound();
        }

        var revision = configurator.IsDeleted || !configurator.IsActive
            ? null
            : await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.ConfiguratorId == configuratorId && r.Status == RevisionStatus.Released, cancellationToken);
        if (revision is null)
        {
            return ConfigurationRules.NotReleased();
        }

        var doc = revision.Definition;
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var informed = answers(doc, errors);
        if (errors.Count > 0)
        {
            return InputError(errors);
        }

        var (inputs, estimated) = MemorialRules.FillEstimates(doc, informed);
        CompiledDefinition? definition = null;
        var calculated = await calculator.CalculateAsync(
            async ct =>
            {
                var compiled = await loader.CompileRevisionAsync(revision, ct);
                if (compiled.IsFailure)
                {
                    return compiled.Error!;
                }

                definition = compiled.Value;
                var converter = doc.Lines.Any(l => l.UnitId is not null) ? await ports.LoadUnitConverterAsync(definition.ItemsById.Keys.ToList(), ct) : null;
                return new PreparedCalculation(definition, inputs, converter);
            },
            includeExplanation: true,
            cancellationToken);
        if (calculated.IsFailure)
        {
            LogRefused(calculated.Error!.Code, tenant.Tenant?.Id, currentUser.UserId, configuratorId);
            return calculated.Error!;
        }

        var output = calculated.Value;
        switch (output.Result.Status)
        {
            case CalculationStatus.InvalidInputs:
                foreach (var issue in output.Result.InputIssues)
                {
                    ConfiguratorSimulationService.Add(errors, issue.Key, issue.Message);
                }

                return InputError(errors);
            case CalculationStatus.Aborted:
                LogAborted(tenant.Tenant?.Id, currentUser.UserId, configuratorId, output.Result.Steps);
                return Error.Validation(ConfiguratorSimulationService.LimitCode, ConfiguratorSimulationService.LimitMessage);
        }

        var result = output.Result;
        var ids = result.Lines.Where(l => l.ItemId is not null).Select(l => l.ItemId!.Value).Concat(result.Product?.ItemId is { } product ? [product] : []);
        var found = await ItemsAsync(ids, cancellationToken);
        var sim = SimulationBuilder.Build(revision, doc, definition!, inputs, output, null, found, 0);
        return new Computed(configurator, revision, inputs, estimated, sim, output);
    }

    private static Error InputError(Dictionary<string, List<string>> errors)
    {
        var fields = errors.ToDictionary(e => "inputs." + e.Key, e => e.Value.ToArray(), StringComparer.Ordinal);
        return Error.Validation("validation", errors.Values.First()[0], fields);
    }

    /// <summary>As respostas gravadas, para recalcular: as que não são mais pergunta (ou mudaram de tipo) ficam de fora; as estimadas são preenchidas de novo.</summary>
    private static Dictionary<string, InputValue> StoredAnswers(DefinitionDoc doc, Configuration configuration)
    {
        var questions = doc.Questions.ToDictionary(q => q.Key, StringComparer.Ordinal);
        return MemorialRules.FromDocs(configuration.Inputs, configuration.EstimatedKeys)
            .Where(a => questions.TryGetValue(a.Key, out var q) && Fits(q.Kind, a.Value.Kind))
            .ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal);
    }

    private static bool Fits(QuestionKind question, InputKind input) => question switch
    {
        QuestionKind.Boolean => input == InputKind.Logical,
        QuestionKind.Option => input == InputKind.Text,
        _ => input == InputKind.Number,
    };

    /// <summary>Do resultado calculado para o que o memorial grava: o cabeçalho (com os documentos derivados em JSON), as linhas e as verificações.</summary>
    private static (MemorialCalculation Calculation, List<ConfigurationLine> Lines, List<ConfigurationCheck> Checks) ToMemorial(Computed c, Guid configurationId)
    {
        var doc = c.Revision.Definition;
        var sim = c.Sim;
        var result = c.Output.Result;
        var estimated = c.Estimated.ToHashSet(StringComparer.Ordinal);
        var values = result.Values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
        var valueList = doc.Variables.Where(v => values.ContainsKey(v.Key)).Select(v =>
        {
            var value = values[v.Key];
            var whyId = sim.Why.ContainsKey("calc:" + v.Key) ? "calc:" + v.Key : null;
            return new ConfigurationValue(v.Key, v.Label, SimulationBuilder.Text(value, v.Decimals), v.UnitLabel, SimulationBuilder.KindOf(value), whyId);
        }).ToList();
        var spec = sim.Specification.Select(s => new ConfigurationSpecLine(s.Key, s.Label, s.Value, s.Unit, s.IsCalculation, s.Pending, !s.IsCalculation && estimated.Contains(s.Key), s.WhyId, s.CheckText)).ToList();
        var notes = sim.Pendings.Where(p => p.Source is "calculation" or "check" or "rule_error")
            .Select(p => new ConfigurationNote(p.Source, p.Pending, p.Title, p.Reason, p.WhyId)).ToList();
        var calculation = new MemorialCalculation(
            c.Revision.Id,
            c.Revision.Revision,
            c.Revision.DefinitionHash,
            result.EngineVersion,
            MemorialRules.ToDocs(c.Inputs),
            c.Estimated,
            JsonSerializer.Serialize(valueList, Json),
            JsonSerializer.Serialize(spec, Json),
            JsonSerializer.Serialize(sim.Why, Json),
            JsonSerializer.Serialize(notes, Json),
            notes.Count,
            sim.Product?.Item?.Id,
            sim.Product?.Pending ?? PendingKind.Consult,
            sim.Product?.Reason,
            UnvalidatedConstants(doc, c.Output.Explanation),
            sim.Blocked,
            result.ResultHash ?? string.Empty);
        var lines = result.Lines.Select(l => ConfigurationLine.FromRule(configurationId, l, l.PendingReason is { } reason ? SimulationBuilder.Friendly(reason) : null)).ToList();
        // S-1: o rótulo gravado é a mensagem do autor (texto de tela), nunca a frase da regra (fórmula, rótulos de cálculo e de constante); a frase é montada na
        // leitura só para quem tem configurator.view.
        var messages = doc.Checks.Where(d => d.Id is not null).ToDictionary(d => d.Id!.Value, d => d.Message);
        var checks = sim.Checks.Select(k => new ConfigurationCheck
        {
            ConfigurationId = configurationId,
            CheckId = k.Id,
            Severity = k.Severity,
            State = k.State,
            Label = Cut(messages.GetValueOrDefault(k.Id) is { Length: > 0 } message ? message : "Verificação", 300),
            Message = k.Message is null ? null : Cut(k.Message, 500),
        }).ToList();
        return (calculation, lines, checks);
    }

    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;

    /// <summary>Rótulos das constantes técnicas "A validar" que alguma fórmula usou neste cálculo (CA 13).</summary>
    private static List<string> UnvalidatedConstants(DefinitionDoc doc, CalculationExplanation? explanation)
    {
        var pending = doc.Constants.Where(k => k.ValidationStatus == ValidationStatus.ToValidate).ToList();
        if (pending.Count == 0 || explanation is null)
        {
            return [];
        }

        var used = new HashSet<string>(StringComparer.Ordinal);
        void Collect(FormulaExplanation? e)
        {
            if (e is not null)
            {
                used.UnionWith(e.Names.Select(n => n.Name));
            }
        }

        foreach (var entry in explanation.Calculations)
        {
            Collect(entry.Explanation);
        }

        Collect(explanation.Product);
        foreach (var rule in explanation.Rules)
        {
            Collect(rule.Condition);
            Collect(rule.Item);
            Collect(rule.Quantity);
            Collect(rule.Scrap);
        }

        foreach (var check in explanation.Checks)
        {
            Collect(check.Explanation);
        }

        return pending.Where(k => used.Contains(k.Key)).Select(k => k.Label).ToList();
    }

    // ---- a tela ----

    private async Task<ConfigurationView> BuildViewAsync(
        Configuration c, IReadOnlyList<ConfigurationLine> lines, IReadOnlyList<ConfigurationCheck> checks, ProductConfigurator configurator, ConfiguratorRevision revision, bool canSee, bool saved,
        CancellationToken cancellationToken)
    {
        var released = await db.ConfiguratorRevisions.AsNoTracking().Where(r => r.ConfiguratorId == c.ConfiguratorId && r.Status == RevisionStatus.Released)
            .FirstOrDefaultAsync(cancellationToken);
        var outdated = c.IsSuggested && released is not null && released.Id != c.ConfiguratorRevisionId;
        var itemIds = lines.SelectMany(l => new[] { l.ItemId, l.OriginalItemId }).Append(c.ProductItemId).Where(i => i is not null).Select(i => i!.Value);
        var found = await ItemsAsync(itemIds, cancellationToken);
        SimItem? Item(Guid? id) => id is { } value
            ? found.TryGetValue(value, out var i) ? new SimItem(i.Id, i.Code, i.Name, i.UnitCode, i.IsActive) : new SimItem(value, value.ToString("D")[..8], "Item não encontrado", string.Empty, false)
            : null;
        var people = await NamesAsync([c.CalculatedBy, c.ValidationRequestedBy, c.ValidatedBy], cancellationToken);
        var doc = revision.Definition;
        var questions = doc.Questions.ToDictionary(q => q.Key, StringComparer.Ordinal);
        var estimated = c.EstimatedKeys.ToHashSet(StringComparer.Ordinal);
        var answers = c.Inputs.Select(a =>
        {
            var q = questions.GetValueOrDefault(a.Key);
            var text = a.Kind switch
            {
                InputKind.Logical => a.Value == "true" ? "Sim" : "Não",
                InputKind.Text => SimulationBuilder.OptionLabel(q, a.Value),
                _ => a.Value,
            };
            return new ConfigurationAnswer(a.Key, q?.Label ?? a.Key, text, a.Value, q?.UnitLabel, estimated.Contains(a.Key), q?.AnsweredBy ?? AnsweredBy.Sales);
        }).ToList();
        // S-1 e M1: sem configurator.view, nada de explicação, frase de regra, rótulo de cálculo ou de constante, chave, tabela, id de regra ou de verificação.
        var why = canSee ? JsonSerializer.Deserialize<Dictionary<string, SimWhy>>(c.Explanation, Json) : null;
        var spec = (JsonSerializer.Deserialize<List<ConfigurationSpecLine>>(c.Specification, Json) ?? [])
            .Select(s => canSee ? s : MemorialRedaction.Spec(s)).ToList();
        var values = canSee ? JsonSerializer.Deserialize<List<ConfigurationValue>>(c.Values, Json) : null;
        var notes = (JsonSerializer.Deserialize<List<ConfigurationNote>>(c.Notes, Json) ?? [])
            .Select(n => canSee ? n : MemorialRedaction.Note(n)).ToList();
        var lineViews = lines.OrderBy(l => l.Sequence).Select(l => new ConfigurationLineView(saved ? l.Id : null, l.Sequence, l.GroupName, Item(l.ItemId), l.Quantity,
            canSee ? l.ScrapPct : null, l.Source, l.Pending, canSee ? l.PendingReason : MemorialRedaction.Reason(l.Pending), l.IsAdjusted, l.OverrideReason, Item(l.OriginalItemId),
            l.OriginalQuantity, l.OriginalPending, l.IsRemoved,
            canSee ? l.RuleIds.Select(r => "rule:" + r.ToString("D")).Where(id => why?.ContainsKey(id) == true).ToList() : null)).ToList();
        var checkDocs = canSee ? doc.Checks.Where(d => d.Id is not null).GroupBy(d => d.Id!.Value).ToDictionary(g => g.Key, g => g.First()) : [];
        var checkViews = checks.Select(k => new ConfigurationCheckView(canSee ? k.CheckId : null, k.Severity, k.State, MemorialRedaction.CheckLabel(k, checkDocs.GetValueOrDefault(k.CheckId), canSee),
            MemorialRedaction.CheckMessage(k, canSee), canSee && why?.ContainsKey("check:" + k.CheckId.ToString("D")) == true ? "check:" + k.CheckId.ToString("D") : null)).ToList();
        var productReason = c.ProductItemId is not null ? null : canSee ? c.ProductReason : MemorialRedaction.Reason(c.ProductPending);
        var product = new ConfigurationProduct(Item(c.ProductItemId), c.ProductItemId is null ? c.ProductPending : PendingKind.None, productReason,
            c.ProductDefinedReason is not null, c.ProductDefinedReason, canSee && why?.ContainsKey("product") == true ? "product" : null);
        var issues = c.IsSuggested
            ? MemorialRules.Issues(c, lines, checks, outdated, c.NotePendingCount, detailed: canSee).Select(i => new ConfigurationIssue(i.Kind, i.Title, saved ? i.LineId : null)).ToList()
            : [];
        // As perguntas da revisão liberada vigente, para o formulário de "Recalcular" (só enquanto o memorial é sugestão).
        var current = c.IsSuggested && released is not null ? released.Definition.Questions : null;
        return new ConfigurationView(
            saved ? c.Id : null, saved ? c.RootId : null, saved ? c.Number : null, c.Revision, c.Status, c.IsCurrent, c.Version, configurator.Id, configurator.Code, configurator.Name,
            c.ConfiguratorRevisionId, c.ConfiguratorRevision, outdated, c.EngineVersion, c.Origin, c.QuoteItemId, c.ProjectId, c.ProjectItemId, answers, c.EstimatedKeys, product, spec,
            values, checkViews, lineViews, notes, issues, why, c.UsesUnvalidated, canSee ? c.UnvalidatedConstants : null, c.HasPending, c.Blocked, c.LineCount, c.AdjustmentCount,
            c.ResultHash, c.ValidatedHash, saved ? c.CalculatedAt : null, Name(people, c.CalculatedBy), c.ValidationRequestedAt, Name(people, c.ValidationRequestedBy), c.ValidatedAt,
            Name(people, c.ValidatedBy), c.ValidationNotes, c.ResponsibleRegister, c.CancelledAt, c.CancelReason, canSee, current, c.CommercialChanged);
    }
}

public sealed partial class ConfigurationService
{
    // Log estruturado sem as respostas: só tenant, usuário e configurador.
    [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "Cálculo do memorial recusado ({Code}): tenant {TenantId}, usuário {UserId}, configurador {ConfiguratorId}.")]
    private partial void LogRefused(string code, Guid? tenantId, Guid? userId, Guid configuratorId);

    [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "Cálculo do memorial abortado por limite: tenant {TenantId}, usuário {UserId}, configurador {ConfiguratorId}, {Steps} passos.")]
    private partial void LogAborted(Guid? tenantId, Guid? userId, Guid configuratorId, int steps);
}
