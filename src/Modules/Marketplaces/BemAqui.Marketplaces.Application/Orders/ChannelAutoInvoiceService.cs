using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>A emissão sem clique da conta (MKT-00p2): o consentimento, os tetos, o uso de hoje, a pausa e o que a pessoa pode fazer. Sem dado do comprador.</summary>
public sealed record ChannelAutoInvoiceView(
    bool Enabled, string? AuthorizedBy, DateTimeOffset? AuthorizedAt, string Terms, string TermsHash, string? AcceptedTerms, int DailyCount, decimal DailyAmount, int FailureLimit, int Failures,
    DateTimeOffset? PausedAt, string? PauseReason, DateTimeOffset? EndedAt, string? EndReason, int TodayCount, decimal TodayAmount, DateTimeOffset? GeneralPausedAt,
    string AccountStatus, uint Version, bool CanAuthorize, bool CanPause);

/// <summary>Autorizar (ou renovar, com novos limites): os tetos do dia, as falhas seguidas que pausam e o aceite do texto.</summary>
public sealed record ChannelAutoInvoiceInput(int DailyCount, decimal DailyAmount, int FailureLimit, bool Accepted, string? TermsHash, uint Version);

/// <summary>A pausa geral (todas as contas da empresa).</summary>
public sealed record ChannelAutoInvoiceGeneralView(DateTimeOffset? PausedAt, string? PausedBy, bool CanPause, bool CanResume);

/// <summary>
/// MKT-00p2 (CA 11, U-9): o consentimento permanente da conta para emitir sem clique as notas dos pedidos pagos. Autorizar (e retomar) exige, na rota,
/// <c>fiscal.approve</c>, <c>marketplaces.edit</c> e o 2FA no ato; grava quem, quando e o texto aceito (a conta é auditada com antes e depois) e avisa os
/// Proprietários. Pausar e desligar pedem só <c>marketplaces.edit</c> e não pedem 2FA: parar tem de ser fácil. A pausa geral para todas as contas.
/// </summary>
public sealed class ChannelAutoInvoiceService(
    IMarketplacesDb db, ConnectorResolver connectors, ICurrentUser currentUser, IUserDirectory users, IPermissionChecker permissions, INotificationService notifications,
    TimeProvider clock)
{
    public const string AuthorizedNotification = "marketplaces.auto_invoice_on";
    public const string StoppedNotification = "marketplaces.auto_invoice_stopped";
    public const string AccountLink = "/app/canais/contas/";

    public async Task<Result<ChannelAutoInvoiceView>> GetAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        return account is null ? NotFound() : await ViewAsync(account, cancellationToken);
    }

    /// <summary>Autorizar ou renovar (retomar a pausa da conta). Só a conta conectada, com o canal liberado, a versão aberta e o texto aceito.</summary>
    public async Task<Result<ChannelAutoInvoiceView>> GrantAsync(Guid accountId, ChannelAutoInvoiceInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para autorizar.");
        }

        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return NotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Version != input.Version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        if (!input.Accepted)
        {
            const string Message = "Marque que você autoriza a emissão sem clique.";
            return Error.Validation(Error.Codes.Validation, Message, new Dictionary<string, string[]> { ["accepted"] = [Message] });
        }

        // Revisão M3: o aceite vale só para o texto vigente, o que a tela mostrou.
        if (!string.Equals(input.TermsHash, ChannelAutoInvoiceRules.TermsHash, StringComparison.Ordinal))
        {
            return Error.Conflict("auto_invoice_terms_changed", "O texto da autorização mudou. Recarregue a página, leia o texto novo e autorize de novo.");
        }

        var now = clock.GetUtcNow();
        var granted = account.GrantAutoInvoice(me, now, input.DailyCount, input.DailyAmount, input.FailureLimit);
        if (granted.IsFailure)
        {
            return granted.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);

        // CA 11: os Proprietários são avisados (sem dado do comprador; o nome de quem autorizou e o da conta).
        var who = await users.DisplayNameAsync(me, cancellationToken) ?? "Uma pessoa";
        var title = $"{who} autorizou a emissão sem clique das notas da conta {account.DisplayName}: até {account.AutoInvoiceDailyCount} notas por dia.";
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            await notifications.NotifyOnceAsync(owner, AuthorizedNotification, title, AccountLink + account.Id,
                "mkt-auto-invoice-on:" + account.Id.ToString("N") + ":" + now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), cancellationToken);
        }

        return await ViewAsync(account, cancellationToken);
    }

    /// <summary>Pausa imediata da conta (sem 2FA). Sem consentimento ou já pausada: 409.</summary>
    public async Task<Result<ChannelAutoInvoiceView>> PauseAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para pausar.");
        }

        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return NotFound();
        }

        if (!account.PauseAutoInvoice(me, clock.GetUtcNow(), "Pausada por pessoa."))
        {
            return Error.Conflict("auto_invoice_not_running", "A emissão sem clique desta conta não está rodando.");
        }

        await db.SaveChangesAsync(cancellationToken);
        await NotifyStopAsync(me, account.AutoInvoiceBy is { } consenter ? [consenter] : [], $"pausou a emissão sem clique da conta {account.DisplayName}.",
            AccountLink + account.Id, "pause:" + account.Id.ToString("N"), cancellationToken);
        return await ViewAsync(account, cancellationToken);
    }

    /// <summary>Desligar (revogar) sem 2FA: o consentimento acaba; voltar é autorizar de novo. Já desligado: devolve como está.</summary>
    public async Task<Result<ChannelAutoInvoiceView>> RevokeAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para desligar.");
        }

        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return NotFound();
        }

        var consenterBefore = account.AutoInvoiceBy;
        if (account.EndAutoInvoice(me, clock.GetUtcNow(), ChannelAutoInvoiceRules.Revoked))
        {
            await db.SaveChangesAsync(cancellationToken);
            await NotifyStopAsync(me, consenterBefore is { } consenter ? [consenter] : [], $"desligou a emissão sem clique da conta {account.DisplayName}.",
                AccountLink + account.Id, "revoke:" + account.Id.ToString("N"), cancellationToken);
        }

        return await ViewAsync(account, cancellationToken);
    }

    public async Task<ChannelAutoInvoiceGeneralView> GeneralAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var by = settings?.AutoInvoicePausedBy is { } id ? await users.DisplayNameAsync(id, cancellationToken) : null;
        var edit = await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken);
        return new ChannelAutoInvoiceGeneralView(settings?.AutoInvoicePausedAt, by, edit, edit && await permissions.HasPermissionAsync("fiscal", "approve", cancellationToken));
    }

    /// <summary>Pausa geral imediata (sem 2FA); retomar (<see cref="ResumeAllAsync"/>) pede o mesmo que autorizar.</summary>
    public Task<Result<ChannelAutoInvoiceGeneralView>> PauseAllAsync(CancellationToken cancellationToken = default) =>
        SetGeneralAsync(pause: true, cancellationToken);

    public Task<Result<ChannelAutoInvoiceGeneralView>> ResumeAllAsync(CancellationToken cancellationToken = default) =>
        SetGeneralAsync(pause: false, cancellationToken);

    private async Task<Result<ChannelAutoInvoiceGeneralView>> SetGeneralAsync(bool pause, CancellationToken ct)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema.");
        }

        var settings = await db.ChannelOrderSettings.FirstOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = ChannelOrderSettings.Default();
            db.ChannelOrderSettings.Add(settings);
        }

        var now = clock.GetUtcNow();
        if (pause ? settings.PauseAutoInvoice(me, now) : settings.ResumeAutoInvoice(me, now))
        {
            await db.SaveChangesAsync(ct);
            if (pause)
            {
                var consenters = await db.ChannelAccounts.AsNoTracking().Where(a => a.AutoInvoice && a.AutoInvoiceBy != null).Select(a => a.AutoInvoiceBy!.Value).Distinct().ToListAsync(ct);
                await NotifyStopAsync(me, consenters, "pausou a emissão sem clique em todas as contas.", "/app/canais/contas", "pause-all", ct);
            }
        }

        return await GeneralAsync(ct);
    }

    /// <summary>
    /// Revisão: quem autorizou e os Proprietários sabem quando outra pessoa para a emissão sem clique (pausa ou desligamento). Quem fez a ação não é avisado;
    /// o texto leva só o nome de quem parou e o da conta.
    /// </summary>
    private async Task NotifyStopAsync(Guid me, IReadOnlyCollection<Guid> consenters, string what, string link, string key, CancellationToken ct)
    {
        var who = await users.DisplayNameAsync(me, ct) ?? "Uma pessoa";
        var at = clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        foreach (var user in (await users.OwnerIdsAsync(ct)).Concat(consenters).Distinct().Where(u => u != me))
        {
            await notifications.NotifyOnceAsync(user, StoppedNotification, who + " " + what, link, "mkt-auto-invoice-" + key + ":" + user.ToString("N") + ":" + at, ct);
        }
    }

    private async Task<ChannelAutoInvoiceView> ViewAsync(ChannelAccount a, CancellationToken ct)
    {
        var dayStart = BusinessTime.StartOfDayUtc(BusinessTime.Today(clock));
        var claimed = db.ChannelOrders.AsNoTracking().Where(o => o.AccountId == a.Id && o.AutoInvoiceClaimedAt >= dayStart);
        var today = new { Count = await claimed.CountAsync(ct), Amount = await claimed.SumAsync(o => o.AutoInvoiceAmount ?? 0m, ct) };
        var general = await db.ChannelOrderSettings.AsNoTracking().Select(s => s.AutoInvoicePausedAt).FirstOrDefaultAsync(ct);
        var by = a.AutoInvoiceBy is { } id ? await users.DisplayNameAsync(id, ct) : null;
        var edit = await permissions.HasPermissionAsync("marketplaces", "edit", ct);
        var approve = await permissions.HasPermissionAsync("fiscal", "approve", ct);
        return new ChannelAutoInvoiceView(a.AutoInvoice, by, a.AutoInvoiceAt, ChannelAutoInvoiceRules.Terms, ChannelAutoInvoiceRules.TermsHash, a.AutoInvoiceTerms, a.AutoInvoiceDailyCount, a.AutoInvoiceDailyAmount,
            a.AutoInvoiceFailureLimit, a.AutoInvoiceFailures, a.AutoInvoicePausedAt, a.AutoInvoicePauseReason, a.AutoInvoiceEndedAt, a.AutoInvoiceEndReason,
            today.Count, today.Amount, general, a.Status.ToString(), a.Version, edit && approve && a.Status == ChannelAccountStatus.Connected, edit);
    }

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
