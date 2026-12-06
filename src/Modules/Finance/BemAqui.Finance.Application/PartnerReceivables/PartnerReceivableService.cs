using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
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
/// é invisível (404 igual).
/// <para>Concorrência: trava compartilhada do aplicativo (espera o aceite do fechamento, INT-09b), trava do <c>externalId</c> (dois envios do mesmo título em fila) e
/// o <c>xmin</c> do título e da ligação.</para>
/// </summary>
public sealed class PartnerReceivableService(
    IFinanceDb db, ConnectedAppContext app, IPartnerAccountMap map, IPartnerContractDirectory contracts, IPartnerPartyLinks partyLinks, IPartnerPeriodLocks periodLocks,
    INumberSequence numbers, BillingSlipService billing, BillingSettingsService settings, BillingSlipReactions reactions, ICurrentUser currentUser, TimeProvider clock)
{
    public const string AppIndex = "ix_partner_receivables_app_external";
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
    public async Task<Result<(PartnerReceivableOutcome Outcome, PartnerReceivableView View)>> UpsertAsync(string externalId, PartnerReceivableBody body,
        CancellationToken cancellationToken = default)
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
            if (!found.TryGetValue(contractExternalId, out contract) || (contract.PartyId is { } owner && owner != partyId))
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
        if (partner is null)
        {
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
                Collection = body.Collection!, BodyHash = hash, CreatedAt = now, UpdatedAt = now,
            };
            receivable.OriginId = partner.Id;
            Classify(receivable, resolved);
            db.Receivables.Add(receivable);
            db.PartnerReceivables.Add(partner);
            AddParts(partner, parts, resolved);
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

                outcome = PartnerReceivableOutcome.Updated;
                await ApplyChangeAsync(partner, receivable, body, parts, resolved, hash, grant, now, cancellationToken);
            }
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

        // Cobrança depois do título gravado (o boleto é pedido pelo job): a falha da cobrança nunca desfaz o título (CA 2). O reenvio igual tenta de novo a
        // cobrança pendente (ex.: a conta do Inter foi conectada depois).
        await EnsureCollectionAsync(partner, cancellationToken);

        return (outcome, await ViewAsync(partner, cancellationToken));
    }

    /// <summary>Cancela o título e o boleto (CA 4). Já cancelado: devolve o título como está.</summary>
    public async Task<Result<PartnerReceivableView>> CancelAsync(string externalId, PartnerReceivableCancelBody body, CancellationToken cancellationToken = default)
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
            return await ViewAsync(partner, cancellationToken);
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

        return await ViewAsync(partner, cancellationToken);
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
            .OrderByDescending(s => s.RequestedAt).Select(s => new { s.Id, s.PdfAttachmentId }).FirstOrDefaultAsync(cancellationToken);
        return slip is null ? null : (receivableId.Value, slip.Id, slip.PdfAttachmentId!.Value);
    }

    /// <summary>
    /// Pede o boleto do título quando a cobrança é do ERP, o título está em aberto sem pagamento e sem boleto, e esta versão ainda não pediu boleto (CA 1 e 2). Sem conta
    /// do Inter ou com o cadastro do cliente incompleto, grava o motivo como "Pendente de configuração" e segue. Também chamada quando o banco confirma o
    /// cancelamento do boleto antigo de um título alterado (CA 3).
    /// </summary>
    public async Task EnsureCollectionAsync(PartnerReceivable partner, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(partner);
        if (partner.Collection != PartnerReceivable.CollectionErp || partner.ReissuePending)
        {
            return;
        }

        var receivable = await db.Receivables.FirstAsync(r => r.Id == partner.ReceivableId, cancellationToken);
        var requestId = PartnerReceivableValidation.SlipRequestId(partner.Id, partner.Revision);
        if (receivable.Status != ReceivableStatus.Open || receivable.PaidAmount > 0 || receivable.BillingSlipId is not null || receivable.DueDate is null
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

        var tracked = db.Entry(partner).State == EntityState.Detached ? await db.PartnerReceivables.FirstAsync(p => p.Id == partner.Id, cancellationToken) : partner;
        if (tracked.CollectionPending != pending)
        {
            tracked.CollectionPending = pending;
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
        if ((amountChanged || dueChanged) && receivable.BillingSlipId is not null)
        {
            await reactions.RequestCancelAsync(receivable, amountChanged ? BillingSlipCancelReason.AmountChanged : BillingSlipCancelReason.DueDateChanged, ct);
            partner.ReissuePending = partner.Collection == PartnerReceivable.CollectionErp;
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

    private async Task<PartnerReceivableView> ViewAsync(PartnerReceivable partner, CancellationToken ct)
    {
        var receivable = await db.Receivables.AsNoTracking().FirstAsync(r => r.Id == partner.ReceivableId, ct);
        var parts = await db.PartnerReceivableParts.AsNoTracking().Where(p => p.PartnerReceivableId == partner.Id && p.Revision == partner.Revision).OrderBy(p => p.Nature)
            .Select(p => new PartnerReceivablePartView(p.Nature, p.Amount)).ToListAsync(ct);
        var slip = await db.BillingSlips.AsNoTracking().Where(s => s.ReceivableId == receivable.Id).OrderByDescending(s => s.RequestedAt).FirstOrDefaultAsync(ct);
        var paidOn = receivable.PaidAmount > 0
            ? await db.ReceivableSettlements.AsNoTracking().Where(s => s.ReceivableId == receivable.Id && s.ReversedAt == null).MaxAsync(s => (DateOnly?)s.Date, ct)
            : null;
        var (collectionStatus, message) = PartnerReceivableRules.CollectionOf(partner, receivable, slip?.Status);
        var slipView = slip is null ? null : new PartnerReceivableSlipView(PartnerReceivableRules.SlipStatus(slip.Status), slip.Amount, slip.DueDate,
            slip.Status == BillingSlipStatus.Issued ? slip.DigitableLine : null, slip.Status == BillingSlipStatus.Issued ? slip.PixCopyPaste : null,
            slip.Status == BillingSlipStatus.Issued && slip.PdfAttachmentId is not null ? "/api/v1/integration/receivables/" + Uri.EscapeDataString(partner.ExternalId) + "/pdf" : null);
        return new PartnerReceivableView(partner.ExternalId, receivable.Number, partner.PartyExternalId, partner.ContractExternalId, partner.Category, receivable.Description,
            PartnerClosingRules.FormatCompetence(partner.Competence), receivable.IssueDate, receivable.DueDate!.Value, receivable.Amount, parts, partner.Collection,
            PartnerReceivableRules.StatusCode(receivable.Status), receivable.IsOverdue(Today), receivable.PaidAmount, paidOn, collectionStatus, message, slipView, null,
            partner.Revision, partner.CreatedAt, partner.UpdatedAt, receivable.Status == ReceivableStatus.Cancelled ? receivable.CancelledAt : null);
    }
}
