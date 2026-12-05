using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Revisão do configurador (CFG-01b CA 7 a 31): ler, salvar o rascunho inteiro (definição como documento, tabelas à parte), liberar, revisar, descartar e
/// marcar constantes como validadas. A validação e a normalização são do domínio (<see cref="DefinitionValidator"/>); a checagem completa do motor
/// (<see cref="DefinitionChecker"/>: ciclos, tipos, limites e item) é obrigatória em todo salvar. O item é só um id, conferido no Estoque em lote (ADR 0006).
/// </summary>
public sealed partial class ConfiguratorRevisionService(
    IConfiguratorDb db, IItems items, ConfiguratorInventoryPorts ports, ICurrentUser currentUser, IUserDirectory users, IEventPublisher events, TimeProvider clock,
    IAuditWriter audit, ITenantContext tenant, ConfiguratorImportGate importGate, ConfiguratorTestCaseRunner testCases)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public async Task<Result<RevisionView>> GetAsync(Guid configuratorId, Guid revisionId, CancellationToken cancellationToken = default)
    {
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        if (revision is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        var tables = await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken);
        return await ViewAsync(revision, tables, cancellationToken);
    }

    /// <summary>
    /// "Salvar rascunho" (CA 26): o documento e só as tabelas que mudaram, numa transação, com a versão aberta. Toda gravação sobe a versão da revisão
    /// (inclusive a que só mexe em tabela). A auditoria recebe uma entrada com os hashes e o resumo (CA 37).
    /// </summary>
    public async Task<Result<RevisionView>> SaveAsync(Guid configuratorId, Guid revisionId, SaveRevisionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(configuratorId, revisionId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var revision = loaded.Value;
        var existing = await db.ConfiguratorTables.Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken);
        var currentDocs = existing.Select(ToDoc).ToList();
        var reference = await ReferenceAsync(revision, cancellationToken);
        var bag = new ValidationBag();

        var removed = (input.RemovedTableIds ?? []).Distinct().ToList();
        foreach (var id in removed.Where(id => existing.All(t => t.TableId != id)))
        {
            bag.Add("removedTableIds", "Tabela desconhecida nesta revisão: " + id.ToString("D") + ".");
        }

        foreach (var id in removed.Where(id => (input.Tables ?? []).Any(t => t?.Id == id)))
        {
            bag.Add("removedTableIds", "A tabela " + id.ToString("D") + " veio para salvar e para excluir ao mesmo tempo.");
        }

        var incomingIds = (input.Tables ?? []).Where(t => t?.Id is not null).Select(t => t.Id!.Value).ToHashSet();
        var context = new ValidationContext
        {
            NewId = Guid.CreateVersion7,
            Existing = revision.Definition,
            ExistingTables = currentDocs.ToDictionary(t => t.Id!.Value),
            Reference = reference?.Definition,
            ReferenceTables = reference?.Tables.ToDictionary(t => t.Id!.Value) ?? [],
            UntouchedTableKeys = currentDocs.Where(t => !incomingIds.Contains(t.Id!.Value) && !removed.Contains(t.Id!.Value)).Select(t => t.Key).ToHashSet(StringComparer.Ordinal),
            KnownItemIds = ItemIdsOf(currentDocs),
        };
        var incoming = input.Definition ?? DefinitionDoc.Empty;
        if (FormulaRenamer.Plan(revision.Definition, incoming) is { Count: > 0 } renames)
        {
            // Troca cruzada ou em cadeia (a→b com b→a) não tem leitura segura: recusa em vez de gravar só parte das trocas.
            if (FormulaRenamer.Conflict(renames) is { } tangled)
            {
                return ConfiguratorRules.Invalid("definition", tangled);
            }

            // CFG-02d CA 9: "Renomear" confirmado; as fórmulas livres que citam a chave antiga saem reescritas na mesma gravação (regra pronta aponta pelo id).
            // As respostas dos casos de teste (CFG-02c) são guardadas pela chave da pergunta e acompanham a troca sempre.
            incoming = input.RewriteFormulas ? FormulaRenamer.Apply(incoming, renames).Definition : FormulaRenamer.RewriteScenarios(incoming, renames);
        }

        var content = DefinitionValidator.Validate(incoming, input.Tables ?? [], context, bag);
        for (var t = 0; t < content.Tables.Count; t++)
        {
            if (content.Tables[t].Id is { } id && existing.Any(e => e.TableId == id) && content.Tables[t].Version is null)
            {
                bag.Add($"tables[{t}].version", "Informe a versão da tabela que você abriu.");
            }
        }

        var after = currentDocs.Where(t => !incomingIds.Contains(t.Id!.Value) && !removed.Contains(t.Id!.Value)).Concat(content.Tables).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        var knownExpected = revision.Definition.Scenarios.SelectMany(s => s.Expected ?? []).Select(e => e.ItemId).ToHashSet();
        var newExpected = content.Definition.Scenarios.SelectMany((s, si) => (s.Expected ?? []).Select((e, ei) => (Scenario: si, Line: ei, e.ItemId))).Where(x => !knownExpected.Contains(x.ItemId)).ToList();
        var itemMap = await ItemsByIdAsync(ItemIdsOf(after).Concat(content.ItemReferences.Select(r => r.ItemId)).Concat(newExpected.Select(x => x.ItemId)).ToHashSet(), cancellationToken);
        foreach (var expected in newExpected.Where(x => !itemMap.TryGetValue(x.ItemId, out var item) || item.IsDeleted))
        {
            bag.Add($"scenarios[{expected.Scenario}].expected[{expected.Line}].itemId", "Item não encontrado entre os cadastrados. Escolha o item pelo código.");
        }

        foreach (var itemRef in content.ItemReferences.Where(r => r.IsNew))
        {
            if (!itemMap.TryGetValue(itemRef.ItemId, out var item) || item.IsDeleted || !item.IsActive)
            {
                // Mesma mensagem para item inexistente, excluído, inativo ou de outro tenant: não revela o que existe fora do tenant (CA 25).
                bag.Add($"tables[{itemRef.TableIndex}].rows[{itemRef.RowIndex}].cells.{itemRef.ColumnKey}", "Item não encontrado entre os ativos. Escolha o item pela busca.");
            }
        }

        var definition = content.Definition;
        if (bag.IsEmpty)
        {
            // CFG-02a: gera as regras prontas, mantém a fórmula livre e confere a definição inteira (ciclos, tipos, limites, itens).
            var kit = await LoadKitAsync(definition, after, cancellationToken);
            var assembled = RuleAssembler.Assemble(new AssemblyInput(definition, after, revision.Definition, kit.Items, kit.Units, kit.UnitIds.Contains), bag);
            if (bag.IsEmpty)
            {
                AddEngineIssues(assembled.Definition, assembled.Unassigned, content.Tables, bag);
                definition = assembled.Definition;
            }
        }

        if (!bag.IsEmpty)
        {
            return Invalid(bag);
        }

        // Versão da tabela velha é conflito mesmo sem mudar o conteúdo (sem UPDATE o EF não confere o token sozinho).
        if (content.Tables.Any(t => existing.FirstOrDefault(e => e.TableId == t.Id!.Value) is { } e && t.Version != e.Version))
        {
            return ConfiguratorRules.Stale();
        }

        var hash = DefinitionHasher.Compute(definition, after);
        var summary = ChangeSummary.Between(revision.Definition, currentDocs, definition, after, revision.DefinitionHash, hash);
        db.Entry(revision).Property(r => r.Version).OriginalValue = input.Version;
        revision.Replace(definition, hash, after.Count, JsonSerializer.Serialize(summary, Json), clock.GetUtcNow(), currentUser.UserId);
        foreach (var table in content.Tables)
        {
            var entity = existing.FirstOrDefault(e => e.TableId == table.Id!.Value);
            if (entity is null)
            {
                entity = new ConfiguratorTable { RevisionId = revision.Id, TableId = table.Id!.Value };
                db.ConfiguratorTables.Add(entity);
            }
            else
            {
                db.Entry(entity).Property(e => e.Version).OriginalValue = table.Version!.Value;
            }

            Fill(entity, table);
        }

        db.ConfiguratorTables.RemoveRange(existing.Where(e => removed.Contains(e.TableId)));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfiguratorRules.Stale();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfiguratorRules.TableKeyIndex))
        {
            return ConfiguratorRules.Invalid("tables", "Duas tabelas usam a mesma chave.");
        }

        return await ViewAsync(revision, await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken), cancellationToken);
    }

    /// <summary>
    /// "Marcar como validado" (CA 18): a constante com valor passa a "Validado por" quem aprovou, no rascunho. O ato fica na auditoria com a chave e o valor
    /// (o resumo da revisão), com quem e quando. Constante vazia não é validada. Mudar o valor depois volta a "A validar" (no salvar).
    /// </summary>
    public async Task<Result<RevisionView>> ValidateConstantsAsync(Guid configuratorId, Guid revisionId, ValidateConstantsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(configuratorId, revisionId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var revision = loaded.Value;
        var ids = (input.ConstantIds ?? []).Distinct().ToList();
        if (ids.Count == 0)
        {
            return ConfiguratorRules.Invalid("constantIds", "Escolha ao menos uma constante técnica.");
        }

        var bag = new ValidationBag();
        var now = clock.GetUtcNow();
        var marked = new List<ValidatedConstant>();
        var constants = revision.Definition.Constants.ToList();
        foreach (var id in ids)
        {
            var index = constants.FindIndex(c => c.Id == id);
            if (index < 0)
            {
                bag.Add("constantIds", "Constante técnica desconhecida nesta revisão.");
            }
            else if (constants[index].Value is null)
            {
                bag.Add("constantIds", $"A constante '{constants[index].Label}' está sem valor e não pode ser validada.");
            }
            else
            {
                constants[index] = constants[index] with { ValidationStatus = ValidationStatus.Validated, ValidatedAt = now, ValidatedBy = currentUser.UserId };
                marked.Add(new ValidatedConstant(constants[index].Key, constants[index].Value));
            }
        }

        if (!bag.IsEmpty)
        {
            return Invalid(bag);
        }

        var tables = await db.ConfiguratorTables.Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken);
        var definition = revision.Definition with { Constants = constants };
        var hash = DefinitionHasher.Compute(definition, tables.Select(ToDoc));
        var summary = new ChangeSummary("validated", revision.DefinitionHash, hash, new Counts(0, 0, 0), new Counts(0, 0, 0), [], marked);
        db.Entry(revision).Property(r => r.Version).OriginalValue = input.Version;
        revision.Replace(definition, hash, tables.Count, JsonSerializer.Serialize(summary, Json), now, currentUser.UserId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfiguratorRules.Stale();
        }

        return await ViewAsync(revision, tables, cancellationToken);
    }

    /// <summary>"Descartar rascunho" (CA 32): só o rascunho é apagado, e não o único (revisão 0 sem liberada se resolve excluindo o configurador).</summary>
    public async Task<Result> DiscardAsync(Guid configuratorId, Guid revisionId, VersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(configuratorId, revisionId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var revision = loaded.Value;
        if (!await db.ConfiguratorRevisions.AnyAsync(r => r.ConfiguratorId == configuratorId && r.Id != revisionId, cancellationToken))
        {
            return Error.Conflict("cannot_discard_first_draft", "Este é o único rascunho do configurador. Para descartá-lo, exclua o configurador.");
        }

        db.Entry(revision).Property(r => r.Version).OriginalValue = input.Version;
        db.ConfiguratorTables.RemoveRange(await db.ConfiguratorTables.Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken));
        db.ConfiguratorRevisions.Remove(revision);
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

    /// <summary>
    /// "Revisar" (CA 31): cria a revisão N + 1 em rascunho com a definição e as tabelas copiadas e os ids preservados; a liberada continua valendo até a nova
    /// ser liberada. Duas revisões ao mesmo tempo: o índice único do rascunho deixa uma, a outra recebe 409.
    /// </summary>
    public async Task<Result<RevisionView>> ReviseAsync(Guid configuratorId, Guid revisionId, VersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var released = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        if (released is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        if (released.Status != RevisionStatus.Released)
        {
            return Error.Conflict("revision_not_released", "Só a revisão liberada vigente é revisada.");
        }

        if (released.Version != input.Version)
        {
            return ConfiguratorRules.Stale();
        }

        if (await db.ConfiguratorRevisions.AnyAsync(r => r.ConfiguratorId == configuratorId && r.Status == RevisionStatus.Draft, cancellationToken))
        {
            return DraftExists();
        }

        var draft = released.Revise(clock.GetUtcNow(), currentUser.UserId);
        db.ConfiguratorRevisions.Add(draft);
        var source = await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken);
        foreach (var table in source)
        {
            db.ConfiguratorTables.Add(new ConfiguratorTable
            {
                RevisionId = draft.Id,
                TableId = table.TableId,
                Key = table.Key,
                Name = table.Name,
                Kind = table.Kind,
                Notes = table.Notes,
                Columns = table.Columns.ToList(),
                Rows = table.Rows.Select(r => r.ToList()).ToList(),
                RowCount = table.RowCount,
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfiguratorRules.DraftIndex) || DbErrors.IsUniqueViolation(ex, ConfiguratorRules.RevisionIndex))
        {
            return DraftExists();
        }

        return await GetAsync(configuratorId, draft.Id, cancellationToken);
    }

    // ---- ajudantes ----

    private static Error DraftExists() => Error.Conflict("draft_exists", "Já existe um rascunho deste configurador. Abra o rascunho ou descarte-o antes de revisar de novo.");

    internal static Error Invalid(ValidationBag bag) => Error.Validation(bag.KeyLocked ? "key_locked" : "validation", bag.First!, bag.Fields);

    /// <summary>Carrega o rascunho (404 de outro configurador ou tenant, 409 se liberada) conferindo a versão aberta de uma vez, antes de qualquer trabalho.</summary>
    private async Task<Result<ConfiguratorRevision>> LoadDraftAsync(Guid configuratorId, Guid revisionId, uint version, CancellationToken cancellationToken)
    {
        var revision = await db.ConfiguratorRevisions.FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        if (revision is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        if (!revision.IsDraft)
        {
            return ConfiguratorRules.NotDraft();
        }

        return revision.Version != version ? ConfiguratorRules.Stale() : revision;
    }

    /// <summary>A revisão de onde o rascunho partiu: base da chave travada (CA 16). Sem ela (revisão 0), nada é travado.</summary>
    private async Task<(DefinitionDoc Definition, List<TableDoc> Tables)?> ReferenceAsync(ConfiguratorRevision revision, CancellationToken cancellationToken)
    {
        if (revision.CopiedFromRevisionId is not { } sourceId)
        {
            return null;
        }

        var source = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == sourceId, cancellationToken);
        if (source is null)
        {
            return null;
        }

        var tables = await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == sourceId).ToListAsync(cancellationToken);
        return (source.Definition, tables.Select(ToDoc).ToList());
    }

    internal static TableDoc ToDoc(ConfiguratorTable table) =>
        new(table.TableId, table.Version, table.Key, table.Name, table.Kind, table.Notes, table.Columns, table.Rows.Select(r => (IReadOnlyList<string?>)r).ToList());

    internal static void Fill(ConfiguratorTable entity, TableDoc table)
    {
        entity.Key = table.Key;
        entity.Name = table.Name;
        entity.Kind = table.Kind;
        entity.Notes = table.Notes;
        entity.Columns = table.Columns.ToList();
        entity.Rows = table.Rows.Select(r => r.ToList()).ToList();
        entity.RowCount = table.Rows.Count;
    }

    internal static HashSet<Guid> ItemIdsOf(IEnumerable<TableDoc> tables)
    {
        var ids = new HashSet<Guid>();
        foreach (var table in tables)
        {
            for (var c = 0; c < table.Columns.Count; c++)
            {
                if (table.Columns[c].Kind != ColumnKind.Item)
                {
                    continue;
                }

                foreach (var row in table.Rows)
                {
                    if (c < row.Count && Guid.TryParse(row[c], out var id))
                    {
                        ids.Add(id);
                    }
                }
            }
        }

        return ids;
    }

    /// <summary>Itens por id, numa consulta só (M-6: nada de uma consulta por célula).</summary>
    internal async Task<Dictionary<Guid, ItemSummary>> ItemsByIdAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0 ? [] : (await items.FindAsync(ids, cancellationToken)).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
}
