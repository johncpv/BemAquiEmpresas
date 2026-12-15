using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Contracts;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Fechamento de competência do aplicativo parceiro, entrada (INT-09a, ADR 0058, plano §4.3 e §5.3). O aplicativo manda o resultado do mês por contrato; o ERP confere
/// tudo de uma vez (contratos, mapa de contas, totais, adiantamentos) e, válido, grava "Aguardando aceite" sem tocar no DRE (aceitar é da INT-09b). Recusado:
/// 422 <c>closing_rejected</c> com os motivos por contrato, e a tentativa fica registrada para a tela e a saúde da integração.
/// <para>Isolamento: o aplicativo vem sempre do token (<see cref="ConnectedAppContext"/>); o fechamento de outro aplicativo responde 404 igual ao inexistente, e o
/// contrato de outro aplicativo é "desconhecido". As entradas do mesmo aplicativo são serializadas por <c>pg_advisory_xact_lock</c>, para a ordem das competências
/// valer em envios simultâneos; cada contrato citado é travado com a chave do contrato externo (<see cref="PartnerContractLocks"/>), a mesma de quem conclui, cancela
/// ou encerra o contrato, para a conferência não ver um contrato mudando.</para>
/// </summary>
public sealed class PartnerClosingService(
    IFinanceDb db, IPartnerAccountMap accountMap, IPartnerContractDirectory contracts, IPartnerSettlementTotals settlements, ConnectedAppContext app, TimeProvider clock,
    PartnerClosingDecisionService decisions, BemAqui.BuildingBlocks.Identity.IUserDirectory users)
    : IPartnerClosings
{
    /// <summary>Combinações distintas de tipo e categoria por fechamento (o teto da resolução do mapa).</summary>
    public const int MaxDistinctKeys = 500;

    /// <summary>Tentativas recusadas guardadas por aplicativo; passou disso, a recusa responde igual e não é registrada de novo.</summary>
    public const int MaxRefusalsPerApp = 1_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    // ---------- entrada pela API ----------

    public async Task<Result<PartnerClosingOutcome>> ReceiveAsync(PartnerClosingBody body, CancellationToken cancellationToken = default)
    {
        if (app.Current is not { } grant)
        {
            return Error.NotFound(Error.Codes.NotFound, IntegrationApi.NotFoundMessage);
        }

        if (PartnerClosingRules.Validate(body, BusinessTime.Today(clock)) is { } invalid)
        {
            return invalid;
        }

        var competence = PartnerClosingRules.ParseCompetence(body.Competence)!.Value;
        var keys = body.Lines!.Select(l => new PartnerLineKey(PartnerMapPath.Closing, l.Type!, PartnerClosingRules.CategoryOf(l.Category))).Distinct().ToList();
        if (keys.Count > MaxDistinctKeys)
        {
            return PartnerClosingRules.Invalid("lines", $"Até {MaxDistinctKeys} combinações de tipo e categoria por fechamento.");
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // A mesma trava do aceite e da recusa (INT-09b) e, compartilhada, a do lote de liquidação: a competência não trava no meio de uma entrada.
        await PartnerClosingDecisionService.LockAppAsync(db, grant.AppId, cancellationToken);
        Result<PartnerClosingOutcome> result;
        try
        {
            result = await ReceiveLockedAsync(grant, body, competence, keys, cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return Error.Conflict(PartnerClosingRules.ExternalIdConflictCode, "Este externalId está sendo gravado por outro envio. Tente de novo.");
        }

        // A recusa (closing_rejected) também é confirmada: a tentativa e as chaves sem mapa ficam registradas.
        if ((result.IsSuccess || result.Error!.Code == PartnerClosingRules.ClosingRejectedCode) && transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return result;
    }

    private async Task<Result<PartnerClosingOutcome>> ReceiveLockedAsync(ConnectedAppGrant grant, PartnerClosingBody body, DateOnly competence, List<PartnerLineKey> keys,
        CancellationToken ct)
    {
        var appId = grant.AppId;
        var hash = PartnerClosingRules.BodyHash(body);
        var existing = await db.PartnerPeriodClosings.AsNoTracking().Where(c => c.AppId == appId && c.ExternalId == body.ExternalId)
            .Select(c => new { c.Id, c.BodyHash }).FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            // Uma tentativa por externalId (plano §4.2): o mesmo corpo devolve o mesmo fechamento; outro corpo é 409.
            return existing.BodyHash == hash
                ? new PartnerClosingOutcome(existing.Id, Created: false)
                : Error.Conflict(PartnerClosingRules.ExternalIdConflictCode, "Este externalId já foi usado em outro fechamento. Cada tentativa tem o seu externalId.");
        }

        var history = (await db.PartnerPeriodClosings.AsNoTracking().Where(c => c.AppId == appId).Select(c => new { c.Competence, c.Status }).ToListAsync(ct))
            .Select(h => (h.Competence, h.Status)).ToList();
        if (PartnerClosingRules.PeriodState(competence, history) is { } periodError)
        {
            return periodError;
        }

        var lines = body.Lines!;
        var advances = body.Totals!.CustomerAdvances;
        var general = PartnerClosingRules.CheckTotals(body);
        var (advanceGeneral, perContract) = PartnerClosingRules.CheckAdvances(advances);
        general.AddRange(advanceGeneral);

        // Contratos (CA 2): todos de uma vez, só os deste aplicativo (o do token). Trava (M1): conclusão, cancelamento e encerramento do contrato esperam este
        // fechamento gravar, e este espera o que já estava mudando o contrato. Só os contratos que existem para o aplicativo são travados: externalId inventado não
        // pega trava (a tabela de travas do PostgreSQL é de todos os tenants) e segue recusado como desconhecido. Depois da trava, a situação é relida.
        var contractIds = lines.Select(l => l.ContractExternalId!).Concat(advances?.ByContract?.Select(a => a.ContractExternalId!) ?? []).Distinct(StringComparer.Ordinal).ToList();
        var known = await contracts.FindAsync(appId, contractIds, ct);
        await AdvisoryLocks.LockAllAsync(db.Database, LockKeys(appId, known), ct);
        var links = known.Count == 0 ? known : await contracts.FindAsync(appId, known.Keys.ToList(), ct);
        foreach (var id in contractIds)
        {
            if (PartnerClosingRules.ContractProblem(links.GetValueOrDefault(id), competence) is { } problem)
            {
                Add(perContract, id, problem);
            }
        }

        // Mapa de contas (CA 2, INT-13): o que faltar fica pendente na tela do mapa, mesmo com a recusa.
        var resolved = new Dictionary<PartnerLineKey, ResolvedPartnerLine>();
        if (keys.Count > 0)
        {
            var resolution = await accountMap.ResolveLinesAsync(grant.ClientId, keys, ct);
            if (resolution.IsFailure)
            {
                if (resolution.Error!.Code != PartnerAccountMapService.MappingMissingCode)
                {
                    return resolution.Error;
                }

                var missing = resolution.Error.Data?.GetValueOrDefault("keys") as IEnumerable<MissingMapKey>;
                general.Add(new PartnerClosingReason(PartnerAccountMapService.MappingMissingCode, resolution.Error.Message, Keys: missing?.ToList() ?? []));
            }
            else
            {
                resolved = resolution.Value.ToDictionary(r => r.Key, r => r);
            }
        }

        // Adiantamentos × lotes (CA 5b): só quando os lotes existem para conferir.
        var ledger = await LedgerAsync(appId, advances, competence, ct);
        if (ledger is not null)
        {
            foreach (var item in advances!.ByContract!)
            {
                var expected = ledger[item.ContractExternalId!];
                if (expected != item.Closing)
                {
                    Add(perContract, item.ContractExternalId!, new PartnerClosingReason(PartnerClosingRules.AdvancesMismatchCode,
                        "O saldo final de adiantamentos do contrato não bate com o acumulado dos lotes (recargas − consumo).", "closing", item.Closing, expected));
                }
            }
        }

        // Saldo de abertura (decisão do PO na INT-09b, falha fechada): na primeira vez que o contrato traz saldo, o saldo inicial precisa ser o que o ERP conhece.
        foreach (var (id, problem) in await OpeningProblemsAsync(appId, advances, competence, ct))
        {
            Add(perContract, id, problem);
        }

        if (general.Count > 0 || perContract.Count > 0)
        {
            return await RefuseAsync(grant, body, competence, general, perContract, ct);
        }

        // Fechamento vazio (competência sem movimento: nenhuma linha, totais zerados) é aceito e gravado "Aguardando aceite" com zero. Decisão conservadora: a
        // competência fica registrada e a ordem dos fechamentos segue; recusar obrigaria o aplicativo a inventar linha para um mês parado.
        var cash = body.CashCheck is null ? null : await settlements.MonthCashTotalsAsync(appId, competence, ct);
        var titles = await TitlesRevenueAsync(appId, competence, lines.Where(l => l.Type == PartnerClosingRules.Revenue).Select(l => PartnerClosingRules.CategoryOf(l.Category) ?? string.Empty), ct);
        var closing = Build(grant, body, competence, hash, ledger is not null, cash, links, resolved, titles);
        await db.SaveChangesAsync(ct);

        // INT-09b CA 3: com o parâmetro do Proprietário ligado e sem divergência, o aceite acontece aqui, na mesma transação e com as mesmas travas. Senão, quem
        // pode aceitar é avisado (próximo passo).
        if (!await decisions.TryAutoAcceptAsync(closing, links, ct))
        {
            await decisions.NotifyAwaitingAsync(closing, ct);
            await db.SaveChangesAsync(ct);
        }

        return new PartnerClosingOutcome(closing.Id, Created: true);
    }

    /// <summary>
    /// Saldo final de cada contrato pelo ERP: saldo de abertura anterior à integração (INT-09b) + recargas dos lotes até o fim do mês − consumo dos fechamentos aceitos −
    /// consumo deste. Null sem lotes.
    /// </summary>
    private async Task<Dictionary<string, decimal>?> LedgerAsync(Guid appId, PartnerAdvancesBody? advances, DateOnly competence, CancellationToken ct)
    {
        if (advances?.ByContract is not { Count: > 0 } items)
        {
            return null;
        }

        var ids = items.Select(i => i.ContractExternalId!).ToList();
        var topups = await settlements.AdvanceTopupsUntilAsync(appId, ids, competence, ct);
        if (topups is null)
        {
            return null;
        }

        var consumedBefore = await (
            from row in db.PartnerPeriodClosingContracts.AsNoTracking()
            join closing in db.PartnerPeriodClosings.AsNoTracking() on row.ClosingId equals closing.Id
            where closing.AppId == appId && closing.Status == PartnerClosingStatus.Accepted && ids.Contains(row.ContractExternalId) && row.AdvancesConsumed != null
            group row by row.ContractExternalId into g
            select new { ContractExternalId = g.Key, Consumed = g.Sum(r => r.AdvancesConsumed!.Value) }).ToDictionaryAsync(g => g.ContractExternalId, g => g.Consumed, ct);
        var openings = await OpeningsAsync(appId, ids, ct);
        return items.ToDictionary(
            i => i.ContractExternalId!,
            i => openings.GetValueOrDefault(i.ContractExternalId!) + topups.GetValueOrDefault(i.ContractExternalId!) - consumedBefore.GetValueOrDefault(i.ContractExternalId!)
                - i.Consumed!.Value,
            StringComparer.Ordinal);
    }

    /// <summary>Saldos de abertura (anteriores à integração) informados no ERP para os contratos do aplicativo.</summary>
    private async Task<Dictionary<string, decimal>> OpeningsAsync(Guid appId, List<string> ids, CancellationToken ct)
    {
        var rows = await db.PartnerAdvanceOpenings.AsNoTracking().Where(o => o.AppId == appId && ids.Contains(o.ContractExternalId))
            .Select(o => new { o.ContractExternalId, o.Amount }).ToListAsync(ct);
        var result = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => ids.Contains(r.ContractExternalId, StringComparer.Ordinal)))
        {
            result[row.ContractExternalId] = row.Amount;
        }

        return result;
    }

    /// <summary>
    /// Saldo inicial dos adiantamentos (decisão do PO na INT-09b, falha fechada): na primeira vez que o contrato traz saldo, ele precisa ser o saldo de abertura informado
    /// no ERP mais as recargas dos lotes antes do mês (<see cref="PartnerClosingAcceptanceRules.OpeningProblem"/>).
    /// </summary>
    private async Task<List<(string ContractExternalId, PartnerClosingReason Problem)>> OpeningProblemsAsync(Guid appId, PartnerAdvancesBody? advances, DateOnly competence,
        CancellationToken ct)
    {
        if (advances?.ByContract is not { Count: > 0 } items)
        {
            return [];
        }

        var ids = items.Select(i => i.ContractExternalId!).Distinct(StringComparer.Ordinal).ToList();
        var accepted = (await (from row in db.PartnerPeriodClosingContracts.AsNoTracking()
                               join closing in db.PartnerPeriodClosings.AsNoTracking() on row.ClosingId equals closing.Id
                               where closing.AppId == appId && closing.Status == PartnerClosingStatus.Accepted && row.AdvancesOpening != null && ids.Contains(row.ContractExternalId)
                               select row.ContractExternalId).Distinct().ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var registered = await OpeningsAsync(appId, ids, ct);
        var before = await settlements.AdvanceTopupsUntilAsync(appId, ids, competence.AddMonths(-1), ct);
        var problems = new List<(string, PartnerClosingReason)>();
        foreach (var item in items)
        {
            var id = item.ContractExternalId!;
            var opening = registered.TryGetValue(id, out var amount) ? amount : (decimal?)null;
            if (PartnerClosingAcceptanceRules.OpeningProblem(item.Opening!.Value, opening, before?.GetValueOrDefault(id) ?? 0m, accepted.Contains(id)) is { } problem)
            {
                problems.Add((id, problem));
            }
        }

        return problems;
    }

    private async Task<Result<PartnerClosingOutcome>> RefuseAsync(ConnectedAppGrant grant, PartnerClosingBody body, DateOnly competence, List<PartnerClosingReason> general,
        Dictionary<string, List<PartnerClosingReason>> perContract, CancellationToken ct)
    {
        var groups = perContract.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new PartnerClosingContractReasons(p.Key, p.Value)).ToList();
        var all = new List<PartnerClosingContractReasons>();
        if (general.Count > 0)
        {
            all.Add(new PartnerClosingContractReasons(null, general));
        }

        all.AddRange(groups);
        if (await db.PartnerClosingRefusals.CountAsync(r => r.AppId == grant.AppId, ct) < MaxRefusalsPerApp)
        {
            db.PartnerClosingRefusals.Add(new PartnerClosingRefusal
            {
                AppId = grant.AppId, ClientId = grant.ClientId, AppName = grant.AppName, ExternalId = body.ExternalId!, Competence = competence, ReceivedAt = clock.GetUtcNow(),
                LineCount = body.Lines!.Count, Reasons = JsonSerializer.Serialize(all, Json),
            });
            await db.SaveChangesAsync(ct);
        }

        var count = groups.Count;
        var message = count > 0
            ? $"Fechamento recusado: {count} contrato(s) com problema{(general.Count > 0 ? " e conferências gerais que não batem" : string.Empty)}. Nada foi gravado como resultado."
            : "Fechamento recusado: as conferências gerais não batem. Nada foi gravado como resultado.";
        return Error.Validation(PartnerClosingRules.ClosingRejectedCode, message) with
        {
            Data = new Dictionary<string, object?> { ["reasons"] = general, ["contracts"] = groups },
        };
    }

    private PartnerPeriodClosing Build(ConnectedAppGrant grant, PartnerClosingBody body, DateOnly competence, string hash, bool ledgerChecked, PartnerMonthCashTotals? cash,
        IReadOnlyDictionary<string, PartnerContractRef> links, Dictionary<PartnerLineKey, ResolvedPartnerLine> resolved, decimal? titlesRevenue)
    {
        var now = clock.GetUtcNow();
        var lines = body.Lines!;
        var sums = PartnerClosingRules.Sum(lines.Select(l => (l.Type!, l.Amount!.Value)));
        var advances = body.Totals!.CustomerAdvances;
        var closing = new PartnerPeriodClosing
        {
            AppId = grant.AppId, ClientId = grant.ClientId, AppName = grant.AppName, ConnectionId = grant.ConnectionId, ExternalId = body.ExternalId!, Competence = competence,
            BodyHash = hash, ReceivedAt = now, UpdatedAt = now, LineCount = lines.Count, ContractCount = lines.Select(l => l.ContractExternalId).Distinct(StringComparer.Ordinal).Count(),
            Revenue = sums.Revenue, TaxDeductions = sums.TaxDeductions, PassThroughCosts = sums.PassThroughCosts, Fees = sums.Fees, Adjustments = sums.Adjustments, Result = sums.Result,
            AdvancesOpening = advances?.Opening, AdvancesTopups = advances?.Topups, AdvancesConsumed = advances?.Consumed, AdvancesClosing = advances?.Closing,
            AdvancesLedgerChecked = ledgerChecked, CashReceived = body.CashCheck?.Received, CashPassedThrough = body.CashCheck?.PassedThrough, CashFees = body.CashCheck?.Fees,
            BatchReceived = cash?.Received, BatchPassedThrough = cash?.PassedThrough, BatchFees = cash?.Fees, TitlesRevenue = titlesRevenue,
        };
        db.PartnerPeriodClosings.Add(closing);

        var advanceOf = (advances?.ByContract ?? []).ToDictionary(a => a.ContractExternalId!, StringComparer.Ordinal);
        var byContract = lines.Select((l, i) => (Line: l, Position: i + 1)).GroupBy(x => x.Line.ContractExternalId!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var id in byContract.Keys.Union(advanceOf.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var link = links[id];
            var own = byContract.GetValueOrDefault(id) ?? [];
            var contractSums = PartnerClosingRules.Sum(own.Select(x => (x.Line.Type!, x.Line.Amount!.Value)));
            var adv = advanceOf.GetValueOrDefault(id);
            db.PartnerPeriodClosingContracts.Add(new PartnerPeriodClosingContract
            {
                ClosingId = closing.Id, ContractExternalId = id, ContractId = link.ContractId, ProjectId = link.ProjectId, ContractNumber = link.Number, LineCount = own.Count,
                Revenue = contractSums.Revenue, TaxDeductions = contractSums.TaxDeductions, PassThroughCosts = contractSums.PassThroughCosts, Fees = contractSums.Fees,
                Adjustments = contractSums.Adjustments, Result = contractSums.Result, AdvancesOpening = adv?.Opening, AdvancesTopups = adv?.Topups, AdvancesConsumed = adv?.Consumed,
                AdvancesClosing = adv?.Closing, AdvancesLedger = ledgerChecked && adv is not null ? adv.Closing : null,
            });
            foreach (var (line, position) in own)
            {
                var target = resolved[new PartnerLineKey(PartnerMapPath.Closing, line.Type!, PartnerClosingRules.CategoryOf(line.Category))];

                db.PartnerPeriodClosingLines.Add(new PartnerPeriodClosingLine
                {
                    ClosingId = closing.Id, Position = position, ContractExternalId = id, ContractId = link.ContractId, LineType = line.Type!, Category = line.Category ?? string.Empty,
                    Amount = line.Amount!.Value, AdjustsCompetence = PartnerClosingRules.ParseCompetence(line.AdjustsCompetence), AccountId = target.AccountId, CostCenterId = target.CostCenterId,
                    Memo = string.IsNullOrWhiteSpace(line.Memo) ? null : line.Memo.Trim(),
                });
            }
        }

        return closing;
    }

    /// <summary>
    /// Fechamento × títulos (INT-08a, plano §5.3): receita própria dos títulos do aplicativo na competência (não cancelados, parte vigente) que o mapa mandou para conta
    /// de resultado, nas categorias das linhas de receita deste fechamento. É a mesma receita entrando duas vezes no DRE (pelo título e pelo fechamento). Null quando o
    /// aplicativo não tem título na competência.
    /// </summary>
    private async Task<decimal?> TitlesRevenueAsync(Guid appId, DateOnly competence, IEnumerable<string> revenueCategories, CancellationToken ct)
    {
        if (!await db.PartnerReceivables.AsNoTracking().AnyAsync(p => p.AppId == appId && p.Competence == competence, ct))
        {
            return null;
        }

        var categories = revenueCategories.Distinct(StringComparer.Ordinal).ToList();
        var rows = await (from p in db.PartnerReceivables.AsNoTracking()
                          join part in db.PartnerReceivableParts.AsNoTracking() on new { p.Id, p.Revision } equals new { Id = part.PartnerReceivableId, part.Revision }
                          join r in db.Receivables.AsNoTracking() on p.ReceivableId equals r.Id
                          join a in db.Accounts.AsNoTracking() on part.AccountId equals a.Id
                          where p.AppId == appId && p.Competence == competence && r.Status != ReceivableStatus.Cancelled && part.Nature == PartnerReceivablePart.OwnRevenue
                              && a.DreGroup != DreGroup.OutsideDre
                          select new { p.Category, part.Amount }).ToListAsync(ct);
        return rows.Where(x => categories.Contains(x.Category ?? string.Empty, StringComparer.Ordinal)).Sum(x => x.Amount);
    }

    /// <summary>Chaves de trava do fechamento: só as dos contratos que existem para o aplicativo (revisão de segurança: externalId inventado não ocupa trava).</summary>
    public static IReadOnlyList<string> LockKeys(Guid appId, IReadOnlyDictionary<string, PartnerContractRef> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        return known.Keys.Select(id => PartnerContractLocks.KeyOf(appId, id)).ToList();
    }

    private static void Add(Dictionary<string, List<PartnerClosingReason>> perContract, string id, PartnerClosingReason reason)
    {
        if (!perContract.TryGetValue(id, out var list))
        {
            perContract[id] = list = [];
        }

        list.Add(reason);
    }

    /// <summary>O fechamento que este aplicativo enviou com o <c>externalId</c>; outro aplicativo, ou inexistente, devolve null (404 igual).</summary>
    public async Task<PartnerClosingView?> FindAsync(string externalId, CancellationToken cancellationToken = default)
    {
        if (app.Current?.AppId is not { } appId || PartnerCodes.Validate(externalId, "externalId", PartnerPeriodClosing.MaxExternalIdLength) is not null)
        {
            return null;
        }

        var closing = await db.PartnerPeriodClosings.AsNoTracking().FirstOrDefaultAsync(c => c.AppId == appId && c.ExternalId == externalId, cancellationToken);
        return closing is null ? null : await ViewAsync(closing, cancellationToken);
    }

    public async Task<PartnerClosingView?> FindByIdAsync(Guid closingId, CancellationToken cancellationToken = default)
    {
        if (app.Current?.AppId is not { } appId)
        {
            return null;
        }

        var closing = await db.PartnerPeriodClosings.AsNoTracking().FirstOrDefaultAsync(c => c.AppId == appId && c.Id == closingId, cancellationToken);
        return closing is null ? null : await ViewAsync(closing, cancellationToken);
    }

    private async Task<PartnerClosingView> ViewAsync(PartnerPeriodClosing closing, CancellationToken ct)
    {
        var rows = await db.PartnerPeriodClosingContracts.AsNoTracking().Where(c => c.ClosingId == closing.Id).OrderBy(c => c.ContractExternalId).ToListAsync(ct);
        return new PartnerClosingView(
            closing.ExternalId, PartnerClosingRules.FormatCompetence(closing.Competence), StatusCode(closing.Status), closing.ReceivedAt,
            new PartnerClosingTotalsView(ByType(closing.Revenue, closing.TaxDeductions, closing.PassThroughCosts, closing.Fees, closing.Adjustments), closing.ContractCount, closing.LineCount,
                closing.Result),
            Advances(closing), Cash(closing),
            rows.Select(r => new PartnerClosingContractView(r.ContractExternalId, r.ContractNumber, ByType(r.Revenue, r.TaxDeductions, r.PassThroughCosts, r.Fees, r.Adjustments), r.Result,
                r.LineCount)).ToList(),
            Warnings(closing));
    }

    public static string StatusCode(PartnerClosingStatus status) => status switch
    {
        PartnerClosingStatus.Accepted => "accepted",
        PartnerClosingStatus.Rejected => "rejected",
        _ => "awaiting_acceptance",
    };

    private static Dictionary<string, decimal> ByType(decimal revenue, decimal deductions, decimal costs, decimal fees, decimal adjustments) => new(StringComparer.Ordinal)
    {
        [PartnerClosingRules.Revenue] = revenue,
        [PartnerClosingRules.TaxDeduction] = deductions,
        [PartnerClosingRules.PassThroughCost] = costs,
        [PartnerClosingRules.Fee] = fees,
        [PartnerClosingRules.Adjustment] = adjustments,
    };

    private static PartnerAdvancesView? Advances(PartnerPeriodClosing c) =>
        c.AdvancesOpening is { } opening ? new PartnerAdvancesView(opening, c.AdvancesTopups ?? 0, c.AdvancesConsumed ?? 0, c.AdvancesClosing ?? 0, c.AdvancesLedgerChecked) : null;

    private static PartnerCashCheckView? Cash(PartnerPeriodClosing c) =>
        c.CashReceived is { } received ? new PartnerCashCheckView(received, c.CashPassedThrough ?? 0, c.CashFees ?? 0, c.BatchReceived, c.BatchPassedThrough, c.BatchFees) : null;

    /// <summary>
    /// Avisos sem recusa (CA 6): a diferença entre o caixa informado e a soma dos lotes do mês ("Em trânsito: R$ X") e as conferências que ainda não tinham lotes.
    /// </summary>
    public static IReadOnlyList<PartnerClosingWarning> Warnings(PartnerPeriodClosing closing)
    {
        ArgumentNullException.ThrowIfNull(closing);
        var warnings = new List<PartnerClosingWarning>();
        if (closing.CashReceived is { } received)
        {
            if (closing.BatchReceived is { } batchReceived)
            {
                AddDifference(warnings, "cash_in_transit", "Em trânsito", received - batchReceived);
                AddDifference(warnings, "cash_passed_through_difference", "Diferença nos repasses", (closing.CashPassedThrough ?? 0) - (closing.BatchPassedThrough ?? 0));
                AddDifference(warnings, "cash_fees_difference", "Diferença nas taxas", (closing.CashFees ?? 0) - (closing.BatchFees ?? 0));
            }
            else
            {
                warnings.Add(new PartnerClosingWarning("cash_check_unavailable", "Sem lotes de liquidação para conferir o caixa do mês."));
            }
        }

        if (closing.AdvancesOpening is not null && !closing.AdvancesLedgerChecked)
        {
            warnings.Add(new PartnerClosingWarning("advances_ledger_unavailable", "Sem lotes de liquidação para conferir o saldo de adiantamentos: a conta do aplicativo fechou."));
        }

        return warnings;
    }

    private static void AddDifference(List<PartnerClosingWarning> warnings, string code, string label, decimal amount)
    {
        if (amount != 0)
        {
            warnings.Add(new PartnerClosingWarning(code, $"{label}: {amount.ToString("C", PtBr)}", amount));
        }
    }

    public Task<bool> HasPendingClosingAsync(Guid contractId, CancellationToken cancellationToken = default) =>
        (from row in db.PartnerPeriodClosingContracts
         join closing in db.PartnerPeriodClosings on row.ClosingId equals closing.Id
         where row.ContractId == contractId && closing.Status == PartnerClosingStatus.AwaitingAcceptance
         select row.Id).AnyAsync(cancellationToken);

    /// <summary>
    /// Resultado do contrato pelos fechamentos aceitos (INT-09b CA 6 e 7): os lançamentos de resultado do contrato somados por fechamento e tipo, com as competências
    /// corrigidas pelos ajustes. Só lê os lançamentos (o que entrou no DRE); o consumo do adiantamento não é resultado e fica fora.
    /// </summary>
    public async Task<IReadOnlyList<ContractClosingResult>> ContractResultsAsync(Guid contractId, CancellationToken cancellationToken = default)
    {
        var rows = await (from entry in db.PartnerClosingEntries.AsNoTracking()
                          join closing in db.PartnerPeriodClosings.AsNoTracking() on entry.ClosingId equals closing.Id
                          where entry.ContractId == contractId && entry.Kind == PartnerClosingEntryKind.Result
                          select new { entry.ClosingId, closing.Competence, closing.AppName, entry.LineType, entry.Amount, entry.AdjustsCompetence }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => (r.ClosingId, r.Competence, r.AppName)).OrderByDescending(g => g.Key.Competence).Take(60).Select(g =>
        {
            // O lançamento guarda o efeito no resultado; a tela mostra receita, deduções, repasses e taxas como valores positivos, igual ao fechamento.
            decimal Of(string type) => g.Where(r => r.LineType == type).Sum(r => r.Amount);
            return new ContractClosingResult(g.Key.ClosingId, PartnerClosingRules.FormatCompetence(g.Key.Competence), g.Key.AppName, Of(PartnerClosingRules.Revenue),
                -Of(PartnerClosingRules.TaxDeduction), -Of(PartnerClosingRules.PassThroughCost), -Of(PartnerClosingRules.Fee), Of(PartnerClosingRules.Adjustment), g.Sum(r => r.Amount),
                g.Where(r => r.AdjustsCompetence != null).Select(r => PartnerClosingRules.FormatCompetence(r.AdjustsCompetence!.Value)).Distinct().Order(StringComparer.Ordinal).ToList());
        }).ToList();
    }

    // ---------- tela (Financeiro → Fechamentos do aplicativo) ----------

    /// <summary>Lista (CA 7): os fechamentos mais recentes por competência e as tentativas recusadas, de um aplicativo ou de todos.</summary>
    public async Task<PartnerClosingsPage> ListAsync(string? clientId, CancellationToken cancellationToken = default)
    {
        var closings = db.PartnerPeriodClosings.AsNoTracking();
        var refusals = db.PartnerClosingRefusals.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            closings = closings.Where(c => c.ClientId == clientId);
            refusals = refusals.Where(r => r.ClientId == clientId);
        }

        var rows = await closings.OrderByDescending(c => c.Competence).ThenByDescending(c => c.ReceivedAt).Take(200).ToListAsync(cancellationToken);
        var refused = await refusals.OrderByDescending(r => r.ReceivedAt).Take(50).ToListAsync(cancellationToken);
        // Aplicativos do filtro: agrupados no banco (uma linha por aplicativo em cada tabela, com o nome mais recente), nunca a tabela inteira na memória.
        var fromClosings = await db.PartnerPeriodClosings.AsNoTracking().GroupBy(c => c.ClientId)
            .Select(g => g.OrderByDescending(c => c.ReceivedAt).Select(c => new { c.ClientId, c.AppName, c.ReceivedAt }).First()).ToListAsync(cancellationToken);
        var fromRefusals = await db.PartnerClosingRefusals.AsNoTracking().GroupBy(r => r.ClientId)
            .Select(g => g.OrderByDescending(r => r.ReceivedAt).Select(r => new { r.ClientId, r.AppName, r.ReceivedAt }).First()).ToListAsync(cancellationToken);
        var apps = fromClosings.Concat(fromRefusals).GroupBy(a => a.ClientId)
            .Select(g => new PartnerClosingAppOption(g.Key, g.OrderByDescending(a => a.ReceivedAt).First().AppName)).OrderBy(a => a.Name, StringComparer.CurrentCulture).ToList();
        return new PartnerClosingsPage(rows.Select(Summary).ToList(), refused.Select(Refusal).ToList(), apps, await decisions.AutoAcceptEnabledAsync(cancellationToken));
    }

    public async Task<Result<PartnerClosingDetail>> DetailAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var closing = await db.PartnerPeriodClosings.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (closing is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Fechamento não encontrado.");
        }

        var rows = await db.PartnerPeriodClosingContracts.AsNoTracking().Where(c => c.ClosingId == id).OrderBy(c => c.ContractNumber).ToListAsync(cancellationToken);
        var lines = await db.PartnerPeriodClosingLines.AsNoTracking().Where(l => l.ClosingId == id).OrderBy(l => l.Position).ToListAsync(cancellationToken);
        var accountIds = lines.Select(l => l.AccountId).Distinct().ToList();
        var centerIds = lines.Where(l => l.CostCenterId != null).Select(l => l.CostCenterId!.Value).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().IgnoreQueryFilters().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => (a.Code, a.Name), cancellationToken);
        var centers = await db.CostCenters.AsNoTracking().IgnoreQueryFilters().Where(c => centerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var linesOf = lines.ToLookup(l => l.ContractExternalId, StringComparer.Ordinal);
        var contractsDetail = rows.Select(r => new PartnerClosingContractDetail(
            r.ContractExternalId, r.ContractId, r.ProjectId, r.ContractNumber, r.LineCount, r.Revenue, r.TaxDeductions, r.PassThroughCosts, r.Fees, r.Adjustments, r.Result,
            r.AdvancesOpening, r.AdvancesTopups, r.AdvancesConsumed, r.AdvancesClosing, r.AdvancesLedger,
            linesOf[r.ContractExternalId].Select(l => new PartnerClosingLineView(
                l.Position, l.LineType, l.Category.Length == 0 ? null : l.Category, l.Amount, l.AdjustsCompetence is { } adj ? PartnerClosingRules.FormatCompetence(adj) : null,
                accounts.TryGetValue(l.AccountId, out var account) ? account.Code : string.Empty, accounts.TryGetValue(l.AccountId, out var named) ? named.Name : "Conta removida",
                l.CostCenterId is { } center && centers.TryGetValue(center, out var centerName) ? centerName : null, l.Memo)).ToList())).ToList();
        return new PartnerClosingDetail(Summary(closing), Checks(closing), Advances(closing), Cash(closing), Warnings(closing), contractsDetail,
            await DecisionAsync(closing, cancellationToken), await InactiveAsync(closing, rows, cancellationToken));
    }

    /// <summary>Quem decidiu, quando e quantos lançamentos entraram (INT-09b); null enquanto aguarda aceite.</summary>
    private async Task<PartnerClosingDecisionView?> DecisionAsync(PartnerPeriodClosing closing, CancellationToken ct)
    {
        if (closing.DecidedAt is not { } at)
        {
            return null;
        }

        var name = closing.DecidedBy is { } by ? await users.DisplayNameAsync(by, ct) : null;
        var entries = await db.PartnerClosingEntries.AsNoTracking().CountAsync(e => e.ClosingId == closing.Id, ct);
        return new PartnerClosingDecisionView(at, name, closing.AutoAccepted, closing.RejectionReason, closing.InactiveContractsConfirmed, entries);
    }

    /// <summary>Contratos que não estão mais ativos agora (só aguardando aceite): a tela avisa antes de aceitar (decisão da INT-09b).</summary>
    private async Task<IReadOnlyList<PartnerClosingInactiveContract>?> InactiveAsync(PartnerPeriodClosing closing, List<PartnerPeriodClosingContract> rows, CancellationToken ct)
    {
        if (closing.Status != PartnerClosingStatus.AwaitingAcceptance || rows.Count == 0)
        {
            return null;
        }

        var links = await contracts.FindAsync(closing.AppId, rows.Select(r => r.ContractExternalId).Distinct(StringComparer.Ordinal).ToList(), ct);
        return PartnerClosingAcceptanceRules.InactiveContracts(rows, links, closing.Competence);
    }

    /// <summary>As conferências do plano §5.3, como ficaram na chegada (CA 7).</summary>
    public static IReadOnlyList<PartnerClosingCheck> Checks(PartnerPeriodClosing closing)
    {
        ArgumentNullException.ThrowIfNull(closing);
        var checks = new List<PartnerClosingCheck>
        {
            new("totals", "Soma por tipo e totais", PartnerClosingCheckState.Ok, "A soma das linhas por tipo, o número de linhas e de contratos e o resultado batem com os totais."),
            new("contracts", "Contratos", PartnerClosingCheckState.Ok, "Todos os contratos existem e estão ativos na competência."),
            new("account_map", "Mapa de contas", PartnerClosingCheckState.Ok, "Toda linha tem conta e centro de custo no mapa do aplicativo."),
        };
        checks.Add(closing.AdvancesOpening is null
            ? new("advances", "Adiantamentos", PartnerClosingCheckState.NotSent, "O aplicativo não enviou saldo de adiantamentos.")
            : closing.AdvancesLedgerChecked
                ? new("advances", "Adiantamentos", PartnerClosingCheckState.Ok, "O saldo fecha (inicial + recargas − consumo) e bate com o acumulado dos lotes.")
                : new("advances", "Adiantamentos", PartnerClosingCheckState.Unavailable, "O saldo fecha (inicial + recargas − consumo). Sem lotes de liquidação para comparar."));
        var cashWarnings = Warnings(closing).Where(w => w.Code.StartsWith("cash_", StringComparison.Ordinal) && w.Code != "cash_check_unavailable").ToList();
        checks.Add(closing.CashReceived is null
            ? new("cash", "Fechamento × lotes", PartnerClosingCheckState.NotSent, "O aplicativo não enviou a conferência de caixa (cashCheck).")
            : closing.BatchReceived is null
                ? new("cash", "Fechamento × lotes", PartnerClosingCheckState.Unavailable, "Sem lotes de liquidação para conferir o caixa do mês.")
                : cashWarnings.Count > 0
                    ? new("cash", "Fechamento × lotes", PartnerClosingCheckState.Warning, string.Join(" · ", cashWarnings.Select(w => w.Message)) + ". Não recusa: caixa e competência têm datas diferentes.")
                    : new("cash", "Fechamento × lotes", PartnerClosingCheckState.Ok, "O caixa informado bate com a soma dos lotes do mês."));
        // INT-08a: receita dos títulos do mês nas mesmas categorias do fechamento (conta em dobro). Aviso, não recusa: o mapa decide onde cada caminho lança.
        checks.Add(closing.TitlesRevenue switch
        {
            null => new("receivables", "Fechamento × títulos", PartnerClosingCheckState.Unavailable, "O aplicativo não enviou títulos a receber nesta competência."),
            0m => new("receivables", "Fechamento × títulos", PartnerClosingCheckState.Ok, "Nenhum título da competência foi para conta de receita nas categorias de receita do fechamento."),
            { } amount => new("receivables", "Fechamento × títulos", PartnerClosingCheckState.Warning,
                $"{amount.ToString("C2", PtBr)} em títulos da competência foram para conta de receita nas mesmas categorias do fechamento: a receita pode estar contada duas vezes. Confira o mapa de contas do aplicativo."),
        });
        return checks;
    }

    private static PartnerClosingSummary Summary(PartnerPeriodClosing c) => new(
        c.Id, c.ClientId, c.AppName, c.ExternalId, PartnerClosingRules.FormatCompetence(c.Competence), c.Status, c.ReceivedAt, c.LineCount, c.ContractCount, c.Revenue, c.TaxDeductions,
        c.PassThroughCosts, c.Fees, c.Adjustments, c.Result, Warnings(c).Count, c.AutoAccepted);

    private static PartnerClosingRefusalView Refusal(PartnerClosingRefusal r) => new(
        r.Id, r.ClientId, r.AppName, r.ExternalId, PartnerClosingRules.FormatCompetence(r.Competence), r.ReceivedAt, r.LineCount,
        JsonSerializer.Deserialize<List<PartnerClosingContractReasons>>(r.Reasons, Json) ?? []);
}
