using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Tipos de pedido da ficha técnica (MKT-06b) na fila do canal: todos com a <b>prioridade mais baixa</b> (não competem com pedido, estoque nem preço), a chave é o
/// id da ficha e o pedido leva só ids (R-17). O resultado é <b>desta conta e desta ficha</b> e nunca vai ao cache comum da plataforma (R-07).
/// </summary>
public static class ListingSpecSyncKinds
{
    /// <summary>Sugestões de categoria pelo título (CA 4b).</summary>
    public const string Predict = "listing.category_predict";

    /// <summary>Tipos de anúncio da conta na categoria (CA 11).</summary>
    public const string ListingTypes = "listing.types";

    /// <summary>Conferência da ficha com o canal, sem publicar (CA 12).</summary>
    public const string Validate = "listing.validate";
}

/// <summary>Base dos executores da ficha técnica: a ficha da conta do pedido (nunca de outra conta), aberta e editável.</summary>
public abstract class ListingSpecExecutorBase(IMarketplacesDb db, TimeProvider clock) : ISyncExecutor
{
    public abstract string Kind { get; }

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public abstract Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken);

    protected IMarketplacesDb Db => db;

    protected TimeProvider Clock => clock;

    protected async Task<(ChannelAccount Account, ListingDraft Draft)?> DraftAsync(SyncContext context, CancellationToken cancellationToken)
    {
        var accountId = context.Call.Account.AccountId;
        if (!Guid.TryParse(context.Key, out var draftId))
        {
            return null;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var draft = account is null ? null
            : await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        return account is null || draft is null || !draft.IsEditable ? null : (account, draft);
    }

    /// <summary>Guarda a leitura da ficha (uma linha por ficha e tipo; o pedido serializado por chave garante uma escrita por vez).</summary>
    protected async Task SaveReadAsync(Guid draftId, ListingDraftReadKind kind, string inputKey, string data, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var row = await db.ListingDraftChannelReads.FirstOrDefaultAsync(r => r.DraftId == draftId && r.Kind == kind, cancellationToken);
        if (row is null)
        {
            db.ListingDraftChannelReads.Add(ListingDraftChannelRead.Create(draftId, kind, inputKey, data, now));
        }
        else
        {
            row.Replace(inputKey, data, now);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    protected static SyncExecution Invalid() => SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
}

/// <summary>
/// <c>listing.category_predict</c> (MKT-06b CA 4b): as sugestões do canal pelo título, com a conta. Os ids são conferidos pela forma (CA 13) e os nomes limpos; as
/// categorias sugeridas que o cache não tem são pedidas ao job de plataforma (só o id: o nome que a conta recebeu nunca vai ao cache).
/// </summary>
public sealed class CategoryPredictExecutor(
    IMarketplacesDb db, IChannelCategoryCatalog categories, BemAqui.BuildingBlocks.Tenancy.ITenantContext tenant, IServiceProvider services, TimeProvider clock)
    : ListingSpecExecutorBase(db, clock)
{
    public override string Kind => ListingSpecSyncKinds.Predict;

    public override async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connector = context.Connector;
        if (!connector.Capabilities.HasFlag(ConnectorCapabilities.CategoryPredict) || await DraftAsync(context, cancellationToken) is not { } found
            || (found.Draft.Title ?? found.Draft.GroupName) is not { Length: > 0 } title)
        {
            return SyncExecution.NoCall;
        }

        var limit = Math.Clamp(connector.SpecRules.MaxSuggestions, 1, ListingSpecLimits.MaxSuggestions);
        var result = await connector.PredictCategoryAsync(context.Call, title, limit, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return Invalid();
        }

        if (!result.IsSuccess)
        {
            return SyncExecution.Fail(ConnectorGuard.CheckError(result.Error));
        }

        var suggestions = result.Value.Where(p => p is not null && ChannelValues.IsExternalId(p.CategoryId))
            .Select(p => new SpecSuggestion(connector.SpecRules.CategoryKey(p.CategoryId), ChannelText.Clean(p.Name, ListingSpecLimits.NameMax) ?? p.CategoryId, ChannelText.Clean(p.Path, ListingSpecLimits.PathMax)))
            .DistinctBy(p => p.Id, StringComparer.Ordinal).Take(limit).ToList();
        await SaveReadAsync(found.Draft.Id, ListingDraftReadKind.Suggestions, ListingSpecReader.SuggestionKey(found.Draft), ListingSpecReader.Serialize(suggestions), cancellationToken);
        var known = await categories.FindAsync(found.Account.Channel, suggestions.Select(s => s.Id).ToArray(), cancellationToken);
        foreach (var missing in suggestions.Where(s => !known.TryGetValue(s.Id, out var n) || !n.DetailLoaded))
        {
            // M1: o id veio do canal (sugestão), por isso pode entrar no cache sem ter sido visto na árvore; conta no teto de pedidos da empresa.
            await categories.RequestAsync(found.Account.Channel, missing.Id, tenant.Tenant?.Id, fromChannel: true, Clock.GetUtcNow(), cancellationToken);
        }

        // MKT-06g CA 2: na ficha do lote ainda sem categoria, a 1ª sugestão entra marcada "Sugerida: confira" (nunca aceita em silêncio: segura o "Pronta").
        if (found.Draft.BatchId is not null && suggestions.Count > 0 && found.Draft.SuggestCategory(suggestions[0].Id, Clock.GetUtcNow()))
        {
            try
            {
                await Db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // A pessoa mexeu na ficha ao mesmo tempo: vale o que ela fez; a ficha velha sai do rastreador (a execução seguinte não a grava por engano).
                Db.Entry(found.Draft).State = EntityState.Detached;
                return SyncExecution.Ok;
            }

            await services.GetRequiredService<ListingDraftIssueCalculator>().RecalculateAsync([found.Draft], cancellationToken);
        }

        return SyncExecution.Ok;
    }
}

/// <summary>
/// <c>listing.types</c> (MKT-06b CA 11): os tipos de anúncio disponíveis <b>para esta conta</b> na categoria da ficha, com o nome do canal e a nota de exposição.
/// Guardados só para esta ficha (valem enquanto a categoria for a mesma). As pendências da ficha são recalculadas em seguida.
/// </summary>
public sealed class ListingTypesExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ListingSpecExecutorBase(db, clock)
{
    public override string Kind => ListingSpecSyncKinds.ListingTypes;

    public override async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connector = context.Connector;
        if (!connector.SpecRules.UsesCategories || await DraftAsync(context, cancellationToken) is not { } found || found.Draft.CategoryId is not { } categoryId)
        {
            return SyncExecution.NoCall;
        }

        var result = await connector.ListListingTypesAsync(context.Call, categoryId, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return Invalid();
        }

        if (!result.IsSuccess)
        {
            return SyncExecution.Fail(ConnectorGuard.CheckError(result.Error));
        }

        var types = result.Value.Where(t => t is not null && ChannelValues.IsExternalId(t.Id))
            .Select(t => new SpecListingType(t.Id, ChannelText.Clean(t.Name, 80) ?? t.Id, ChannelText.Clean(t.Note, ListingSpecLimits.NoteMax)))
            .DistinctBy(t => t.Id, StringComparer.Ordinal).Take(ListingSpecLimits.MaxListingTypes).ToList();
        await SaveReadAsync(found.Draft.Id, ListingDraftReadKind.ListingTypes, categoryId, ListingSpecReader.Serialize(types), cancellationToken);
        // Resolvido na hora do uso, sem ciclo de serviços (o recálculo pode enfileirar pedidos).
        await services.GetRequiredService<ListingDraftIssueCalculator>().RecalculateAsync([found.Draft], cancellationToken);
        return SyncExecution.Ok;
    }
}

/// <summary>
/// <c>listing.validate</c> (MKT-06b CA 12): confere a ficha inteira no canal <b>sem publicar</b> (inclusive os obrigatórios condicionais). Cada causa vira pendência
/// (erro) ou "Atenção" (aviso), com a mensagem limpa e cortada. O preço e a quantidade são os do momento (tabela da conta e estoque publicado, R-11); a ficha
/// guardada continua sem preço. Vale para o conteúdo conferido (impressão digital); mudou a ficha, a conferência deixa de contar.
/// </summary>
public sealed class ListingValidateExecutor(IMarketplacesDb db, ListingSpecReader specs, IServiceProvider services, TimeProvider clock)
    : ListingSpecExecutorBase(db, clock), ISyncExecutor
{
    public override string Kind => ListingSpecSyncKinds.Validate;

    /// <summary>MKT-06h2: o que o conector declara para a conferência (obrigatórios condicionais e a ficha inteira).</summary>
    public int CallCost(IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return Math.Clamp(connector.ValidateListingCalls, 1, 5);
    }

    public override async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connector = context.Connector;
        if (!connector.Capabilities.HasFlag(ConnectorCapabilities.ListingValidate) || await DraftAsync(context, cancellationToken) is not { } found)
        {
            return SyncExecution.NoCall;
        }

        var (account, draft) = found;
        var state = await specs.LoadAsync(account, draft, cancellationToken);
        if (state.Sheet is null)
        {
            return SyncExecution.NoCall;
        }

        var calculator = services.GetRequiredService<ListingDraftIssueCalculator>();
        var facts = (await calculator.FactsAsync(account, [draft], cancellationToken))[draft.Id];
        var price = facts.Price ?? facts.Minimum;
        if (price is not > 0)
        {
            return SyncExecution.NoCall;
        }

        var quantity = facts.PublishedStock is > 0 ? (int)Math.Max(1m, Math.Floor(facts.PublishedStock.Value)) : 1;
        var data = new ListingDraftData(draft.Title, draft.GroupName, draft.CategoryId, ListingSpecReader.Features(state.Sheet), draft.Condition, draft.WarrantyMonths,
            draft.ManufacturingDays, draft.ListingType, [], draft.Sku, price.Value, quantity, []);
        var result = await connector.ValidateListingAsync(context.Call, data, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return Invalid();
        }

        if (!result.IsSuccess)
        {
            return SyncExecution.Fail(ConnectorGuard.CheckError(result.Error));
        }

        var causes = result.Value.Where(c => c is not null)
            .Select(c => new SpecCheckCause(ChannelValues.IsExternalId(c.AttributeId) ? c.AttributeId : null, ChannelValues.IsExternalId(c.Code) ? c.Code : "channel",
                ChannelText.Clean(c.Message, ListingDraftRules.MessageMax) ?? "O canal recusou a ficha sem dizer o motivo.", c.Blocking))
            .Take(ListingSpecLimits.MaxCauses).ToList();
        await SaveReadAsync(draft.Id, ListingDraftReadKind.Check, state.Fingerprint, ListingSpecReader.Serialize(causes), cancellationToken);
        await calculator.RecalculateAsync([draft], cancellationToken);
        return SyncExecution.Ok;
    }
}
