using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Application.Reconciliation;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerReceivables;

/// <summary>
/// Título a receber pela API dos aplicativos parceiros (INT-08a, ADR 0058, plano 4.3): <c>PUT</c> cria ou altera o título por aplicativo + <c>externalId</c>, com o
/// cliente e o contrato que o aplicativo já ligou (INT-07a/07b), a conta e o centro do mapa (INT-13, caminho Título) e a origem "Aplicativo". Com
/// <c>collection: erp</c> o boleto com Pix sai pelo mesmo fluxo da BNK-01b e o título entra na régua (FIN-09); sem conta do Inter conectada, o título nasce e a
/// cobrança fica "Pendente de configuração", sem erro para o aplicativo. O aplicativo vem sempre da concessão do token, nunca do corpo; o título de outro aplicativo
/// é invisível (404 igual). Com <c>settlement</c> (INT-08b), o título nasce ou fica baixado na conta da <c>accountKey</c> (origem da baixa "Aplicativo").
/// <para>Concorrência: trava compartilhada do aplicativo (espera o aceite do fechamento, INT-09b), trava do <c>externalId</c> (dois envios do mesmo título em fila) e
/// o <c>xmin</c> do título e da ligação.</para>
/// </summary>
public sealed partial class PartnerReceivableService(
    IFinanceDb db, ConnectedAppContext app, IPartnerAccountMap map, IPartnerContractDirectory contracts, IPartnerPartyLinks partyLinks, IPartnerPeriodLocks periodLocks,
    INumberSequence numbers, BillingSlipService billing, BillingSettingsService settings, BillingSlipReactions reactions, ICurrentUser currentUser, TimeProvider clock,
    IPermissionChecker permissions, INotificationService notifications, IUserDirectory users, ReceivableService receivables, ReconciliationPeriodGuard reconciliation,
    PartnerReceivableNotices notices, PartnerLimits.PartnerLimitGate limits)
{
    /// <summary>Aviso a quem tem <c>finance.edit</c> do cancelamento ou da redução de valor feitos pelo aplicativo (revisão de segurança, M2).</summary>
    public const string ChangeNotification = "finance.partner_receivable_change";

    /// <summary>Aviso ao Proprietário do volume de recebimentos do aplicativo no dia acima do limite (revisão de segurança da INT-08b, M1b).</summary>
    public const string DailyVolumeNotification = "finance.partner_receivable_daily_volume";

    /// <summary>Acima de tantos cancelamentos e reduções do aplicativo na mesma hora, um resumo por hora no lugar do aviso de cada título.</summary>
    public const int HourlyNoticeLimit = 5;

    public const string EditForbiddenMessage = "O aplicativo não tem a permissão finance.edit, necessária para alterar um título que já existe. Peça para reconectar o aplicativo com essa permissão.";

    public const string CreateForbiddenMessage = "O aplicativo não tem a permissão finance.create, necessária para criar o título.";

    public const string SettlementWithAmountChangeMessage =
        "O mesmo envio não pode mudar o valor e informar o recebimento. Envie primeiro o valor novo, sem settlement, e depois o recebimento.";

    public const string AppIndex ="ix_partner_receivables_app_external";
    public const string PeriodClosedCode = "period_closed";
    public const string NotEditableCode = "receivable_not_editable";
    public const string NotCancellableCode = "receivable_not_cancellable";
    public const string ExternalIdConflictCode = "external_id_conflict";
    public const string ContractNotFoundCode = "contract_not_found";
    public const string ContractNotActiveCode = "contract_not_active";

    /// <summary>Cobrança pendente: sem conta do Inter conectada e testada (CA 2).</summary>
    public const string PendingNoBank = "bank_integration_missing";

    /// <summary>Cobrança pendente: cadastro do cliente sem documento ou endereço de cobrança completo.</summary>
    public const string PendingPayer = "payer_incomplete";

    /// <summary>Cobrança pendente: o pedido do boleto foi recusado por outra regra (ex.: vencimento fora do prazo do banco).</summary>
    public const string PendingRefused = "billing_refused";

    public const string CancelPrefix = "Cancelado pelo aplicativo: ";

    private DateOnly Today => BusinessTime.Today(clock);

    /// <summary>Cria, altera ou confirma o título (CA 1, 1b, 2, 3, 6 e 7). Nada grava se qualquer conferência falhar.</summary>
    public Task<Result<(PartnerReceivableOutcome Outcome, PartnerReceivableView View)>> UpsertAsync(string externalId, PartnerReceivableBody body,
        CancellationToken cancellationToken = default) => UpsertCoreAsync(externalId, body, null, cancellationToken);

    /// <summary>
    /// A escrita do título. Com <paramref name="executing"/> (INT-18 CA 8), é a operação aprovada por pessoa rodando como se tivesse chegado agora: mesmas regras da
    /// rota, sem o teto (a operação aprovada não conta, CA 14).
    /// </summary>
    internal async Task<Result<(PartnerReceivableOutcome Outcome, PartnerReceivableView View)>> UpsertCoreAsync(string externalId, PartnerReceivableBody body,
        PartnerPendingOperation? executing, CancellationToken cancellationToken)
    {
        if (app.Current is not { } grant)
        {
            return Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);
        }

        if (PartnerReceivableValidation.Validate(externalId, body, Today) is { } invalid)
        {
            return invalid;
        }

        var issueDate = body.IssueDate!.Value;
        var partyId = await partyLinks.FindPartyIdAsync(body.PartyExternalId!, cancellationToken);
        if (partyId is null)
        {
            return ReceivableService.Invalid("partyExternalId", "Cliente desconhecido. Envie o cliente por PUT /parties/{externalId} antes do título.");
        }

        PartnerContractRef? contract = null;
        if (body.ContractExternalId is { } contractExternalId)
        {
            var found = await contracts.FindAsync(grant.AppId, [contractExternalId], cancellationToken);
            // Revisão de segurança (B3): contrato sem cliente conta como não encontrado (nunca liga título a contrato de dono desconhecido).
            if (!found.TryGetValue(contractExternalId, out contract) || contract.PartyId is not { } owner || owner != partyId)
            {
                return Error.Validation(ContractNotFoundCode, "Contrato não encontrado para este cliente: envie o contrato antes do título.",
                    new Dictionary<string, string[]> { ["contractExternalId"] = ["Envie o contrato deste cliente por PUT /contracts/{externalId} antes do título."] });
            }

            if (contract.Status != ContractState.Active || contract.StartsOn > issueDate || contract.EndsOn < issueDate)
            {
                return Error.Conflict(ContractNotActiveCode, "O contrato não está ativo na data de emissão do título.");
            }
        }

        // Categoria: a do título; sem ela, a padrão do contrato (plano 4.3).
        var category = body.Category ?? contract?.Category;
        var parts = PartnerReceivableValidation.Parts(body);
        var resolution = await map.ResolveLinesAsync(grant.ClientId, parts.Select(p => new PartnerLineKey(PartnerMapPath.Receivable, p.Nature, category)).ToList(), cancellationToken);
        if (resolution.IsFailure)
        {
            return resolution.Error!;
        }

        var resolved = resolution.Value;

        // CA 1b: o repasse a terceiros nunca é receita; a conta dele no mapa precisa ser do grupo Fora da DRE.
        var passThrough = resolved.Where(r => r.Key.Type == PartnerReceivablePart.PassThrough).Select(r => r.AccountId).ToList();
        if (passThrough.Count > 0 && await db.Accounts.AsNoTracking().AnyAsync(a => passThrough.Contains(a.Id) && a.DreGroup != DreGroup.OutsideDre, cancellationToken))
        {
            return Error.Validation(PartnerAccountMapService.MappingMissingCode,
                "O repasse a terceiros precisa ir para uma conta do grupo Fora da DRE no mapa de contas do aplicativo (caminho Título).") with
            {
                Data = new Dictionary<string, object?> { ["keys"] = new[] { new MissingMapKey("receivable", PartnerReceivablePart.PassThrough, category) } },
            };
        }

        var competence = PartnerReceivableValidation.CompetenceOf(body);
        var hash = PartnerReceivableValidation.BodyHash(externalId, body);

        // INT-08b CA 1: a conta do recebimento é a da accountKey no mapa do aplicativo (INT-13 CA 6b); chave sem conta ativa: 422 unknown_account_key.
        // Revisão de segurança (B2): a chave só é resolvida (e a pendência só é gravada) depois da conferência de permissão; o reenvio igual não resolve nada.
        var settleAccount = (Guid?)null;
        if (body.Settlement is { } paid)
        {
            var current = await db.PartnerReceivables.AsNoTracking().Where(p => p.AppId == grant.AppId && p.ExternalId == externalId).Select(p => p.BodyHash)
                .FirstOrDefaultAsync(cancellationToken);
            if (current != hash)
            {
                if (await ForbiddenAsync(current is null, cancellationToken) is { } forbidden)
                {
                    return forbidden;
                }

                var keys = await map.ResolveAccountKeysAsync(grant.ClientId, [paid.AccountKey!], cancellationToken);
                if (keys.IsFailure)
                {
                    return keys.Error!;
                }

                settleAccount = keys.Value[paid.AccountKey!];
            }
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockAsync(grant.AppId, externalId, cancellationToken);
        var partner = await db.PartnerReceivables.FirstOrDefaultAsync(p => p.AppId == grant.AppId && p.ExternalId == externalId, cancellationToken);

        // CA 7 (INT-09b CA 4): competência fechada para o aplicativo; vale também para a do título que já existe.
        if (await periodLocks.IsClosedAsync(grant.AppId, competence, cancellationToken) || (partner is not null && await periodLocks.IsClosedAsync(grant.AppId, partner.Competence, cancellationToken)))
        {
            return Error.Conflict(PeriodClosedCode, $"A competência de {competence:MM/yyyy} já está fechada para o aplicativo (fechamento aceito). O título não pode ser gravado nem alterado.");
        }

        var now = clock.GetUtcNow();
        Receivable receivable;
        PartnerReceivableOutcome outcome;
        var reducedFrom = (decimal?)null;
        var gate = (LimitDecision?)null;
        PartnerPendingOperation? pending = null;
        if (partner is null)
        {
            // Revisão de segurança (M2): a rota aceita finance.create ou finance.edit; criar exige finance.create.
            if (await ForbiddenAsync(true, cancellationToken) is { } forbidden)
            {
                return forbidden;
            }

            if (await SettlementPeriodErrorAsync(body, settleAccount, cancellationToken) is { } closedCreate)
            {
                return closedCreate;
            }

            // INT-18 CA 2 e 7: o título criado já liquidado conta no teto; acima dele, o título nasce em aberto e a baixa espera uma pessoa.
            if (body.Settlement is not null && executing is null)
            {
                gate = await GateAsync(grant, body.Settlement.Amount, cancellationToken);
            }

            outcome = PartnerReceivableOutcome.Created;
            receivable = new Receivable
            {
                Number = await numbers.NextAsync(ReceivableService.DocType, cancellationToken), PartyId = partyId.Value,
                Description = PartnerReceivableValidation.DescriptionOf(body, grant.AppName, externalId), IssueDate = issueDate, DueDate = body.DueDate, Amount = body.Amount,
                ProjectId = contract?.ProjectId, Status = ReceivableStatus.Open, Origin = DocumentOrigin.PartnerApp, CreatedAt = now, CreatedBy = currentUser.UserId,
            };
            partner = new PartnerReceivable
            {
                AppId = grant.AppId, ClientId = grant.ClientId, AppName = grant.AppName, ConnectionId = grant.ConnectionId, ExternalId = externalId, ReceivableId = receivable.Id,
                PartyExternalId = body.PartyExternalId!, ContractExternalId = body.ContractExternalId, ContractId = contract?.ContractId, Category = category, Competence = competence,
                Collection = body.Collection!, BodyHash = gate is { Reason: not null } ? PartnerReceivableValidation.BodyHash(externalId, body with { Settlement = null }) : hash,
                CreatedAt = now, UpdatedAt = now,
            };
            receivable.OriginId = partner.Id;
            Classify(receivable, resolved);
            db.Receivables.Add(receivable);
            db.PartnerReceivables.Add(partner);
            AddParts(partner, parts, resolved);
            if (gate is { Reason: { } reason })
            {
                // INT-18 CA 7: o título fica em aberto (sem boleto: o cliente já pagou, segundo o aplicativo) e a baixa espera. A impressão gravada é a do corpo sem o
                // recebimento: o reenvio igual acha a operação aguardando (CA 10), não o "unchanged".
                pending = NewOperation(grant, partner, receivable, PartnerOperationKinds.Settle, true, reason, body.Amount, settleAccount, body.Settlement!.PaidOn, body, hash, now);
                settleAccount = null;
            }

            if (partner.Collection == PartnerReceivable.CollectionNone || (body.Settlement is not null && pending is null))
            {
                // INT-10 CA 1: cobrança do aplicativo, sem boleto, ou título criado já liquidado (sem boleto): o título criado já é a "cobrança emitida" e o
                // settled sai logo depois, na mesma gravação. Com cobrança do ERP em aberto, o aviso sai com o boleto.
                await notices.RaiseAsync(receivable, PartnerReceivableNoticeTypes.Issued, null, cancellationToken);
            }
        }
        else
        {
            receivable = await db.Receivables.FirstAsync(r => r.Id == partner.ReceivableId, cancellationToken);
            if (partner.BodyHash == hash)
            {
                outcome = PartnerReceivableOutcome.Unchanged;
            }
            else
            {
                // Revisão de segurança (M2): alterar título que já existe exige finance.edit (o reenvio igual, não).
                if (await ForbiddenAsync(false, cancellationToken) is { } forbidden)
                {
                    return forbidden;
                }

                // INT-18 CA 10 e 23: o mesmo corpo de uma operação aguardando devolve a mesma operação; o de uma recusada devolve a recusa, sem executar.
                if (executing is null && await ReplayAsync(partner, null, hash, cancellationToken) is { } replay)
                {
                    return (replay.Status == PartnerOperationStatuses.Pending ? PartnerReceivableOutcome.PendingApproval : PartnerReceivableOutcome.Rejected,
                        await ViewAsync(partner, replay, cancellationToken));
                }

                if (await NotEditableAsync(receivable, cancellationToken) is { } locked)
                {
                    return locked;
                }

                var changed = PartnerReceivableValidation.LockedChanges(partner, receivable.IssueDate, body, category);
                if (changed.Count > 0)
                {
                    return Error.Conflict(NotEditableCode,
                        "Pela API só mudam vencimento, valor, composição e descrição do título. Para mudar o resto, cancele este título e envie outro externalId.") with
                    {
                        Data = new Dictionary<string, object?> { ["fields"] = changed },
                    };
                }

                // Revisão de segurança (B1): valor novo e recebimento no mesmo envio é ambíguo (qual valor foi pago?): 422, um envio de cada vez.
                if (body.Settlement is not null && body.Amount != receivable.Amount)
                {
                    return ReceivableService.Invalid("settlement", SettlementWithAmountChangeMessage);
                }

                if (await SettlementPeriodErrorAsync(body, settleAccount, cancellationToken) is { } closedUpdate)
                {
                    return closedUpdate;
                }

                // INT-18 CA 2, 7, 22, 23 e 26: a baixa e a redução (a diferença) contam no teto; acima dele, ou com o título já aguardando outra operação, ou com um
                // nova tentativa do mesmo tipo depois de uma recusa, a operação espera uma pessoa e o título não muda.
                if (executing is null)
                {
                    var kind = body.Settlement is not null ? PartnerOperationKinds.Settle : body.Amount < receivable.Amount ? PartnerOperationKinds.Reduce : null;
                    var amount = kind == PartnerOperationKinds.Reduce ? receivable.Amount - body.Amount : receivable.Amount;
                    var waiting = await db.PartnerPendingOperations.AsNoTracking().Where(o => o.PartnerReceivableId == partner.Id && o.Status == PartnerOperationStatuses.Pending)
                        .Select(o => o.Kind).ToListAsync(cancellationToken);
                    if (waiting.Count > 0 && (kind is null || waiting.Contains(kind)))
                    {
                        return Error.Conflict(NotEditableCode, AwaitingMessage);
                    }

                    if (kind is not null)
                    {
                        string? reason = waiting.Count > 0 ? PartnerOperationReasons.TitlePending : null;
                        if (reason is null && await RejectedBeforeAsync(partner, kind, cancellationToken))
                        {
                            reason = PartnerOperationReasons.AfterRejection;
                        }

                        if (reason is null)
                        {
                            gate = await GateAsync(grant, amount, cancellationToken);
                            reason = gate.Reason;
                        }

                        if (reason is not null)
                        {
                            pending = NewOperation(grant, partner, receivable, kind, false, reason, amount, settleAccount, body.Settlement?.PaidOn, body, hash, now);
                            return await SavePendingAsync(grant, partner, pending, gate, transaction, cancellationToken);
                        }
                    }
                }

                outcome = PartnerReceivableOutcome.Updated;
                if (body.Amount < receivable.Amount)
                {
                    reducedFrom = receivable.Amount;
                    partner.ReducedAt = now;
                }

                await ApplyChangeAsync(partner, receivable, body, parts, resolved, hash, grant, now, cancellationToken);
            }
        }

        // INT-08b CA 1 e 3: o título nasce (ou fica) baixado na conta da accountKey, na data paga, origem "Aplicativo", na mesma gravação do título.
        ReceivableSettlement? settled = null;
        if (outcome != PartnerReceivableOutcome.Unchanged && body.Settlement is not null && settleAccount is null && pending is null)
        {
            // O título mudou entre a conferência da chave (fora da trava) e a gravação: o envio é refeito, nunca grava o título sem o recebimento.
            return Error.Conflict("concurrency_conflict", "Este título mudou durante o envio. Tente de novo.");
        }

        if (outcome != PartnerReceivableOutcome.Unchanged && settleAccount is { } settleTo)
        {
            var settlement = await receivables.SettleFromPartnerAppAsync(receivable, settleTo, body.Settlement!.PaidOn!.Value, grant.AppName, cancellationToken);
            if (settlement.IsFailure)
            {
                return settlement.Error!;
            }

            settled = settlement.Value;
            partner.SettlementMethod = body.Settlement.Method;
            partner.ReissuePending = false;
            partner.CollectionPending = null;

            // O boleto aberto do título é cancelado no banco (job depois do commit, BNK-01b CA 17): o cliente já pagou por fora. Sem reemissão nem pendência depois.
            await reactions.RequestCancelAsync(receivable, BillingSlipCancelReason.SettledOtherMeans, cancellationToken);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return Error.Conflict(ExternalIdConflictCode, "Este título está sendo gravado por outro envio. Tente de novo.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "Este título mudou durante o envio. Tente de novo.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        await AfterLimitAsync(grant, gate, pending, cancellationToken);
        if (pending is not null)
        {
            return (PartnerReceivableOutcome.PendingApproval, await ViewAsync(partner, pending, cancellationToken));
        }

        // Cobrança depois do título gravado (o boleto é pedido pelo job): a falha da cobrança nunca desfaz o título (CA 2). O reenvio igual tenta de novo a
        // cobrança pendente (ex.: a conta do Inter foi conectada depois).
        if (reducedFrom is { } previous)
        {
            await NotifyChangeAsync(grant, receivable, $"reduziu o valor de {ReceivableService.Money(previous)} para {ReceivableService.Money(receivable.Amount)}",
                "reduce:" + partner.Id.ToString("N") + ":" + partner.Revision.ToString(CultureInfo.InvariantCulture), now, cancellationToken);
        }

        // INT-08b: o recebimento informado pelo aplicativo avisa quem tem finance.edit, como o cancelamento e a redução (M2).
        if (settled is not null)
        {
            await NotifyChangeAsync(grant, receivable, $"informou o recebimento de {ReceivableService.Money(settled.Total)} em {settled.Date:dd/MM/yyyy}",
                "settle:" + settled.Id.ToString("N"), now, cancellationToken);

            // INT-18 CA 21: com o teto valendo, ele substitui o aviso do volume do dia (INT-08b M1b); desligado (ou ainda no aviso de 15 dias), o aviso continua.
            if (executing is null && gate is not { Active: true })
            {
                await NotifyDailyVolumeAsync(grant, cancellationToken);
            }
        }

        try
        {
            await EnsureCollectionAsync(partner, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Revisão de segurança (B2): o título já foi gravado; outro envio (ou o job) mexeu na ligação no meio. Responde com a visão atual, sem 500.
            var partnerId = partner.Id;
            db.Entry(partner).State = EntityState.Detached;
            partner = await db.PartnerReceivables.AsNoTracking().FirstAsync(p => p.Id == partnerId, cancellationToken);
        }

        return (outcome, await ViewAsync(partner, cancellationToken));
    }

    /// <summary>Cancela o título e o boleto (CA 4). Já cancelado: devolve o título como está.</summary>
    public Task<Result<(PartnerReceivableOutcome Outcome, PartnerReceivableView View)>> CancelAsync(string externalId, PartnerReceivableCancelBody body,
        CancellationToken cancellationToken = default) => CancelCoreAsync(externalId, body, null, cancellationToken);

    /// <summary>O cancelamento; com <paramref name="executing"/>, a operação aprovada por pessoa (INT-18 CA 8), sem o teto nem a alçada.</summary>
    internal async Task<Result<(PartnerReceivableOutcome Outcome, PartnerReceivableView View)>> CancelCoreAsync(string externalId, PartnerReceivableCancelBody body,
        PartnerPendingOperation? executing, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (app.Current is not { } grant || SettlementBatchValidationExternal(externalId))
        {
            return Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);
        }

        if (PartnerReceivableValidation.Reason(body.Reason) is { } invalid)
        {
            return invalid;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockAsync(grant.AppId, externalId, cancellationToken);
        var partner = await db.PartnerReceivables.FirstOrDefaultAsync(p => p.AppId == grant.AppId && p.ExternalId == externalId, cancellationToken);
        if (partner is null)
        {
            return Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);
        }

        var receivable = await db.Receivables.FirstAsync(r => r.Id == partner.ReceivableId, cancellationToken);
        if (receivable.Status == ReceivableStatus.Cancelled)
        {
            return (PartnerReceivableOutcome.Unchanged, await ViewAsync(partner, cancellationToken));
        }

        if (await periodLocks.IsClosedAsync(grant.AppId, partner.Competence, cancellationToken))
        {
            return Error.Conflict(PeriodClosedCode, $"A competência de {partner.Competence:MM/yyyy} já está fechada para o aplicativo (fechamento aceito). O título não pode ser cancelado.");
        }

        if (receivable.PaidAmount > 0 || receivable.Status is ReceivableStatus.Paid or ReceivableStatus.PartiallyPaid || await PaidAtBankAsync(receivable.Id, cancellationToken))
        {
            return Error.Conflict(NotCancellableCode, "O título já tem pagamento e não pode ser cancelado. O estorno é feito no ERP, por uma pessoa.");
        }

        var now = clock.GetUtcNow();
        LimitDecision? gate = null;
        if (executing is null)
        {
            // INT-18 CA 3, 22, 23 e 26: o mesmo cancelamento aguardando devolve a mesma operação; o recusado devolve a recusa; com outra operação aguardando no título,
            // ou acima da alçada (com o teto ligado ou não, sem consumir o teto), aguarda; abaixo da alçada, conta no teto.
            var hash = CancelHash(body);
            if (await ReplayAsync(partner, PartnerOperationKinds.Cancel, hash, cancellationToken) is { } replay)
            {
                return (replay.Status == PartnerOperationStatuses.Pending ? PartnerReceivableOutcome.PendingApproval : PartnerReceivableOutcome.Rejected,
                    await ViewAsync(partner, replay, cancellationToken));
            }

            string? waitReason = await db.PartnerPendingOperations.AsNoTracking()
                .AnyAsync(o => o.PartnerReceivableId == partner.Id && o.Status == PartnerOperationStatuses.Pending, cancellationToken)
                ? PartnerOperationReasons.TitlePending
                : null;
            if (waitReason is null && await RejectedBeforeAsync(partner, PartnerOperationKinds.Cancel, cancellationToken))
            {
                waitReason = PartnerOperationReasons.AfterRejection; // revisão de segurança (M1): depois de uma recusa, o mesmo tipo sempre espera uma pessoa
            }
            if (waitReason is null && receivable.Amount > await FinanceParametersService.ValueAsync(db, FinanceParametersService.CancelAmount, cancellationToken))
            {
                waitReason = PartnerOperationReasons.ApprovalThreshold;
            }

            if (waitReason is null)
            {
                gate = await GateAsync(grant, receivable.Amount, cancellationToken);
                waitReason = gate.Reason;
            }

            if (waitReason is not null)
            {
                var operation = NewOperation(grant, partner, receivable, PartnerOperationKinds.Cancel, false, waitReason, receivable.Amount, null, null, body, hash, now);
                return await SavePendingAsync(grant, partner, operation, gate, transaction, cancellationToken);
            }
        }

        var reason = CancelPrefix + body.Reason!.Trim();
        receivable.Status = ReceivableStatus.Cancelled;
        receivable.CancelReason = reason.Length <= 200 ? reason : reason[..200];
        receivable.CancelledAt = now;
        receivable.CancelledBy = currentUser.UserId;
        partner.ReissuePending = false;
        partner.CollectionPending = null;
        partner.UpdatedAt = now;
        partner.ConnectionId = grant.ConnectionId;

        // BNK-01b CA 17: o boleto aberto é cancelado no Inter (job); o título já está cancelado.
        await reactions.RequestCancelAsync(receivable, BillingSlipCancelReason.ReceivableCancelled, cancellationToken);
        await notices.RaiseAsync(receivable, PartnerReceivableNoticeTypes.Cancelled, null, cancellationToken); // INT-10 CA 1
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("concurrency_conflict", "Este título mudou durante o cancelamento. Tente de novo.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        await AfterLimitAsync(grant, gate, null, cancellationToken);
        await NotifyChangeAsync(grant, receivable, $"cancelou o título de {ReceivableService.Money(receivable.Amount)}", "cancel:" + receivable.Id.ToString("N"), now,
            cancellationToken);
        return (PartnerReceivableOutcome.Updated, await ViewAsync(partner, cancellationToken));
    }

    /// <summary>O título do aplicativo pelo <c>externalId</c>; de outro aplicativo ou inexistente, null (404 igual).</summary>
    public async Task<PartnerReceivableView?> FindAsync(string externalId, CancellationToken cancellationToken = default)
    {
        if (app.Current is not { } grant || SettlementBatchValidationExternal(externalId))
        {
            return null;
        }

        var partner = await db.PartnerReceivables.AsNoTracking().FirstOrDefaultAsync(p => p.AppId == grant.AppId && p.ExternalId == externalId, cancellationToken);
        return partner is null ? null : await ViewAsync(partner, cancellationToken);
    }

    /// <summary>O boleto com PDF do título do aplicativo (para o link do <c>GET</c>); de outro aplicativo, sem boleto ou sem PDF, null.</summary>
    public async Task<(Guid ReceivableId, Guid SlipId, Guid AttachmentId)?> PdfAsync(string externalId, CancellationToken cancellationToken = default)
    {
        if (app.Current is not { } grant || SettlementBatchValidationExternal(externalId))
        {
            return null;
        }

        var receivableId = await db.PartnerReceivables.AsNoTracking().Where(p => p.AppId == grant.AppId && p.ExternalId == externalId).Select(p => (Guid?)p.ReceivableId)
            .FirstOrDefaultAsync(cancellationToken);
        if (receivableId is null)
        {
            return null;
        }

        var slip = await db.BillingSlips.AsNoTracking().Where(s => s.ReceivableId == receivableId && s.Status == BillingSlipStatus.Issued && s.PdfAttachmentId != null)
            .OrderByDescending(s => s.RequestedAt).FirstOrDefaultAsync(cancellationToken);
        if (slip is null)
        {
            return null;
        }

        // Revisão de segurança (M1, e A1 da INT-08b): o PDF do boleto de valor ou vencimento antigo, com cancelamento pendente ou do título já baixado ou cancelado
        // não sai para o aplicativo (404, como o título sem boleto).
        var receivable = await db.Receivables.AsNoTracking().FirstAsync(r => r.Id == receivableId, cancellationToken);
        return PartnerReceivableRules.SlipPayable(receivable, slip) ? (receivableId.Value, slip.Id, slip.PdfAttachmentId!.Value) : null;
    }

    /// <summary>
    /// Pede o boleto do título quando a cobrança é do ERP, o título está em aberto sem pagamento e sem boleto, e esta versão ainda não pediu boleto (CA 1 e 2). Sem conta
    /// do Inter ou com o cadastro do cliente incompleto, grava o motivo como "Pendente de configuração" e segue. Também chamada quando o banco confirma o
    /// cancelamento do boleto antigo de um título alterado (CA 3).
    /// </summary>
    public async Task EnsureCollectionAsync(PartnerReceivable partner, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(partner);
        if (partner.Collection != PartnerReceivable.CollectionErp)
        {
            return;
        }

        var receivable = await db.Receivables.FirstAsync(r => r.Id == partner.ReceivableId, cancellationToken);
        if (partner.ReissuePending)
        {
            // Revisão de segurança (M1): a reemissão só espera enquanto o boleto do título está com o cancelamento pendente. Recusado (o boleto antigo continua
            // ativo), a cobrança fica "Pendente de configuração"; já sem boleto, o novo sai agora.
            var slip = receivable.BillingSlipId is { } slipId ? await db.BillingSlips.AsNoTracking().FirstOrDefaultAsync(s => s.Id == slipId, cancellationToken) : null;
            if (slip is { CancelPending: true })
            {
                return;
            }

            var current = await TrackedAsync(partner, cancellationToken);
            current.ReissuePending = false;
            partner.ReissuePending = false;
            if (slip is { HoldsReceivable: true })
            {
                current.CollectionPending = PendingRefused;
                partner.CollectionPending = PendingRefused;
                await db.SaveChangesAsync(cancellationToken);
                return;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        var requestId = PartnerReceivableValidation.SlipRequestId(partner.Id, partner.Revision);
        // INT-18 CA 27: com operação aguardando aprovação, o boleto não sai (o aplicativo informou que o cliente já pagou, ou pediu o cancelamento); ao decidir, sai.
        if (receivable.Status != ReceivableStatus.Open || receivable.PaidAmount > 0 || receivable.BillingSlipId is not null || receivable.DueDate is null
            || await db.PartnerPendingOperations.AsNoTracking().AnyAsync(o => o.PartnerReceivableId == partner.Id && o.Status == PartnerOperationStatuses.Pending, cancellationToken)
            || await db.BillingSlips.AsNoTracking().AnyAsync(s => s.ReceivableId == receivable.Id && (s.ClientRequestId == requestId || s.Status == BillingSlipStatus.PaidPendingReview), cancellationToken))
        {
            return;
        }

        string? pending;
        var account = await BillingAccountAsync(cancellationToken);
        if (account is null)
        {
            pending = PendingNoBank;
        }
        else
        {
            var defaults = await settings.DefaultsAsync(cancellationToken);
            var due = BillingSlipRules.SuggestedDueDate(receivable.DueDate, Today);
            var issued = await billing.IssueAsync(receivable.Id, new BillingSlipInput(account.Value, due, defaults.FinePct, defaults.InterestMonthPct, 0m, null, null, defaults.AutoEmail,
                receivable.Version), requestId, cancellationToken);
            pending = issued.IsSuccess ? null : issued.Error!.Code switch
            {
                BillingSlipService.MissingIntegrationCode => PendingNoBank,
                BillingSlipService.PreconditionsCode => PendingPayer,
                _ => PendingRefused,
            };
        }

        var tracked = await TrackedAsync(partner, cancellationToken);
        if (tracked.CollectionPending != pending)
        {
            tracked.CollectionPending = pending;
            partner.CollectionPending = pending;
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>CA 3: o banco confirmou o cancelamento do boleto antigo do título alterado; sai o boleto novo, com o valor e o vencimento de agora.</summary>
    public async Task ReissueAsync(Guid receivableId, CancellationToken cancellationToken = default)
    {
        var partner = await db.PartnerReceivables.FirstOrDefaultAsync(p => p.ReceivableId == receivableId, cancellationToken);
        if (partner is not { ReissuePending: true })
        {
            return;
        }

        partner.ReissuePending = false;
        await db.SaveChangesAsync(cancellationToken);
        await EnsureCollectionAsync(partner, cancellationToken);
    }

    /// <summary>
    /// Revisão de segurança (M1): o banco recusou o cancelamento do boleto antigo, ou ele expirou, com a reemissão pendente. O título sai da reemissão (senão
    /// ficaria nela para sempre, com o boleto de valor antigo) e a cobrança fica "Pendente de configuração" (<c>billing_refused</c>): a equipe financeira resolve no
    /// ERP, e o título fica fora da régua até lá.
    /// </summary>
    public async Task ReissueStoppedAsync(Guid receivableId, CancellationToken cancellationToken = default)
    {
        var partner = await db.PartnerReceivables.FirstOrDefaultAsync(p => p.ReceivableId == receivableId, cancellationToken);
        if (partner is not { ReissuePending: true })
        {
            return;
        }

        partner.ReissuePending = false;
        partner.CollectionPending = PendingRefused;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Revisão de segurança (M2): aviso a quem tem <c>finance.edit</c> de cada cancelamento e redução de valor feitos pelo aplicativo, com o link para o título; acima de
    /// <see cref="HourlyNoticeLimit"/> na mesma hora (do mesmo aplicativo), um resumo por hora com o link para a lista. Grava já (depois do título gravado).
    /// </summary>
    private async Task NotifyChangeAsync(ConnectedAppGrant grant, Receivable receivable, string what, string key, DateTimeOffset now, CancellationToken ct)
    {
        var recipients = await users.UsersWithPermissionAsync("finance.edit", ct);
        if (recipients.Count == 0)
        {
            return;
        }

        var hour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        var count = await ChangesSinceAsync(grant.AppId, hour, ct);
        if (count <= HourlyNoticeLimit)
        {
            var title = $"{grant.AppName} {what} · título {receivable.Number}";
            foreach (var user in recipients)
            {
                await notifications.NotifyOnceAsync(user, ChangeNotification, title, "/app/financeiro/receber/" + receivable.Id, "partner-receivable:" + key, ct);
            }

            return;
        }

        var summary = $"{grant.AppName}: {count.ToString(CultureInfo.InvariantCulture)} cancelamentos, reduções de valor e recebimentos de títulos nesta hora. Confira.";
        var hourKey = "partner-receivable-hour:" + grant.AppId.ToString("N") + ":" + BusinessTime.ToBusiness(hour).ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
        foreach (var user in recipients)
        {
            await notifications.NotifyGroupedAsync(user, ChangeNotification, summary, "/app/financeiro/receber", hourKey, ct);
        }
    }

    /// <summary>Cancelamentos, reduções e recebimentos informados pelo aplicativo desde <paramref name="since"/> (aviso por hora; o recebimento entra com a INT-08b).</summary>
    private Task<int> ChangesSinceAsync(Guid appId, DateTimeOffset since, CancellationToken ct) =>
        CountChangesAsync(db, db.PartnerReceivables.AsNoTracking().Where(p => p.AppId == appId), since, ct);

    /// <summary>
    /// Revisão de segurança (M1b): quando o aplicativo passa, no dia, de <c>finance.partner_daily_settlements</c> baixas ou de
    /// <c>finance.partner_daily_settled_amount</c> recebidos (padrão 10 baixas ou R$ 50.000,00), o Proprietário é avisado uma vez por dia e aplicativo.
    /// Só aviso: o teto com bloqueio está pendente do PO.
    /// </summary>
    private async Task NotifyDailyVolumeAsync(ConnectedAppGrant grant, CancellationToken ct)
    {
        var since = BusinessTime.StartOfDayUtc(Today);
        var today = await db.PartnerReceivables.AsNoTracking().Where(p => p.AppId == grant.AppId)
            .Join(db.ReceivableSettlements.AsNoTracking(), p => p.ReceivableId, s => s.ReceivableId, (p, s) => s)
            .Where(s => s.Source == SettlementSource.PartnerApp && s.CreatedAt >= since)
            .GroupBy(_ => 1).Select(g => new { Count = g.Count(), Total = g.Sum(s => s.Total) }).FirstOrDefaultAsync(ct);
        if (today is null)
        {
            return;
        }

        var maxCount = await FinanceParametersService.ValueAsync(db, FinanceParametersService.PartnerDailySettlements, ct);
        var maxAmount = await FinanceParametersService.ValueAsync(db, FinanceParametersService.PartnerDailySettledAmount, ct);
        if (today.Count <= maxCount && today.Total <= maxAmount)
        {
            return;
        }

        var title = $"O aplicativo {grant.AppName} informou {today.Count.ToString(CultureInfo.InvariantCulture)} recebimentos hoje, somando {ReceivableService.Money(today.Total)}: "
            + $"acima do limite do dia ({maxCount.ToString("0", CultureInfo.InvariantCulture)} baixas ou {ReceivableService.Money(maxAmount)}). Confira se o aplicativo está certo.";
        var key = "partner-receivable-daily:" + grant.AppId.ToString("N") + ":" + Today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            await notifications.NotifyOnceAsync(owner, DailyVolumeNotification, title, "/app/financeiro/receber", key, ct);
        }
    }

    /// <summary>
    /// INT-08b: recebimento com data no período de conciliação fechado da conta (BNK-03b CA 11). A API não tem quem aprove nem motivo: recusa com 409
    /// <c>period_closed</c>, como o lote de liquidação.
    /// </summary>
    private async Task<Error?> SettlementPeriodErrorAsync(PartnerReceivableBody body, Guid? account, CancellationToken ct) =>
        account is { } id && body.Settlement?.PaidOn is { } paidOn && await reconciliation.IsClosedAsync(id, paidOn, ct)
            ? Error.Conflict(PeriodClosedCode, $"A conciliação da conta do recebimento está fechada em {paidOn:dd/MM/yyyy}. O título não pode ser baixado nessa data.")
            : null;

    /// <summary>
    /// Cancelamentos feitos pelo aplicativo, reduções de valor e recebimentos informados pelo aplicativo nos títulos de <paramref name="partners"/> desde
    /// <paramref name="since"/> (aviso por hora e alerta da saúde da integração, INT-15). A redução conta uma vez por título (a última). O recebimento entra também
    /// no alerta diário desde a revisão de segurança da INT-08b (M1a, revê a D11).
    /// </summary>
    internal static async Task<int> CountChangesAsync(IFinanceDb db, IQueryable<PartnerReceivable> partners, DateTimeOffset since, CancellationToken ct)
    {
        var cancelled = await partners.Join(db.Receivables.AsNoTracking(), p => p.ReceivableId, r => r.Id, (p, r) => r)
            .CountAsync(r => r.CancelledAt >= since && r.CancelReason != null && r.CancelReason.StartsWith(CancelPrefix), ct);
        var reduced = await partners.CountAsync(p => p.ReducedAt >= since, ct);
        var settled = await partners.Join(db.ReceivableSettlements.AsNoTracking(), p => p.ReceivableId, s => s.ReceivableId, (p, s) => s)
            .CountAsync(s => s.Source == SettlementSource.PartnerApp && s.CreatedAt >= since, ct);
        return cancelled + reduced + settled;
    }

    /// <summary>Criar exige <c>finance.create</c>; alterar título que já existe, <c>finance.edit</c> (revisão de segurança M2 da INT-08a).</summary>
    private async Task<Error?> ForbiddenAsync(bool creating, CancellationToken ct) =>
        await permissions.HasPermissionAsync("finance", creating ? StandardActions.Create : StandardActions.Edit, ct)
            ? null
            : Error.Forbidden(Error.Codes.Forbidden, creating ? CreateForbiddenMessage : EditForbiddenMessage);

    private async Task<PartnerReceivable> TrackedAsync(PartnerReceivable partner, CancellationToken ct) =>
        db.Entry(partner).State == EntityState.Detached ? await db.PartnerReceivables.FirstAsync(p => p.Id == partner.Id, ct) : partner;

    private async Task ApplyChangeAsync(PartnerReceivable partner, Receivable receivable, PartnerReceivableBody body, IReadOnlyList<(string Nature, decimal Amount)> parts,
        IReadOnlyList<ResolvedPartnerLine> resolved, string hash, ConnectedAppGrant grant, DateTimeOffset now, CancellationToken ct)
    {
        var amountChanged = receivable.Amount != body.Amount;
        var dueChanged = receivable.DueDate != body.DueDate;
        receivable.Amount = body.Amount;
        receivable.DueDate = body.DueDate;
        receivable.Description = PartnerReceivableValidation.DescriptionOf(body, grant.AppName, partner.ExternalId);
        Classify(receivable, resolved);
        partner.Revision++;
        partner.BodyHash = hash;
        partner.UpdatedAt = now;
        partner.ConnectionId = grant.ConnectionId;
        partner.AppName = grant.AppName;
        AddParts(partner, parts, resolved);

        // CA 3: valor ou vencimento novo com boleto aberto: o boleto antigo é cancelado no Inter e o novo sai na confirmação (ReissueAsync).
        // Revisão de segurança (B1): com settlement no mesmo envio, o boleto é cancelado só como "liquidado por outro meio" (sem reemissão), logo depois.
        if ((amountChanged || dueChanged) && receivable.BillingSlipId is not null && body.Settlement is null)
        {
            // Revisão de segurança (M1): a reemissão só fica pendente se o cancelamento foi de fato pedido agora (boleto já com cancelamento pendente mantém o estado).
            if (await reactions.RequestCancelAsync(receivable, amountChanged ? BillingSlipCancelReason.AmountChanged : BillingSlipCancelReason.DueDateChanged, ct))
            {
                partner.ReissuePending = partner.Collection == PartnerReceivable.CollectionErp;
                partner.CollectionPending = null;
            }
        }
    }

    /// <summary>Título já pago, com baixa, cancelado ou com pagamento do banco aguardando conferência: não muda (CA 3).</summary>
    private async Task<Error?> NotEditableAsync(Receivable receivable, CancellationToken ct)
    {
        if (receivable.Status == ReceivableStatus.Cancelled)
        {
            return Error.Conflict(NotEditableCode, "O título está cancelado e não muda. Envie outro externalId para um título novo.");
        }

        return receivable.PaidAmount > 0 || receivable.Status is ReceivableStatus.Paid or ReceivableStatus.PartiallyPaid || await PaidAtBankAsync(receivable.Id, ct)
            ? Error.Conflict(NotEditableCode, "O título já tem pagamento e não muda pela API.")
            : null;
    }

    private Task<bool> PaidAtBankAsync(Guid receivableId, CancellationToken ct) =>
        db.BillingSlips.AsNoTracking().AnyAsync(s => s.ReceivableId == receivableId && (s.Status == BillingSlipStatus.PaidPendingReview || s.Status == BillingSlipStatus.Paid), ct);

    /// <summary>A conta e o centro do título no ERP: os da receita própria (ou, sem ela, os do repasse). O DRE lê as partes (TitleRevenueRecognition).</summary>
    private static void Classify(Receivable receivable, IReadOnlyList<ResolvedPartnerLine> resolved)
    {
        var main = resolved.FirstOrDefault(r => r.Key.Type == PartnerReceivablePart.OwnRevenue) ?? resolved[0];
        receivable.AccountId = main.AccountId;
        receivable.CostCenterId = main.CostCenterId;
    }

    private void AddParts(PartnerReceivable partner, IReadOnlyList<(string Nature, decimal Amount)> parts, IReadOnlyList<ResolvedPartnerLine> resolved)
    {
        foreach (var (nature, amount) in parts)
        {
            var target = resolved.First(r => r.Key.Type == nature);
            db.PartnerReceivableParts.Add(new PartnerReceivablePart
            {
                PartnerReceivableId = partner.Id, Revision = partner.Revision, Nature = nature, Amount = amount, AccountId = target.AccountId, CostCenterId = target.CostCenterId,
            });
        }
    }

    /// <summary>Trava compartilhada do aplicativo (não entra no meio de um aceite de fechamento) e a do título (dois envios do mesmo título ficam em fila).</summary>
    private async Task LockAsync(Guid appId, string externalId, CancellationToken ct)
    {
        await PartnerClosingDecisionService.LockAppSharedAsync(db, appId, ct);
        await AdvisoryLocks.LockAllAsync(db.Database, [appId.ToString("N") + ":receivable:" + externalId], ct);
    }

    /// <summary>A conta com a integração Inter ativa e testada (a padrão primeiro), como no diálogo "Emitir boleto".</summary>
    private async Task<Guid?> BillingAccountAsync(CancellationToken ct)
    {
        var rows = await db.BankIntegrations.AsNoTracking().Where(i => i.Status == BankIntegrationStatus.Active && i.LastTestOutcome == BankTestOutcome.Ok)
            .Join(db.BankAccounts.AsNoTracking().Where(a => a.IsActive), i => i.BankAccountId, a => a.Id, (i, a) => new { a.Id, a.Name, a.IsDefault }).ToListAsync(ct);
        return rows.OrderByDescending(r => r.IsDefault).ThenBy(r => r.Name, StringComparer.CurrentCulture).Select(r => (Guid?)r.Id).FirstOrDefault();
    }

    private static bool SettlementBatchValidationExternal(string? externalId) => PartnerSettlement.SettlementBatchValidation.ExternalId(externalId, "externalId") is not null;

    private async Task<PartnerReceivableView> ViewAsync(PartnerReceivable partner, PartnerPendingOperation operation, CancellationToken ct)
    {
        var view = await ViewAsync(partner, ct);
        return view with
        {
            Result = operation.Status == PartnerOperationStatuses.Pending ? "pending_approval" : PartnerOperationStatuses.Rejected, PendingOperationId = operation.Id,
            Reason = operation.Status == PartnerOperationStatuses.Pending ? operation.Reason : null,
        };
    }

    private async Task<PartnerReceivableView> ViewAsync(PartnerReceivable partner, CancellationToken ct)
    {
        var receivable = await db.Receivables.AsNoTracking().FirstAsync(r => r.Id == partner.ReceivableId, ct);
        var parts = await db.PartnerReceivableParts.AsNoTracking().Where(p => p.PartnerReceivableId == partner.Id && p.Revision == partner.Revision).OrderBy(p => p.Nature)
            .Select(p => new PartnerReceivablePartView(p.Nature, p.Amount)).ToListAsync(ct);
        var slip = await db.BillingSlips.AsNoTracking().Where(s => s.ReceivableId == receivable.Id).OrderByDescending(s => s.RequestedAt).FirstOrDefaultAsync(ct);
        var paidOn = receivable.PaidAmount > 0
            ? await db.ReceivableSettlements.AsNoTracking().Where(s => s.ReceivableId == receivable.Id && s.ReversedAt == null).MaxAsync(s => (DateOnly?)s.Date, ct)
            : null;
        var outdated = PartnerReceivableRules.SlipOutdated(receivable, slip);
        var (collectionStatus, message) = PartnerReceivableRules.CollectionOf(partner, receivable, slip?.Status, outdated);
        var payable = PartnerReceivableRules.SlipPayable(receivable, slip);
        // INT-18: enquanto o título tem operação aguardando, o GET mostra qual (a mais antiga).
        var waiting = await db.PartnerPendingOperations.AsNoTracking().Where(o => o.PartnerReceivableId == partner.Id && o.Status == PartnerOperationStatuses.Pending)
            .OrderBy(o => o.RequestedAt).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct);
        var slipView = slip is null ? null : new PartnerReceivableSlipView(PartnerReceivableRules.SlipStatus(slip.Status), slip.Amount, slip.DueDate,
            payable ? slip.DigitableLine : null, payable ? slip.PixCopyPaste : null,
            payable && slip.PdfAttachmentId is not null ? "/api/v1/integration/receivables/" + Uri.EscapeDataString(partner.ExternalId) + "/pdf" : null);
        return new PartnerReceivableView(partner.ExternalId, receivable.Number, partner.PartyExternalId, partner.ContractExternalId, partner.Category, receivable.Description,
            PartnerClosingRules.FormatCompetence(partner.Competence), receivable.IssueDate, receivable.DueDate!.Value, receivable.Amount, parts, partner.Collection,
            PartnerReceivableRules.StatusCode(receivable.Status), receivable.IsOverdue(Today), receivable.PaidAmount, paidOn, collectionStatus, message, slipView, null,
            partner.Revision, partner.CreatedAt, partner.UpdatedAt, receivable.Status == ReceivableStatus.Cancelled ? receivable.CancelledAt : null, null, waiting);
    }
}
