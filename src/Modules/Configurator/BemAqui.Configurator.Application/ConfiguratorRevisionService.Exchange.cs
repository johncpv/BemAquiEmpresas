using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Portable;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Configurator.Domain.RuleKinds;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Exportar e importar o configurador (CFG-02e). Exportar entrega o segredo industrial do tenant: a rota exige <c>approve</c> e 2FA recente, e o ato fica na
/// auditoria com o hash do arquivo. Importar é entrada hostil e passa pelo mesmo caminho do "Salvar rascunho": o arquivo vira documento (ids novos, itens
/// do tenant por código) e este passa pelo <see cref="DefinitionValidator"/> e pelo <see cref="RuleAssembler"/>, que regeram fórmula e frase de toda regra
/// pronta. Nada do arquivo é confiado.
/// </summary>
public sealed partial class ConfiguratorRevisionService
{
    private const string AuditEntity = nameof(ConfiguratorRevision);

    // ---- exportar ----

    /// <summary>O arquivo de uma revisão (rascunho ou liberada). Item e unidade saem pelo código; custo, usuário, tenant e ids do banco não saem.</summary>
    public async Task<Result<ExportedFile>> ExportAsync(Guid configuratorId, Guid revisionId, CancellationToken cancellationToken = default)
    {
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        var configurator = await db.Configurators.AsNoTracking().FirstOrDefaultAsync(c => c.Id == configuratorId, cancellationToken);
        if (revision is null || configurator is null)
        {
            return ConfiguratorRules.NotFound();
        }

        var tables = (await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken)).Select(ToDoc).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        var doc = revision.Definition;
        var itemIds = ItemIdsOf(tables);
        foreach (var part in AllParts(doc).Where(p => p.RuleParams is not null))
        {
            PortableParams.CollectItemIds(part.RuleParams!.Value, itemIds);
        }

        itemIds.UnionWith(doc.Scenarios.SelectMany(s => s.Expected ?? []).Select(e => e.ItemId));
        var codes = (await ItemsByIdAsync(itemIds, cancellationToken)).ToDictionary(i => i.Key, i => i.Value.Code);
        var unitIds = doc.Lines.Where(l => l.UnitId is not null).Select(l => l.UnitId!.Value).ToHashSet();
        var unitCodes = unitIds.Count == 0 ? new Dictionary<Guid, string>() : (await ports.UnitCodesAsync(unitIds, cancellationToken)).ToDictionary(u => u.Key, u => u.Value);

        var file = PortableExporter.Export(new ExportSource(configurator.Code, configurator.Name, configurator.Description, configurator.ResponsibilityNotice, doc, tables,
            id => codes.GetValueOrDefault(id), id => unitCodes.GetValueOrDefault(id)));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(file, ConfiguratorFileLimits.Options);
        var hash = Hash(bytes);

        // Falha fechada: sem o registro na auditoria, o arquivo não sai.
        await audit.RecordEventAsync(AuditEntity, revisionId.ToString("D"), AuditActions.Exported, new Dictionary<string, object?>
        {
            ["configuratorCode"] = configurator.Code,
            ["revision"] = revision.Revision,
            ["fileHash"] = hash,
            ["formatVersion"] = FileFormat.Current,
            ["bytes"] = bytes.Length,
        }, cancellationToken);
        return new ExportedFile(bytes, $"{configurator.Code}-rev{revision.Revision}.json", hash);
    }

    // ---- importar ----

    /// <summary>Os exemplos embarcados no produto (CA 12 e 13).</summary>
    public static IReadOnlyList<SampleInfo> ListSamples() => ConfiguratorSamples.All;

    /// <summary>
    /// A prévia (CA 3 a 6): lê, converte e confere o arquivo pelo mesmo caminho do salvar, sem gravar nada. <paramref name="configuratorId"/> <c>null</c> é
    /// "configurador novo"; com id, "nova revisão" daquele configurador.
    /// </summary>
    public async Task<Result<ImportPreview>> PreviewImportAsync(ImportInput input, Guid? configuratorId, CancellationToken cancellationToken = default)
    {
        var staged = await StageAsync(input, configuratorId, cancellationToken);
        return staged.IsFailure ? staged.Error! : staged.Value.Preview;
    }

    /// <summary>
    /// A importação (CA 3, 4, 6 e 8): a mesma conferência da prévia e, sem nenhum problema, grava numa transação só o configurador novo (revisão 0) ou o
    /// rascunho da próxima revisão, sempre em rascunho. Item sem par no Estoque fica com a referência vazia e a regra "Com erro" (a liberação recusa até
    /// resolver). Com problema, 422 e nada é gravado.
    /// </summary>
    public async Task<Result<ImportResult>> ImportAsync(ImportInput input, Guid? configuratorId, CancellationToken cancellationToken = default)
    {
        var staged = await StageAsync(input, configuratorId, cancellationToken);
        if (staged.IsFailure)
        {
            return staged.Error!;
        }

        var run = staged.Value;
        var preview = run.Preview;
        if (!preview.CanImport || run.Definition is null || run.Tables is null)
        {
            if (preview.Problems.Count == 0 && !preview.CodeAvailable && configuratorId is null)
            {
                return ConfiguratorRules.CodeExists();
            }

            var fields = preview.Problems.GroupBy(p => p.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(p => p.Message).ToArray(), StringComparer.Ordinal);
            return Error.Validation(preview.KeyLocked ? "key_locked" : "validation", preview.Problems[0].Message, fields);
        }

        var now = clock.GetUtcNow();
        var definition = run.Definition;
        var tables = run.Tables;
        var hash = DefinitionHasher.Compute(definition, tables);
        var source = run.SampleKey is { } key ? "sample:" + key : "file";
        ConfiguratorRevision revision;
        Guid targetId;
        ChangeSummary summary;
        if (configuratorId is null)
        {
            var configurator = new ProductConfigurator
            {
                Code = run.Header!.Code, Name = run.Header.Name, Description = run.Header.Description, ResponsibilityNotice = run.Header.Notice, CreatedAt = now, CreatedBy = currentUser.UserId,
            };
            revision = new ConfiguratorRevision { ConfiguratorId = configurator.Id, Revision = 0, CreatedAt = now, CreatedBy = currentUser.UserId };
            summary = ChangeSummary.Between(DefinitionDoc.Empty, [], definition, tables, null, hash);
            db.Configurators.Add(configurator);
            targetId = configurator.Id;
        }
        else
        {
            var released = run.Base!;
            revision = released.Revise(now, currentUser.UserId);
            var sourceTables = (await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == released.Id).ToListAsync(cancellationToken)).Select(ToDoc).ToList();
            summary = ChangeSummary.Between(released.Definition, sourceTables, definition, tables, released.DefinitionHash, hash);
            targetId = configuratorId.Value;
        }

        summary = summary with { Act = "imported", Source = source };
        revision.Replace(definition, hash, tables.Count, JsonSerializer.Serialize(summary, Json), now, currentUser.UserId);
        db.ConfiguratorRevisions.Add(revision);
        foreach (var table in tables)
        {
            var entity = new ConfiguratorTable { RevisionId = revision.Id, TableId = table.Id!.Value };
            Fill(entity, table);
            db.ConfiguratorTables.Add(entity);
        }

        try
        {
            // Grava junto, na mesma transação: o cadastro, a revisão, as tabelas, a auditoria por entidade e o ato "Imported" com o hash do arquivo.
            await audit.RecordEventAsync(AuditEntity, revision.Id.ToString("D"), AuditActions.Imported, new Dictionary<string, object?>
            {
                ["fileHash"] = run.Preview.FileHash,
                ["source"] = source,
                ["revision"] = revision.Revision,
                ["questions"] = definition.Questions.Count,
                ["calculations"] = definition.Variables.Count,
                ["rules"] = definition.Lines.Count,
                ["tables"] = tables.Count,
                ["rulesWithErrors"] = preview.RulesWithErrors,
                ["itemsNotFound"] = preview.Items.Count(i => i.Situation is ItemSituation.NotFound or ItemSituation.Inactive or ItemSituation.Incompatible),
            }, cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfiguratorRules.CodeIndex))
        {
            return ConfiguratorRules.CodeExists();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfiguratorRules.DraftIndex) || DbErrors.IsUniqueViolation(ex, ConfiguratorRules.RevisionIndex))
        {
            return DraftExists();
        }

        return new ImportResult(targetId, revision.Id, revision.Revision, run.SampleKey is not null, preview.RulesWithErrors, preview.Items.Count(i => i.Situation is ItemSituation.NotFound or ItemSituation.Inactive or ItemSituation.Incompatible), run.Preview.FileHash);
    }

    private sealed record Header(string Code, string Name, string? Description, string Notice);

    private sealed record Staged(ImportPreview Preview, DefinitionDoc? Definition, List<TableDoc>? Tables, Header? Header, ConfiguratorRevision? Base, string? SampleKey);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static Error Refused(string code, string message, string field = "file") => Error.Validation(code, message, new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>O erro de arquivo acima de 2 MB (422), o mesmo da conferência; a rota o usa antes da chave de idempotência para não gravar nada por um envio recusado.</summary>
    public static Error FileTooLarge() => Refused("file_too_large", "O arquivo passa de 2 MB. Um arquivo do configurador é menor que isso.");

    /// <summary>Teto de itens e de usos devolvidos na prévia (revisão I-1): a resposta nunca cresce com o arquivo.</summary>
    internal const int MaxItemViews = 5_000;

    internal const int MaxUseViews = 1_000;

    /// <summary>
    /// Entra na vaga do tenant (uma conferência por vez, com cota por minuto: revisões I-2 e M-2) e confere. A conferência de arquivo custa CPU; o
    /// exemplo embarcado também passa, pelo mesmo caminho.
    /// </summary>
    private async Task<Result<Staged>> StageAsync(ImportInput input, Guid? configuratorId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Extra is { Count: > 0 } || string.IsNullOrEmpty(input.File) == string.IsNullOrEmpty(input.SampleKey) || input.File?.Length > ConfiguratorFileLimits.MaxBytes)
        {
            // Recusas baratas e certas não gastam a vaga.
            return await StageCoreAsync(input, configuratorId, cancellationToken);
        }

        var gateLease = await importGate.EnterAsync(tenant.Tenant?.Id ?? Guid.Empty, cancellationToken);
        if (gateLease.IsFailure)
        {
            return gateLease.Error!;
        }

        using var held = gateLease.Value;
        return await StageCoreAsync(input, configuratorId, cancellationToken);
    }

    private async Task<Result<Staged>> StageCoreAsync(ImportInput input, Guid? configuratorId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Extra is { Count: > 0 })
        {
            return Refused("validation", $"O campo '{Names.Safe(input.Extra.Keys.First())}' não existe nesta chamada.", "body");
        }

        var hasFile = !string.IsNullOrEmpty(input.File);
        var hasSample = !string.IsNullOrEmpty(input.SampleKey);
        if (hasFile == hasSample)
        {
            return Refused("validation", "Envie o arquivo do configurador ou escolha um exemplo.");
        }

        // O teto vem antes de qualquer cópia: texto com mais caracteres que o teto tem mais bytes que o teto.
        if (hasFile && input.File!.Length > ConfiguratorFileLimits.MaxBytes)
        {
            return FileTooLarge();
        }

        byte[] bytes;
        if (hasSample)
        {
            bytes = ConfiguratorSamples.Read(input.SampleKey) ?? [];
            if (bytes.Length == 0)
            {
                return Error.NotFound("sample_not_found", "Exemplo não encontrado.");
            }
        }
        else
        {
            bytes = Encoding.UTF8.GetBytes(input.File!);
        }

        var read = ConfiguratorFileReader.Read(bytes);
        if (read.Refusal is { } refusal)
        {
            return Refused(refusal.Code, refusal.Location is null ? refusal.Message : $"{refusal.Message} ({refusal.Location})");
        }

        var file = read.File!;

        // Contagens acima dos limites do motor: recusa antes de traduzir, de buscar item e de montar a resposta (revisão I-1).
        if (PortableImporter.OverLimit(file) is { } over)
        {
            return Refused("validation", over);
        }

        var hash = Hash(bytes);
        var sampleKey = hasSample ? input.SampleKey : null;

        ConfiguratorRevision? baseRevision = null;
        ImportBase? baseline = null;
        ProductConfigurator? target = null;
        if (configuratorId is { } existingId)
        {
            target = await db.Configurators.AsNoTracking().FirstOrDefaultAsync(c => c.Id == existingId, cancellationToken);
            if (target is null)
            {
                return ConfiguratorRules.NotFound();
            }

            if (await db.ConfiguratorRevisions.AnyAsync(r => r.ConfiguratorId == existingId && r.Status == RevisionStatus.Draft, cancellationToken))
            {
                return Error.Conflict("draft_exists", "Já existe um rascunho deste configurador. Descarte o rascunho antes de importar como nova revisão (se ele é o único, importe como um configurador novo).");
            }

            baseRevision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.ConfiguratorId == existingId && r.Status == RevisionStatus.Released, cancellationToken);
            if (baseRevision is null)
            {
                return Error.Conflict("revision_not_released", "Este configurador não tem revisão liberada para receber uma nova revisão.");
            }

            var baseTables = (await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == baseRevision.Id).ToListAsync(cancellationToken)).Select(ToDoc).ToList();
            baseline = new ImportBase(baseRevision.Definition, baseTables);
        }

        var bag = new ValidationBag();
        if (file.Extra is { Count: > 0 })
        {
            bag.Add("file", $"O campo '{Names.Safe(file.Extra.Keys.First())}' não existe neste arquivo.");
        }

        if (file.Configurator?.Extra is { Count: > 0 } headerExtra)
        {
            bag.Add("configurator", $"O campo '{Names.Safe(headerExtra.Keys.First())}' não existe neste arquivo.");
        }

        var hints = ReadHints(file, bag);
        var codes = PortableImporter.ItemCodes(file, bag);
        if (codes.Count > ConfiguratorFileLimits.MaxDistinctItemCodes)
        {
            return Refused("validation", $"O arquivo cita itens demais (no máximo {ConfiguratorFileLimits.MaxDistinctItemCodes} códigos diferentes).");
        }

        // Itens escolhidos à mão ("Usar itens meus"): só vale para código que o arquivo cita; o servidor confere o id no Estoque do tenant.
        var chosen = (input.Mappings ?? []).Where(m => m is { Code: { Length: > 0 } code, ItemId: var id } && id != Guid.Empty && codes.Contains(code.Trim()))
            .GroupBy(m => m.Code!.Trim(), StringComparer.Ordinal).Take(ConfiguratorFileLimits.MaxDistinctItemCodes).ToDictionary(g => g.Key, g => g.First().ItemId, StringComparer.Ordinal);
        var kit = await ports.LoadRuleKitAsync(chosen.Values, codes, [], cancellationToken);
        var catalog = new ImportCatalog(kit.Items, chosen);
        var mapped = chosen.Where(c => kit.Items.Find(c.Value) is not null).Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        var unitCodes = PortableImporter.UnitCodes(file);
        var unitIds = unitCodes.Count == 0 ? new Dictionary<string, Guid>() : (await ports.UnitIdsByCodesAsync(unitCodes, cancellationToken)).ToDictionary(u => u.Key, u => u.Value, StringComparer.Ordinal);

        var prepared = PortableImporter.Prepare(file, new ImportServices(Guid.CreateVersion7, catalog, code => unitIds.TryGetValue(code, out var id) ? id : null, mapped), baseline, bag);
        var context = new ValidationContext
        {
            NewId = Guid.CreateVersion7,
            Existing = WithoutEmpty(prepared.Definition),
            IsImport = true,
            ExistingTables = prepared.Tables.Where(t => t is not null && t.Id is not null).ToDictionary(t => t.Id!.Value),
            Reference = baseline?.Definition,
            ReferenceTables = baseline?.Tables.ToDictionary(t => t.Id!.Value) ?? [],
        };
        var content = DefinitionValidator.Validate(prepared.Definition, prepared.Tables, context, bag);
        var definition = content.Definition;
        var tables = content.Tables.OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        if (bag.IsEmpty)
        {
            var ruleKit = await LoadKitAsync(definition, tables, cancellationToken);
            // Previous é o próprio documento: o que a regra não resolve (item sem par, referência perdida) fica "Com erro" em vez de recusar o arquivo todo (CA 6);
            // forma, tipo, versão, limite e campo desconhecido continuam recusando (são estruturais).
            var assembled = RuleAssembler.Assemble(new AssemblyInput(definition, tables, definition, ruleKit.Items, ruleKit.Units, ruleKit.UnitIds.Contains), bag);
            if (bag.IsEmpty)
            {
                AddEngineIssues(assembled.Definition, assembled.Unassigned, content.Tables, bag);
                definition = assembled.Definition;
            }
        }

        var header = target is null ? ReadHeader(file, input, bag) : null;
        var codeAvailable = true;
        string? suggested = null;
        if (header is not null)
        {
            if (await db.Configurators.AnyAsync(c => c.Code == header.Code, cancellationToken))
            {
                codeAvailable = false;
                suggested = await FreeCodeAsync(header.Code, cancellationToken);
            }
        }

        var problems = bag.Fields.SelectMany(f => f.Value.Take(1).Select(m => new ImportProblem(f.Key, m))).Take(RegistryLimits.MaxErrors).ToList();
        var ruleErrors = definition.Variables.Count(v => v.HasIssues) + (definition.ProductRule?.HasIssues == true ? 1 : 0) + definition.Lines.Count(l => l.HasIssues) + definition.Checks.Count(c => c.HasIssues);
        var views = bag.IsEmpty ? ItemViews(prepared.Items, hints) : [];
        var counts = new ImportCounts(definition.Questions.Count, definition.Constants.Count, tables.Count, definition.Variables.Count, definition.Lines.Count, definition.Checks.Count, definition.Scenarios.Count);
        var canImport = bag.IsEmpty && (target is not null || (header is not null && codeAvailable));
        var preview = new ImportPreview(sampleKey is null ? "file" : "sample", sampleKey, hash, file.FormatVersion, file.EngineVersion, header?.Code ?? file.Configurator?.Code, header?.Name ?? file.Configurator?.Name,
            header?.Description ?? file.Configurator?.Description, suggested, codeAvailable, counts, views, ruleErrors, canImport, bag.KeyLocked, problems);
        return new Staged(preview, bag.IsEmpty ? definition : null, bag.IsEmpty ? tables : null, header, baseRevision, sampleKey);
    }

    /// <summary>Cadastro do configurador novo: o código e o nome da pessoa valem sobre os do arquivo; tudo passa pelas mesmas regras do "Novo configurador".</summary>
    private static Header? ReadHeader(ConfiguratorFile file, ImportInput input, ValidationBag bag)
    {
        var source = file.Configurator;
        var code = ConfiguratorService.Code(bag, string.IsNullOrWhiteSpace(input.Code) ? source?.Code : input.Code);
        var name = TextInput.Read(bag, "name", string.IsNullOrWhiteSpace(input.Name) ? source?.Name : input.Name, RegistryLimits.NameMax, true, "o nome");
        var description = TextInput.Read(bag, "description", source?.Description, RegistryLimits.DescriptionMax, false, "a descrição");
        var notice = TextInput.Read(bag, "responsibilityNotice", string.IsNullOrWhiteSpace(source?.ResponsibilityNotice) ? ConfiguratorRules.DefaultNotice : source.ResponsibilityNotice,
            RegistryLimits.NoticeMax, true, "o aviso de responsabilidade");
        return code is null || name is null || notice is null ? null : new Header(code, name, description, notice);
    }

    /// <summary>Dicas de item do arquivo (só o exemplo as traz): texto de exibição, limpo pelas mesmas regras de texto do salvar.</summary>
    private static Dictionary<string, FileItemHint> ReadHints(ConfiguratorFile file, ValidationBag bag)
    {
        var result = new Dictionary<string, FileItemHint>(StringComparer.Ordinal);
        var hints = file.Items ?? [];
        if (hints.Count > ConfiguratorFileLimits.MaxItemHints)
        {
            bag.Add("items", $"O arquivo traz itens demais (no máximo {ConfiguratorFileLimits.MaxItemHints}).");
            return result;
        }

        for (var i = 0; i < hints.Count; i++)
        {
            if (hints[i] is not { } hint)
            {
                bag.Add($"items[{i}]", "Item vazio.");
                continue;
            }

            if (hint.Extra is { Count: > 0 })
            {
                bag.Add($"items[{i}]", $"O campo '{Names.Safe(hint.Extra.Keys.First())}' não existe neste arquivo.");
            }

            var code = TextInput.Read(bag, $"items[{i}].code", hint.Code, 100, true, "o código do item");
            var name = TextInput.Read(bag, $"items[{i}].name", hint.Name, 100, false, "o nome do item");
            var type = TextInput.Read(bag, $"items[{i}].type", hint.Type, 40, false, "o tipo do item");
            var unit = TextInput.Read(bag, $"items[{i}].unit", hint.Unit, RegistryLimits.UnitMax, false, "a unidade do item");
            if (code is not null)
            {
                result[code] = new FileItemHint(code, name, type, unit);
            }
        }

        return result;
    }

    /// <summary>Itens da prévia, só quando o arquivo está estruturalmente certo, com teto de itens e de usos (o relatório é para a pessoa ler, não para crescer com o arquivo).</summary>
    private static List<ImportItemView> ItemViews(IReadOnlyList<ImportedItem> items, Dictionary<string, FileItemHint> hints)
    {
        var views = new List<ImportItemView>();
        var uses = MaxUseViews;
        foreach (var item in items.Take(MaxItemViews))
        {
            var kept = item.Uses.Take(Math.Max(0, uses)).ToList();
            uses -= kept.Count;
            views.Add(ItemView(item with { Uses = kept }, hints));
        }

        return views;
    }

    private static ImportItemView ItemView(ImportedItem item, Dictionary<string, FileItemHint> hints)
    {
        hints.TryGetValue(item.Code, out var hint);
        return new ImportItemView(item.Code, hint?.Name ?? item.MatchedName, hint?.Type, hint?.Unit, item.Situation, item.MatchedName, item.Uses);
    }

    /// <summary>O primeiro código livre da forma <c>CODIGO-2</c>, <c>CODIGO-3</c>... (cabe nos 20 caracteres do código).</summary>
    private async Task<string> FreeCodeAsync(string code, CancellationToken cancellationToken)
    {
        var prefix = code.Length > 12 ? code[..12] : code;
        var taken = (await db.Configurators.AsNoTracking().Where(c => c.Code.StartsWith(prefix)).Select(c => c.Code).Take(200).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        for (var n = 2; n < 1_000; n++)
        {
            var suffix = "-" + n;
            var candidate = (code.Length + suffix.Length > RegistryLimits.CodeMax ? code[..(RegistryLimits.CodeMax - suffix.Length)] : code) + suffix;
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }

        return code;
    }

    /// <summary>Retira os elementos nulos de um documento recém-lido (o validador os recusa, mas não pode tropeçar neles ao montar o contexto).</summary>
    private static DefinitionDoc WithoutEmpty(DefinitionDoc doc) => doc with
    {
        Questions = [.. doc.Questions.Where(q => q is not null)],
        Constants = [.. doc.Constants.Where(c => c is not null)],
        Variables = [.. doc.Variables.Where(v => v is not null)],
        Lines = [.. doc.Lines.Where(l => l is not null)],
        Checks = [.. doc.Checks.Where(c => c is not null)],
        Scenarios = [.. doc.Scenarios.Where(s => s is not null)],
    };

    /// <summary>Catálogo da importação: o item que a pessoa escolheu para um código vale no lugar do que o Estoque acha por esse código.</summary>
    private sealed class ImportCatalog(IRuleItemCatalog inner, IReadOnlyDictionary<string, Guid> chosen) : IRuleItemCatalog
    {
        public RuleItem? Find(Guid itemId) => inner.Find(itemId);

        public RuleItem? FindByCode(string code) => chosen.TryGetValue(code, out var id) ? inner.Find(id) : inner.FindByCode(code);
    }
}
