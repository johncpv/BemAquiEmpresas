using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

public sealed partial class ConfigurationService
{
    /// <summary>
    /// O memorial para mudar: visível para quem pede (404), em sugestão (validado: 409 <c>configuration_validated</c>; substituído ou cancelado: 409
    /// <c>configuration_closed</c>) e na versão que a tela leu (409 <c>concurrency_conflict</c>, S-3). A versão também vai para o EF, que recusa a gravação se
    /// outra pessoa gravar entre a leitura e a escrita.
    /// </summary>
    private async Task<Result<Configuration>> EditableAsync(Guid id, uint? version, CancellationToken cancellationToken)
    {
        var configuration = await VisibleAsync(id, await CanSeeAllAsync(cancellationToken), tracked: true, cancellationToken);
        if (configuration is null)
        {
            return ConfigurationRules.NotFound();
        }

        if (configuration.Status == ConfigurationStatus.Validated)
        {
            return ConfigurationRules.Validated();
        }

        if (!configuration.IsSuggested)
        {
            return ConfigurationRules.Closed();
        }

        if (version is { } read)
        {
            if (configuration.Version != read)
            {
                return ConfigurationRules.Stale();
            }

            db.Entry(configuration).Property(c => c.Version).OriginalValue = read;
        }

        return configuration;
    }

    private static string? Reason(string? text, out Error? error, string field = "reason", int max = Configuration.ReasonMax)
    {
        error = null;
        var value = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (value is null)
        {
            error = ConfigurationRules.Invalid(field, "Informe o motivo.");
        }
        else if (value.Length > max || value.Any(c => char.IsControl(c) && c is not '\n' and not '\r'))
        {
            error = ConfigurationRules.Invalid(field, $"O motivo tem até {max} caracteres.");
        }

        return value;
    }

    // ---- recalcular (CA 8, 14, 20) ----

    /// <summary>
    /// "Recalcular": o mesmo memorial (número, raiz e revisão), com as linhas regravadas e a versão do cabeçalho subindo; usa sempre a revisão liberada
    /// vigente do configurador (S-4). Com ajustes manuais, só segue com <c>discardAdjustments</c> (409 <c>adjustments_will_be_discarded</c> com a contagem);
    /// os ajustes descartados ficam na auditoria (CA 20). Sem respostas no corpo, usa as gravadas.
    /// </summary>
    public async Task<Result<ConfigurationView>> RecalculateAsync(Guid id, RecalculateConfigurationInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await EditableAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        if (await QuoteGuardAsync(loaded.Value, cancellationToken) is { } notDraft)
        {
            return notDraft;
        }

        var done = await RecalculateCoreAsync(loaded.Value, input.Answers, input.DiscardAdjustments, cancellationToken);
        return done.IsFailure ? done.Error! : await GetAsync(id, cancellationToken);
    }

    /// <summary>
    /// CFG-03b CA 22: memorial de orçamento só muda pelo orçamento em rascunho. As rotas do módulo (recalcular, cancelar, revisar) recusam com 409
    /// <c>quote_not_draft</c> quando o item de origem é de orçamento enviado, aprovado, perdido ou superado; o Comercial muda pelo contrato.
    /// CFG-04b: o memorial já vinculado a um projeto (orçamento aprovado e contrato criado) deixa de ser do orçamento e passa a exigir o acesso ao projeto
    /// (<see cref="ProjectAccessGuardAsync"/>, 404) em toda rota que passa por aqui: recalcular, cancelar e revisar.
    /// </summary>
    private async Task<Error?> QuoteGuardAsync(Configuration configuration, CancellationToken cancellationToken)
    {
        if (configuration.ProjectId is not null)
        {
            return await ProjectAccessGuardAsync(configuration, cancellationToken);
        }

        return configuration.QuoteItemId is { } item && !await origins.AcceptsChangesAsync(item, cancellationToken)
            ? Error.Conflict("quote_not_draft", "Este memorial é de um orçamento que não está em rascunho. Para mudar, crie uma revisão do orçamento.")
            : null;
    }

    /// <summary>
    /// CFG-04b CA 12: mudar (recalcular, cancelar, revisar) ou comparar memorial ligado a projeto exige acesso ao projeto (<c>projects.view</c>) e que o item seja daquele projeto, ativo; senão 404 (não
    /// distingue memorial de outro projeto de memorial inexistente). Memorial sem projeto não passa por aqui.
    /// </summary>
    private async Task<Error?> ProjectAccessGuardAsync(Configuration configuration, CancellationToken cancellationToken)
    {
        if (configuration.ProjectId is not { } project)
        {
            return null;
        }

        return configuration.ProjectItemId is { } item && await permissions.HasPermissionAsync("projects", "view", cancellationToken)
            && await projectOrigins.ExistsAsync(project, item, cancellationToken)
            ? null
            : ConfigurationRules.NotFound();
    }

    /// <summary>O recálculo do memorial em sugestão, sem a leitura da tela (usado pela rota e pelo contrato do orçamento).</summary>
    internal async Task<Result<Configuration>> RecalculateCoreAsync(
        Configuration configuration, IReadOnlyDictionary<string, JsonElement>? answers, bool discardAdjustments, CancellationToken cancellationToken)
    {
        var id = configuration.Id;
        var lines = await db.ConfigurationLines.AsNoTracking().Where(l => l.ConfigurationId == id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        var adjusted = lines.Where(l => l.IsAdjusted).ToList();
        var adjustments = adjusted.Count + (configuration.ProductDefinedReason is null ? 0 : 1);
        if (adjustments > 0 && !discardAdjustments)
        {
            var message = adjustments == 1 ? "Recalcular descarta 1 ajuste manual." : $"Recalcular descarta {adjustments} ajustes manuais.";
            return Error.Conflict("adjustments_will_be_discarded", message) with { Data = new Dictionary<string, object?> { ["adjustments"] = adjustments } };
        }

        var computed = await ComputeAsync(configuration.ConfiguratorId, (doc, errors) => answers is null
            ? StoredAnswers(doc, configuration)
            : ConfiguratorSimulationService.FromJson(doc, answers, errors), cancellationToken);
        if (computed.IsFailure)
        {
            return computed.Error!;
        }

        var now = clock.GetUtcNow();
        var (calculation, newLines, checks) = ToMemorial(computed.Value, configuration.Id);
        var commercial = await CommercialGuardAsync(configuration, computed.Value, calculation.Inputs, cancellationToken);
        if (commercial.IsFailure)
        {
            return commercial.Error!;
        }

        try
        {
            await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
            configuration.CommercialChanged = commercial.Value;
            await db.ConfigurationLines.Where(l => l.ConfigurationId == id).ExecuteDeleteAsync(cancellationToken);
            await db.ConfigurationChecks.Where(c => c.ConfigurationId == id).ExecuteDeleteAsync(cancellationToken);
            configuration.ApplyCalculation(calculation, now, currentUser.UserId);
            configuration.Recount(newLines);
            db.ConfigurationLines.AddRange(newLines);
            db.ConfigurationChecks.AddRange(checks);
            if (adjustments > 0)
            {
                // Uma entrada só com os ajustes descartados (a linha não é auditada por entidade, A-5).
                await audit.RecordEventAsync(nameof(Configuration), id.ToString(), "AdjustmentsDiscarded", new Dictionary<string, object?>
                {
                    ["adjustments"] = adjusted.Select(Describe).ToList(),
                    ["productDefinedReason"] = configuration.ProductDefinedReason,
                }, cancellationToken);
            }
            else
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfigurationRules.Stale();
        }

        return configuration;
    }

    /// <summary>
    /// CFG-04a CA 13 (S-5): no memorial já vinculado a projeto (depois da aprovação), mudar resposta de pergunta "muda o que foi vendido" exige
    /// <c>configurator.approve</c> (só com <c>configure</c>: 403 <c>forbidden</c>, nada gravado). Devolve a marca <c>commercial_changed</c> da revisão: as
    /// respostas comerciais diferem das da revisão de onde ela nasceu (ou das gravadas, na revisão 0). O contrato não muda; o aditivo é da CFG-04b.
    /// </summary>
    private async Task<Result<bool>> CommercialGuardAsync(Configuration configuration, Computed computed, IReadOnlyList<AnswerDoc> answers, CancellationToken cancellationToken)
    {
        if (configuration.ProjectId is null)
        {
            return configuration.CommercialChanged;
        }

        var keys = computed.Revision.Definition.Questions.Where(q => q.IsCommercial).Select(q => q.Key).ToHashSet(StringComparer.Ordinal);
        if (MemorialRules.CommercialChanged(configuration.Inputs, answers, keys) && !await permissions.HasPermissionAsync("configurator", "approve", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Mudar resposta que muda o que foi vendido, depois do contrato, é do responsável técnico (aprovar memorial).");
        }

        // I-1: a marca é persistente na cadeia de revisões: a revisão que nasce de uma marcada continua marcada, mesmo sem mudar resposta comercial.
        var parent = configuration.ParentConfigurationId is { } parentId
            ? await db.Configurations.AsNoTracking().Where(c => c.Id == parentId).Select(c => new { c.Inputs, c.CommercialChanged }).FirstOrDefaultAsync(cancellationToken)
            : null;
        return MemorialRules.CommercialChanged(parent?.Inputs ?? configuration.Inputs, answers, keys) || (parent?.CommercialChanged ?? false) || (parent is null && configuration.CommercialChanged);
    }

    private static Dictionary<string, object?> Describe(ConfigurationLine line) => new()
    {
        ["lineId"] = line.Id,
        ["sequence"] = line.Sequence,
        ["source"] = line.Source.ToString(),
        ["itemId"] = line.ItemId,
        ["quantity"] = line.Quantity,
        ["removed"] = line.IsRemoved,
        ["originalItemId"] = line.OriginalItemId,
        ["originalQuantity"] = line.OriginalQuantity,
        ["reason"] = line.OverrideReason,
    };

    // ---- ajuste manual (CA 16 a 18, 21) ----

    /// <summary>
    /// Ajuste manual de linha (com <c>configurator.approve</c>): trocar item ou quantidade, excluir ou incluir, sempre com motivo. O item tem de existir,
    /// estar ativo, não ser Serviço e não repetir na lista; a quantidade é positiva com até 4 casas (422 no campo). A linha guarda o original do motor, a
    /// pendência dela é resolvida, a versão do cabeçalho sobe e o ajuste vai para a auditoria (antes e depois). O bloqueio não é contornado por ajuste:
    /// as verificações dependem das respostas e dos cálculos, não das linhas (S-8).
    /// </summary>
    public async Task<Result<ConfigurationView>> AdjustLineAsync(Guid id, AdjustLineInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await EditableAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var configuration = loaded.Value;
        var reason = Reason(input.Reason, out var reasonError);
        if (reasonError is not null)
        {
            return reasonError;
        }

        var lines = await db.ConfigurationLines.Where(l => l.ConfigurationId == id).ToListAsync(cancellationToken);
        ConfigurationLine? line = null;
        if (input.Kind != LineAdjustmentKind.Add)
        {
            line = input.LineId is { } lineId ? lines.FirstOrDefault(l => l.Id == lineId) : null;
            if (line is null)
            {
                return ConfigurationRules.Invalid("lineId", "Linha não encontrada neste memorial.");
            }
        }

        var before = line is null ? null : Snapshot(line);
        if (input.Kind == LineAdjustmentKind.Remove)
        {
            if (line!.IsRemoved)
            {
                return ConfigurationRules.Invalid("lineId", "Esta linha já foi excluída.");
            }

            line.Remove(reason!);
        }
        else
        {
            var itemId = input.ItemId ?? line?.ItemId;
            var quantity = input.Quantity ?? line?.Quantity;
            if (itemId is null)
            {
                return ConfigurationRules.Invalid("itemId", "Escolha o item.");
            }

            if (quantity is not { } q || q <= 0m)
            {
                return ConfigurationRules.Invalid("quantity", "A quantidade precisa ser maior que zero.");
            }

            if (decimal.Round(q, 4) != q || q > 99_999_999_999_999m)
            {
                return ConfigurationRules.Invalid("quantity", "A quantidade tem até 4 casas decimais.");
            }

            var item = (await items.FindAsync([itemId.Value], cancellationToken)).FirstOrDefault(i => !i.IsDeleted);
            var itemError = item is null ? "Item não encontrado."
                : !item.IsActive ? "Este item está inativo. Escolha um item ativo."
                : item.Type == ItemType.Service ? "Serviço não entra na lista de materiais. Escolha um material."
                : lines.FirstOrDefault(l => l.Id != line?.Id && !l.IsRemoved && l.ItemId == itemId && l.Pending == PendingKind.None) is { } twin
                    ? $"Este item já está na lista (linha {twin.Sequence.ToString(CultureInfo.InvariantCulture)}). Ajuste a quantidade daquela linha."
                    : null;
            if (itemError is not null)
            {
                return ConfigurationRules.Invalid("itemId", itemError);
            }

            if (line is null)
            {
                var sequence = lines.Count == 0 ? 1 : lines.Max(l => l.Sequence) + 1;
                line = ConfigurationLine.Manual(id, sequence, string.IsNullOrWhiteSpace(input.Group) ? null : input.Group.Trim()[..Math.Min(80, input.Group.Trim().Length)],
                    itemId.Value, q, item!.UnitId, reason!);
                db.ConfigurationLines.Add(line);
                lines.Add(line);
            }
            else
            {
                line.Adjust(itemId.Value, q, item!.UnitId, reason!);
            }
        }

        configuration.Touch(clock.GetUtcNow(), currentUser.UserId);
        configuration.Recount(lines);
        try
        {
            await audit.RecordEventAsync(nameof(Configuration), id.ToString(), "LineAdjusted", new Dictionary<string, object?>
            {
                ["kind"] = input.Kind.ToString(),
                ["lineId"] = line.Id,
                ["sequence"] = line.Sequence,
                ["reason"] = reason,
                ["before"] = before,
                ["after"] = Snapshot(line),
            }, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfigurationRules.Stale();
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfigurationRules.LineItemIndex))
        {
            return ConfigurationRules.Invalid("itemId", "Este item já está na lista. Ajuste a quantidade daquela linha.");
        }

        return await GetAsync(id, cancellationToken);
    }

    private static Dictionary<string, object?> Snapshot(ConfigurationLine line) => new()
    {
        ["itemId"] = line.ItemId,
        ["quantity"] = line.Quantity,
        ["pending"] = line.Pending.ToString(),
        ["removed"] = line.IsRemoved,
    };

    // ---- definir produto (CA 19) ----

    /// <summary>"Definir produto" (E-6, <c>configurator.approve</c>): só com o produto "Fora das regras"; item do tipo Produto acabado e ativo (422) e motivo.</summary>
    public async Task<Result<ConfigurationView>> DefineProductAsync(Guid id, DefineProductInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await EditableAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var configuration = loaded.Value;
        if (configuration.ProductItemId is not null)
        {
            return Error.Conflict("product_already_defined", "O produto deste memorial já está definido. Para trocar, mude as respostas e recalcule.");
        }

        var reason = Reason(input.Reason, out var reasonError);
        if (reasonError is not null)
        {
            return reasonError;
        }

        var item = (await items.FindAsync([input.ItemId], cancellationToken)).FirstOrDefault(i => !i.IsDeleted);
        var itemError = item is null ? "Item não encontrado."
            : !item.IsActive ? "Este item está inativo. Escolha um item ativo."
            : item.Type != ItemType.Finished ? "Escolha um item do tipo Produto acabado."
            : null;
        if (itemError is not null)
        {
            return ConfigurationRules.Invalid("itemId", itemError);
        }

        configuration.DefineProduct(input.ItemId, reason!, clock.GetUtcNow(), currentUser.UserId);
        configuration.Recount(await db.ConfigurationLines.AsNoTracking().Where(l => l.ConfigurationId == id).ToListAsync(cancellationToken));
        return await SaveAndViewAsync(configuration, cancellationToken);
    }

    // ---- pedir validação (CA 22) ----

    /// <summary>"Pedir validação" (E-5, <c>configurator.configure</c>): marca quem e quando, sem mudar a situação; pedir de novo só atualiza a data.</summary>
    public async Task<Result<ConfigurationView>> RequestValidationAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var loaded = await EditableAsync(id, null, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var previous = loaded.Value.ValidationRequestedAt;
        loaded.Value.RequestValidation(clock.GetUtcNow(), currentUser.UserId);
        var saved = await SaveAndViewAsync(loaded.Value, cancellationToken);
        if (saved.IsSuccess)
        {
            await notifier.ValidationRequestedAsync(loaded.Value, previous, currentUser.UserId, cancellationToken);
        }

        return saved;
    }

    // ---- cancelar (CA 33) ----

    /// <summary>Cancela o memorial em sugestão, com motivo (até 200). Validado não é cancelado (409 <c>configuration_validated</c>).</summary>
    public async Task<Result<ConfigurationView>> CancelAsync(Guid id, CancelConfigurationInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await EditableAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        if (await QuoteGuardAsync(loaded.Value, cancellationToken) is { } notDraft)
        {
            return notDraft;
        }

        var reason = Reason(input.Reason, out var reasonError);
        if (reasonError is not null)
        {
            return reasonError;
        }

        loaded.Value.Cancel(reason!, clock.GetUtcNow(), currentUser.UserId);
        return await SaveAndViewAsync(loaded.Value, cancellationToken);
    }

    private async Task<Result<ConfigurationView>> SaveAndViewAsync(Configuration configuration, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfigurationRules.Stale();
        }

        return await GetAsync(configuration.Id, cancellationToken);
    }

    // ---- validar (CA 23 a 31) ----

    /// <summary>A confirmação de "Validar memorial" (CA 30): ajustes, estimativas, teto da BOM, alertas, o que falta, o registro e o aviso completo.</summary>
    public async Task<Result<ValidationPreview>> ValidationPreviewAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var configuration = await VisibleAsync(id, await CanSeeAllAsync(cancellationToken), tracked: false, cancellationToken);
        if (configuration is null)
        {
            return ConfigurationRules.NotFound();
        }

        if (!configuration.IsSuggested)
        {
            return configuration.Status == ConfigurationStatus.Validated ? ConfigurationRules.Validated() : ConfigurationRules.Closed();
        }

        var lines = await db.ConfigurationLines.AsNoTracking().Where(l => l.ConfigurationId == id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        var checks = await db.ConfigurationChecks.AsNoTracking().Where(c => c.ConfigurationId == id).ToListAsync(cancellationToken);
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstAsync(r => r.Id == configuration.ConfiguratorRevisionId, cancellationToken);
        var configurator = await db.Configurators.IgnoreQueryFilters().AsNoTracking().FirstAsync(c => c.Id == configuration.ConfiguratorId, cancellationToken);
        var outdated = await IsRulesOutdatedAsync(configuration, cancellationToken);
        var issues = MemorialRules.Issues(configuration, lines, checks, outdated, configuration.NotePendingCount);
        var found = await ItemsAsync(lines.SelectMany(l => new[] { l.ItemId, l.OriginalItemId }).Where(i => i is not null).Select(i => i!.Value), cancellationToken);
        string Code(Guid? itemId) => itemId is { } v && found.TryGetValue(v, out var i) ? i.Code : "—";
        static string Qty(decimal? q) => q is { } v ? Numbers.Format(v).Replace('.', ',') : "—";
        var adjustments = lines.Where(l => l.IsAdjusted).Select(l =>
            l.Source == LineSource.Manual ? $"Linha {l.Sequence}: incluída {Code(l.ItemId)} × {Qty(l.Quantity)} ({l.OverrideReason})"
            : l.IsRemoved ? $"Linha {l.Sequence}: calculado {Code(l.OriginalItemId)} × {Qty(l.OriginalQuantity)} → excluída ({l.OverrideReason})"
            : $"Linha {l.Sequence}: calculado {(l.OriginalItemId is null ? "sem item" : Code(l.OriginalItemId))} × {Qty(l.OriginalQuantity)} → ajustado {Code(l.ItemId)} × {Qty(l.Quantity)} ({l.OverrideReason})").ToList();
        if (configuration.ProductDefinedReason is { } defined)
        {
            adjustments.Insert(0, $"Produto definido pela Engenharia ({defined})");
        }

        var labels = revision.Definition.Questions.ToDictionary(q => q.Key, q => q.Label, StringComparer.Ordinal);
        var estimated = configuration.EstimatedKeys.Select(k => labels.GetValueOrDefault(k) ?? k).ToList();
        var alerts = checks.Where(c => c.Severity == CheckSeverity.Warn && c.State == CheckState.Failed).Select(c => c.Message ?? c.Label).ToList();
        var register = currentUser.UserId is { } me ? await users.ProfessionalRegisterAsync(me, cancellationToken) : null;
        return new ValidationPreview(configuration.Version, issues.Count == 0, issues.Select(i => new ConfigurationIssue(i.Kind, i.Title, i.LineId)).ToList(), adjustments, estimated,
            alerts, configuration.LineCount, MemorialRules.BomMaxLines, register, revision.ResponsibilityNoticeAccepted ?? configurator.ResponsibilityNotice, ConfigurationRules.Declaration, configuration.CommercialChanged && configuration.ProjectId is not null);
    }

    private async Task<bool> IsRulesOutdatedAsync(Configuration configuration, CancellationToken cancellationToken) =>
        configuration.IsSuggested && await db.ConfiguratorRevisions.AsNoTracking()
            .Where(r => r.ConfiguratorId == configuration.ConfiguratorId && r.Status == RevisionStatus.Released)
            .Select(r => (Guid?)r.Id).FirstOrDefaultAsync(cancellationToken) is { } current && current != configuration.ConfiguratorRevisionId;

    /// <summary>
    /// "Validar memorial" (<c>configurator.approve</c>; o 2FA recente é da rota, E-1). Exige a versão lida (S-3), regras em dia (S-4), nenhum bloqueio (S-8),
    /// produto definido e nenhuma pendência (409 <c>configuration_rules_outdated</c>, <c>configuration_blocked</c> ou <c>configuration_has_pending</c> com a
    /// lista). Grava quem, quando, a observação, o registro profissional copiado do cadastro (S-6) e o <c>validated_hash</c>, também na auditoria com as linhas
    /// finais; o validado anterior da mesma raiz vira substituído na mesma transação; sai <see cref="ConfigurationValidated"/>.
    /// </summary>
    public async Task<Result<ConfigurationView>> ValidateAsync(Guid id, ValidateConfigurationInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await EditableAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var configuration = loaded.Value;
        var notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        if (notes is { Length: > Configuration.NotesMax })
        {
            return ConfigurationRules.Invalid("notes", "A observação tem até 500 caracteres.");
        }

        var lines = await db.ConfigurationLines.AsNoTracking().Where(l => l.ConfigurationId == id).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        var checks = await db.ConfigurationChecks.AsNoTracking().Where(c => c.ConfigurationId == id).ToListAsync(cancellationToken);
        var issues = MemorialRules.Issues(configuration, lines, checks, await IsRulesOutdatedAsync(configuration, cancellationToken), configuration.NotePendingCount);
        if (issues.Count > 0)
        {
            var list = issues.Select(i => new ConfigurationIssue(i.Kind, i.Title, i.LineId)).ToList();
            var error = issues.Any(i => i.Kind == "outdated")
                ? Error.Conflict("configuration_rules_outdated", "As regras do configurador mudaram depois do cálculo. Recalcule antes de validar.")
                : issues.Any(i => i.Kind == "blocked")
                    ? Error.Conflict("configuration_blocked", "Uma verificação bloqueia este memorial. Mude as respostas ou corrija a regra no configurador.")
                    : Error.Conflict("configuration_has_pending", "Resolva as pendências antes de validar.");
            return error with { Data = new Dictionary<string, object?> { ["issues"] = list } };
        }

        var me = currentUser.UserId;
        var register = me is { } user ? await users.ProfessionalRegisterAsync(user, cancellationToken) : null;
        var hash = MemorialRules.ValidatedHash(configuration, lines);
        var now = clock.GetUtcNow();
        var previous = await db.Configurations.FirstOrDefaultAsync(c => c.RootId == configuration.RootId && c.Id != id && c.Status == ConfigurationStatus.Validated, cancellationToken);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            if (previous is not null)
            {
                previous.Supersede(now, me);
                configuration.IsCurrent = false;
                await db.SaveChangesAsync(cancellationToken);
            }

            configuration.Validate(hash, notes, register, now, me);
            events.Publish(new ConfigurationValidated(configuration.Id, configuration.RootId, configuration.Number, configuration.Revision, hash, configuration.QuoteItemId,
                configuration.ProjectId, configuration.ProjectItemId));
            if (previous is not null)
            {
                // CFG-04b CA 3: a revisão que substitui outra da mesma raiz avisa o Comercial e a Engenharia (o contrato e a BOM não mudam sozinhos).
                events.Publish(new ConfigurationRevised(configuration.RootId, configuration.Id, previous.Id, configuration.CommercialChanged, configuration.ProjectId,
                    configuration.ProjectItemId, configuration.Number, configuration.Revision));
            }

            // A validação grava o hash e as linhas finais numa entrada só (A-5: a linha não é auditada por entidade).
            await audit.RecordEventAsync(nameof(Configuration), id.ToString(), "Validated", new Dictionary<string, object?>
            {
                ["validatedHash"] = hash,
                ["resultHash"] = configuration.ResultHash,
                ["definitionHash"] = configuration.DefinitionHash,
                ["lines"] = lines.Select(l => string.Join('|', l.Sequence.ToString(CultureInfo.InvariantCulture), l.Source.ToString(), l.ItemId?.ToString("D") ?? "-",
                    l.Quantity is { } q ? Numbers.Format(q) : "-", l.IsRemoved ? "removed" : "kept", l.IsAdjusted ? "adjusted" : "rule")).ToList(),
            }, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(ex, ConfigurationRules.CurrentIndex))
        {
            return ConfigurationRules.Stale();
        }

        await notifier.ValidatedAsync(configuration, configuration.ValidationRequestedBy, me, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    // ---- revisar (CA 32) ----

    /// <summary>
    /// "Revisar memorial" (<c>configurator.approve</c>): do validado vigente nasce a revisão seguinte (mesma raiz e número), em sugestão, com as respostas
    /// copiadas, recalculada com a revisão liberada vigente e sem os ajustes. A validada continua valendo até a nova ser validada. Uma revisão em sugestão
    /// por vez (409 <c>revision_in_progress</c>).
    /// </summary>
    public async Task<Result<ConfigurationView>> ReviseAsync(Guid id, ConfigurationVersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var configuration = await VisibleAsync(id, await CanSeeAllAsync(cancellationToken), tracked: false, cancellationToken);
        if (configuration is null)
        {
            return ConfigurationRules.NotFound();
        }

        if (configuration.Status != ConfigurationStatus.Validated)
        {
            return configuration.IsSuggested
                ? Error.Conflict("configuration_not_validated", "Só o memorial validado é revisado. Este ainda é sugestão: ajuste ou recalcule.")
                : ConfigurationRules.Closed();
        }

        if (configuration.Version != input.Version)
        {
            return ConfigurationRules.Stale();
        }

        // Memorial de projeto: o acesso ao projeto é conferido dentro do QuoteGuardAsync (404 sem projects.view ou item de outro projeto).
        if (await QuoteGuardAsync(configuration, cancellationToken) is { } notDraft)
        {
            return notDraft;
        }

        var revised = await ReviseCoreAsync(configuration, null, cancellationToken);
        return revised.IsFailure ? revised.Error! : await GetAsync(revised.Value.Id, cancellationToken);
    }

    /// <summary>A revisão seguinte do validado, com as respostas dadas (ou as gravadas), sem a leitura da tela (usado pela rota e pelo contrato do orçamento).</summary>
    internal async Task<Result<Configuration>> ReviseCoreAsync(Configuration configuration, IReadOnlyDictionary<string, JsonElement>? answers, CancellationToken cancellationToken)
    {
        if (await db.Configurations.AnyAsync(c => c.RootId == configuration.RootId && c.Status == ConfigurationStatus.Suggested, cancellationToken))
        {
            return Error.Conflict("revision_in_progress", "Já existe uma revisão deste memorial em sugestão. Abra-a para continuar.");
        }

        var computed = await ComputeAsync(configuration.ConfiguratorId, (doc, errors) => answers is null
            ? StoredAnswers(doc, configuration)
            : ConfiguratorSimulationService.FromJson(doc, answers, errors), cancellationToken);
        if (computed.IsFailure)
        {
            return computed.Error!;
        }

        var now = clock.GetUtcNow();
        // I-1: a próxima é a maior revisão da raiz + 1 (as canceladas contam), para uma revisão cancelada não travar a seguinte no índice único.
        var last = await db.Configurations.Where(c => c.RootId == configuration.RootId).MaxAsync(c => c.Revision, cancellationToken);
        var next = configuration.Revise(last + 1, now, currentUser.UserId);
        next.CommercialChanged = configuration.CommercialChanged; // I-1: a marca de mudança comercial segue na cadeia de revisões.
        var (calculation, lines, checks) = ToMemorial(computed.Value, next.Id);
        next.ApplyCalculation(calculation, now, currentUser.UserId);
        next.Recount(lines);
        db.Configurations.Add(next);
        db.ConfigurationLines.AddRange(lines);
        db.ConfigurationChecks.AddRange(checks);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ConfigurationRules.RevisionIndex))
        {
            return Error.Conflict("revision_in_progress", "Outra pessoa revisou este memorial agora. Recarregue.");
        }

        return next;
    }
}
