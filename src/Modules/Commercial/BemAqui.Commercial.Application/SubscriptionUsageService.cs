using System.Text.Json.Serialization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Item da assinatura na aba (REC-01g CA 1): quantidade contratada × preço unitário.</summary>
public sealed record SubscriptionItemView(Guid Id, Guid? ItemId, string Description, decimal Quantity, decimal UnitPrice, decimal Amount);

/// <summary>Quantidade de um item na competência.</summary>
public sealed record SubscriptionUsageLineView(Guid SubscriptionItemId, string Description, decimal Quantity, decimal UnitPrice, decimal Amount);

/// <summary>
/// Uso de uma competência na aba (REC-01g): situação, quem informou (aplicativo ou à mão), valor, anterior e variação, se o título já saiu e as linhas.
/// <c>Id</c> nulo = competência sem uso informado (vale a última quantidade).
/// </summary>
public sealed record SubscriptionUsageView(
    Guid? Id, DateOnly Competence, UsageStatus? Status, UsageSource? Source, DateTimeOffset? ReportedAt, decimal Amount, decimal? PreviousAmount, decimal? VariationPct, bool Billed,
    DateTimeOffset? ConfirmedAt, IReadOnlyList<SubscriptionUsageLineView> Lines, uint Version);

/// <summary>Itens, limite de variação, a próxima competência aberta (o padrão propositivo do "Informar quantidade") e o uso das competências.</summary>
public sealed record SubscriptionUsageOverview(
    IReadOnlyList<SubscriptionItemView> Items, bool ByUsage, int VariationLimitPct, DateOnly? NextCompetence, IReadOnlyList<SubscriptionUsageView> Periods)
{
    /// <summary>Revisão A1: a rotina do ERP gera os títulos desta assinatura do aplicativo (opt-in).</summary>
    public bool BillingByErp { get; init; }

    /// <summary>Piso da cobrança (primeira competência que o ERP cobra), quando há.</summary>
    public DateOnly? BillingFrom { get; init; }

    /// <summary>Versão da assinatura, para ligar ou desligar a cobrança pelo ERP (409 se mudou).</summary>
    public uint SubscriptionVersion { get; init; }
}

/// <summary>Revisão A1: ligar ou desligar a cobrança pelo ERP da assinatura do aplicativo, com a versão da assinatura mostrada.</summary>
public sealed record BillingByErpInput([property: JsonRequired] bool Enabled, [property: JsonRequired] uint Version);

/// <summary>Resultado com o verbo ("Cobrança pelo ERP ligada") e o piso da cobrança.</summary>
public sealed record BillingByErpResult(bool BillingByErp, DateOnly? BillingFrom, string Message);

/// <summary>"Informar quantidade" à mão (CA 1): a quantidade de cada item; item fora do envio fica com a última.</summary>
public sealed record ManualUsageInput(IReadOnlyList<ManualUsageItemInput>? Items);

public sealed record ManualUsageItemInput(Guid SubscriptionItemId, decimal Quantity);

/// <summary>"Confirmar quantidade" (CA 5): a versão do uso mostrado (se mudou, 409).</summary>
public sealed record ConfirmUsageInput([property: JsonRequired] uint Version);

/// <summary>Resultado com o verbo ("Quantidade informada", "Quantidade confirmada").</summary>
public sealed record UsageActionResult(SubscriptionUsageView Usage, string Message);

/// <summary>Item do uso enviado pelo aplicativo: <c>itemCode</c> do item recorrente da assinatura e a quantidade inteira.</summary>
public sealed record PartnerUsageItemInput(string? ItemCode, int? Quantity);

/// <summary>Uso enviado pelo aplicativo (CA 2): competência <c>AAAA-MM</c>, itens e, quando o código se repete em contratos, o <c>contractExternalId</c>.</summary>
public sealed record PartnerUsageInput(string? ContractExternalId, string? Competence, IReadOnlyList<PartnerUsageItemInput>? Items);

public sealed record PartnerUsageItemView(string ItemCode, int Quantity, decimal UnitPrice, decimal Amount);

/// <summary>Uso de uma competência visto pelo aplicativo: <c>status</c> <c>reported</c>, <c>pending_confirmation</c> ou <c>confirmed</c>; <c>billed</c> = o título já saiu.</summary>
public sealed record PartnerUsageView(string Competence, string Status, decimal Amount, bool Billed, IReadOnlyList<PartnerUsageItemView> Items);

/// <summary>
/// Assinatura vista pelo aplicativo (<c>GET /integration/subscriptions/{externalId}</c>): itens e quantidades contratadas e o uso das últimas competências. Nunca o id
/// do ERP.
/// </summary>
public sealed record PartnerSubscriptionDetailView(
    string ExternalId, string ContractExternalId, int BillingDay, DateOnly? StartsOn, string Status, decimal MonthlyAmount, IReadOnlyList<PartnerSubscriptionItemView> Items,
    IReadOnlyList<PartnerUsageView> Usage, bool BillingByErp);

/// <summary>Degraus de uso das assinaturas por uso, lidos do banco (para a cobrança, o painel e a aba).</summary>
public static class SubscriptionUsagePricing
{
    /// <summary>Itens e usos das assinaturas do aplicativo (todas do tenant quando <paramref name="ids"/> é nulo), em três consultas fixas.</summary>
    public static async Task<Dictionary<Guid, (List<SubscriptionItem> Items, List<UsagePeriod> Usages)>> LoadAsync(ICommercialDb db, IReadOnlyCollection<Guid>? ids,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var external = db.ContractSubscriptions.AsNoTracking().Where(s => s.ExternalId != null && s.MergedIntoId == null);
        if (ids is not null)
        {
            if (ids.Count == 0)
            {
                return [];
            }

            external = external.Where(s => ids.Contains(s.Id));
        }

        var items = await db.SubscriptionItems.AsNoTracking().Where(i => external.Any(s => s.Id == i.SubscriptionId)).OrderBy(i => i.Position).ToListAsync(ct);
        if (items.Count == 0)
        {
            return [];
        }

        var usages = await db.SubscriptionUsages.AsNoTracking().Where(u => external.Any(s => s.Id == u.SubscriptionId))
            .Select(u => new { u.Id, u.SubscriptionId, u.Competence, u.Status }).ToListAsync(ct);
        var usageIds = usages.Select(u => u.Id).ToList();
        var lines = usageIds.Count == 0
            ? []
            : await db.SubscriptionUsageLines.AsNoTracking().Where(l => db.SubscriptionUsages.Any(u => u.Id == l.UsageId && external.Any(s => s.Id == u.SubscriptionId)))
                .Select(l => new { l.UsageId, l.SubscriptionItemId, l.Quantity }).ToListAsync(ct);
        var linesByUsage = lines.ToLookup(l => l.UsageId);
        var usagesBySubscription = usages.ToLookup(u => u.SubscriptionId);
        return items.GroupBy(i => i.SubscriptionId).ToDictionary(g => g.Key, g => (g.ToList(), usagesBySubscription[g.Key]
            .Select(u => new UsagePeriod(u.Competence, u.Status, linesByUsage[u.Id].ToDictionary(l => l.SubscriptionItemId, l => l.Quantity))).ToList()));
    }

    /// <summary>Degraus, linhas contratadas e competências em espera de cada assinatura por uso (as outras não aparecem no dicionário).</summary>
    public static async Task<Dictionary<Guid, UsagePricing>> PricingAsync(ICommercialDb db, IReadOnlyCollection<Guid>? ids, CancellationToken ct) =>
        (await LoadAsync(db, ids, ct)).ToDictionary(p => p.Key, p => SubscriptionUsageRules.Pricing(p.Value.Items, p.Value.Usages));
}

/// <summary>
/// Uso da assinatura por competência (REC-01g CA 2 a 5): pelo aplicativo parceiro (<c>POST /integration/subscriptions/{externalId}/usage</c>, o aplicativo vem do
/// token e só alcança assinatura de contrato dele) e à mão no ERP ("Informar quantidade", <c>subscriptions.edit</c>); "Confirmar quantidade" com
/// <c>subscriptions.approve</c>. Tudo numa transação com a trava da assinatura (<see cref="SubscriptionLocks"/>), a mesma da geração do título: o uso confere
/// o título dentro da trava (409 <c>usage_period_billed</c>) e a rotina relê o valor dentro dela.
/// </summary>
public sealed class SubscriptionUsageService(
    ICommercialDb db, ISubscriptionBillingCalendar calendar, IItems items, ConnectedAppContext app, ICurrentUser currentUser, TimeProvider clock)
{
    public const string UniqueIndex = "ux_subscription_usages_competence";
    public const string VariationKey = "subscriptions.usage_variation_pct";
    public const string BilledCode = "usage_period_billed";
    public const string NotActiveCode = "subscription_not_active";
    public const string NotByUsageCode = "subscription_not_by_usage";
    public const string LockedCode = "usage_period_locked";

    public static string Link(Guid contractId) => $"/app/contratos/{contractId}?aba=assinatura";

    /// <summary>Limite da variação que pede confirmação (CA 5): o parâmetro do tenant (0 a 1.000), padrão 30%.</summary>
    public async Task<int> VariationLimitAsync(CancellationToken cancellationToken = default) => await VariationLimitAsync(db, cancellationToken);

    internal static async Task<int> VariationLimitAsync(ICommercialDb db, CancellationToken ct)
    {
        var stored = await db.CommercialParameters.AsNoTracking().Where(p => p.Key == VariationKey).Select(p => p.Value).FirstOrDefaultAsync(ct);
        return stored is { } v ? (int)Math.Clamp(v, 0, SubscriptionUsageRules.MaxVariationPct) : SubscriptionUsageRules.DefaultVariationPct;
    }

    // ---------- aplicativo parceiro ----------

    /// <summary>Regras de entrada que não dependem do banco; null se serve, senão o 422 com o campo.</summary>
    public static Error? ValidatePartnerInput(PartnerUsageInput? input)
    {
        if (input is null)
        {
            return Invalid("body", "Envie o uso da assinatura.");
        }

        if (input.ContractExternalId is { Length: > 0 } contract && PartnerCodes.Validate(contract, "contractExternalId", ContractExternalRef.MaxExternalIdLength) is { } badContract)
        {
            return badContract;
        }

        if (SubscriptionUsageRules.ParseCompetence(input.Competence) is null)
        {
            return Invalid("competence", "Informe a competência no formato AAAA-MM (mês calendário).");
        }

        if (input.Items is not { Count: > 0 } list || list.Count > SubscriptionUsageRules.MaxItems)
        {
            return Invalid("items", $"Informe de 1 a {SubscriptionUsageRules.MaxItems} itens.");
        }

        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var j = 0; j < list.Count; j++)
        {
            var item = list[j];
            var field = $"items[{j}]";
            if (item is null || string.IsNullOrWhiteSpace(item.ItemCode) || item.ItemCode.Trim().Length > 60)
            {
                return Invalid(field + ".itemCode", "Informe o itemCode do item da assinatura (até 60 caracteres).");
            }

            if (!codes.Add(item.ItemCode.Trim()))
            {
                return Invalid(field + ".itemCode", "Item repetido no mesmo envio.");
            }

            if (item.Quantity is not (>= 0 and <= SubscriptionUsageRules.MaxQuantity))
            {
                return Invalid(field + ".quantity", $"Informe a quantidade, inteira, de 0 a {SubscriptionUsageRules.MaxQuantity:N0}.".Replace(",", ".", StringComparison.Ordinal));
            }
        }

        return null;
    }

    /// <summary>
    /// <c>POST /integration/subscriptions/{externalId}/usage</c> (CA 2 a 5). Assinatura de outro aplicativo, inexistente ou de código inválido: o mesmo 404.
    /// </summary>
    public async Task<Result<PartnerUsageView>> ReportFromAppAsync(string externalId, PartnerUsageInput input, CancellationToken cancellationToken = default)
    {
        if (app.Current is not { } grant || PartnerCodes.Validate(externalId, "externalId", ContractExternalRef.MaxExternalIdLength) is not null)
        {
            return NotFound();
        }

        if (ValidatePartnerInput(input) is { } invalid)
        {
            return invalid;
        }

        var found = await FindForAppAsync(grant.AppId, externalId, input.ContractExternalId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var subscription = found.Value.Subscription;
        var subscriptionItems = await db.SubscriptionItems.AsNoTracking().Where(i => i.SubscriptionId == subscription.Id).OrderBy(i => i.Position).ToListAsync(cancellationToken);
        var codes = input.Items!.Select(i => i.ItemCode!.Trim()).ToList();
        var byCode = (await items.FindByCodesAsync(codes, cancellationToken)).ToDictionary(i => i.Code, i => i.Id, StringComparer.OrdinalIgnoreCase);
        var quantities = new Dictionary<Guid, decimal>();
        for (var j = 0; j < input.Items!.Count; j++)
        {
            var match = byCode.TryGetValue(codes[j], out var itemId) ? subscriptionItems.FirstOrDefault(s => s.ItemId == itemId) : null;
            if (match is null)
            {
                // CA 2: inexistente e fora da assinatura respondem o mesmo 422, sem dizer qual.
                return Invalid($"items[{j}].itemCode", "itemCode fora desta assinatura: informe o código de um item da assinatura.");
            }

            quantities[match.Id] = input.Items[j].Quantity!.Value;
        }

        var competence = SubscriptionUsageRules.ParseCompetence(input.Competence)!.Value;
        var result = await ReportAsync(subscription.Id, competence, quantities, UsageSource.App, grant.AppId, null, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error!;
        }

        return PartnerView(result.Value, subscriptionItems, await CodesAsync(subscriptionItems, cancellationToken));
    }

    /// <summary>
    /// <c>GET /integration/subscriptions/{externalId}</c>: a assinatura e o uso das últimas competências; outro aplicativo = 404 igual. Revisão B1: o código
    /// repetido em mais de um contrato responde o mesmo 422 do <c>contractExternalId</c> do envio do uso.
    /// </summary>
    public async Task<Result<(PartnerSubscriptionDetailView View, Guid SubscriptionId)>> FindForAppAsync(string externalId, string? contractExternalId,
        CancellationToken cancellationToken = default)
    {
        if (app.Current is not { } grant || PartnerCodes.Validate(externalId, "externalId", ContractExternalRef.MaxExternalIdLength) is not null
            || (contractExternalId is { Length: > 0 } c && PartnerCodes.Validate(c, "contractExternalId", ContractExternalRef.MaxExternalIdLength) is not null))
        {
            return NotFound();
        }

        var found = await FindForAppAsync(grant.AppId, externalId, contractExternalId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (s, contractRef) = found.Value;
        var subscriptionItems = await db.SubscriptionItems.AsNoTracking().Where(i => i.SubscriptionId == s.Id).OrderBy(i => i.Position).ToListAsync(cancellationToken);
        var codes = await CodesAsync(subscriptionItems, cancellationToken);
        var periods = await PeriodsAsync(s, subscriptionItems, cancellationToken);
        var view = new PartnerSubscriptionDetailView(
            s.ExternalId!, contractRef, s.DueDay, s.StartDate, PartnerStatus(s.Status), subscriptionItems.Sum(i => i.Amount),
            subscriptionItems.Select(i => new PartnerSubscriptionItemView(Code(codes, i), i.UnitPrice, (int)i.Quantity)).ToList(),
            periods.Where(p => p.Id is not null).Select(p => PartnerView(p, subscriptionItems, codes)).ToList(), s.BillingByErp);
        return (view, s.Id);
    }

    /// <summary>
    /// A assinatura do código num contrato deste aplicativo. Nenhuma: 404 (igual para outro aplicativo). Mais de uma (o mesmo código em contratos diferentes): 422
    /// pedindo o <c>contractExternalId</c>.
    /// </summary>
    private async Task<Result<(ContractSubscription Subscription, string ContractExternalId)>> FindForAppAsync(Guid appId, string externalId, string? contractExternalId,
        CancellationToken ct)
    {
        var refs = db.ContractExternalRefs.AsNoTracking().Where(r => r.AppId == appId);
        if (!string.IsNullOrEmpty(contractExternalId))
        {
            refs = refs.Where(r => r.ExternalId == contractExternalId);
        }

        var matches = await (from r in refs
                             join s in db.ContractSubscriptions.AsNoTracking() on r.ContractId equals s.ContractId
                             where s.ExternalId == externalId && s.MergedIntoId == null
                             select new { Subscription = s, Contract = r.ExternalId }).Take(2).ToListAsync(ct);
        return matches.Count switch
        {
            0 => NotFound(),
            1 => (matches[0].Subscription, matches[0].Contract),
            _ => Invalid("contractExternalId", "Este código de assinatura existe em mais de um contrato: informe o contractExternalId."),
        };
    }

    // ---------- ERP ----------

    /// <summary>Itens e uso da assinatura do contrato (aba Assinatura); outro contrato ou outro tenant = 404.</summary>
    public async Task<Result<SubscriptionUsageOverview>> OverviewAsync(Guid contractId, Guid subscriptionId, CancellationToken cancellationToken = default)
    {
        var s = await db.ContractSubscriptions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == subscriptionId && x.ContractId == contractId, cancellationToken);
        if (s is null)
        {
            return SubscriptionNotFound();
        }

        var subscriptionItems = await db.SubscriptionItems.AsNoTracking().Where(i => i.SubscriptionId == s.Id).OrderBy(i => i.Position).ToListAsync(cancellationToken);
        var itemViews = subscriptionItems.Select(i => new SubscriptionItemView(i.Id, i.ItemId, i.Description, i.Quantity, i.UnitPrice, i.Amount)).ToList();
        if (!s.ByUsage || s.MergedIntoId is not null)
        {
            return new SubscriptionUsageOverview(itemViews, false, await VariationLimitAsync(cancellationToken), null, []);
        }

        var next = s.Status is SubscriptionStatus.Active or SubscriptionStatus.Scheduled ? await calendar.NextOpenCompetenceAsync(s.Id, s.DueDay, cancellationToken) : (DateOnly?)null;
        return new SubscriptionUsageOverview(itemViews, true, await VariationLimitAsync(cancellationToken), next, await PeriodsAsync(s, subscriptionItems, cancellationToken))
        {
            BillingByErp = s.BillingByErp, BillingFrom = s.BillingStartCompetence, SubscriptionVersion = s.Version,
        };
    }

    /// <summary>
    /// Revisão A1: o financeiro liga ou desliga a cobrança pelo ERP da assinatura do aplicativo (<c>subscriptions.edit</c>; a assinatura é auditada). Ao ligar, o
    /// piso da cobrança sobe para a primeira competência com vencimento a pelo menos 3 dias: nada retroativo. Só a assinatura do aplicativo; versão diferente, 409.
    /// </summary>
    public async Task<Result<BillingByErpResult>> SetBillingByErpAsync(Guid contractId, Guid subscriptionId, BillingByErpInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var exists = await db.ContractSubscriptions.AsNoTracking().AnyAsync(x => x.Id == subscriptionId && x.ContractId == contractId && x.MergedIntoId == null, cancellationToken);
        if (!exists)
        {
            return SubscriptionNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(subscriptionId, cancellationToken);
        var s = await db.ContractSubscriptions.FirstAsync(x => x.Id == subscriptionId, cancellationToken);
        if (!s.ByUsage)
        {
            return Error.Conflict(NotByUsageCode, "Esta assinatura já é cobrada pelo ERP: a opção vale só para a assinatura do aplicativo parceiro.");
        }

        if (s.Version != input.Version)
        {
            return Error.Conflict("concurrency_conflict", "A assinatura mudou desde que você abriu a tela. Confira de novo antes de salvar.");
        }

        if (input.Enabled && s.Status is not (SubscriptionStatus.Active or SubscriptionStatus.Scheduled))
        {
            return Error.Conflict(NotActiveCode, "A assinatura está suspensa, encerrada ou cancelada: a cobrança pelo ERP não pode ser ligada.");
        }

        if (ApplyBillingByErp(s, input.Enabled, BusinessTime.Today(clock)))
        {
            db.Entry(s).Property(x => x.Version).OriginalValue = input.Version;
            await db.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        var message = s.BillingByErp
            ? $"Cobrança pelo ERP ligada. O primeiro título é o da competência {SubscriptionUsageRules.FormatCompetence(s.BillingStartCompetence ?? SubscriptionUsageRules.MonthOf(BusinessTime.Today(clock)))}."
            : "Cobrança pelo ERP desligada. O ERP não gera mais os títulos desta assinatura.";
        return new BillingByErpResult(s.BillingByErp, s.BillingStartCompetence, message);
    }

    /// <summary>
    /// Revisão A1: liga ou desliga a cobrança pelo ERP; ao ligar, sobe o piso para a primeira competência com vencimento a 3 dias ou mais (sem retroativo).
    /// Devolve se mudou. Usado também pelo <c>PUT /contracts</c> (<c>billingByErp</c>).
    /// </summary>
    internal static bool ApplyBillingByErp(ContractSubscription s, bool enabled, DateOnly today)
    {
        if (!s.SetBillingByErp(enabled))
        {
            return false;
        }

        if (enabled)
        {
            s.RaiseBillingFloor(SubscriptionUsageRules.FirstBillableCompetence(today, s.DueDay, BillingNoticeDays));
        }

        return true;
    }

    /// <summary>Antecedência mínima do vencimento do primeiro título da assinatura do aplicativo (sem título vencido ao nascer).</summary>
    public const int BillingNoticeDays = 3;

    /// <summary>"Informar quantidade" à mão (CA 1, <c>subscriptions.edit</c>): só na assinatura por uso; a mesma regra do aplicativo.</summary>
    public async Task<Result<UsageActionResult>> ReportManuallyAsync(Guid contractId, Guid subscriptionId, string competenceText, ManualUsageInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var s = await db.ContractSubscriptions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == subscriptionId && x.ContractId == contractId, cancellationToken);
        if (s is null || s.MergedIntoId is not null)
        {
            return SubscriptionNotFound();
        }

        if (!s.ByUsage)
        {
            return Error.Conflict(NotByUsageCode, "Esta assinatura não é cobrada pelo uso. Para mudar a quantidade, proponha a troca de plano.");
        }

        if (SubscriptionUsageRules.ParseCompetence(competenceText) is not { } competence)
        {
            return Invalid("competence", "Escolha a competência (mês).");
        }

        if (input.Items is not { Count: > 0 } list || list.Count > SubscriptionUsageRules.MaxItems)
        {
            return Invalid("items", "Informe a quantidade de pelo menos um item.");
        }

        var ids = await db.SubscriptionItems.AsNoTracking().Where(i => i.SubscriptionId == s.Id).Select(i => i.Id).ToListAsync(cancellationToken);
        var quantities = new Dictionary<Guid, decimal>();
        for (var j = 0; j < list.Count; j++)
        {
            var item = list[j];
            if (item is null || !ids.Contains(item.SubscriptionItemId) || quantities.ContainsKey(item.SubscriptionItemId))
            {
                return Invalid($"items[{j}].subscriptionItemId", "Escolha um item desta assinatura, uma vez só.");
            }

            if (item.Quantity < 0 || item.Quantity > SubscriptionUsageRules.MaxQuantity || decimal.Truncate(item.Quantity) != item.Quantity)
            {
                return Invalid($"items[{j}].quantity", "Informe a quantidade, inteira e maior ou igual a zero.");
            }

            quantities[item.SubscriptionItemId] = item.Quantity;
        }

        var result = await ReportAsync(s.Id, competence, quantities, UsageSource.Manual, null, currentUser.UserId, cancellationToken);
        if (result.IsFailure)
        {
            return result.Error!;
        }

        var message = result.Value.Status == UsageStatus.PendingConfirmation
            ? "Quantidade informada. A variação passou do limite: o título só sai depois da confirmação de quem aprova assinaturas."
            : "Quantidade informada.";
        return new UsageActionResult(result.Value, message);
    }

    /// <summary>"Confirmar quantidade" (CA 5, <c>subscriptions.approve</c>, 2FA recente): libera a competência para o título.</summary>
    public async Task<Result<UsageActionResult>> ConfirmAsync(Guid contractId, Guid subscriptionId, string competenceText, ConfirmUsageInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (SubscriptionUsageRules.ParseCompetence(competenceText) is not { } competence
            || !await db.ContractSubscriptions.AsNoTracking().AnyAsync(x => x.Id == subscriptionId && x.ContractId == contractId && x.MergedIntoId == null, cancellationToken))
        {
            return SubscriptionNotFound();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(subscriptionId, cancellationToken);
        var usage = await db.SubscriptionUsages.FirstOrDefaultAsync(u => u.SubscriptionId == subscriptionId && u.Competence == competence, cancellationToken);
        if (usage is null)
        {
            return Error.NotFound("subscription_usage_not_found", "Não há quantidade informada nesta competência.");
        }

        if (usage.Version != input.Version)
        {
            return Error.Conflict("concurrency_conflict", "A quantidade mudou desde que você abriu a tela. Confira de novo antes de confirmar.");
        }

        if (await calendar.HasChargeAsync(subscriptionId, competence, cancellationToken))
        {
            return Billed();
        }

        if (!usage.Confirm(currentUser.UserId, clock.GetUtcNow()))
        {
            return Error.Conflict("usage_not_pending", "Esta quantidade não aguarda confirmação.");
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var s = await db.ContractSubscriptions.AsNoTracking().FirstAsync(x => x.Id == subscriptionId, cancellationToken);
        var subscriptionItems = await db.SubscriptionItems.AsNoTracking().Where(i => i.SubscriptionId == s.Id).OrderBy(i => i.Position).ToListAsync(cancellationToken);
        var view = (await PeriodsAsync(s, subscriptionItems, cancellationToken)).First(p => p.Competence == competence);
        return new UsageActionResult(view, "Quantidade confirmada. O título da competência sai na próxima rodada da cobrança.");
    }

    // ---------- núcleo ----------

    /// <summary>
    /// Grava o uso da competência (CA 2 a 5) com a trava da assinatura: confere a situação e o título dentro da trava, calcula o valor anterior (a última
    /// quantidade) e o novo, decide se pede confirmação e substitui as linhas (todas as quantidades do mês, para o título não depender de outro mês).
    /// </summary>
    private async Task<Result<SubscriptionUsageView>> ReportAsync(Guid subscriptionId, DateOnly competence, IReadOnlyDictionary<Guid, decimal> informed, UsageSource source,
        Guid? appId, Guid? userId, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockAsync(subscriptionId, ct);
        var s = await db.ContractSubscriptions.AsNoTracking().FirstAsync(x => x.Id == subscriptionId, ct);
        if (s.Status is not (SubscriptionStatus.Active or SubscriptionStatus.Scheduled))
        {
            return Error.Conflict(NotActiveCode, "A assinatura está encerrada ou cancelada e não recebe uso.");
        }

        var today = BusinessTime.Today(clock);
        var first = SubscriptionUsageRules.MonthOf(s.StartedOn ?? s.StartDate ?? today);
        if (s.BillingStartCompetence is { } floor && floor > first)
        {
            first = floor;
        }

        var last = SubscriptionUsageRules.MonthOf(today).AddMonths(SubscriptionUsageRules.MaxMonthsAhead);
        if (competence < first || competence > last)
        {
            return Invalid("competence",
                $"A competência vai de {SubscriptionUsageRules.FormatCompetence(first)} a {SubscriptionUsageRules.FormatCompetence(last)} (do início da cobrança até o mês seguinte ao atual).");
        }

        if (await calendar.HasChargeAsync(subscriptionId, competence, ct))
        {
            return Billed();
        }

        var subscriptionItems = await db.SubscriptionItems.AsNoTracking().Where(i => i.SubscriptionId == subscriptionId).OrderBy(i => i.Position).ToListAsync(ct);
        var loaded = await SubscriptionUsagePricing.LoadAsync(db, [subscriptionId], ct);
        var usages = loaded.TryGetValue(subscriptionId, out var l) ? l.Usages : [];
        // O item que não veio no envio fica com a última quantidade (CA 2).
        var latest = SubscriptionUsageRules.QuantitiesAt(subscriptionItems, usages, competence, exceptCompetence: competence);
        var current = new Dictionary<Guid, decimal>(latest);
        foreach (var (itemId, quantity) in informed)
        {
            current[itemId] = quantity;
        }

        var usage = await db.SubscriptionUsages.FirstOrDefaultAsync(u => u.SubscriptionId == subscriptionId && u.Competence == competence, ct);
        if (usage is not null)
        {
            var stored = (await db.SubscriptionUsageLines.AsNoTracking().Where(x => x.UsageId == usage.Id).ToListAsync(ct)).ToDictionary(x => x.SubscriptionItemId, x => x.Quantity);
            if (SubscriptionUsageRules.SameQuantities(stored, current))
            {
                // Revisão M1: as mesmas quantidades já gravadas não mudam nada (situação, confirmação, quem informou) e a resposta é a mesma (idempotente).
                return (await PeriodsAsync(s, subscriptionItems, ct)).First(p => p.Competence == competence);
            }

            if (source == UsageSource.App && (usage.Source == UsageSource.Manual || usage.Status == UsageStatus.Confirmed))
            {
                // Revisão M2: a quantidade informada à mão ou confirmada por uma pessoa não é sobrescrita pelo aplicativo.
                return Error.Conflict(LockedCode,
                    "A quantidade desta competência foi informada ou confirmada por uma pessoa no ERP e não muda pelo aplicativo. Fale com o financeiro da empresa.");
            }

            // Reenvio antes do título (CA 2): substitui as quantidades do mês.
            db.SubscriptionUsageLines.RemoveRange(await db.SubscriptionUsageLines.Where(x => x.UsageId == usage.Id).ToListAsync(ct));
        }
        else
        {
            usage = SubscriptionUsage.Create(subscriptionId, s.ContractId, competence);
            db.SubscriptionUsages.Add(usage);
        }

        // Revisão B2: a variação compara com o último mês já faturado ou confirmado (sem nenhum, a contratada), não com o envio anterior.
        var baseline = SubscriptionUsageRules.BaselineCompetence(usages, competence, await calendar.LastChargedCompetenceAsync(subscriptionId, competence, ct));
        var (_, previousAmount) = SubscriptionUsageRules.LinesOf(subscriptionItems, SubscriptionUsageRules.BaselineQuantities(subscriptionItems, usages, baseline));
        var (_, amount) = SubscriptionUsageRules.LinesOf(subscriptionItems, current);
        var limit = await VariationLimitAsync(ct);

        usage.Report(source, appId, userId, previousAmount, amount, SubscriptionUsageRules.NeedsConfirmation(previousAmount, amount, limit), clock.GetUtcNow());
        foreach (var item in subscriptionItems)
        {
            db.SubscriptionUsageLines.Add(new SubscriptionUsageLine { UsageId = usage.Id, SubscriptionItemId = item.Id, Quantity = current[item.Id] });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return Error.Conflict("concurrency_conflict", "Outro envio desta competência está sendo gravado. Tente de novo.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        var view = (await PeriodsAsync(s, subscriptionItems, ct)).First(p => p.Competence == competence);
        return view;
    }

    /// <summary>Trava consultiva da assinatura (a mesma da geração do título e do ciclo de vida), solta no fim da transação.</summary>
    private async Task LockAsync(Guid subscriptionId, CancellationToken ct) =>
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock({SubscriptionLocks.KeyOf(subscriptionId)})) AS l").ToListAsync(ct);

    /// <summary>
    /// O uso das últimas <see cref="SubscriptionUsageRules.HistoryMonths"/> competências (e das à frente já informadas), do mais recente para o mais antigo, com
    /// "título gerado" conferido no Financeiro.
    /// </summary>
    private async Task<List<SubscriptionUsageView>> PeriodsAsync(ContractSubscription s, IReadOnlyList<SubscriptionItem> subscriptionItems, CancellationToken ct)
    {
        var from = SubscriptionUsageRules.MonthOf(BusinessTime.Today(clock)).AddMonths(-SubscriptionUsageRules.HistoryMonths);
        var rows = await db.SubscriptionUsages.AsNoTracking().Where(u => u.SubscriptionId == s.Id && u.Competence >= from).OrderByDescending(u => u.Competence).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var lines = (await db.SubscriptionUsageLines.AsNoTracking().Where(x => ids.Contains(x.UsageId)).ToListAsync(ct)).ToLookup(x => x.UsageId);
        var result = new List<SubscriptionUsageView>();
        foreach (var u in rows)
        {
            var quantities = lines[u.Id].ToDictionary(x => x.SubscriptionItemId, x => x.Quantity);
            var (charge, _) = SubscriptionUsageRules.LinesOf(subscriptionItems, quantities);
            var lineViews = subscriptionItems.OrderBy(i => i.Position).Zip(charge)
                .Select(x => new SubscriptionUsageLineView(x.First.Id, x.Second.Description, x.Second.Quantity, x.Second.UnitPrice, x.Second.Amount)).ToList();
            result.Add(new SubscriptionUsageView(u.Id, u.Competence, u.Status, u.Source, u.ReportedAt, u.Amount, u.PreviousAmount, u.VariationPct,
                await calendar.HasChargeAsync(s.Id, u.Competence, ct), u.ConfirmedAt, lineViews, u.Version));
        }

        return result;
    }

    private async Task<Dictionary<Guid, string>> CodesAsync(IReadOnlyList<SubscriptionItem> subscriptionItems, CancellationToken ct)
    {
        var ids = subscriptionItems.Where(i => i.ItemId != null).Select(i => i.ItemId!.Value).Distinct().ToList();
        return ids.Count == 0 ? [] : (await items.FindAsync(ids, ct)).ToDictionary(i => i.Id, i => i.Code);
    }

    private static string Code(IReadOnlyDictionary<Guid, string> codes, SubscriptionItem item) =>
        item.ItemId is { } id ? codes.GetValueOrDefault(id, string.Empty) : string.Empty;

    private static PartnerUsageView PartnerView(SubscriptionUsageView usage, IReadOnlyList<SubscriptionItem> subscriptionItems, IReadOnlyDictionary<Guid, string> codes) =>
        new(SubscriptionUsageRules.FormatCompetence(usage.Competence), PartnerUsageStatus(usage.Status), usage.Amount, usage.Billed,
            usage.Lines.Select(l => new PartnerUsageItemView(Code(codes, subscriptionItems.First(i => i.Id == l.SubscriptionItemId)), (int)l.Quantity, l.UnitPrice, l.Amount)).ToList());

    private static string PartnerUsageStatus(UsageStatus? status) => status switch
    {
        UsageStatus.PendingConfirmation => "pending_confirmation",
        UsageStatus.Confirmed => "confirmed",
        _ => "reported",
    };

    private static string PartnerStatus(SubscriptionStatus status) => status switch
    {
        SubscriptionStatus.Scheduled => "scheduled",
        SubscriptionStatus.Active => "active",
        SubscriptionStatus.Suspended => "suspended",
        _ => "ended",
    };

    private static Error Billed() =>
        Error.Conflict(BilledCode, "O título desta competência já foi gerado: a quantidade não muda mais. Corrija na competência seguinte.");

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);

    private static Error SubscriptionNotFound() => Error.NotFound("subscription_not_found", "Assinatura não encontrada neste contrato.");

    private static Error Invalid(string field, string message) =>
        Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] });
}
