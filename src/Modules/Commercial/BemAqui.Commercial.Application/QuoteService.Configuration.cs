using System.Text.Json;
using BemAqui.BuildingBlocks.Web;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// "Configurar" no item do orçamento (CFG-03b). O vendedor responde às perguntas do Comercial, vê a sugestão (sem gravar nada) e aplica ao item o produto, a
/// composição de Material com o custo vivo e o preço sugerido; o item guarda a raiz, o número, a revisão e os hashes do que foi aplicado. O Configurador não
/// lê custo: o custo da lista é calculado aqui. Efeito no orçamento só com "Aplicar ao item" e "Atualizar o item" (o sistema sugere, não decide). Custo, lista e
/// margem só saem para quem tem <c>quotes.view_cost</c> (S-2); a explicação do cálculo nunca sai (S-1).
/// </summary>
public sealed partial class QuoteService
{
    /// <summary>Descrição das linhas de Material que vieram de um memorial; a marca que vale é <see cref="QuoteItemCost.Origin"/> (I-3), nunca o texto.</summary>
    public const string MemorialLinePrefix = "Memorial";

    public const string NoCostSource = "None";
    public const string ReconfigureState = "Reconfigure";
    public const string ConfiguredProductLockedMessage = "Troque o produto pelo Configurar.";
    public const string MemorialLinesLockedMessage = "As linhas que vieram do memorial não mudam na composição: use Reconfigurar ou Atualizar o item.";
    public const string NeedsEngineeringDescription = "A definir pela Engenharia";
    private const string ConfiguratorModule = "configurator";

    private bool ConfiguratorReleased => tenant.Resolved?.IsReleased(ConfiguratorModule) == true;

    private async Task<Error?> ConfigureAccessAsync(CancellationToken ct)
    {
        if (!ConfiguratorReleased)
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, ModuleEndpoints.NotReleasedMessage);
        }

        return await permissions.HasPermissionAsync(ConfiguratorModule, "configure", ct)
            ? null
            : Error.Forbidden(Error.Codes.Forbidden, "Você não tem acesso a esta funcionalidade. Fale com o administrador.");
    }

    // ---- perguntas ----

    /// <summary>Os configuradores que o vendedor pode usar: vazio sem o módulo, sem a ação <c>configure</c> ou sem configurador liberado (o botão não aparece, CA 2).</summary>
    public async Task<IReadOnlyList<QuoteConfiguratorOption>> ConfiguratorsAsync(CancellationToken cancellationToken = default) =>
        await ConfigureAccessAsync(cancellationToken) is not null
            ? []
            : (await configs.ConfiguratorsAsync(cancellationToken)).Select(c => new QuoteConfiguratorOption(c.Id, c.Code, c.Name)).ToList();

    /// <summary>As perguntas da revisão liberada vigente (as do Comercial no passo 1; as da Engenharia recolhidas na visita técnica).</summary>
    public async Task<Result<QuoteConfiguratorForm>> ConfiguratorFormAsync(Guid configuratorId, CancellationToken cancellationToken = default)
    {
        if (await ConfigureAccessAsync(cancellationToken) is { } denied)
        {
            return denied;
        }

        var form = await configs.QuestionsAsync(configuratorId, cancellationToken);
        return form.IsFailure
            ? form.Error!
            : new QuoteConfiguratorForm(form.Value.Id, form.Value.Code, form.Value.Name, form.Value.Revision, form.Value.Questions.Select(q => new QuoteConfigQuestion(
                q.Key, q.Label, q.Kind, q.Unit, q.Required, q.Min, q.Max, q.Options.Select(o => new QuoteConfigOption(o.Value, o.Label)).ToList(), q.DefaultValue, q.Group,
                q.AnsweredByEngineering, q.HelpText)).ToList());
    }

    // ---- calcular sem gravar (CA 6 a 9) ----

    /// <summary>
    /// Passo 2: calcula pelo contrato sem gravar nada (nenhum memorial, número ou auditoria) e monta o que seria aplicado: produto, especificação, problemas, preço
    /// sugerido e, só com <c>quotes.view_cost</c>, a lista de materiais com o custo vivo.
    /// </summary>
    public async Task<Result<QuoteConfigResult>> CalculateConfigurationAsync(Guid id, QuoteConfigureInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await ConfigureAccessAsync(cancellationToken) is { } denied)
        {
            return denied;
        }

        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (quote is null)
        {
            return NotFound();
        }

        if (quote.Status != QuoteStatus.Draft || !quote.IsCurrent)
        {
            return Error.Conflict("quote_sent", "Orçamento enviado não é alterado. Crie uma nova revisão.");
        }

        QuoteItem? item = null;
        if (input.ItemId is { } itemId)
        {
            item = await db.QuoteItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
            if (item is null)
            {
                return Error.NotFound("quote_item_not_found", "Item não encontrado neste orçamento.");
            }
        }

        var summary = await configs.CalculateAsync(input.ConfiguratorId, input.Answers ?? new Dictionary<string, JsonElement>(), cancellationToken);
        if (summary.IsFailure)
        {
            return summary.Error!;
        }

        var plan = await PlanAsync(quote, item, summary.Value, null, cancellationToken);
        return await ResultOfAsync(plan, summary.Value, cancellationToken);
    }

    // ---- aplicar (CA 11 a 19) ----

    /// <summary>
    /// "Aplicar ao item": numa transação, o Configurador recalcula e grava o memorial (origem: este item) e o item recebe o produto, a descrição, as linhas de
    /// Material (as de outra natureza ficam), o preço sugerido (o digitado à mão fica) e a raiz, o número, a revisão e os hashes aplicados. Item novo nasce aqui.
    /// </summary>
    public async Task<Result<QuoteDetail>> ApplyConfigurationAsync(Guid id, QuoteConfigureApplyInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await ConfigureAccessAsync(cancellationToken) is { } denied)
        {
            return denied;
        }

        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        QuoteItem item;
        var isNew = input.ItemId is null;
        if (input.ItemId is { } itemId)
        {
            var found = await db.QuoteItems.FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
            if (found is null)
            {
                return Error.NotFound("quote_item_not_found", "Item não encontrado neste orçamento.");
            }

            if (found.Kind == QuoteItemKind.Service)
            {
                return Invalid("itemId", "Serviço não é configurado: escolha um item de equipamento ou produto.");
            }

            item = found;
        }
        else
        {
            var count = await db.QuoteItems.CountAsync(i => i.QuoteId == quote.Id, cancellationToken);
            if (count >= MaxItems)
            {
                return Invalid("items", $"O orçamento aceita até {MaxItems} itens.");
            }

            var sequence = count == 0 ? 1 : await db.QuoteItems.Where(i => i.QuoteId == quote.Id).MaxAsync(i => i.Sequence, cancellationToken) + 1;
            item = new QuoteItem { QuoteId = quote.Id, Sequence = sequence, Kind = QuoteItemKind.Equipment, Quantity = 1m };
        }

        if (input.ProductItemId is { } chosen && First(await items.FindAsync([chosen], cancellationToken)) is not { IsActive: true, IsDeleted: false, Type: ItemType.Finished })
        {
            return Invalid("productItemId", "Escolha um produto acabado ativo.");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var saved = await configs.ApplyToQuoteItemAsync(input.ConfiguratorId, input.Answers ?? new Dictionary<string, JsonElement>(), item.Id,
            item.AppliedConfigurationRevision is null ? null : item.ConfigurationRootId, input.DiscardAdjustments, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        var summary = saved.Value;
        var overridden = input.ProductItemId is { } p && p != summary.ProductItemId;
        if (overridden)
        {
            if (summary.ProductItemId is null)
            {
                return Invalid("productItemId", "O produto ainda depende da Engenharia. Aplique primeiro e troque o produto depois que ele for definido.");
            }

            if (!input.ConfirmProductOverride)
            {
                return Invalid("confirmProductOverride", "Confirme a troca: a lista e o custo continuam os do produto recomendado.");
            }
        }

        var plan = await PlanAsync(quote, isNew ? null : item, summary, overridden ? input.ProductItemId : null, cancellationToken);
        if (plan.TooMany)
        {
            return Invalid("lines", $"A composição aceita até {MaxLines} linhas. Este memorial tem {plan.NewMaterial.Count} de material.");
        }

        if (isNew)
        {
            db.QuoteItems.Add(item);
        }

        if (await ApplyPlanAsync(item, plan, summary, overridden, cancellationToken) is { } error)
        {
            return error;
        }

        quote.UpdatedAt = clock.GetUtcNow();
        await RecalculateAsync(quote, cancellationToken);
        if (await SaveOrConflictAsync(cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return await DetailAsync(quote, cancellationToken);
    }

    // ---- atualizar o item (CA 23, 24) ----

    /// <summary>Antes e depois de "Atualizar o item": produto, descrição e preço (e a composição, com <c>quotes.view_cost</c>). Não grava nada.</summary>
    public async Task<Result<QuoteConfigUpdatePreview>> ConfigurationUpdatePreviewAsync(Guid id, Guid itemId, CancellationToken cancellationToken = default)
    {
        if (await ConfigureAccessAsync(cancellationToken) is { } denied)
        {
            return denied;
        }

        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (quote is null)
        {
            return NotFound();
        }

        var item = await db.QuoteItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
        if (item is null || item.ConfigurationRootId is null)
        {
            return Error.NotFound("quote_item_not_found", "Item configurado não encontrado neste orçamento.");
        }

        var summary = await LatestSummaryAsync(item, cancellationToken);
        if (summary.IsFailure)
        {
            return summary.Error!;
        }

        var plan = await PlanAsync(quote, item, summary.Value, item.ConfiguredProductOverridden ? item.ItemId : null, cancellationToken);
        var after = await ResultOfAsync(plan, summary.Value, cancellationToken);
        var before = await CanViewCostAsync(cancellationToken) ? await MaterialViewsAsync(plan.Removed, cancellationToken) : null;
        var beforeName = item.ItemId is { } pid ? First(await items.FindAsync([pid], cancellationToken))?.Name : null;
        return new QuoteConfigUpdatePreview(item.Description, item.UnitPrice, beforeName, after, item.PriceOverridden, before);
    }

    /// <summary>"Atualizar o item": regrava produto, composição de Material e preço a partir do memorial mais novo, com a confirmação do usuário.</summary>
    public async Task<Result<QuoteDetail>> UpdateConfiguredItemAsync(Guid id, Guid itemId, VersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await ConfigureAccessAsync(cancellationToken) is { } denied)
        {
            return denied;
        }

        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        var item = await db.QuoteItems.FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
        if (item is null || item.ConfigurationRootId is null)
        {
            return Error.NotFound("quote_item_not_found", "Item configurado não encontrado neste orçamento.");
        }

        var summary = await LatestSummaryAsync(item, cancellationToken);
        if (summary.IsFailure)
        {
            return summary.Error!;
        }

        var overridden = item.ConfiguredProductOverridden && item.ItemId is not null && summary.Value.ProductItemId is not null;
        var plan = await PlanAsync(quote, item, summary.Value, overridden ? item.ItemId : null, cancellationToken);
        if (plan.TooMany)
        {
            return Invalid("lines", $"A composição aceita até {MaxLines} linhas. Este memorial tem {plan.NewMaterial.Count} de material.");
        }

        if (await ApplyPlanAsync(item, plan, summary.Value, overridden, cancellationToken) is { } error)
        {
            return error;
        }

        quote.UpdatedAt = clock.GetUtcNow();
        await RecalculateAsync(quote, cancellationToken);
        return await SaveOrConflictAsync(cancellationToken) is { } conflict ? conflict : await DetailAsync(quote, cancellationToken);
    }

    private async Task<Error?> SaveOrConflictAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "O orçamento mudou desde que você abriu. Recarregue.");
        }
    }

    /// <summary>O memorial mais novo do item (a sugestão seguinte à validada, se houver), lido pela origem gravada.</summary>
    private async Task<Result<ConfigurationSummary>> LatestSummaryAsync(QuoteItem item, CancellationToken ct)
    {
        if (!ConfiguratorReleased)
        {
            return Error.Conflict("configuration_module_off", QuoteConfigurationGate.ModuleOffMessage);
        }

        var gate = (await configs.ForQuoteItemsAsync([item.Id], ct)).GetValueOrDefault(item.Id);
        if (gate is null || gate.RootId != item.ConfigurationRootId)
        {
            return Error.NotFound("configuration_not_found", "Memorial de cálculo não encontrado para este item.");
        }

        return await configs.GetAsync(gate.RootId, item.Id, gate.LatestRevision, ct) is { } summary
            ? summary
            : Error.NotFound("configuration_not_found", "Memorial de cálculo não encontrado para este item.");
    }

    // ---- desvincular e pedir validação (CA 20, 38) ----

    /// <summary>
    /// "Desvincular": o item volta a ser comum; o memorial em sugestão é cancelado e o validado fica. Com o módulo liberado exige
    /// <c>configurator.configure</c>; com o módulo desligado basta <c>quotes.edit</c> (a saída do CA 34). I-2: se o que está aplicado no item não é o memorial
    /// validado (ou não dá para saber, com o módulo desligado), as linhas de Material do memorial saem da composição e o preço sugerido é refeito (o digitado
    /// fica): número não validado não segue como item comum, sem trava. Com o validado aplicado, as linhas ficam e passam a ser linhas comuns.
    /// </summary>
    public async Task<Result<QuoteDetail>> UnlinkConfigurationAsync(Guid id, Guid itemId, VersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ConfiguratorReleased && await ConfigureAccessAsync(cancellationToken) is { } denied)
        {
            return denied;
        }

        var editable = await EditableAsync(id, input.Version, cancellationToken);
        if (editable.IsFailure)
        {
            return editable.Error!;
        }

        var quote = editable.Value;
        var item = await db.QuoteItems.FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
        if (item is null)
        {
            return Error.NotFound("quote_item_not_found", "Item não encontrado neste orçamento.");
        }

        if (item.ConfigurationRootId is not { } root)
        {
            return Error.Conflict("item_not_configured", "Este item não tem memorial de cálculo.");
        }

        var gate = ConfiguratorReleased ? (await configs.ForQuoteItemsAsync([item.Id], cancellationToken)).GetValueOrDefault(item.Id) : null;
        var validated = QuoteConfigurationGate.Evaluate(item, gate) == ConfigurationVerdict.Ok;
        var memorialLines = (await db.QuoteItemCosts.Where(c => c.QuoteItemId == item.Id).ToListAsync(cancellationToken)).Where(IsMemorialLine).ToList();
        if (validated)
        {
            foreach (var line in memorialLines)
            {
                line.Origin = null;
            }
        }
        else if (memorialLines.Count > 0)
        {
            db.QuoteItemCosts.RemoveRange(memorialLines);
            item.UnitCost -= memorialLines.Sum(l => l.Total);
            if (!item.PriceOverridden && await SuggestAsync(quote, item, item.Pct, cancellationToken) is { } suggestError)
            {
                return suggestError;
            }
        }

        await CancelMemorialAsync(root, item.Id, "Memorial desvinculado do item", cancellationToken);
        ClearConfiguration(item);
        quote.UpdatedAt = clock.GetUtcNow();
        await RecalculateAsync(quote, cancellationToken);
        return await SaveOrConflictAsync(cancellationToken) is { } error ? error : await DetailAsync(quote, cancellationToken);
    }

    /// <summary>"Pedir validação" (E-5): marcação no memorial; vale no rascunho e no enviado (a Engenharia valida depois do envio quando a trava é "Antes de aprovar").</summary>
    public async Task<Result<QuoteDetail>> RequestConfigurationValidationAsync(Guid id, Guid itemId, CancellationToken cancellationToken = default)
    {
        if (await ConfigureAccessAsync(cancellationToken) is { } denied)
        {
            return denied;
        }

        var quote = await db.Quotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (quote is null)
        {
            return NotFound();
        }

        if (quote.Status is not (QuoteStatus.Draft or QuoteStatus.Sent) || !quote.IsCurrent)
        {
            return Error.Conflict("quote_not_open", "Só o orçamento em rascunho ou enviado pede validação do memorial.");
        }

        var item = await db.QuoteItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == itemId && i.QuoteId == quote.Id, cancellationToken);
        if (item is null || item.ConfigurationRootId is not { } root)
        {
            return Error.NotFound("quote_item_not_found", "Item configurado não encontrado neste orçamento.");
        }

        var asked = await configs.RequestValidationAsync(root, item.Id, cancellationToken);
        return asked.IsFailure ? asked.Error! : await DetailAsync(quote, cancellationToken);
    }

    // ---- o item na tela (CA 20, 36) ----

    /// <summary>Chip, número, "Estimado", especificação e a faixa "O memorial mudou depois de aplicado" de cada item configurado. Sem custo, lista nem explicação.</summary>
    private async Task<Dictionary<Guid, QuoteItemConfiguration>> ConfigurationViewsAsync(IReadOnlyList<QuoteItem> lines, CancellationToken ct)
    {
        var configured = lines.Where(l => l.ConfigurationRootId != null).ToList();
        var views = new Dictionary<Guid, QuoteItemConfiguration>();
        if (configured.Count == 0)
        {
            return views;
        }

        var released = ConfiguratorReleased;
        var gates = released ? await configs.ForQuoteItemsAsync(configured.Select(l => l.Id).ToList(), ct) : new Dictionary<Guid, ConfigurationGate>();
        // M-5: o memorial aplicado de todos os itens numa leitura só.
        var applied = released
            ? await configs.AppliedForQuoteItemsAsync(configured.Select(l => new QuoteItemMemorial(l.Id, l.ConfigurationRootId!.Value, l.AppliedConfigurationRevision ?? 0)).ToList(), ct)
            : new Dictionary<Guid, ConfigurationSummary>();
        foreach (var line in configured)
        {
            var number = line.ConfigurationNumber ?? string.Empty;
            var revision = line.AppliedConfigurationRevision ?? 0;
            var gate = gates.GetValueOrDefault(line.Id);
            if (line.AppliedConfigurationRevision is null)
            {
                // B-3: cópia sem o memorial clonado; "Reconfigurar" (ou desvincular) antes de seguir.
                views[line.Id] = new QuoteItemConfiguration(null, number, 0, ReconfigureState, null, false, 0, [], line.ConfiguredProductOverridden, false, line.ConfigurationChangedAt, false, false);
                continue;
            }

            if (!released || gate is null || gate.RootId != line.ConfigurationRootId)
            {
                views[line.Id] = new QuoteItemConfiguration(null, number, revision, released ? "Unavailable" : "ModuleOff", null, false, 0, [], line.ConfiguredProductOverridden, false, line.ConfigurationChangedAt, false, false);
                continue;
            }

            var summary = applied.GetValueOrDefault(line.Id);
            var spec = (summary?.Specification ?? []).Select(s => new QuoteConfigSpec(s.Label, s.Value, s.Unit, s.Estimated)).ToList();
            var current = revision == gate.Revision;
            var latest = revision == gate.LatestRevision;
            var status = current ? gate.Status : latest ? gate.LatestStatus : "Suggested";
            var who = current ? gate.ValidatedByName : latest ? gate.LatestValidatedByName : null;
            var changed = line.ConfigurationChangedAt != null || !latest || line.AppliedResultHash != gate.LatestResultHash || line.AppliedContentHash != gate.LatestContentHash;
            // B-1: "Depende da Engenharia" pela fonte (o produto do memorial aplicado e o do mais novo, se for ele), nunca só pelo produto gravado no item.
            var state = QuoteConfigurationGate.NeedsEngineering(line, gate, summary) ? "NeedsEngineering" : status == "Validated" ? "Validated" : "Suggested";
            views[line.Id] = new QuoteItemConfiguration(gate.ConfiguratorId, gate.Number, revision, state, state == "Validated" ? who : null, latest ? gate.LatestValidationRequested : gate.ValidationRequested,
                spec.Count(s => s.Estimated), spec, line.ConfiguredProductOverridden, changed, line.ConfigurationChangedAt, summary?.Blocked ?? false, latest ? gate.LatestHasPending : summary?.HasPending ?? false);
        }

        return views;
    }

    // ---- composição e preço ----

    private sealed record ConfigPlan(
        List<QuoteItemCost> NewMaterial, List<QuoteItemCost> Kept, List<QuoteItemCost> Removed, decimal UnitCost, QuoteItemSheet Sheet, string? SoldName, Guid? SoldItemId, string Description,
        bool TooMany, decimal? SuggestedPrice, string? PriceMessage, bool AnyNoCost);

    /// <summary>% (no modo do orçamento) e despesas do produto vendido; sem ficha, o que o item já tinha.</summary>
    private sealed record QuoteItemSheet(decimal? Pct, decimal? TaxPct, decimal? CommissionPct, decimal? ExpensesPct);

    private async Task<ConfigPlan> PlanAsync(Quote quote, QuoteItem? existing, ConfigurationSummary summary, Guid? productOverride, CancellationToken ct)
    {
        var costs = existing is null ? [] : await db.QuoteItemCosts.AsNoTracking().Where(c => c.QuoteItemId == existing.Id).ToListAsync(ct);
        var removed = costs.Where(IsMemorialLine).ToList();
        var kept = costs.Where(c => !IsMemorialLine(c)).ToList();
        var usable = summary.Lines.Where(l => !l.Pending && l.ItemId != null && l.Quantity is > 0).ToList();
        var live = usable.Count == 0 ? [] : (await pricingSource.LiveUnitCostsAsync(usable.Select(l => l.ItemId!.Value).Distinct().ToList(), ct)).ToDictionary(l => l.ItemId);
        var label = string.IsNullOrEmpty(summary.Number) ? MemorialLinePrefix : $"{MemorialLinePrefix} {summary.Number}";
        var material = new List<QuoteItemCost>();
        foreach (var line in usable)
        {
            var quantity = Math.Round(line.Quantity!.Value * (1m + line.ScrapPct / 100m), 4, MidpointRounding.AwayFromZero);
            var found = live.GetValueOrDefault(line.ItemId!.Value);
            var unit = found?.UnitCost ?? await LastMaterialCostAsync(line.ItemId.Value, ct);
            var source = found?.UnitCost is not null ? found.Source : unit is null ? NoCostSource : null;
            var rounded = Math.Round(unit ?? 0m, 6, MidpointRounding.AwayFromZero);
            material.Add(new QuoteItemCost
            {
                QuoteItemId = existing?.Id ?? Guid.Empty, CostType = CostType.Material, Description = label, ItemId = line.ItemId, Quantity = quantity, UnitCost = rounded,
                Total = QuotePricing.LineTotal(quantity, rounded), CostSource = source, Origin = QuoteItemCost.ConfigurationOrigin,
            });
        }

        var unitCost = kept.Sum(c => c.Total) + material.Sum(c => c.Total);
        var soldId = productOverride ?? summary.ProductItemId;
        var sheet = soldId is { } sold ? await pricingSource.ForItemAsync(sold, ct) : null;
        var values = sheet is null
            ? new QuoteItemSheet(existing?.Pct, existing?.TaxPct, existing?.CommissionPct, existing?.ExpensesPct)
            : new QuoteItemSheet(
                sheet.Pct is { } pct ? QuotePricing.ConvertPct(pct, sheet.Mode, QuotePricing.Of(quote.PricingMode), sheet.VariablePct) : existing?.Pct, sheet.TaxPct, sheet.CommissionPct, sheet.ExpensesPct);
        var soldName = soldId is { } id ? First(await items.FindAsync([id], ct))?.Name : null;
        var description = summary.ProductItemId is null ? NeedsEngineeringDescription : (soldName ?? summary.ProductName ?? NeedsEngineeringDescription);
        description = description.Length > 300 ? description[..300] : description;
        var (price, message) = await SuggestForPlanAsync(quote, values, unitCost, ct);
        return new ConfigPlan(material, kept, removed, unitCost, values, soldName, soldId, description, kept.Count + material.Count > MaxLines, price, message, material.Any(m => m.CostSource == NoCostSource));
    }

    /// <summary>Linha que veio do memorial (CA 13, I-3): só elas são trocadas ao aplicar de novo e só elas são travadas na composição do item configurado.</summary>
    private static bool IsMemorialLine(QuoteItemCost c) => c.Origin == QuoteItemCost.ConfigurationOrigin;

    private async Task<(decimal? Price, string? Message)> SuggestForPlanAsync(Quote quote, QuoteItemSheet sheet, decimal unitCost, CancellationToken ct)
    {
        var effective = sheet.Pct ?? await commercialParameters.DefaultPricingPctAsync(ct);
        if (effective is null)
        {
            return (null, "Defina o % que a empresa costuma aplicar em Configurações para o sistema sugerir o preço.");
        }

        var variable = QuotePricing.Variable(sheet.TaxPct, sheet.CommissionPct, sheet.ExpensesPct);
        var price = QuotePricing.SuggestedPrice(unitCost, quote.PricingMode, effective.Value, variable, await pricingSource.RoundingAsync(ct));
        return price is { } value ? (value, null) : (null, variable > 0 ? "A margem mais as despesas precisa ficar abaixo de 100%." : "A margem precisa ser menor que 100%.");
    }

    private async Task<QuoteConfigResult> ResultOfAsync(ConfigPlan plan, ConfigurationSummary summary, CancellationToken ct)
    {
        var seeCost = await CanViewCostAsync(ct);
        var problems = (summary.Issues ?? []).Select(i => new QuoteConfigProblem(i.Kind, i.Message)).ToList();
        var spec = summary.Specification.Select(s => new QuoteConfigSpec(s.Label, s.Value, s.Unit, s.Estimated)).ToList();
        decimal? margin = null;
        if (seeCost && plan.SuggestedPrice is > 0m)
        {
            margin = Math.Round((plan.SuggestedPrice.Value - plan.UnitCost) / plan.SuggestedPrice.Value * 100m, 2, MidpointRounding.AwayFromZero);
        }

        return new QuoteConfigResult(summary.ConfiguratorId, plan.SoldItemId, plan.SoldItemId == summary.ProductItemId ? summary.ProductCode : null, plan.SoldName ?? summary.ProductName,
            summary.ProductItemId is null, summary.Blocked, summary.HasPending, problems, spec, spec.Count(s => s.Estimated), plan.Description, plan.SuggestedPrice,
            plan.SuggestedPrice is null ? plan.PriceMessage : null, seeCost ? plan.NewMaterial.Count : null, seeCost ? await MaterialViewsAsync(plan.NewMaterial, ct) : null, seeCost ? plan.UnitCost : null, margin,
            seeCost && plan.AnyNoCost);
    }

    private async Task<IReadOnlyList<QuoteConfigMaterial>> MaterialViewsAsync(IReadOnlyList<QuoteItemCost> lines, CancellationToken ct)
    {
        var ids = lines.Where(l => l.ItemId != null).Select(l => l.ItemId!.Value).Distinct().ToList();
        var found = ids.Count == 0 ? [] : (await items.FindAsync(ids, ct)).ToDictionary(i => i.Id);
        return lines.Select(l =>
        {
            var item = l.ItemId is { } id ? found.GetValueOrDefault(id) : null;
            var noCost = l.CostSource == NoCostSource;
            return new QuoteConfigMaterial(l.ItemId ?? Guid.Empty, item?.Code ?? string.Empty, item?.Name ?? l.Description ?? string.Empty, item?.UnitCode, l.Quantity, noCost ? null : l.UnitCost, noCost ? null : l.Total, noCost);
        }).ToList();
    }

    /// <summary>Grava o plano no item: produto, descrição, composição (só as linhas de Material do memorial anterior saem), %, preço e a identidade do que foi aplicado.</summary>
    private async Task<Error?> ApplyPlanAsync(QuoteItem item, ConfigPlan plan, ConfigurationSummary summary, bool overridden, CancellationToken ct)
    {
        var previous = await db.QuoteItemCosts.Where(c => c.QuoteItemId == item.Id).ToListAsync(ct);
        db.QuoteItemCosts.RemoveRange(previous.Where(IsMemorialLine));
        db.QuoteItemCosts.AddRange(plan.NewMaterial.Select(m => new QuoteItemCost
        {
            QuoteItemId = item.Id, CostType = m.CostType, Description = m.Description, ItemId = m.ItemId, Quantity = m.Quantity, UnitCost = m.UnitCost, Total = m.Total, CostSource = m.CostSource,
            Origin = QuoteItemCost.ConfigurationOrigin,
        }));
        item.Kind = QuoteItemKind.Equipment;
        item.ItemId = summary.ProductItemId is null ? null : plan.SoldItemId;
        item.Description = plan.Description;
        item.UnitCost = plan.UnitCost;
        item.Pct = plan.Sheet.Pct;
        item.TaxPct = plan.Sheet.TaxPct is 0m ? null : plan.Sheet.TaxPct;
        item.CommissionPct = plan.Sheet.CommissionPct is 0m ? null : plan.Sheet.CommissionPct;
        item.ExpensesPct = plan.Sheet.ExpensesPct is 0m ? null : plan.Sheet.ExpensesPct;
        item.CostOrigin = null;
        item.CostSheetRevision = null;
        item.ConfigurationRootId = summary.RootId;
        item.ConfigurationNumber = summary.Number;
        item.AppliedConfigurationRevision = summary.Revision;
        item.AppliedResultHash = summary.ResultHash;
        item.AppliedContentHash = summary.ContentHash;
        item.ConfigurationChangedAt = null;
        item.ConfiguredProductOverridden = overridden;
        // CFG-03d: a cópia da especificação aplicada (sem custo) para o PDF e o snapshot não dependerem do módulo ligado.
        item.ConfigurationSpec = summary.RootId is { } appliedRoot && await configs.SpecificationAsync(appliedRoot, item.Id, summary.Revision, ct) is { } specification
            ? SpecificationPdf.SerializeCopy(specification)
            : null;
        if (item.PriceOverridden)
        {
            // CA 14: o preço digitado fica; o sugerido aparece ao lado, com "Usar o sugerido".
            return null;
        }

        if (plan.SuggestedPrice is not { } price)
        {
            return item.UnitCost > 0 ? Invalid("pct", plan.PriceMessage ?? "Defina o % que a empresa costuma aplicar.") : null;
        }

        item.UnitPrice = price;
        item.PriceSource = QuotePriceSource.Suggested;
        item.PriceListId = null;
        item.PriceListVersion = null;
        item.PriceListName = null;
        return null;
    }

    private static void ClearConfiguration(QuoteItem item)
    {
        item.ConfigurationRootId = null;
        item.ConfigurationNumber = null;
        item.AppliedConfigurationRevision = null;
        item.AppliedResultHash = null;
        item.AppliedContentHash = null;
        item.ConfigurationChangedAt = null;
        item.ConfiguredProductOverridden = false;
        item.ConfigurationSpec = null;
    }

    /// <summary>Cancela o memorial em sugestão do item; o validado fica e o módulo desligado não impede (a falha do contrato é ignorada: o item já saiu do orçamento).</summary>
    private async Task CancelMemorialAsync(Guid root, Guid itemId, string reason, CancellationToken ct)
    {
        if (ConfiguratorReleased)
        {
            _ = await configs.CancelAsync(root, itemId, reason, ct);
        }
    }

    /// <summary>
    /// Item copiado com memorial (CA 26 e 27). Revisão do orçamento: herda a raiz, a revisão e os hashes aplicados, e a origem do memorial passa para o item novo
    /// (se a troca de origem falhar, a revisão falha: M-1). Cópia: o memorial é clonado como novo (número e raiz novos, mesmas respostas, em sugestão) e o item
    /// fica sem hashes aplicados e marcado "O memorial mudou depois de aplicado": as linhas e o preço ainda são os do original, então a faixa e a trava exigem
    /// "Atualizar o item" (B-3). Se o clone não for possível (módulo desligado ou configurador sem revisão liberada), o item copiado vem sem as linhas do memorial
    /// e marcado "Reconfigurar": continua configurado pela raiz de origem, que não é dele, e a trava o bloqueia até reconfigurar ou desvincular.
    /// Clonar e trocar a origem não exigem <c>configurator.configure</c>: são efeito do documento (copiar ou revisar o orçamento, com <c>quotes.edit</c>; M-3).
    /// </summary>
    private async Task<Error?> CarryMemorialAsync(QuoteItem source, QuoteItem target, bool inherit, CancellationToken ct)
    {
        var root = source.ConfigurationRootId!.Value;
        if (inherit)
        {
            target.ConfigurationRootId = root;
            target.ConfigurationNumber = source.ConfigurationNumber;
            target.AppliedConfigurationRevision = source.AppliedConfigurationRevision;
            target.AppliedResultHash = source.AppliedResultHash;
            target.AppliedContentHash = source.AppliedContentHash;
            target.ConfigurationChangedAt = source.ConfigurationChangedAt;
            target.ConfiguredProductOverridden = source.ConfiguredProductOverridden;
            target.ConfigurationSpec = source.ConfigurationSpec;
            if (ConfiguratorReleased && await configs.RebindQuoteItemAsync(root, source.Id, target.Id, ct) is { IsFailure: true } rebind)
            {
                return Error.Conflict("configuration_rebind_failed",
                    $"Não foi possível levar o memorial {source.ConfigurationNumber} do item {source.Sequence} para a nova revisão. Tente de novo; se continuar, desvincule o memorial do item.") with
                {
                    Data = new Dictionary<string, object?> { ["sequence"] = source.Sequence, ["reason"] = rebind.Error?.Code },
                };
            }

            return null;
        }

        var cloned = ConfiguratorReleased ? await configs.CloneAsync(root, source.Id, target.Id, ct) : null;
        target.ConfiguredProductOverridden = source.ConfiguredProductOverridden;
        target.ConfigurationChangedAt = clock.GetUtcNow();
        target.AppliedResultHash = null;
        target.AppliedContentHash = null;
        if (cloned is { IsSuccess: true })
        {
            target.ConfigurationRootId = cloned.Value.RootId;
            target.ConfigurationNumber = cloned.Value.Number;
            target.AppliedConfigurationRevision = cloned.Value.Revision;
            target.ConfigurationSpec = source.ConfigurationSpec;
            return null;
        }

        // Sem clone: o item fica preso à raiz de origem (de outro item), que a trava não aceita; o vendedor reconfigura ou desvincula.
        target.ConfigurationRootId = root;
        target.ConfigurationNumber = source.ConfigurationNumber;
        target.AppliedConfigurationRevision = null;
        target.ConfigurationSpec = null;
        return null;
    }

    /// <summary>B-3: o item copiado cujo memorial não pôde ser clonado não leva as linhas do memorial de origem.</summary>
    private static bool CarriesMemorialLines(QuoteItem target) => target.AppliedConfigurationRevision is not null;

    /// <summary>Orçamento perdido ou expirado: os memoriais em sugestão dos itens são cancelados (CA 28); os validados ficam.</summary>
    internal async Task CancelMemorialsOfQuoteAsync(Guid quoteId, string reason, CancellationToken ct)
    {
        var configured = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId && i.ConfigurationRootId != null).Select(i => new { i.Id, Root = i.ConfigurationRootId!.Value }).ToListAsync(ct);
        foreach (var item in configured)
        {
            await CancelMemorialAsync(item.Root, item.Id, reason, ct);
        }
    }
}
