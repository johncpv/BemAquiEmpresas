using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Acordo comercial vigente (referência, início e fim) enviado pelo aplicativo parceiro (INT-07b CA 0).</summary>
public sealed record PartnerAgreementInput(string? Reference, DateOnly? StartsOn, DateOnly? EndsOn);

/// <summary>Item recorrente da assinatura: <c>itemCode</c> do item recorrente do ERP, preço unitário e quantidade (INT-07b CA 3).</summary>
public sealed record PartnerSubscriptionItemInput(string? ItemCode, decimal? UnitPrice, int? Quantity);

/// <summary>Assinatura do contrato por mês calendário: código do aplicativo, dia de vencimento, início e itens (INT-07b CA 3).</summary>
/// <remarks>Revisão da REC-01g (A1): <c>BillingByErp</c> (opcional, aditivo) liga ou desliga a cobrança da assinatura pela rotina do ERP; ausente não muda nada (a nova nasce desligada).</remarks>
public sealed record PartnerSubscriptionInput(string? ExternalId, int? BillingDay, DateOnly? StartsOn, IReadOnlyList<PartnerSubscriptionItemInput>? Items, bool? BillingByErp = null);

/// <summary>
/// Contrato externo enviado pelo aplicativo parceiro (INT-07b): só estes campos existem; orçamento, marco, etapa e hora não fazem parte do contrato da rota.
/// <c>Status</c> é <c>active</c> (padrão) ou <c>ended</c>.
/// </summary>
public sealed record PartnerContractInput(
    string? PartyExternalId, string? Title, DateOnly? StartsOn, DateOnly? EndsOn, string? Category, PartnerAgreementInput? Agreement, string? Status,
    IReadOnlyList<PartnerSubscriptionInput>? Subscriptions);

public enum PartnerContractStatus
{
    Created,
    Updated,
}

public sealed record PartnerContractOutcome(PartnerContractStatus Status, Guid ContractId);

/// <summary>Acordo no histórico do contrato (o vigente tem <c>SupersededAt</c> nulo).</summary>
public sealed record PartnerAgreementView(string Reference, DateOnly? StartsOn, DateOnly? EndsOn, DateTimeOffset RecordedAt, DateTimeOffset? SupersededAt);

public sealed record PartnerSubscriptionItemView(string ItemCode, decimal UnitPrice, int Quantity);

public sealed record PartnerSubscriptionView(string ExternalId, int BillingDay, DateOnly? StartsOn, string Status, IReadOnlyList<PartnerSubscriptionItemView> Items, bool BillingByErp);

/// <summary>
/// Contrato visto pelo aplicativo que o ligou (INT-07b): nunca o id do ERP, nem do contrato nem do projeto. <c>Number</c> é o número legível do tenant (CTR-…).
/// <c>Status</c>: <c>active</c>, <c>ended</c> ou <c>cancelled</c> (cancelado no ERP).
/// </summary>
public sealed record PartnerContractView(
    string ExternalId, string PartyExternalId, string Number, string Title, string Status, DateOnly StartsOn, DateOnly? EndsOn, string? Category, PartnerAgreementView? Agreement,
    IReadOnlyList<PartnerAgreementView> AgreementHistory, IReadOnlyList<PartnerSubscriptionView> Subscriptions,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Outcome = null);

/// <summary>
/// Contrato externo por <c>externalId</c> (INT-07b, ADR 0058 §7 e §8): cada contrato do cliente no sistema do parceiro vira um Contrato e um Projeto de serviço no ERP,
/// sem orçamento, orçado nem marco. A ligação (<see cref="ContractExternalRef"/>) é por <b>aplicativo + externalId</b> e o <c>connected_app</c> vem do token: o contrato de
/// outro aplicativo responde 404 igual ao inexistente. O <c>externalId</c> é estável pelo pagador (um contrato por cliente e aplicativo); o acordo novo atualiza o
/// atributo e o anterior fica no histórico. Criação ou alteração, a ligação e as assinaturas saem numa transação só, serializada por aplicativo + externalId.
/// </summary>
public sealed class PartnerContractService(
    ICommercialDb db, IPartnerPartyLinks partyLinks, IItems items, IReceivables receivables, INumberSequence numbers, IEventPublisher events, ConnectedAppContext app, TimeProvider clock,
    IPartnerClosings closings)
{
    public const string ContractNotActiveCode = "contract_not_active";
    public const string OpenReceivablesCode = "contract_has_open_receivables";
    public const string PendingClosingCode = "contract_has_pending_closing";
    public const string PartyHasContractCode = "contract_exists_for_party";
    public const string ExternalIdConflictCode = "external_id_conflict";
    public const int MaxSubscriptions = 10;
    public const int MaxItemsPerSubscription = 20;
    public const int MaxTitleLength = 200;
    public const int MaxQuantity = 1_000_000;
    public const decimal MaxUnitPrice = 9_999_999_999m;
    public const int MaxAgreementHistoryInView = 20;

    private Guid? AppId => app.Current?.AppId;

    /// <summary>Null se o <c>externalId</c> serve; senão o 422 (mesmo formato do cliente: sem CPF, CNPJ nem outro dado pessoal).</summary>
    public static Error? ValidateExternalId(string? externalId) => PartnerCodes.Validate(externalId, "externalId", ContractExternalRef.MaxExternalIdLength);

    /// <summary>Regras de entrada que não dependem do banco (formato, datas, limites, duplicidade); null se serve, senão o 422 com o campo.</summary>
    public static Error? ValidateInput(PartnerContractInput? input, bool creating)
    {
        if (input is null)
        {
            return Invalid("body", "Envie o contrato.");
        }

        if (PartnerCodes.Validate(input.PartyExternalId, "partyExternalId", ContractExternalRef.MaxExternalIdLength) is { } badParty)
        {
            return badParty;
        }

        var title = input.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > MaxTitleLength)
        {
            return Invalid("title", $"Informe o título do contrato, até {MaxTitleLength} caracteres.");
        }

        if (input.StartsOn is not { } start)
        {
            return Invalid("startsOn", "Informe o início da vigência.");
        }

        if (input.EndsOn is { } end && end < start)
        {
            return Invalid("endsOn", "O fim da vigência não pode ser antes do início.");
        }

        if (input.Category is { Length: > 0 } category && PartnerCodes.Validate(category, "category", ContractExternalRef.MaxCategoryLength) is { } badCategory)
        {
            return badCategory;
        }

        if (input.Status is not null && !(StatusIs(input.Status, "active") || StatusIs(input.Status, "ended")))
        {
            return Invalid("status", "O status é 'active' ou 'ended'.");
        }

        if (creating && StatusIs(input.Status, "ended"))
        {
            return Invalid("status", "O contrato nasce 'active'. Envie 'ended' depois, quando a relação acabar.");
        }

        return ValidateAgreement(input.Agreement) ?? ValidateSubscriptions(input.Subscriptions, start);
    }

    /// <summary>O 422 de cliente desconhecido (CA 5): aponta <c>partyExternalId</c>, igual para cliente inexistente, de outro aplicativo ou que o ERP inativou.</summary>
    public static Error UnknownParty() => Invalid("partyExternalId", "Cliente desconhecido. Envie o cliente por PUT /parties/{externalId} antes do contrato.");

    private static Error? ValidateAgreement(PartnerAgreementInput? agreement)
    {
        if (agreement is null)
        {
            return null;
        }

        if (PartnerCodes.Validate(agreement.Reference, "agreement.reference", ContractExternalAgreement.MaxReferenceLength) is { } bad)
        {
            return bad;
        }

        return agreement is { StartsOn: { } s, EndsOn: { } e } && e < s ? Invalid("agreement.endsOn", "O fim do acordo não pode ser antes do início.") : null;
    }

    private static Error? ValidateSubscriptions(IReadOnlyList<PartnerSubscriptionInput>? subscriptions, DateOnly contractStart)
    {
        if (subscriptions is null)
        {
            return null;
        }

        if (subscriptions.Count > MaxSubscriptions)
        {
            return Invalid("subscriptions", $"Até {MaxSubscriptions} assinaturas por contrato.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < subscriptions.Count; i++)
        {
            var s = subscriptions[i];
            var at = $"subscriptions[{i}]";
            if (s is null)
            {
                return Invalid(at, "Assinatura vazia.");
            }

            if (PartnerCodes.Validate(s.ExternalId, at + ".externalId", ContractExternalRef.MaxExternalIdLength) is { } bad)
            {
                return bad;
            }

            if (!seen.Add(s.ExternalId!))
            {
                return Invalid(at + ".externalId", "Assinatura repetida no mesmo contrato.");
            }

            if (s.BillingDay is not (>= 1 and <= 28))
            {
                return Invalid(at + ".billingDay", "O dia de vencimento vai de 1 a 28 (a assinatura é por mês calendário).");
            }

            if (s.Items is not { Count: > 0 } || s.Items.Count > MaxItemsPerSubscription)
            {
                return Invalid(at + ".items", $"Informe de 1 a {MaxItemsPerSubscription} itens recorrentes.");
            }

            var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var j = 0; j < s.Items.Count; j++)
            {
                var item = s.Items[j];
                var field = $"{at}.items[{j}]";
                if (item is null || string.IsNullOrWhiteSpace(item.ItemCode) || item.ItemCode.Length > 60)
                {
                    return Invalid(field + ".itemCode", "Informe o itemCode do item recorrente (até 60 caracteres).");
                }

                if (!codes.Add(item.ItemCode.Trim()))
                {
                    return Invalid(field + ".itemCode", "Item repetido na mesma assinatura.");
                }

                if (item.UnitPrice is not (> 0 and <= MaxUnitPrice) || decimal.Round(item.UnitPrice.Value, 2) != item.UnitPrice)
                {
                    return Invalid(field + ".unitPrice", "Informe o preço unitário, maior que zero, com até 2 casas.");
                }

                if (item.Quantity is not (>= 1 and <= MaxQuantity))
                {
                    return Invalid(field + ".quantity", "Informe a quantidade, inteira e maior que zero.");
                }

                if (decimal.Round(item.UnitPrice.Value * item.Quantity.Value, 2) > SubscriptionTerms.MaxMonthlyAmount)
                {
                    return Invalid(field + ".unitPrice", "O valor mensal do item passa do limite.");
                }
            }

            if (s.StartsOn is { } begin && begin < contractStart)
            {
                return Invalid(at + ".startsOn", "A assinatura não começa antes do contrato.");
            }
        }

        return null;
    }

    /// <summary>O contrato que o aplicativo ligou a este <c>externalId</c> (CA 1 e do GET). Outro aplicativo, ou sem ligação, devolve null: o chamador responde 404 igual.</summary>
    public async Task<(PartnerContractView View, Guid ContractId)?> FindAsync(string externalId, CancellationToken cancellationToken = default)
    {
        if (AppId is not { } appId || ValidateExternalId(externalId) is not null)
        {
            return null;
        }

        var link = await db.ContractExternalRefs.AsNoTracking().FirstOrDefaultAsync(r => r.AppId == appId && r.ExternalId == externalId, cancellationToken);
        return link is null ? null : (await ViewAsync(link, cancellationToken), link.ContractId);
    }

    public async Task<Result<PartnerContractOutcome>> UpsertAsync(string externalId, PartnerContractInput input, CancellationToken cancellationToken = default)
    {
        if (AppId is not { } appId || app.Current is not { } grant)
        {
            return Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);
        }

        if (ValidateExternalId(externalId) is { } badId)
        {
            return badId;
        }

        var existsAlready = await db.ContractExternalRefs.AsNoTracking().AnyAsync(r => r.AppId == appId && r.ExternalId == externalId, cancellationToken);
        if (ValidateInput(input, !existsAlready) is { } invalid)
        {
            return invalid;
        }

        // Criação ou alteração, ligação e assinaturas numa transação só, serializada por aplicativo + externalId: dois PUT simultâneos não duplicam contrato nem projeto.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var lockKey = PartnerContractLocks.KeyOf(appId, externalId);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken);
        Result<PartnerContractOutcome> result;
        try
        {
            result = await UpsertLockedAsync(appId, grant, externalId, input, cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return DbErrors.IsUniqueViolation(ex, "ix_contract_external_refs_app_party")
                ? Error.Conflict(PartyHasContractCode, "Este cliente já tem um contrato neste aplicativo. O contrato é estável pelo pagador: reenvie o externalId dele.")
                : Error.Conflict(ExternalIdConflictCode, "Este externalId está sendo gravado por outro envio. Tente de novo.");
        }

        if (result.IsSuccess && transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return result;
    }

    private async Task<Result<PartnerContractOutcome>> UpsertLockedAsync(Guid appId, ConnectedAppGrant grant, string externalId, PartnerContractInput input, CancellationToken ct)
    {
        var partyId = await partyLinks.FindPartyIdAsync(input.PartyExternalId!, ct);
        if (partyId is null)
        {
            return UnknownParty();
        }

        var link = await db.ContractExternalRefs.FirstOrDefaultAsync(r => r.AppId == appId && r.ExternalId == externalId, ct);
        var now = clock.GetUtcNow();
        if (link is null)
        {
            return await CreateAsync(appId, grant, externalId, partyId.Value, input, now, ct);
        }

        return await UpdateAsync(link, partyId.Value, input, now, ct);
    }

    private async Task<Result<PartnerContractOutcome>> CreateAsync(Guid appId, ConnectedAppGrant grant, string externalId, Guid partyId, PartnerContractInput input, DateTimeOffset now,
        CancellationToken ct)
    {
        if (await db.ContractExternalRefs.AnyAsync(r => r.AppId == appId && r.PartyId == partyId, ct))
        {
            return Error.Conflict(PartyHasContractCode, "Este cliente já tem um contrato neste aplicativo. O contrato é estável pelo pagador: reenvie o externalId dele.");
        }

        var resolved = await ResolveItemsAsync(input.Subscriptions, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var start = input.StartsOn!.Value;
        var title = input.Title!.Trim();
        var contract = new Contract
        {
            Number = await numbers.NextAsync(QuoteApprovalService.ContractDocType, ct), PartyId = partyId, SignedAt = start, TotalValue = 0m, CreatedAt = now,
            ExternalOrigin = OriginOf(grant),
        };
        db.Contracts.Add(contract);
        var project = new Project
        {
            Number = await numbers.NextAsync(QuoteApprovalService.ProjectDocType, ct), ContractId = contract.Id, PartyId = partyId, Name = title, CreatedAt = now, StartedOn = start,
            Status = ProjectStatus.InProgress, ExecutionKind = ExecutionKind.Service, ExecutionKindSource = ExecutionKindSource.External,
        };
        db.Projects.Add(project);
        var link = new ContractExternalRef
        {
            AppId = appId, ExternalId = externalId, ContractId = contract.Id, PartyId = partyId, ConnectionId = grant.ConnectionId, StartsOn = start, EndsOn = input.EndsOn,
            Category = Clean(input.Category), CreatedAt = now,
        };
        db.ContractExternalRefs.Add(link);
        if (input.Agreement is { } agreement)
        {
            db.ContractExternalAgreements.Add(NewAgreement(link.Id, 1, agreement, now));
        }

        AddSubscriptions(contract, partyId, start, input.Subscriptions, resolved.Value, existing: [], now);
        await db.SaveChangesAsync(ct);
        return new PartnerContractOutcome(PartnerContractStatus.Created, contract.Id);
    }

    private async Task<Result<PartnerContractOutcome>> UpdateAsync(ContractExternalRef link, Guid partyId, PartnerContractInput input, DateTimeOffset now, CancellationToken ct)
    {
        // Cliente, início e (pelo ERP) o resto não mudam pela API: a troca é feita por uma pessoa no ERP (mesma regra do documento do cliente, INT-07a CA 4).
        if (link.PartyId != partyId || link.StartsOn != input.StartsOn)
        {
            return Error.Conflict(PartiesBackofficeCode, "O cliente e o início do contrato não mudam pela API. A troca é feita no ERP, por uma pessoa.");
        }

        var contract = await db.Contracts.FirstAsync(c => c.Id == link.ContractId, ct);
        var project = await db.Projects.FirstAsync(p => p.ContractId == contract.Id, ct);
        var ending = StatusIs(input.Status, "ended");
        if (contract.Status == ContractStatus.Completed)
        {
            // Contrato encerrado: reenviar 'ended' é idempotente; qualquer outra coisa é recusada (o contrato não reabre pela API).
            return ending && Same(link, project, input)
                ? new PartnerContractOutcome(PartnerContractStatus.Updated, contract.Id)
                : Error.Conflict(ContractNotActiveCode, "O contrato está encerrado e não muda pela API.");
        }

        if (contract.Status != ContractStatus.Active)
        {
            return Error.Conflict(ContractNotActiveCode, "O contrato foi cancelado no ERP e não muda pela API.");
        }

        var resolved = await ResolveItemsAsync(input.Subscriptions, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var existing = await db.ContractSubscriptions.Where(s => s.ContractId == contract.Id && s.ExternalId != null).ToListAsync(ct);
        var live = existing.Where(e => e.MergedIntoId == null).ToList();
        var existingItems = await ItemsOfAsync(live.Select(e => e.Id).ToList(), ct);
        if (SubscriptionChanged(input.Subscriptions, resolved.Value, live, existingItems) is { } changed)
        {
            return changed;
        }

        if (ending && (input.Subscriptions ?? []).Any(s => !existing.Any(e => e.ExternalId == s.ExternalId)))
        {
            return Invalid("subscriptions", "Não é possível criar uma assinatura nova no mesmo envio que encerra o contrato. Encerre o contrato sem assinatura nova.");
        }

        project.Name = input.Title!.Trim();
        link.EndsOn = input.EndsOn;
        link.Category = Clean(input.Category);
        await ChangeAgreementAsync(link, input.Agreement, now, ct);
        AddSubscriptions(contract, partyId, link.StartsOn, input.Subscriptions, resolved.Value, existing, now);
        if (ending)
        {
            var blocked = await EndAsync(contract, project, existing, now, ct);
            if (blocked is not null)
            {
                return blocked;
            }
        }

        await db.SaveChangesAsync(ct);
        return new PartnerContractOutcome(PartnerContractStatus.Updated, contract.Id);
    }

    /// <summary>
    /// <c>status: ended</c> (CA 4): sem título em aberto nem fechamento "Aguardando aceite" com linha do contrato (INT-09a), conclui o contrato, encerra o projeto e as
    /// assinaturas; senão 409 com o motivo.
    /// </summary>
    private async Task<Error?> EndAsync(Contract contract, Project project, List<ContractSubscription> subscriptions, DateTimeOffset now, CancellationToken ct)
    {
        var titles = await receivables.ByProjectAsync(project.Id, ct);
        var open = titles.Count(t => t.Status is not (ReceivableStatus.Paid or ReceivableStatus.Cancelled));
        if (open > 0)
        {
            return Error.Conflict(OpenReceivablesCode, $"O contrato tem {open} título(s) em aberto. Pague ou cancele os títulos antes de encerrar o contrato.");
        }

        if (await closings.HasPendingClosingAsync(contract.Id, ct))
        {
            return Error.Conflict(PendingClosingCode, "O contrato tem fechamento de competência aguardando aceite. Encerre o contrato depois do aceite ou da recusa do fechamento.");
        }

        contract.Status = ContractStatus.Completed;
        contract.CompletedAt = now;
        project.Status = ProjectStatus.Closed;
        project.ClosedAt = now;
        foreach (var subscription in subscriptions)
        {
            subscription.EndWithContract();
        }

        return null;
    }

    /// <summary>Acordo novo (CA 0): o vigente fica no histórico e o novo passa a valer dali em diante; o mesmo acordo reenviado não grava nada. Nenhum contrato nem projeto novo nasce.</summary>
    private async Task ChangeAgreementAsync(ContractExternalRef link, PartnerAgreementInput? agreement, DateTimeOffset now, CancellationToken ct)
    {
        if (agreement is null)
        {
            return;
        }

        var current = await db.ContractExternalAgreements.Where(a => a.RefId == link.Id && a.SupersededAt == null).FirstOrDefaultAsync(ct);
        if (current is not null && current.Reference == agreement.Reference && current.StartsOn == agreement.StartsOn && current.EndsOn == agreement.EndsOn)
        {
            return;
        }

        var sequence = current is null ? 1 : current.Sequence + 1;
        current?.SupersededAt = now;
        if (current is not null)
        {
            // O índice parcial aceita um só vigente: o antigo é fechado e salvo antes de entrar o novo.
            await db.SaveChangesAsync(ct);
        }

        db.ContractExternalAgreements.Add(NewAgreement(link.Id, sequence, agreement, now));
    }

    private static ContractExternalAgreement NewAgreement(Guid refId, int sequence, PartnerAgreementInput a, DateTimeOffset now) =>
        new() { RefId = refId, Sequence = sequence, Reference = a.Reference!, StartsOn = a.StartsOn, EndsOn = a.EndsOn, RecordedAt = now };

    /// <summary>Itens recorrentes pelo código (CA 3): inexistente, inativo ou não recorrente respondem o mesmo 422, sem dizer qual.</summary>
    private async Task<Result<Dictionary<string, ItemSummary>>> ResolveItemsAsync(IReadOnlyList<PartnerSubscriptionInput>? subscriptions, CancellationToken ct)
    {
        var codes = (subscriptions ?? []).SelectMany(s => s.Items ?? []).Select(i => i.ItemCode!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var resolved = new Dictionary<string, ItemSummary>(StringComparer.OrdinalIgnoreCase);
        if (codes.Count == 0)
        {
            return resolved;
        }

        foreach (var item in await items.FindByCodesAsync(codes, ct))
        {
            if (item.IsRecurring && item.IsActive && !item.IsDeleted)
            {
                resolved[item.Code] = item;
            }
        }

        foreach (var (s, i) in (subscriptions ?? []).Select((s, i) => (s, i)))
        {
            for (var j = 0; j < (s.Items?.Count ?? 0); j++)
            {
                if (!resolved.ContainsKey(s.Items![j].ItemCode!.Trim()))
                {
                    return Invalid($"subscriptions[{i}].items[{j}].itemCode", "itemCode desconhecido: informe o código de um item recorrente ativo do ERP.");
                }
            }
        }

        return resolved;
    }

    /// <summary>
    /// Assinaturas já gravadas não mudam por esta rota (a quantidade do mês é da REC-01g): reenviar igual não faz nada, diferente é 409. Assinatura nova entra.
    /// </summary>
    private static Error? SubscriptionChanged(IReadOnlyList<PartnerSubscriptionInput>? incoming, Dictionary<string, ItemSummary> resolved, List<ContractSubscription> existing,
        ILookup<Guid, SubscriptionItem> existingItems)
    {
        foreach (var s in incoming ?? [])
        {
            var rows = existing.Where(e => e.ExternalId == s.ExternalId).ToList();
            if (rows.Count == 0)
            {
                continue;
            }

            // REC-01g: uma assinatura por código, com os itens em subscription_items (a quantidade contratada; a do mês é do uso).
            var items = existingItems[rows[0].Id].ToList();
            var sameItems = s.Items!.Count == items.Count
                && s.Items.All(i => items.Any(r => r.ItemId == resolved[i.ItemCode!.Trim()].Id && r.UnitPrice == i.UnitPrice && r.Quantity == i.Quantity));
            var begin = s.StartsOn ?? rows[0].StartDate;
            if (!sameItems || rows.Any(r => r.DueDay != s.BillingDay || (s.StartsOn is not null && r.StartDate != begin)))
            {
                return Error.Conflict(PartiesBackofficeCode, "As condições desta assinatura não mudam por este PUT. A quantidade do mês é informada pelo uso; outras mudanças são feitas no ERP.");
            }
        }

        return null;
    }

    private void AddSubscriptions(Contract contract, Guid partyId, DateOnly contractStart, IReadOnlyList<PartnerSubscriptionInput>? incoming, Dictionary<string, ItemSummary> resolved,
        List<ContractSubscription> existing, DateTimeOffset now)
    {
        var today = BusinessTime.Today(clock);
        foreach (var s in incoming ?? [])
        {
            if (existing.Any(e => e.ExternalId == s.ExternalId))
            {
                // Revisão A1: billingByErp informado liga ou desliga a cobrança pelo ERP da assinatura já gravada (ao ligar, sem retroativo); ausente, nada muda.
                if (s.BillingByErp is { } flag && existing.FirstOrDefault(e => e.ExternalId == s.ExternalId && e.MergedIntoId == null) is { } live)
                {
                    SubscriptionUsageService.ApplyBillingByErp(live, flag, today);
                }

                continue;
            }

            var startsOn = s.StartsOn ?? contractStart;
            // REC-01g: uma assinatura por código, com um item por items[] (antes, uma linha por item); a mensalidade é a soma de quantidade × preço.
            var lines = s.Items!.Select(item => (Summary: resolved[item.ItemCode!.Trim()], UnitPrice: item.UnitPrice!.Value, Quantity: item.Quantity!.Value)).ToList();
            var amount = lines.Sum(l => SubscriptionUsageRules.Money(l.UnitPrice * l.Quantity));
            // Por mês calendário, sem fidelidade, multa nem carência; reajuste e aviso prévio ficam para o aditivo no ERP.
            var terms = SubscriptionTerms.Defaults(amount, s.BillingDay!.Value) with
            {
                StartMode = SubscriptionStartMode.Date, StartDate = startsOn, FidelityMonths = 0, EarlyCancelFeePct = null, AdjustmentIndex = AdjustmentIndex.None, NoticeDays = 0,
            };
            var name = string.Join(" + ", lines.Select(l => l.Summary.Name.Trim()));
            name = name.Length > SubscriptionItem.MaxDescriptionLength ? name[..SubscriptionItem.MaxDescriptionLength] : name;
            var row = ContractSubscription.From(contract.Id, partyId, lines[0].Summary.Id, null, name, terms, now, s.ExternalId);
            // Sem retroativo (REC-01g): início no passado ou hoje cobra a partir da primeira competência com vencimento a 3 dias ou mais.
            if (SubscriptionUsageRules.BackdatedFloor(startsOn, today, s.BillingDay!.Value, SubscriptionUsageService.BillingNoticeDays) is { } floor)
            {
                row.RaiseBillingFloor(floor);
            }

            // Revisão A1: a rotina do ERP só cobra com opt-in (billingByErp: true); sem o campo, a assinatura nasce fora da cobrança automática.
            if (s.BillingByErp == true)
            {
                row.SetBillingByErp(true);
            }

            if (startsOn <= today && row.Activate(startsOn))
            {
                events.Publish(new SubscriptionActivated(row.Id, contract.Id, partyId, startsOn));
            }

            db.ContractSubscriptions.Add(row);
            for (var i = 0; i < lines.Count; i++)
            {
                var description = lines[i].Summary.Name.Trim();
                db.SubscriptionItems.Add(new SubscriptionItem
                {
                    SubscriptionId = row.Id, ItemId = lines[i].Summary.Id, Description = description.Length > SubscriptionItem.MaxDescriptionLength ? description[..SubscriptionItem.MaxDescriptionLength] : description,
                    UnitPrice = lines[i].UnitPrice, Quantity = lines[i].Quantity, Position = i + 1, CreatedAt = now,
                });
            }
        }
    }

    private async Task<PartnerContractView> ViewAsync(ContractExternalRef link, CancellationToken ct)
    {
        var contract = await db.Contracts.AsNoTracking().Where(c => c.Id == link.ContractId).Select(c => new { c.Number, c.Status }).FirstAsync(ct);
        var title = await db.Projects.AsNoTracking().Where(p => p.ContractId == link.ContractId).Select(p => p.Name).FirstAsync(ct);
        var agreements = await db.ContractExternalAgreements.AsNoTracking().Where(a => a.RefId == link.Id).OrderByDescending(a => a.Sequence).Take(MaxAgreementHistoryInView)
            .Select(a => new PartnerAgreementView(a.Reference, a.StartsOn, a.EndsOn, a.RecordedAt, a.SupersededAt)).ToListAsync(ct);
        var rows = await db.ContractSubscriptions.AsNoTracking().Where(s => s.ContractId == link.ContractId && s.ExternalId != null && s.MergedIntoId == null)
            .OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).ToListAsync(ct);
        var subscriptionItems = await ItemsOfAsync(rows.Select(r => r.Id).ToList(), ct);
        var itemIds = subscriptionItems.SelectMany(g => g).Where(i => i.ItemId != null).Select(i => i.ItemId!.Value).Distinct().ToList();
        var codes = itemIds.Count == 0 ? [] : (await items.FindAsync(itemIds, ct)).ToDictionary(i => i.Id, i => i.Code);
        var subscriptions = rows.Select(r => new PartnerSubscriptionView(
            r.ExternalId!, r.DueDay, r.StartDate, StatusOf(r.Status),
            subscriptionItems[r.Id].Select(i => new PartnerSubscriptionItemView(i.ItemId is { } id ? codes.GetValueOrDefault(id, string.Empty) : string.Empty, i.UnitPrice, (int)i.Quantity)).ToList(), r.BillingByErp))
            .ToList();
        var party = await partyLinks.ExternalIdOfAsync(link.PartyId, ct) ?? string.Empty;
        var status = contract.Status switch { ContractStatus.Completed => "ended", ContractStatus.Cancelled => "cancelled", _ => "active" };
        return new PartnerContractView(link.ExternalId, party, contract.Number, title, status, link.StartsOn, link.EndsOn, link.Category, agreements.FirstOrDefault(a => a.SupersededAt is null), agreements,
            subscriptions);
    }

    /// <summary>REC-01g: os itens das assinaturas, na ordem.</summary>
    private async Task<ILookup<Guid, SubscriptionItem>> ItemsOfAsync(List<Guid> ids, CancellationToken ct) =>
        ids.Count == 0
            ? Array.Empty<SubscriptionItem>().ToLookup(i => i.SubscriptionId)
            : (await db.SubscriptionItems.AsNoTracking().Where(i => ids.Contains(i.SubscriptionId)).OrderBy(i => i.Position).ToListAsync(ct)).ToLookup(i => i.SubscriptionId);

    private static string StatusOf(SubscriptionStatus status) => status switch
    {
        SubscriptionStatus.Scheduled => "scheduled",
        SubscriptionStatus.Active => "active",
        SubscriptionStatus.Suspended => "suspended",
        _ => "ended",
    };

    /// <summary>Reenvio do mesmo contrato encerrado (idempotência): título, fim, categoria e acordo iguais ao gravado.</summary>
    private static bool Same(ContractExternalRef link, Project project, PartnerContractInput input) =>
        project.Name == input.Title?.Trim() && link.EndsOn == input.EndsOn && link.Category == Clean(input.Category);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string OriginOf(ConnectedAppGrant grant)
    {
        var name = string.IsNullOrWhiteSpace(grant.AppName) ? grant.ClientId : grant.AppName.Trim();
        var origin = "Aplicativo " + name;
        return origin.Length > 120 ? origin[..120] : origin;
    }

    private static bool StatusIs(string? status, string expected) => string.Equals(status ?? "active", expected, StringComparison.Ordinal);

    private static Error Invalid(string field, string message) =>
        Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] });

    /// <summary>Código 409 compartilhado com o cliente (INT-07a CA 4): mudança que só o ERP faz.</summary>
    private const string PartiesBackofficeCode = "field_change_requires_backoffice";
}
