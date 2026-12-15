using System.Globalization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Seção <c>Marketplaces:AutoInvoice</c>: a chave da plataforma (desligada, nenhuma empresa emite sem clique) e o ritmo de cada rodada.</summary>
public sealed class ChannelAutoInvoiceOptions
{
    public const string Section = "Marketplaces:AutoInvoice";

    /// <summary>Chave geral da plataforma: <c>false</c> para tudo na hora, em todas as empresas, sem mexer no consentimento de ninguém.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Quantos pedidos de cada conta uma rodada olha, no máximo.</summary>
    public int PerAccountPerRun { get; set; } = 20;

    /// <summary>Quanto tempo o pedido que a prévia recusou espera para ser olhado de novo (minutos).</summary>
    public int RecheckMinutes { get; set; } = 30;
}

/// <summary>O que uma rodada fez (para o teste e o log; sem dado do comprador).</summary>
public sealed record ChannelAutoInvoiceRun(int Issued, int Refused, int Failed, int CapReached, int Paused, string? Stopped);

/// <summary>
/// MKT-00p2 CA 12: a emissão sem clique de uma empresa. Para cada conta com o consentimento, conectada, sem pausa (da conta ou geral) e com o canal liberado, e com
/// quem autorizou ainda com <c>fiscal.approve</c> e <c>marketplaces.edit</c> (senão o consentimento cai), olha os pedidos em "Emitir nota" pagos depois do
/// consentimento e, um por um: a mesma prévia do clique (<see cref="ChannelInvoiceService.PreviewAsync"/>; recusado fica na lista com o motivo), a reserva no teto
/// do dia sob a trava da conta (duas réplicas nunca tomam o mesmo pedido; a conta, a pausa e o consentimento são conferidos de novo ali) e a mesma emissão do
/// clique (<see cref="ChannelInvoiceService.IssueAsync"/>, que confere de novo o pedido cancelado no canal; o Fiscal garante uma nota por pedido). A auditoria leva
/// o ator "Integração {canal}, autorizada por {pessoa} em {data}". N falhas seguidas pausam a conta e avisam quem autorizou; o teto avisa uma vez por dia.
/// </summary>
public sealed partial class ChannelAutoInvoiceRunner(
    IMarketplacesDb db, ChannelInvoiceService invoices, IOutgoingInvoices fiscalInvoices, ConnectorResolver connectors, IUserDirectory users,
    INotificationService notifications, AuditOrigin origin, TenantContextHolder tenant, IOptionsMonitor<ChannelAutoInvoiceOptions> options, TimeProvider clock,
    ILogger<ChannelAutoInvoiceRunner> logger)
{
    public const string PausedNotification = "marketplaces.auto_invoice_paused";
    public const string CapNotification = "marketplaces.auto_invoice_cap";
    public const string FellNotification = "marketplaces.auto_invoice_ended";
    public const string FiscalApprove = "fiscal.approve";
    public const string MarketplacesEdit = "marketplaces.edit";

    /// <summary>Recusas do próprio canal na emissão (o pedido mudou entre a prévia e a emissão): não contam como falha da emissão.</summary>
    private static readonly HashSet<string> ChannelRefusals = new(StringComparer.Ordinal)
    {
        ChannelInvoiceService.CancelledRefusal, ChannelInvoiceService.GenericLineRefusal, ChannelInvoiceService.ChannelFulfillmentRefusal,
        ChannelInvoiceService.NotCurrentRefusal, ChannelInvoiceService.NoFiscalRefusal, ChannelInvoiceService.DuplicateSalesOrderRefusal,
    };

    private int _issued;
    private int _refused;
    private int _failed;
    private int _cap;
    private int _paused;

    public async Task<ChannelAutoInvoiceRun> RunAsync(CancellationToken cancellationToken = default)
    {
        // O job confere tudo de novo na hora: empresa de teste, módulos e a chave da plataforma.
        if (tenant.Resolved is not { } resolved || !BemAqui.BuildingBlocks.Sandbox.SandboxEffects.IsLive(resolved) || !resolved.IsReleased(ConnectorResolver.BaseModule)
            || !resolved.IsReleased(ChannelInvoiceService.FiscalModule) || !options.CurrentValue.Enabled)
        {
            return Result(null);
        }

        if (await db.ChannelOrderSettings.AsNoTracking().AnyAsync(s => s.AutoInvoicePausedAt != null, cancellationToken))
        {
            return Result(null);
        }

        var accounts = await db.ChannelAccounts.AsNoTracking()
            .Where(a => a.AutoInvoice && a.Status == ChannelAccountStatus.Connected && a.AutoInvoicePausedAt == null)
            .OrderBy(a => a.Id).Select(a => a.Id).ToListAsync(cancellationToken);
        if (accounts.Count == 0)
        {
            return Result(null);
        }

        var approvers = (await users.UsersWithPermissionAsync(FiscalApprove, cancellationToken)).ToHashSet();
        var editors = (await users.UsersWithPermissionAsync(MarketplacesEdit, cancellationToken)).ToHashSet();
        foreach (var accountId in accounts)
        {
            if (await AccountAsync(accountId, approvers, editors, cancellationToken) is { } stopped)
            {
                return Result(stopped);
            }
        }

        return Result(null);
    }

    private ChannelAutoInvoiceRun Result(string? stopped) => new(_issued, _refused, _failed, _cap, _paused, stopped);

    /// <summary>Uma conta. Devolve o motivo quando a emissão inteira para (emissor, SEFAZ ou configuração fiscal): as outras contas esperam a próxima rodada.</summary>
    private async Task<string?> AccountAsync(Guid accountId, HashSet<Guid> approvers, HashSet<Guid> editors, CancellationToken ct)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstAsync(a => a.Id == accountId, ct);
        if (!connectors.IsChannelReleased(account.Channel) || account.AutoInvoiceBy is not { } by || account.AutoInvoiceAt is not { } since)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        if (!approvers.Contains(by) || !editors.Contains(by))
        {
            origin.Label = null; // Revisão B2: a queda é do sistema, não da integração autorizada por esta pessoa (nem de outra conta da rodada).
            await FallAsync(accountId, by, ct);
            return null;
        }

        var name = await users.DisplayNameAsync(by, ct) ?? "pessoa";
        origin.Label = Actor(connectors.NameOf(account.Channel), name, since);
        var recheck = now.AddMinutes(-Math.Max(1, options.CurrentValue.RecheckMinutes));
        var candidates = (await invoices.StagedAsync(accountId, ct))
            .Where(x => x.Stage == ChannelOrderStage.ToInvoice).Select(x => x.Order)
            .Where(o => o.AutoInvoiceClaimedAt is null && (o.PaidAt ?? o.ImportedAt) >= since && !o.CancelledInChannel
                && (o.AutoInvoiceCheckedAt is null || o.AutoInvoiceCheckedAt < recheck)
                && !o.Pendings.Any(p => p.ResolvedAt is null && p.Kind is ChannelOrderPendingKinds.InvoiceBlocked or ChannelOrderPendingKinds.GenericLine))
            .Take(Math.Max(1, options.CurrentValue.PerAccountPerRun)).Select(o => o.Id).ToList();
        foreach (var orderId in candidates)
        {
            var preview = await invoices.PreviewAsync([orderId], ct);
            if (preview.IsFailure)
            {
                // Revisão B6: a prévia em falha também espera o RecheckMinutes antes de olhar de novo.
                await MarkAsync(orderId, "Refused", release: false, ct);
                continue;
            }

            if (preview.Value.Stopped)
            {
                return preview.Value.StopReason ?? "A emissão parou.";
            }

            var line = preview.Value.Items[0];
            if (!line.Ok || line.InvoiceId is not { } invoiceId)
            {
                // A prévia recusou (DIFAL, sem endereço, sem regra fiscal, separar o pedido): não é emitido e fica na lista com o motivo.
                await MarkAsync(orderId, "Refused", release: false, ct);
                _refused++;
                continue;
            }

            switch (await ClaimAsync(accountId, orderId, line.Total, ct))
            {
                case Claim.Taken:
                    continue;
                case Claim.Blocked:
                    return null;
                case Claim.Cap:
                    _cap++;
                    await NotifyAsync(by, CapNotification, $"A emissão sem clique da conta {account.DisplayName} chegou ao teto do dia. Os outros pedidos esperam o clique ou amanhã.",
                        accountId, "mkt-auto-invoice-cap:" + accountId.ToString("N") + ":" + BusinessTime.Today(clock).ToString("yyyyMMdd", CultureInfo.InvariantCulture), ct);
                    return null;
            }

            // Revisão B3: a pausa ou a revogação entre a reserva e a emissão vale na hora; a reserva sai (nada foi ao Fiscal).
            if (await BlockedNowAsync(accountId, ct))
            {
                await MarkAsync(orderId, "Refused", release: true, ct);
                return null;
            }

            var issued = await invoices.IssueAsync([new ChannelInvoiceIssueLine(orderId, invoiceId, line.Version)], ct);
            var item = issued.IsSuccess && issued.Value.Items.Count > 0 ? issued.Value.Items[0] : null;
            var outcome = item?.Outcome ?? nameof(SalesInvoiceIssueOutcome.Failed);
            var stopped = issued.IsSuccess && issued.Value.Stopped;
            // Recusa antes do Fiscal: a do canal (o pedido mudou entre a prévia e a emissão) e a da rota (pedido não encontrado, conjunto inválido).
            var refused = issued.IsFailure || (outcome == nameof(SalesInvoiceIssueOutcome.Failed) && item is not null && ChannelRefusals.Contains(item.Message));
            // Revisão M2: a reserva só sai quando é certo que nada foi criado: não tentada, recusada antes do Fiscal, ou falha com a nota ainda em rascunho (ou sem
            // nota). Na dúvida (parada, erro depois do envio), a reserva fica e conta no teto; a conferência de pendentes da FIS-03a resolve a nota.
            var release = outcome == nameof(SalesInvoiceIssueOutcome.NotTried) || refused
                || (outcome == nameof(SalesInvoiceIssueOutcome.Failed) && !stopped && await NothingCreatedAsync(orderId, ct));
            // Revisão B1: emissor ou SEFAZ fora do ar (parada sistêmica) param a rodada sem contar falha da conta.
            var failed = !refused && (outcome == nameof(SalesInvoiceIssueOutcome.Rejected) || (outcome == nameof(SalesInvoiceIssueOutcome.Failed) && !stopped));
            if (outcome is nameof(SalesInvoiceIssueOutcome.Authorized) or nameof(SalesInvoiceIssueOutcome.Processing))
            {
                _issued++;
            }
            else if (refused)
            {
                _refused++;
            }
            else if (failed)
            {
                _failed++;
            }

            var paused = await RecordAsync(accountId, orderId, refused ? "Refused" : outcome, release, failed, counts: failed || outcome is nameof(SalesInvoiceIssueOutcome.Authorized) or nameof(SalesInvoiceIssueOutcome.Processing), ct);
            if (paused)
            {
                _paused++;
                await NotifyAsync(by, PausedNotification, $"A emissão sem clique da conta {account.DisplayName} pausou depois de falhas seguidas. Confira as notas e autorize de novo para retomar.",
                    accountId, "mkt-auto-invoice-paused:" + accountId.ToString("N") + ":" + now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), ct);
                return null;
            }

            if (issued.IsSuccess && issued.Value.Stopped)
            {
                return issued.Value.StopReason ?? "A emissão parou.";
            }
        }

        return null;
    }

    /// <summary>A conta ainda pode emitir agora (consentimento, situação e pausas lidos de novo, sem a trava)?</summary>
    private async Task<bool> BlockedNowAsync(Guid accountId, CancellationToken ct)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstAsync(a => a.Id == accountId, ct);
        var general = await db.ChannelOrderSettings.AsNoTracking().Select(s => s.AutoInvoicePausedAt).FirstOrDefaultAsync(ct);
        return ChannelAutoInvoiceRules.Blocker(account, general) is not null;
    }

    /// <summary>Revisão M2: a nota do pedido, lida na fonte, ainda é rascunho (ou não existe)? Só então soltar a reserva é seguro.</summary>
    private async Task<bool> NothingCreatedAsync(Guid orderId, CancellationToken ct)
    {
        var salesOrderId = await db.ChannelOrders.AsNoTracking().Where(o => o.Id == orderId).Select(o => o.SalesOrderId).FirstOrDefaultAsync(ct);
        if (salesOrderId is not { } id)
        {
            return true;
        }

        var invoice = await fiscalInvoices.ForSalesOrderAsync(id, includeHomologation: true, ct);
        return invoice is null || invoice.Status == DraftStatus;
    }

    /// <summary>A situação do rascunho no contrato do Fiscal (texto).</summary>
    public const string DraftStatus = "Draft";

    private enum Claim
    {
        Ok,
        Taken,
        Blocked,
        Cap,
    }

    /// <summary>
    /// A reserva do pedido no teto do dia, numa transação com a trava da conta: o consentimento, a situação e as pausas são lidos de novo (a pausa vale na hora), o
    /// pedido já tomado não é tomado de novo e o uso de hoje é somado com a trava, então duas rodadas juntas não passam do teto.
    /// </summary>
    private async Task<Claim> ClaimAsync(Guid accountId, Guid orderId, decimal amount, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await AdvisoryLocks.LockAllAsync(db.Database, ["marketplaces:auto-invoice:" + accountId.ToString("N")], ct);
        var account = await db.ChannelAccounts.AsNoTracking().FirstAsync(a => a.Id == accountId, ct);
        var general = await db.ChannelOrderSettings.AsNoTracking().Select(s => s.AutoInvoicePausedAt).FirstOrDefaultAsync(ct);
        if (ChannelAutoInvoiceRules.Blocker(account, general) is not null)
        {
            return Claim.Blocked;
        }

        var order = await db.ChannelOrders.Include(o => o.Pendings).FirstAsync(o => o.Id == orderId, ct);
        if (order.AutoInvoiceClaimedAt is not null || order.CancelledInChannel)
        {
            return Claim.Taken;
        }

        var dayStart = BusinessTime.StartOfDayUtc(BusinessTime.Today(clock));
        var claimed = db.ChannelOrders.AsNoTracking().Where(o => o.AccountId == accountId && o.AutoInvoiceClaimedAt >= dayStart);
        var today = new { Count = await claimed.CountAsync(ct), Amount = await claimed.SumAsync(o => o.AutoInvoiceAmount ?? 0m, ct) };
        if (ChannelAutoInvoiceRules.CapBlocker(account.AutoInvoiceDailyCount, account.AutoInvoiceDailyAmount, today.Count, today.Amount, amount) is not null)
        {
            return Claim.Cap;
        }

        order.ClaimAutoInvoice(amount, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Claim.Ok;
    }

    private async Task MarkAsync(Guid orderId, string result, bool release, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var order = await db.ChannelOrders.FirstAsync(o => o.Id == orderId, ct);
        order.RecordAutoInvoice(result, release, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Grava o resultado no pedido e na conta (falhas seguidas, pausa no limite). Devolve <c>true</c> quando esta falha pausou a conta.</summary>
    private async Task<bool> RecordAsync(Guid accountId, Guid orderId, string result, bool release, bool failed, bool counts, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var now = clock.GetUtcNow();
        var order = await db.ChannelOrders.FirstAsync(o => o.Id == orderId, ct);
        order.RecordAutoInvoice(result, release, now);
        var paused = false;
        if (counts)
        {
            var account = await db.ChannelAccounts.FirstAsync(a => a.Id == accountId, ct);
            paused = account.RecordAutoInvoiceAttempt(failed, now);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A conta mudou no meio (pausada, desligada): grava só o pedido; o contador de falhas fica para a próxima.
            db.ChangeTracker.Clear();
            var again = await db.ChannelOrders.FirstAsync(o => o.Id == orderId, ct);
            again.RecordAutoInvoice(result, release, now);
            await db.SaveChangesAsync(ct);
            return false;
        }

        if (failed)
        {
            LogFailed(logger, orderId, result);
        }

        return paused;
    }

    /// <summary>Quem autorizou perdeu a permissão (ou o acesso): o consentimento cai sozinho e os Proprietários são avisados.</summary>
    private async Task FallAsync(Guid accountId, Guid by, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var account = await db.ChannelAccounts.FirstAsync(a => a.Id == accountId, ct);
        if (!account.EndAutoInvoice(null, clock.GetUtcNow(), ChannelAutoInvoiceRules.FellPermission))
        {
            return;
        }

        await db.SaveChangesAsync(ct);
        var title = $"A emissão sem clique da conta {account.DisplayName} foi desligada: quem autorizou não tem mais a permissão. Autorize de novo, se for o caso.";
        foreach (var owner in (await users.OwnerIdsAsync(ct)).Append(by).Distinct())
        {
            await NotifyAsync(owner, FellNotification, title, accountId, "mkt-auto-invoice-ended:" + accountId.ToString("N") + ":" + owner.ToString("N")
                + ":" + clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), ct);
        }
    }

    private async Task NotifyAsync(Guid user, string type, string title, Guid accountId, string key, CancellationToken ct) =>
        await notifications.NotifyOnceAsync(user, type, title, ChannelAutoInvoiceService.AccountLink + accountId, key, ct);

    /// <summary>O ator da auditoria (CA 12): "Integração {canal}, autorizada por {pessoa} em {data}".</summary>
    public static string Actor(string channel, string person, DateTimeOffset authorizedAt)
    {
        var label = $"Integração {channel}, autorizada por {person} em {BusinessTime.ToBusiness(authorizedAt).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}";
        return label.Length <= 300 ? label : label[..300];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Emissão sem clique do pedido do canal {OrderId} terminou em {Result}.")]
    private static partial void LogFailed(ILogger logger, Guid orderId, string result);
}

public sealed record ChannelAutoInvoiceArgs;

/// <summary>MKT-00p2: a emissão sem clique de um tenant (sempre com o <c>tenantId</c>; só empresa ativa, pela base do job).</summary>
public sealed class ChannelAutoInvoiceJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ChannelAutoInvoiceJob> logger)
    : TenantJob<ChannelAutoInvoiceArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ChannelAutoInvoiceArgs args, CancellationToken cancellationToken) =>
        await services.GetRequiredService<ChannelAutoInvoiceRunner>().RunAsync(cancellationToken);
}

/// <summary>Recorrente global (a cada 10 minutos): um job por tenant ativo, fora do sandbox, com <c>marketplaces</c> e <c>fiscal</c> liberados, na fila fiscal.</summary>
public sealed class ChannelAutoInvoiceRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver, IOptionsMonitor<ChannelAutoInvoiceOptions> options)
    : GlobalRecurringJob<ChannelAutoInvoiceJob, ChannelAutoInvoiceArgs>(directory, jobs)
{
    public const string Id = "marketplaces-auto-invoice";
    public const string Cron = "*/10 * * * *";

    protected override string Queue => JobQueues.Fiscal;

    protected override ChannelAutoInvoiceArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        if (!options.CurrentValue.Enabled)
        {
            return false;
        }

        var resolved = await resolver.FindByIdAsync(tenant.Id, cancellationToken);
        return BemAqui.BuildingBlocks.Sandbox.SandboxEffects.IsLive(resolved) && resolved!.IsReleased(ConnectorResolver.BaseModule) && resolved.IsReleased(ChannelInvoiceService.FiscalModule);
    }
}
