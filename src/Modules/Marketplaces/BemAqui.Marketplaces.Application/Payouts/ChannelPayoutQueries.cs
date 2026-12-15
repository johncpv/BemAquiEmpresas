using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Payouts;

/// <summary>Uma conta do canal na tela Repasses (CA 3): pronta para conferir ou o aviso com o link para o parâmetro.</summary>
/// <remarks>
/// MKT-01h CA 20: <c>ChannelName</c> e <c>ReportPageUrl</c> montam "Relatório não reconhecido: baixe de novo no {canal} (abre em outra aba)"; <c>ReportGenerating</c>
/// mostra "O relatório ainda está sendo gerado pelo canal" enquanto a leitura pelo acesso da conta espera o canal.
/// </remarks>
public sealed record PayoutAccountState(Guid AccountId, string Name, string Channel, bool Ready, string? NotReadyMessage, bool ReadsByApi, bool AcceptsFile,
    string? ChannelName = null, string? ReportPageUrl = null, bool ReportGenerating = false);

/// <summary>Cabeçalho da tela: com nenhuma conta pronta, só a aba Previsão aparece (CA 3).</summary>
public sealed record PayoutOverviewDto(IReadOnlyList<PayoutAccountState> Accounts, bool FinanceReleased, bool AnyReady, bool CanImport, long MaxFileBytes);

/// <summary>Uma semana (segunda a domingo, pela data do repasse) de uma conta (CA 13). <c>ConfirmedPercent</c> é o "% já confirmado pelo repasse".</summary>
public sealed record PayoutWeekRow(DateOnly WeekStart, DateOnly WeekEnd, Guid AccountId, string AccountName, decimal Expected, decimal Released, decimal Difference,
    int Payouts, int NoDifference, int? ConfirmedPercent);

/// <summary>Um repasse na lista (CA 7, 13 e 15). <c>UploadedByName</c> é o selo "arquivo enviado por {pessoa}" (só quando a origem é arquivo).</summary>
public sealed record PayoutListRow(Guid Id, string Number, Guid AccountId, string AccountName, DateOnly PeriodFrom, DateOnly PeriodTo, string Source, string? UploadedByName,
    decimal Expected, decimal Released, decimal Difference, string Situation, int Lines, int LateMovements, DateTimeOffset ImportedAt, uint Version);

public sealed record PayoutListPage(IReadOnlyList<PayoutListRow> Items, int Page, int PageSize, int Total);

/// <summary>Uma liberação no detalhe (termo do canal só aqui).</summary>
public sealed record PayoutReleaseRow(string ExternalRef, string Kind, string KindLabel, string? FeeKind, string? FeeKindLabel, decimal Gross, decimal Fee, decimal Net,
    DateOnly ReleasedOn);

/// <summary>Um pedido no detalhe: esperado × repassado × diferença, a decisão do casamento e o texto da diferença (com sinal; nunca só cor).</summary>
public sealed record PayoutOrderRow(Guid? ChannelOrderId, string ExternalOrderId, decimal? Expected, decimal Released, decimal? Difference, string Match, string? DifferenceText,
    IReadOnlyList<PayoutReleaseRow> Releases);

/// <summary>Bloco Despesas (CA 14): tipo → conta de "Onde lançar cada tarifa" → valor. Sem conta, <c>LedgerAccountName</c> nulo e a tela pede a escolha.</summary>
public sealed record PayoutExpenseRow(string FeeKind, string Label, string? LedgerAccountName, decimal Amount);

public sealed record PayoutDetailDto(
    Guid Id,
    string Number,
    Guid AccountId,
    string AccountName,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    string Source,
    string? UploadedByName,
    bool RequiresStatement,
    string Situation,
    decimal Expected,
    decimal Released,
    decimal Difference,
    decimal TotalIn,
    decimal TotalOut,
    decimal TotalNet,
    decimal TolerancePerOrder,
    IReadOnlyList<PayoutOrderRow> Orders,
    IReadOnlyList<PayoutReleaseRow> WithoutOrder,
    IReadOnlyList<PayoutExpenseRow>? Expenses,
    PayoutStatementLine? StatementLine,
    bool StatementSearched,
    Guid? FileAttachmentId,
    DateTimeOffset? AttachmentPurgedAt,
    int LateMovements,
    DateTimeOffset ImportedAt,
    DateTimeOffset? ConfirmedAt,
    uint Version,
    string? ConfirmedByName,
    bool SelfConfirmed,
    DateTimeOffset? UndoneAt,
    string? UndoReason,
    bool CanApprove);

/// <summary>Uma data da Previsão (CA 3): os títulos contra o canal ainda em aberto que o canal deve repassar naquele dia.</summary>
public sealed record PayoutForecastRow(DateOnly Date, Guid AccountId, string AccountName, int Orders, decimal Net, bool ToConfirm);

/// <summary>Pedido de leitura da conta pelo sistema: quantos dias foram enfileirados.</summary>
public sealed record PayoutImportRequestedDto(int Days);

/// <summary>"Onde o dinheiro cai" e "Tolerância por pedido" da conta (CA 10). As contas financeiras só saem para quem vê o Financeiro.</summary>
public sealed record PayoutSettingsDto(Guid AccountId, Guid? ReceivingAccountId, string? ReceivingAccountName, decimal TolerancePerOrder, decimal MaxTolerancePerOrder,
    int RetentionDays, IReadOnlyList<PayoutAccountOption> Accounts, bool FinanceReleased, bool CanEdit, uint Version);

public sealed record PayoutSettingsInput(Guid? ReceivingAccountId, decimal TolerancePerOrder, uint Version);

/// <summary>
/// Leitura da tela Repasses (MKT-00m1 CA 3, 13, 14 e 19). <b>Só leitura</b>; ids de conta e de repasse vêm da rota e são procurados no banco do tenant (outro tenant ou
/// inexistente, 404). Nada do comprador sai daqui: o detalhe mostra o id do pedido no canal, nunca nome ou documento; o anexo bruto só aparece (como id, para baixar
/// pela rota do anexo, que audita) para quem tem <c>marketplaces.view_buyer_data</c>. O bloco Despesas e a linha do extrato só para quem vê o Financeiro.
/// </summary>
public sealed class ChannelPayoutQueries(
    IMarketplacesDb db,
    IChannelPayoutReads finance,
    IChartOfAccounts chart,
    IPermissionChecker permissions,
    IUserDirectory users,
    ConnectorResolver connectors,
    PayoutFileReader reader,
    ChannelPayoutImporter importer,
    SyncQueueService queue,
    TenantContextHolder tenant,
    TimeProvider clock,
    IOptions<PayoutOptions> options)
{
    /// <summary>Semanas mostradas por padrão (e teto do período pedido).</summary>
    public const int DefaultWeeks = 12;
    public const int MaxWeeks = 53;
    public const int ForecastMaxDays = 92;
    public const int ImportNowDays = 7;

    private bool FinanceReleased => tenant.Resolved?.IsReleased(ChannelPayoutImporter.FinanceModule) == true;

    public async Task<PayoutOverviewDto> OverviewAsync(CancellationToken cancellationToken = default)
    {
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.Status != ChannelAccountStatus.Disconnected).ToListAsync(cancellationToken);
        var ids = accounts.Select(a => a.Id).ToList();
        var generating = await db.HealthEvents.AsNoTracking()
            .Where(h => ids.Contains(h.AccountId) && h.Kind == ImportPayoutsExecutor.GeneratingKind && h.ResolvedAt == null).Select(h => h.AccountId).Distinct().ToListAsync(cancellationToken);
        // MKT-01h (revisão M2): enviar o arquivo exige também a ação de aprovar dos repasses (o arquivo já aplica as tarifas finais nos pedidos).
        var canSendFile = await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken);
        var states = accounts.Where(a => connectors.IsChannelReleased(a.Channel)).OrderBy(a => a.DisplayName, StringComparer.CurrentCulture).Select(a =>
        {
            var notReady = importer.Readiness(a);
            return new PayoutAccountState(a.Id, a.DisplayName, a.Channel, notReady is null, notReady?.Message, reader.ReadsByApi(a.Channel), canSendFile && reader.AcceptsFile(a.Channel),
                reader.ChannelName(a.Channel), reader.ReportPageUrl(a.Channel), generating.Contains(a.Id));
        }).ToList();
        var canImport = await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken);
        return new PayoutOverviewDto(states, FinanceReleased, states.Any(s => s.Ready), canImport, options.Value.MaxFileBytes);
    }

    public async Task<Result<IReadOnlyList<PayoutWeekRow>>> WeeksAsync(DateOnly? from, DateOnly? to, Guid? accountId, CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var end = PayoutMatcher.WeekStart(to ?? today).AddDays(6);
        var start = PayoutMatcher.WeekStart(from ?? end.AddDays(-7 * DefaultWeeks + 1));
        if (start > end || end.DayNumber - start.DayNumber > 7 * MaxWeeks)
        {
            return PeriodError();
        }

        var imports = await (await ImportsQueryAsync(accountId, cancellationToken)).Where(i => i.PeriodTo >= start && i.PeriodTo <= end).ToListAsync(cancellationToken);
        var figures = await FiguresAsync(imports, cancellationToken);
        var names = await AccountNamesAsync(cancellationToken);
        var coverage = await CoverageAsync(start, end, accountId, cancellationToken);
        IReadOnlyList<PayoutWeekRow> rows = imports.GroupBy(i => (Week: PayoutMatcher.WeekStart(i.PeriodTo), i.AccountId)).OrderByDescending(g => g.Key.Week)
            .ThenBy(g => names.GetValueOrDefault(g.Key.AccountId), StringComparer.CurrentCulture).Select(g =>
            {
                var list = g.Select(i => figures[i.Id]).ToList();
                return new PayoutWeekRow(g.Key.Week, g.Key.Week.AddDays(6), g.Key.AccountId, names.GetValueOrDefault(g.Key.AccountId) ?? string.Empty,
                    list.Sum(f => f.Expected), list.Sum(f => f.Released), list.Sum(f => f.Difference), list.Count,
                    list.Count(f => f.Situation is PayoutSituation.NoDifference or PayoutSituation.Confirmed), coverage.GetValueOrDefault(g.Key));
            }).ToList();
        return Result.Success(rows);
    }

    public async Task<Result<PayoutListPage>> ListAsync(Guid? accountId, DateOnly? weekStart, string? situation, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        PayoutSituation? wanted = null;
        if (!string.IsNullOrEmpty(situation))
        {
            if (!Enum.TryParse<PayoutSituation>(situation, ignoreCase: false, out var parsed) || !Enum.IsDefined(parsed))
            {
                return Error.Validation(Error.Codes.Validation, "Situação inválida.", new Dictionary<string, string[]> { ["situation"] = ["Situação inválida."] });
            }

            wanted = parsed;
        }

        var query = await ImportsQueryAsync(accountId, cancellationToken);
        if (weekStart is { } week)
        {
            var monday = PayoutMatcher.WeekStart(week);
            query = query.Where(i => i.PeriodTo >= monday && i.PeriodTo <= monday.AddDays(6));
        }

        // A situação depende das liberações: filtra em memória sobre o período pedido, com o teto do período.
        var imports = await query.OrderByDescending(i => i.PeriodTo).ThenByDescending(i => i.Number).Take(PayoutListLimit).ToListAsync(cancellationToken);
        var figures = await FiguresAsync(imports, cancellationToken);
        var filtered = imports.Where(i => wanted is null || figures[i.Id].Situation == wanted).ToList();
        var pageItems = filtered.Skip((page.Page - 1) * page.PageSize).Take(page.PageSize).ToList();
        var names = await AccountNamesAsync(cancellationToken);
        var uploaders = await UploaderNamesAsync(pageItems, cancellationToken);
        var rows = pageItems.Select(i =>
        {
            var f = figures[i.Id];
            return new PayoutListRow(i.Id, i.Number, i.AccountId, names.GetValueOrDefault(i.AccountId) ?? string.Empty, i.PeriodFrom, i.PeriodTo, i.Source.ToString(),
                Uploader(i, uploaders), f.Expected, f.Released, f.Difference, f.Situation.ToString(), i.Lines, i.LateMovements, i.ImportedAt, i.Version);
        }).ToList();
        return new PayoutListPage(rows, page.Page, page.PageSize, filtered.Count);
    }

    /// <summary>Teto de repasses lidos por consulta da lista (um por dia e conta: mais de um ano de uma conta).</summary>
    public const int PayoutListLimit = 2000;

    public async Task<Result<PayoutDetailDto>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var import = await db.PayoutImports.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, cancellationToken);
        var account = import is null ? null : await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == import.AccountId, cancellationToken);
        if (import is null || account is null || !connectors.IsChannelReleased(account.Channel))
        {
            return NotFound();
        }

        var releases = await db.PayoutReleases.AsNoTracking().Where(r => r.ImportId == id).OrderBy(r => r.ReleasedOn).ThenBy(r => r.ExternalRef).ToListAsync(cancellationToken);
        var figures = Figures(import, releases);
        var orders = releases.Where(r => r.Match != PayoutMatch.NoOrder && r.ChannelOrderExternalId is not null).GroupBy(r => r.ChannelOrderExternalId!).Select(g =>
        {
            var first = g.First();
            var released = g.Sum(r => r.NetAmount);
            return new PayoutOrderRow(first.ChannelOrderId, g.Key, first.ExpectedNet, released, first.Difference, first.Match.ToString(),
                first.Difference is { } d ? Explain(first.Match, d) : null, g.Select(Row).ToList());
        }).OrderByDescending(o => o.Difference is { } d ? Math.Abs(d) : 0m).ThenBy(o => o.ExternalOrderId, StringComparer.Ordinal).ToList();
        var withoutOrder = releases.Where(r => r.Match == PayoutMatch.NoOrder).Select(Row).ToList();

        var seesFinance = FinanceReleased && await permissions.HasPermissionAsync("finance", "view", cancellationToken);
        IReadOnlyList<PayoutExpenseRow>? expenses = null;
        PayoutStatementLine? line = null;
        if (seesFinance)
        {
            expenses = await ExpensesAsync(import.AccountId, releases, cancellationToken);
            if (account.ReceivingAccountId is { } bank && figures.Withdrawn > 0)
            {
                line = await finance.StatementLineAsync(bank, import.PeriodTo, import.PeriodTo.AddDays(options.Value.StatementSearchDays), figures.Withdrawn, cancellationToken);
            }
        }

        var seesFile = import.FileAttachmentId is not null && import.AttachmentPurgedAt is null && await permissions.HasPermissionAsync("marketplaces", "view_buyer_data", cancellationToken);
        var uploader = import.UploadedBy is { } by ? await users.DisplayNameAsync(by, cancellationToken) : null;
        return new PayoutDetailDto(import.Id, import.Number, import.AccountId, account.DisplayName, import.PeriodFrom, import.PeriodTo, import.Source.ToString(),
            import.Source == PayoutSource.File ? uploader ?? UnknownUploader : null, import.RequiresStatement, figures.Situation.ToString(), figures.Expected, figures.Released,
            figures.Difference, import.TotalIn, import.TotalOut, import.TotalNet, import.TolerancePerOrder, orders, withoutOrder, expenses, line,
            seesFinance && account.ReceivingAccountId is not null && figures.Withdrawn > 0, seesFile ? import.FileAttachmentId : null, import.AttachmentPurgedAt,
            import.LateMovements, import.ImportedAt, import.ConfirmedAt, import.Version, import.ConfirmedBy is { } confirmer ? await users.DisplayNameAsync(confirmer, cancellationToken) ?? UnknownUploader : null,
            import.SelfConfirmed, import.UndoneAt, import.UndoReason, FinanceReleased && await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken));
    }

    /// <summary>Selo do arquivo enviado por pessoa cujo usuário não existe mais (nunca some: o selo não é retirado).</summary>
    public const string UnknownUploader = "usuário removido";

    public async Task<Result<IReadOnlyList<PayoutForecastRow>>> ForecastAsync(DateOnly? from, DateOnly? to, Guid? accountId, CancellationToken cancellationToken = default)
    {
        var today = BusinessTime.Today(clock);
        var start = from ?? today;
        var end = to ?? start.AddDays(30);
        if (start > end || end.DayNumber - start.DayNumber > ForecastMaxDays)
        {
            return PeriodError();
        }

        var accounts = await ReleasedAccountIdsAsync(accountId, cancellationToken);
        var orders = await db.ChannelOrders.AsNoTracking()
            .Where(o => accounts.Contains(o.AccountId) && o.ReceivableId != null && o.ExpectedPayoutDate != null && o.ExpectedPayoutDate >= start && o.ExpectedPayoutDate <= end)
            .Select(o => new { o.AccountId, o.ReceivableId, Date = o.ExpectedPayoutDate!.Value, o.PayoutDateToConfirm }).ToListAsync(cancellationToken);
        var receivables = FinanceReleased && orders.Count > 0 ? await finance.ReceivablesAsync(orders.Select(o => o.ReceivableId!.Value).ToList(), cancellationToken)
            : new Dictionary<Guid, ChannelReceivableState>();
        var names = await AccountNamesAsync(cancellationToken);
        IReadOnlyList<PayoutForecastRow> rows = orders.Where(o => receivables.TryGetValue(o.ReceivableId!.Value, out var r) && !r.Settled && r.Balance > 0)
            .GroupBy(o => (o.Date, o.AccountId)).OrderBy(g => g.Key.Date).ThenBy(g => names.GetValueOrDefault(g.Key.AccountId), StringComparer.CurrentCulture)
            .Select(g => new PayoutForecastRow(g.Key.Date, g.Key.AccountId, names.GetValueOrDefault(g.Key.AccountId) ?? string.Empty, g.Count(),
                g.Sum(o => receivables[o.ReceivableId!.Value].Balance), g.Any(o => o.PayoutDateToConfirm))).ToList();
        return Result.Success(rows);
    }

    /// <summary>"Ler os repasses agora" (CA 4): enfileira a leitura dos últimos dias; quem chama o canal é a fila, no ritmo dela. Repasse igual não muda nada.</summary>
    public async Task<Result<PayoutImportRequestedDto>> ImportNowAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (importer.Readiness(account) is { } notReady)
        {
            return notReady;
        }

        if (account.Status != ChannelAccountStatus.Connected || !reader.ReadsByApi(account.Channel))
        {
            return Error.Conflict("payout_api_unavailable", "Este canal não deixa ler os repasses agora. Envie o arquivo do canal pelo computador.");
        }

        var today = BusinessTime.Today(clock);
        for (var day = 1; day <= ImportNowDays; day++)
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, PayoutSyncKinds.Import, PayoutSyncKinds.Key(today.AddDays(-day)), SyncRequestOrigin.Manual),
                cancellationToken);
            if (queued.IsFailure)
            {
                return queued.Error!;
            }
        }

        await queue.RunNowAsync(accountId, cancellationToken);
        return new PayoutImportRequestedDto(ImportNowDays);
    }

    public async Task<Result<PayoutSettingsDto>> SettingsAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var canEdit = FinanceReleased && await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken)
            && await permissions.HasPermissionAsync("finance", "edit", cancellationToken);
        var seesFinance = FinanceReleased && (canEdit || await permissions.HasPermissionAsync("finance", "view", cancellationToken));
        var accounts = seesFinance ? await finance.AccountsAsync(cancellationToken) : [];
        string? current = null;
        if (seesFinance && account.ReceivingAccountId is { } chosen)
        {
            current = accounts.FirstOrDefault(a => a.Id == chosen)?.Name ?? (await finance.FindAccountAsync(chosen, cancellationToken))?.Name;
        }

        var retention = (await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? ChannelOrderSettings.Default()).BuyerDataRetentionDays;
        return new PayoutSettingsDto(account.Id, account.ReceivingAccountId, current, account.PayoutTolerancePerOrder, options.Value.MaxTolerancePerOrder, retention, accounts,
            FinanceReleased, canEdit, account.Version);
    }

    /// <summary>
    /// Grava "Onde o dinheiro cai" e a tolerância (CA 10): exige <c>marketplaces.edit</c> (rota) e <c>finance.edit</c> (aqui), o Financeiro liberado e a conta financeira
    /// do tenant (senão 404). Auditada pela conta do canal (antes e depois); a tolerância nova só vale para os repasses importados depois (cada repasse guarda a sua).
    /// </summary>
    public async Task<Result<PayoutSettingsDto>> SaveSettingsAsync(Guid accountId, PayoutSettingsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel) || !FinanceReleased)
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (!await permissions.HasPermissionAsync("finance", "edit", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Você não tem permissão para editar o Financeiro.");
        }

        if (account.Version != input.Version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        if (input.ReceivingAccountId is { } bank && bank != account.ReceivingAccountId && await finance.FindAccountAsync(bank, cancellationToken) is not { IsActive: true })
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta financeira não encontrada.");
        }

        var changed = account.SetPayoutSettings(input.ReceivingAccountId, input.TolerancePerOrder, options.Value.MaxTolerancePerOrder);
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        return await SettingsAsync(accountId, cancellationToken);
    }

    private sealed record ImportFigures(decimal Expected, decimal Released, decimal Difference, decimal Withdrawn, PayoutSituation Situation);

    /// <summary>
    /// Números de um repasse: esperado = o líquido do título de cada pedido casado (uma vez por pedido); repassado = o que o canal moveu, menos os saques; diferença =
    /// repassado − esperado das liberações com pedido (sem pedido, o valor todo é diferença). Saque é o dinheiro que sai do canal para "Onde o dinheiro cai".
    /// </summary>
    private static ImportFigures Figures(PayoutImport import, IReadOnlyList<PayoutRelease> releases)
    {
        var moved = releases.Where(r => r.Kind != PayoutReleaseKinds.Withdrawal).ToList();
        var expected = moved.Where(r => r.ChannelOrderId is not null && r.ExpectedNet is not null).GroupBy(r => r.ChannelOrderId!.Value).Sum(g => g.First().ExpectedNet!.Value);
        var released = moved.Sum(r => r.NetAmount);
        var withdrawn = -releases.Where(r => r.Kind == PayoutReleaseKinds.Withdrawal).Sum(r => r.NetAmount);
        var situation = PayoutMatcher.Situation(import.IsConfirmed, releases.Select(r => (r.Kind, r.Match)));
        return new ImportFigures(expected, released, released - expected, withdrawn, situation);
    }

    private async Task<Dictionary<Guid, ImportFigures>> FiguresAsync(IReadOnlyList<PayoutImport> imports, CancellationToken cancellationToken)
    {
        var ids = imports.Select(i => i.Id).ToList();
        var releases = ids.Count == 0 ? [] : await db.PayoutReleases.AsNoTracking().Where(r => ids.Contains(r.ImportId)).ToListAsync(cancellationToken);
        var byImport = releases.ToLookup(r => r.ImportId);
        return imports.ToDictionary(i => i.Id, i => Figures(i, byImport[i.Id].ToList()));
    }

    /// <summary>
    /// "% já confirmado pelo repasse" (CA 13): dos títulos contra o canal com data prevista na semana, a parte do líquido cujo pedido já apareceu num repasse.
    /// </summary>
    private async Task<Dictionary<(DateOnly, Guid), int?>> CoverageAsync(DateOnly start, DateOnly end, Guid? accountId, CancellationToken cancellationToken)
    {
        var result = new Dictionary<(DateOnly, Guid), int?>();
        if (!FinanceReleased)
        {
            return result;
        }

        var accounts = await ReleasedAccountIdsAsync(accountId, cancellationToken);
        var orders = await db.ChannelOrders.AsNoTracking()
            .Where(o => accounts.Contains(o.AccountId) && o.ReceivableId != null && o.ExpectedPayoutDate != null && o.ExpectedPayoutDate >= start && o.ExpectedPayoutDate <= end)
            .Select(o => new { o.Id, o.AccountId, o.ReceivableId, Date = o.ExpectedPayoutDate!.Value }).ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return result;
        }

        var orderIds = orders.Select(o => o.Id).ToList();
        var seen = (await db.PayoutReleases.AsNoTracking().Where(r => r.ChannelOrderId != null && orderIds.Contains(r.ChannelOrderId!.Value))
            .Select(r => r.ChannelOrderId!.Value).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var receivables = await finance.ReceivablesAsync(orders.Select(o => o.ReceivableId!.Value).ToList(), cancellationToken);
        foreach (var group in orders.GroupBy(o => (PayoutMatcher.WeekStart(o.Date), o.AccountId)))
        {
            var total = group.Sum(o => receivables.TryGetValue(o.ReceivableId!.Value, out var r) ? r.Net : 0m);
            var covered = group.Where(o => seen.Contains(o.Id)).Sum(o => receivables.TryGetValue(o.ReceivableId!.Value, out var r) ? r.Net : 0m);
            result[group.Key] = total <= 0 ? null : (int)Math.Floor(covered * 100m / total);
        }

        return result;
    }

    private async Task<IReadOnlyList<PayoutExpenseRow>> ExpensesAsync(Guid accountId, IReadOnlyList<PayoutRelease> releases, CancellationToken cancellationToken)
    {
        var byKind = releases.Where(r => r.FeeKind is not null && (r.Kind == PayoutReleaseKinds.Fee || r.FeeAmount > 0))
            .GroupBy(r => r.FeeKind!).Select(g => (Kind: g.Key, Amount: g.Sum(r => r.Kind == PayoutReleaseKinds.Fee ? -r.NetAmount : r.FeeAmount))).ToList();
        if (byKind.Count == 0)
        {
            return [];
        }

        var mapping = await db.ChannelFeeAccounts.AsNoTracking().Where(r => r.AccountId == accountId).ToListAsync(cancellationToken);
        var ledgerIds = mapping.Where(m => m.LedgerAccountId is not null).Select(m => m.LedgerAccountId!.Value).Distinct().ToList();
        var ledger = ledgerIds.Count == 0 ? [] : (await chart.FindAsync(ledgerIds, cancellationToken)).ToDictionary(a => a.Id);
        return byKind.OrderBy(k => ChannelFeeKinds.All.ToList().IndexOf(k.Kind)).Select(k =>
        {
            var row = mapping.FirstOrDefault(m => m.FeeKind == k.Kind);
            var name = row?.LedgerAccountId is { } id && ledger.TryGetValue(id, out var a) ? a.Code + " " + a.Name : null;
            return new PayoutExpenseRow(k.Kind, ChannelFeeKinds.Label(k.Kind), name, k.Amount);
        }).ToList();
    }

    /// <summary>Repasses das contas cujo canal está liberado (revisão B3: conta de canal desligado não aparece na lista nem nas semanas).</summary>
    private async Task<IQueryable<PayoutImport>> ImportsQueryAsync(Guid? accountId, CancellationToken cancellationToken)
    {
        var accounts = await ReleasedAccountIdsAsync(accountId, cancellationToken);
        return db.PayoutImports.AsNoTracking().Where(i => i.Status == PayoutImportStatus.Imported && accounts.Contains(i.AccountId));
    }

    private async Task<List<Guid>> ReleasedAccountIdsAsync(Guid? accountId, CancellationToken cancellationToken)
    {
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => accountId == null || a.Id == accountId).Select(a => new { a.Id, a.Channel }).ToListAsync(cancellationToken);
        return accounts.Where(a => connectors.IsChannelReleased(a.Channel)).Select(a => a.Id).ToList();
    }

    private async Task<Dictionary<Guid, string>> AccountNamesAsync(CancellationToken cancellationToken) =>
        (await db.ChannelAccounts.AsNoTracking().ToListAsync(cancellationToken)).ToDictionary(a => a.Id, a => a.DisplayName);

    private async Task<IReadOnlyDictionary<Guid, string>> UploaderNamesAsync(IReadOnlyList<PayoutImport> imports, CancellationToken cancellationToken)
    {
        var ids = imports.Where(i => i.Source == PayoutSource.File && i.UploadedBy is not null).Select(i => i.UploadedBy!.Value).Distinct().ToList();
        return ids.Count == 0 ? new Dictionary<Guid, string>() : await users.DisplayNamesAsync(ids, cancellationToken);
    }

    private static string? Uploader(PayoutImport import, IReadOnlyDictionary<Guid, string> names) =>
        import.Source != PayoutSource.File ? null : import.UploadedBy is { } by && names.TryGetValue(by, out var name) ? name : UnknownUploader;

    private static PayoutReleaseRow Row(PayoutRelease r) => new(r.ExternalRef, r.Kind, PayoutReleaseKinds.Label(r.Kind), r.FeeKind,
        r.FeeKind is null ? null : ChannelFeeKinds.Label(r.FeeKind), r.GrossAmount, r.FeeAmount, r.NetAmount, r.ReleasedOn);

    private static string Explain(PayoutMatch match, decimal difference) => match switch
    {
        PayoutMatch.WithinTolerance => PayoutMatcher.DifferenceText(difference) + " (dentro da tolerância)",
        PayoutMatch.AlreadySettled => "Título já baixado à mão",
        PayoutMatch.Pending => "Repasse ainda não conferido: o pedido ainda não tem título",
        _ => PayoutMatcher.DifferenceText(difference),
    };

    private static Error PeriodError() =>
        Error.Validation(Error.Codes.Validation, "Período inválido.", new Dictionary<string, string[]> { ["from"] = ["Período inválido."] });

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Repasse não encontrado.");

    private static Error AccountNotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
