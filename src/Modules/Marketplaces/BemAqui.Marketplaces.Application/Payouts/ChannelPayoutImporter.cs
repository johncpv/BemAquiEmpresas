using System.Globalization;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Payouts;

/// <summary>Configuração do repasse (D-13: regra de terceiro é configuração). Seção <c>Marketplaces:Payouts</c>.</summary>
public sealed class PayoutOptions
{
    public const string Section = "Marketplaces:Payouts";

    /// <summary>Tamanho máximo do arquivo enviado por pessoa (CA 5).</summary>
    public int MaxFileBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>Linhas máximas de um relatório (arquivo ou API).</summary>
    public int MaxLines { get; set; } = 5000;

    /// <summary>Janela de datas aceita, em dias para trás a partir de hoje (CA 6).</summary>
    public int WindowDays { get; set; } = 120;

    /// <summary>Teto da plataforma para a "Tolerância por pedido" (CA 10), em R$.</summary>
    public decimal MaxTolerancePerOrder { get; set; } = 50m;

    /// <summary>Dias depois do repasse em que a linha do extrato correspondente é procurada (CA 14).</summary>
    public int StatementSearchDays { get; set; } = 5;

    /// <summary>
    /// MKT-01h CA 11: no arquivo que não diz de quem é, a proporção mínima (0 a 1) das referências de pedido que precisam existir na conta para o relatório ser
    /// aceito como dela.
    /// </summary>
    public decimal MinOwnOrderShare { get; set; } = 0.8m;

    /// <summary>MKT-01h CA 11 (revisão M2): no mesmo arquivo, o mínimo absoluto de pedidos encontrados na conta (a proporção sozinha aceita 1 pedido em 1).</summary>
    public int MinOwnOrders { get; set; } = 3;

    /// <summary>
    /// MKT-01h CA 11 (revisão M2): no mesmo arquivo, o teto (0 a 1) da parte em valor das movimentações sem pedido (ajustes e tarifas avulsas, sem contar o saque)
    /// sobre o valor de todas elas: um pedido real com centenas de ajustes livres não passa.
    /// </summary>
    public decimal MaxNoOrderShare { get; set; } = 0.2m;

    /// <summary>MKT-01h CA 7: espera mínima, em minutos, entre dois passos da leitura do relatório que o canal ainda está gerando.</summary>
    public int ReportPollMinutes { get; set; } = 10;

    /// <summary>MKT-01h CA 7: quantas vezes a fila volta para ver se o relatório ficou pronto antes de desistir do dia (com aviso na Saúde).</summary>
    public int ReportMaxPolls { get; set; } = 12;
}

/// <summary>Tipo do pedido de fila do repasse (MKT-00m1 CA 4): a chave é o dia (<c>yyyy-MM-dd</c>) e o <c>payload</c> é vazio (só ids, CA 18).</summary>
public static class PayoutSyncKinds
{
    public const string Import = "payouts.import";

    public static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateOnly? Day(string key) =>
        DateOnly.TryParseExact(key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}

/// <summary>Como terminou a importação: repasse novo, relatório corrigido que substituiu as linhas, ou movimentação depois da confirmação (o repasse não mudou).</summary>
public static class PayoutImportOutcomes
{
    public const string Created = "Created";
    public const string Replaced = "Replaced";
    public const string Unchanged = "Unchanged";
    public const string AfterConfirmation = "AfterConfirmation";
}

/// <summary>O resultado de uma importação aceita: o repasse, quantas linhas, o líquido recalculado e a situação depois do casamento.</summary>
public sealed record PayoutImportResult(Guid ImportId, string Number, string Outcome, int Lines, decimal TotalNet, string Situation, int LateMovements)
{
    /// <summary>Linhas idênticas repetidas no relatório, descartadas na leitura (MKT-01h CA 17).</summary>
    public int DuplicatesDropped { get; init; }
}

/// <summary>
/// Importar e conferir o repasse (MKT-00m1 CA 4 a 11 e 16). O relatório é saneado como entrada não confiável (<see cref="PayoutInput"/>) e, numa transação travada por
/// conta: o mesmo arquivo ou o mesmo período não entram duas vezes; o relatório corrigido de um repasse ainda não confirmado substitui as linhas; depois de confirmado,
/// movimentação nova não muda o repasse e vira a pendência "Movimentação depois da confirmação". Cada liberação é casada pedido a pedido com o título contra o canal
/// (lido pelo Financeiro, só leitura), as tarifas finais vão para o pedido (o resultado passa a "Realizado") e o estorno abre a pendência "Estorno no repasse".
/// <b>Nada é baixado nem lançado aqui</b> (MKT-00m2). O evento <see cref="ChannelPayoutImported"/> sai no outbox só com ids e valor.
/// </summary>
public sealed class ChannelPayoutImporter(
    IMarketplacesDb db,
    INumberSequence numbers,
    IChannelPayoutReads finance,
    IEventPublisher events,
    TenantContextHolder tenant,
    TimeProvider clock,
    IOptions<PayoutOptions> options)
{
    public const string FinanceModule = "finance";
    public const string AlreadyImportedCode = "payout_already_imported";
    public const string AlreadyImportedMessage = "Este repasse já foi importado.";

    /// <summary>MKT-01h (revisão A1): a mesma movimentação já está em outro repasse com outros valores.</summary>
    public const string RefConflictCode = "payout_movement_changed";

    public const string RefConflictMessage = "O relatório traz uma movimentação que já está em outro repasse com outros valores. Confira o relatório no canal e fale com o suporte se continuar.";

    public const string NotReadyCode = "payout_not_ready";
    public const string NotReadyMessage = "Diga onde o dinheiro deste canal cai para conferir os repasses.";

    private PayoutOptions Settings => options.Value;

    /// <summary>
    /// A conta pode conferir repasses? (CA 3): módulo <c>finance</c> liberado e "Onde o dinheiro cai" definida. Nulo = pode. Conta desconectada não importa.
    /// </summary>
    public Error? Readiness(ChannelAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (account.Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "Conta desconectada não importa repasses.");
        }

        return tenant.Resolved?.IsReleased(FinanceModule) != true || account.ReceivingAccountId is null ? Error.Conflict(NotReadyCode, NotReadyMessage) : null;
    }

    /// <summary>
    /// Importa o relatório (já lido pelo conector). <paramref name="storeFile"/> grava o anexo do arquivo enviado por pessoa dentro da mesma transação e devolve o id
    /// do anexo (o anexo anterior do repasse substituído é apagado por ele); <paramref name="sha256"/> é o do arquivo. Relatório recusado: nada é gravado e o erro diz o motivo sem repetir o conteúdo.
    /// </summary>
    public async Task<Result<PayoutImportResult>> ImportAsync(ChannelAccount account, PayoutReportRaw raw, PayoutSource source, Guid? uploadedBy, string? sha256,
        Func<PayoutImport, Task<Guid>>? storeFile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(raw);
        var result = await ImportCoreAsync(account, raw, source, uploadedBy, sha256, storeFile, cancellationToken);
        // MKT-01h CA 17: as linhas idênticas repetidas que o conector descartou aparecem na resposta, com a contagem.
        return result.IsSuccess && raw.DuplicatesDropped > 0 ? Result<PayoutImportResult>.Success(result.Value with { DuplicatesDropped = raw.DuplicatesDropped }) : result;
    }

    private async Task<Result<PayoutImportResult>> ImportCoreAsync(ChannelAccount account, PayoutReportRaw raw, PayoutSource source, Guid? uploadedBy, string? sha256,
        Func<PayoutImport, Task<Guid>>? storeFile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (Readiness(account) is { } notReady)
        {
            return notReady;
        }

        var today = BusinessTime.Today(clock);
        // MKT-01h CA 10 e 11: o vendedor ausente só é aceito no arquivo enviado por pessoa (a origem é decidida pelo caminho de entrada, nunca pelo arquivo), e
        // aí a conta é conferida pelos pedidos.
        var (report, rejection) = PayoutInput.Sanitize(raw, account.SellerId, new PayoutLimits(Settings.MaxLines, Settings.WindowDays, today),
            sellerUnknownAllowed: source == PayoutSource.File);
        if (rejection is not null)
        {
            return Error.Validation(rejection.Code, rejection.Message, new Dictionary<string, string[]> { ["file"] = [rejection.Message] });
        }

        if (report!.Lines.Count == 0)
        {
            return Error.Validation("payout_empty", "O relatório não tem movimentações no período.", new Dictionary<string, string[]> { ["file"] = ["O relatório não tem movimentações no período."] });
        }

        if (raw.SellerId is null && !await BelongsAsync(account, report, cancellationToken))
        {
            return Error.Validation(PayoutOwnership.Code, PayoutOwnership.Message, new Dictionary<string, string[]> { ["file"] = [PayoutOwnership.Message] });
        }

        var now = clock.GetUtcNow();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"payout:" + account.Id.ToString("N")}))", cancellationToken);
            if (sha256 is not null && await db.PayoutImports.AsNoTracking().FirstOrDefaultAsync(i => i.AccountId == account.Id && i.FileSha256 == sha256, cancellationToken) is { } same)
            {
                return AlreadyImported(same.Id);
            }

            var existing = await db.PayoutImports.FirstOrDefaultAsync(i => i.AccountId == account.Id && i.PeriodFrom == report.From && i.PeriodTo == report.To
                && i.Status == PayoutImportStatus.Imported, cancellationToken);
            var refs = report.Lines.Select(l => l.ExternalRef).ToList();
            var elsewhere = await db.PayoutReleases.AsNoTracking().Where(r => r.AccountId == account.Id && refs.Contains(r.ExternalRef) && (existing == null || r.ImportId != existing.Id))
                .Select(r => new { r.ExternalRef, r.ImportId, r.Kind, r.FeeKind, r.ChannelOrderExternalId, r.GrossAmount, r.FeeAmount, r.NetAmount, r.ReleasedOn })
                .ToListAsync(cancellationToken);
            var taken = elsewhere.Select(r => r.ExternalRef).ToHashSet(StringComparer.Ordinal);
            // MKT-01h (revisão A1): a movimentação que já está em outro repasse só é deixada de lado se for a mesma (mesmos valores). A mesma referência com outros
            // valores recusa o relatório inteiro: nunca some calada.
            var byRef = report.Lines.ToDictionary(l => l.ExternalRef, StringComparer.Ordinal);
            if (elsewhere.Any(r => byRef[r.ExternalRef] is var l && (r.Kind != l.Kind || r.FeeKind != l.FeeKind || r.ChannelOrderExternalId != l.OrderId
                    || r.GrossAmount != l.Gross || r.FeeAmount != l.Fee || r.NetAmount != l.Net || r.ReleasedOn != l.ReleasedOn)))
            {
                return Error.Validation(RefConflictCode, RefConflictMessage, new Dictionary<string, string[]> { ["file"] = [RefConflictMessage] });
            }

            if (existing is { IsConfirmed: true })
            {
                // CA 8: depois de confirmado, o repasse não muda; o que chegou de novo vira a pendência "Movimentação depois da confirmação".
                var mine = (await db.PayoutReleases.AsNoTracking().Where(r => r.ImportId == existing.Id).Select(r => r.ExternalRef).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
                var late = report.Lines.Count(l => !mine.Contains(l.ExternalRef) && !taken.Contains(l.ExternalRef));
                existing.NoteLateMovements(late, now);
                existing.Touch(now);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new PayoutImportResult(existing.Id, existing.Number, PayoutImportOutcomes.AfterConfirmation, existing.Lines, existing.TotalNet, nameof(PayoutSituation.Confirmed), late);
            }

            // Reimportar não duplica: a movimentação que já está em outro repasse da conta fica onde está.
            var fresh = new PayoutReport(report.From, report.To, report.Lines.Where(l => !taken.Contains(l.ExternalRef)).ToList());
            if (fresh.Lines.Count == 0)
            {
                return AlreadyImported(elsewhere[0].ImportId);
            }

            var purgeAfter = source == PayoutSource.File ? BuyerDataRetention.PurgeAfter(today, await RetentionDaysAsync(cancellationToken)) : (DateOnly?)null;
            PayoutImport import;
            var previousOrders = new List<Guid>();
            if (existing is null)
            {
                import = PayoutImport.Create(account.Id, await numbers.NextAsync(PayoutImport.DocType, cancellationToken), fresh, source, uploadedBy, sha256,
                    account.PayoutTolerancePerOrder, purgeAfter, uploadedBy, now);
                db.PayoutImports.Add(import);
            }
            else
            {
                // CA 8: relatório corrigido de um repasse ainda não confirmado substitui as linhas (o selo do arquivo fica, CA 7).
                import = existing;
                var old = await db.PayoutReleases.Where(r => r.ImportId == import.Id).ToListAsync(cancellationToken);
                if (storeFile is null && old.All(r => r.Match != PayoutMatch.Pending) && Same(old, fresh.Lines))
                {
                    // A leitura diária do mesmo período sem mudança (inclusive a do repasse que veio de arquivo): nada é regravado, o arquivo e o selo ficam.
                    import.Touch(now);
                    await db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return new PayoutImportResult(import.Id, import.Number, PayoutImportOutcomes.Unchanged, import.Lines, import.TotalNet,
                        PayoutMatcher.Situation(false, old.Select(r => (r.Kind, r.Match))).ToString(), 0);
                }

                previousOrders = old.Where(r => r.ChannelOrderId is not null).Select(r => r.ChannelOrderId!.Value).Distinct().ToList();
                db.PayoutReleases.RemoveRange(old);
                await db.SaveChangesAsync(cancellationToken);
                import.Replace(fresh, source, uploadedBy, sha256, purgeAfter, now);
            }

            var releases = fresh.Lines.Select(l => PayoutRelease.Create(import.Id, account.Id, l)).ToList();
            db.PayoutReleases.AddRange(releases);
            await MatchAsync(account, import, releases, previousOrders, now, cancellationToken);
            if (storeFile is not null)
            {
                import.AttachFile(await storeFile(import));
            }

            events.Publish(new ChannelPayoutImported(import.Id, account.Id, import.TotalNet));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            var situation = PayoutMatcher.Situation(import.IsConfirmed, releases.Select(r => (r.Kind, r.Match)));
            return new PayoutImportResult(import.Id, import.Number, existing is null ? PayoutImportOutcomes.Created : PayoutImportOutcomes.Replaced, import.Lines, import.TotalNet,
                situation.ToString(), 0);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, PayoutImport.FileIndex) || DbErrors.IsUniqueViolation(ex, PayoutImport.PeriodIndex)
            || DbErrors.IsUniqueViolation(ex, PayoutRelease.ExternalIndex))
        {
            return Error.Conflict("payout_concurrent", "Outra importação deste repasse terminou agora. Abra a lista de repasses de novo.");
        }
    }

    /// <summary>
    /// Casamento pedido a pedido (CA 9) e efeitos no pedido (CA 11 e 16). O repassado de um pedido soma as liberações dele em todos os repasses da conta (o estorno de
    /// um dia conta contra a liberação de outro). O pedido que já virou pedido de venda é "pedido no ERP"; sem título ainda, a liberação fica sem decisão.
    /// </summary>
    private async Task MatchAsync(ChannelAccount account, PayoutImport import, List<PayoutRelease> releases, List<Guid> previousOrders, DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        var ids = releases.Where(r => r.ChannelOrderExternalId is not null).Select(r => r.ChannelOrderExternalId!).Distinct(StringComparer.Ordinal).ToList();
        var direct = await db.ChannelOrders.Where(o => o.AccountId == account.Id && ids.Contains(o.ExternalId)).Select(o => new { o.ExternalId, o.Id }).ToListAsync(cancellationToken);
        var viaCart = await db.ChannelOrderMembers.Where(m => ids.Contains(m.ExternalId))
            .Join(db.ChannelOrders.Where(o => o.AccountId == account.Id), m => m.ChannelOrderId, o => o.Id, (m, o) => new { m.ExternalId, o.Id }).ToListAsync(cancellationToken);
        var orderOf = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var pair in viaCart.Concat(direct))
        {
            orderOf[pair.ExternalId] = pair.Id;
        }

        var orderIds = orderOf.Values.Concat(previousOrders).Distinct().ToList();
        var orders = await db.ChannelOrders.Include(o => o.Fees).Include(o => o.Pendings).Where(o => orderIds.Contains(o.Id)).AsSplitQuery().ToListAsync(cancellationToken);
        var byId = orders.ToDictionary(o => o.Id);
        var receivableIds = orders.Where(o => o.ReceivableId is not null).Select(o => o.ReceivableId!.Value).ToList();
        var receivables = await finance.ReceivablesAsync(receivableIds, cancellationToken);
        var others = await db.PayoutReleases.AsNoTracking().Where(r => r.ChannelOrderId != null && orderIds.Contains(r.ChannelOrderId!.Value) && r.ImportId != import.Id)
            .ToListAsync(cancellationToken);

        foreach (var release in releases.Where(r => r.ChannelOrderExternalId is null || !orderOf.ContainsKey(r.ChannelOrderExternalId)))
        {
            release.SetMatch(PayoutMatch.NoOrder, null, null, null, null);
        }

        foreach (var group in releases.Where(r => r.ChannelOrderExternalId is not null && orderOf.ContainsKey(r.ChannelOrderExternalId)).GroupBy(r => orderOf[r.ChannelOrderExternalId!]))
        {
            var order = byId[group.Key];
            var all = group.Concat(others.Where(o => o.ChannelOrderId == order.Id)).ToList();
            var released = all.Sum(r => r.NetAmount);
            PayoutOrderTarget? target = null;
            if (order.ImportState == ChannelOrderImportState.Imported && order.SalesOrderId is not null)
            {
                var receivable = order.ReceivableId is { } rid && receivables.TryGetValue(rid, out var found) ? found : null;
                target = new PayoutOrderTarget(order.Id, receivable?.ReceivableId, receivable?.Net, receivable?.Settled == true);
            }

            var match = PayoutMatcher.Decide(target, released, import.TolerancePerOrder);
            var expected = match == PayoutMatch.NoOrder ? null : target?.ExpectedNet;
            foreach (var release in group)
            {
                release.SetMatch(match, match == PayoutMatch.NoOrder ? null : order.Id, target?.ReceivableId, expected, expected is { } e ? released - e : null);
            }

            if (match == PayoutMatch.NoOrder)
            {
                continue;
            }

            ApplyFinalFees(order, all, at);
            var reversed = -all.Where(r => PayoutReleaseKinds.IsReversal(r.Kind)).Sum(r => r.NetAmount);
            order.NotePayoutReversals(reversed,
                string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"Estorno ou contestação de {reversed:C} no repasse (último: {import.Number})."), at);
        }

        // Pedido que estava no relatório anterior e saiu do corrigido: as tarifas finais passam a ser só as dos outros repasses.
        foreach (var orderId in previousOrders.Where(id => byId.ContainsKey(id) && !releases.Any(r => r.ChannelOrderId == id)))
        {
            ApplyFinalFees(byId[orderId], others.Where(o => o.ChannelOrderId == orderId).ToList(), at);
        }
    }

    /// <summary>CA 11: as tarifas finais do pedido saem de todas as liberações dele (a já descontada na liberação e as cobradas à parte); a esperada nunca é tocada.</summary>
    private void ApplyFinalFees(ChannelOrder order, List<PayoutRelease> releases, DateTimeOffset at)
    {
        var lines = releases.Where(r => r.FeeKind is not null && (r.Kind == PayoutReleaseKinds.Fee || (r.Kind == PayoutReleaseKinds.OrderRelease && r.FeeAmount > 0)))
            .Select(r => new ChannelFeeLine(r.FeeKind!, r.FeeAmount, ChannelFeeDirection.Charge, ChannelFeeSource.PayoutReport, r.ExternalRef)).ToList();
        foreach (var removed in order.ReplaceFinalFees(lines, releases.Count > 0, at))
        {
            db.ChannelOrderFees.Remove(removed);
        }
    }

    /// <summary>
    /// CA 11: o relatório sem vendedor é desta conta quando a proporção das referências de pedido dele que existem na conta (o espelho ou um pedido do carrinho)
    /// chega ao mínimo da configuração. Só leitura; consulta com lista, nunca conjunto.
    /// </summary>
    private async Task<bool> BelongsAsync(ChannelAccount account, PayoutReport report, CancellationToken cancellationToken)
    {
        var refs = report.Lines.Where(l => l.OrderId is not null).Select(l => l.OrderId!).Distinct(StringComparer.Ordinal).ToList();
        if (refs.Count == 0 || !PayoutOwnership.FreeLinesWithin(report.Lines, Settings.MaxNoOrderShare))
        {
            return false;
        }

        var direct = await db.ChannelOrders.AsNoTracking().Where(o => o.AccountId == account.Id && refs.Contains(o.ExternalId)).Select(o => o.ExternalId).ToListAsync(cancellationToken);
        var viaCart = await db.ChannelOrderMembers.AsNoTracking().Where(m => refs.Contains(m.ExternalId))
            .Join(db.ChannelOrders.Where(o => o.AccountId == account.Id), m => m.ChannelOrderId, o => o.Id, (m, o) => m.ExternalId).ToListAsync(cancellationToken);
        var found = direct.Concat(viaCart).Distinct(StringComparer.Ordinal).Count();
        return PayoutOwnership.Belongs(refs.Count, found, Settings.MinOwnOrderShare, Settings.MinOwnOrders);
    }

    private static bool Same(List<PayoutRelease> old, IReadOnlyList<PayoutLine> lines) =>
        old.Count == lines.Count && lines.All(l => old.Any(r => r.ExternalRef == l.ExternalRef && r.Kind == l.Kind && r.FeeKind == l.FeeKind && r.ChannelOrderExternalId == l.OrderId
            && r.GrossAmount == l.Gross && r.FeeAmount == l.Fee && r.NetAmount == l.Net && r.ReleasedOn == l.ReleasedOn));

    private async Task<int> RetentionDaysAsync(CancellationToken cancellationToken) =>
        (await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? ChannelOrderSettings.Default()).BuyerDataRetentionDays;

    private static Error AlreadyImported(Guid importId) => Error.Conflict(AlreadyImportedCode, AlreadyImportedMessage) with
    {
        Data = new Dictionary<string, object?> { ["importId"] = importId },
    };
}
