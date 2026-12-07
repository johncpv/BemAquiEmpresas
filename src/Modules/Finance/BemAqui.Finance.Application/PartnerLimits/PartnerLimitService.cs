using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application.PartnerLimits;

/// <summary>Estatística dos últimos 3 meses (CA 4); valores nulos sem <c>finance.view</c>.</summary>
public sealed record PartnerLimitStatsView(
    int Days, decimal AverageCount, int MaxCount, decimal P95Count, decimal? AverageAmount, decimal? MaxAmount, decimal? P95Amount, decimal? P95Single);

/// <summary>Sugestão de teto ≈ 2 × p95 (CA 4); valores nulos sem <c>finance.view</c>.</summary>
public sealed record PartnerLimitSuggestionView(int DailyCount, decimal? DailyAmount, decimal? SingleAmount);

/// <summary>
/// Seção "Limites de baixa automática" do aplicativo (INT-18 CA 1, 4, 5 e 30). Sem <c>finance.view</c>, os valores vêm nulos (<c>ValuesHidden</c>) e só a quantidade
/// aparece. <c>Exists</c> falso: o teto ainda não nasceu (vale o padrão do tenant, falha fechada). <c>StartsOn</c>: aplicativo já conectado, teto a partir deste dia.
/// </summary>
public sealed record PartnerLimitView(
    string ClientId, string AppName, bool Exists, bool Enabled, int DailyCount, decimal? DailyAmount, decimal? SingleAmount, DateOnly? StartsOn, DateTimeOffset? ChangedAt,
    string? ChangedByName, int TodayCount, decimal? TodayAmount, int PendingCount, PartnerLimitStatsView? Stats, PartnerLimitSuggestionView? Suggestion, string? NoHistoryMessage,
    bool ValuesHidden, bool CanEdit, bool CanEditValues, bool CanLoosen);

/// <summary>Gravação da seção (CA 11 e 30). Sem <c>finance.view</c>, os valores não vão (ficam como estão).</summary>
public sealed record PartnerLimitInput(bool Enabled, int DailyCount, decimal? DailyAmount, decimal? SingleAmount);

/// <summary>
/// Teto de baixas automáticas pela API de pessoas (INT-18 CA 1, 4, 5, 11 e 30). Ler: <c>partner_apps.view</c>; gravar: <c>partner_apps.set_limits</c> com 2FA recente
/// (na rota); afrouxar (subir qualquer limite ou desligar) também exige <c>finance.approve</c>; mexer nos valores, <c>finance.view</c>. A auditoria antes/depois sai da
/// entidade de configuração (<c>IAuditable</c>); a alteração fica também em <see cref="PartnerLimitChange"/> (segregação D13) e avisa os Proprietários.
/// </summary>
public sealed class PartnerLimitService(
    IFinanceDb db, IPartnerAppAccess access, PartnerLimitGate gate, IPermissionChecker permissions, ICurrentUser currentUser, IUserDirectory users,
    INotificationService notifications, TimeProvider clock)
{
    public const string NoHistoryMessage = "A sugestão aparece depois de 30 dias de uso.";
    public const string LoosenForbiddenMessage = "Para subir um limite ou desligar o teto você precisa também da permissão de aprovar no Financeiro (finance.approve).";
    public const string ValuesForbiddenMessage = "Para mudar os valores do teto você precisa ver o Financeiro (finance.view).";

    public async Task<Result<PartnerLimitView>> GetAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (await access.FindVisibleAsync(clientId, cancellationToken) is not { } definition)
        {
            return PartnerAppErrors.NotFound;
        }

        return await ViewAsync(clientId, definition.Name, cancellationToken);
    }

    public async Task<Result<PartnerLimitView>> SaveAsync(string clientId, PartnerLimitInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await access.FindVisibleAsync(clientId, cancellationToken) is not { } definition)
        {
            return PartnerAppErrors.NotFound;
        }

        var seeValues = await permissions.HasPermissionAsync("finance", StandardActions.View, cancellationToken);

        // Revisão de segurança (M2): a linha fica travada (FOR UPDATE) até a gravação, para o "antes" e o "afrouxar" serem calculados sobre o valor que de fato será trocado.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var locked = await db.PartnerAccountSettings.FromSql($"SELECT * FROM finance.partner_account_settings WHERE client_id = {clientId} FOR UPDATE").ToListAsync(cancellationToken);
        var settings = locked.FirstOrDefault();
        var before = await CurrentAsync(settings, clientId, cancellationToken);
        if (!seeValues && (input.DailyAmount is { } a && a != before.DailyAmount || input.SingleAmount is { } s && s != before.SingleAmount))
        {
            return Error.Forbidden(Error.Codes.Forbidden, ValuesForbiddenMessage);
        }

        var after = new PartnerLimitValues(input.Enabled, input.DailyCount, seeValues ? input.DailyAmount ?? before.DailyAmount : before.DailyAmount,
            seeValues ? input.SingleAmount ?? before.SingleAmount : before.SingleAmount);
        if (Invalid(after) is { } invalid)
        {
            return invalid;
        }

        if (PartnerLimitRules.IsLoosening(before, after) && !await permissions.HasPermissionAsync("finance", StandardActions.Approve, cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, LoosenForbiddenMessage);
        }

        if (before == after && settings is { LimitDailyCount: not null })
        {
            return await ViewAsync(clientId, definition.Name, cancellationToken);
        }

        var now = clock.GetUtcNow();
        var userId = currentUser.UserId ?? Guid.Empty;
        if (settings is null)
        {
            settings = new PartnerAccountSettings { ClientId = clientId };
            db.PartnerAccountSettings.Add(settings);
        }

        settings.LimitEnabled = after.Enabled;
        settings.LimitDailyCount = after.DailyCount;
        settings.LimitDailyAmount = after.DailyAmount;
        settings.LimitSingleAmount = after.SingleAmount;
        settings.LimitStartsOn = null; // a pessoa decidiu: vale já (CA 31)
        settings.LimitChangedAt = now;
        settings.LimitChangedBy = userId;
        var summary = PartnerLimitRules.ChangeSummary(definition.Name, before, after);
        db.PartnerLimitChanges.Add(new PartnerLimitChange { ClientId = clientId, ChangedBy = userId, ChangedAt = now, Summary = summary.Length <= 500 ? summary : summary[..500] });

        // CA 11: os Proprietários sabem de toda mudança (inclusive desligar), com o resumo; o aviso grava junto com a mudança.
        var link = PartnerReceivableService.LimitsLink(clientId);
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            notifications.Notify(owner, PartnerReceivableService.LimitNotification, summary, link);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is DbUpdateConcurrencyException || ex is DbUpdateException dbEx && BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(dbEx))
        {
            return Error.Conflict("concurrency_conflict", "Outra pessoa mudou o teto ao mesmo tempo. Recarregue e tente de novo.");
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return await ViewAsync(clientId, definition.Name, cancellationToken);
    }

    private static Error? Invalid(PartnerLimitValues values)
    {
        if (values.DailyCount < 1 || values.DailyCount > PartnerLimitRules.MaxDailyCount)
        {
            return ReceivableService.Invalid("dailyCount", $"Informe de 1 a {PartnerLimitRules.MaxDailyCount:N0} baixas por dia.");
        }

        if (values.DailyAmount <= 0 || values.DailyAmount > PartnerLimitRules.MaxAmount || decimal.Round(values.DailyAmount, 2) != values.DailyAmount)
        {
            return ReceivableService.Invalid("dailyAmount", "Informe um valor por dia maior que zero, com até 2 casas.");
        }

        if (values.SingleAmount <= 0 || values.SingleAmount > PartnerLimitRules.MaxAmount || decimal.Round(values.SingleAmount, 2) != values.SingleAmount)
        {
            return ReceivableService.Invalid("singleAmount", "Informe um valor máximo de uma baixa maior que zero, com até 2 casas.");
        }

        return values.SingleAmount > values.DailyAmount
            ? ReceivableService.Invalid("singleAmount", "O valor máximo de uma baixa não pode passar do valor total por dia.")
            : null;
    }

    /// <summary>O teto que vale agora, sem gravar: o salvo; sem linha ou sem valores, o padrão do tenant (com a sugestão, para o já conectado).</summary>
    private async Task<PartnerLimitValues> CurrentAsync(PartnerAccountSettings? settings, string clientId, CancellationToken ct)
    {
        if (settings is { LimitDailyCount: { } count, LimitDailyAmount: { } daily, LimitSingleAmount: { } single })
        {
            return new PartnerLimitValues(settings.LimitEnabled, count, daily, single);
        }

        var defaults = await gate.DefaultsAsync(ct);
        var initial = settings?.LimitStartsOn is null ? defaults : PartnerLimitRules.Initial(defaults, await gate.SuggestionAsync(clientId, ct));
        return initial with { Enabled = settings?.LimitEnabled ?? true };
    }

    private async Task<PartnerLimitView> ViewAsync(string clientId, string appName, CancellationToken ct)
    {
        var settings = await db.PartnerAccountSettings.AsNoTracking().FirstOrDefaultAsync(s => s.ClientId == clientId, ct);
        var values = await CurrentAsync(settings, clientId, ct);
        var seeValues = await permissions.HasPermissionAsync("finance", StandardActions.View, ct);
        var canEdit = await permissions.HasPermissionAsync("partner_apps", "set_limits", ct);
        var canLoosen = await permissions.HasPermissionAsync("finance", StandardActions.Approve, ct);
        var usage = await gate.UsageAsync(clientId, BusinessTime.Today(clock), ct);
        var pending = await db.PartnerPendingOperations.AsNoTracking().CountAsync(o => o.ClientId == clientId && o.Status == PartnerOperationStatuses.Pending, ct);
        var stats = await gate.StatsAsync(clientId, ct);
        var suggestion = stats is null ? null : PartnerLimitRules.Suggest(stats);
        var changedBy = settings?.LimitChangedBy is { } by ? await users.DisplayNameAsync(by, ct) : null;
        return new PartnerLimitView(clientId, appName, settings is { LimitDailyCount: not null }, values.Enabled, values.DailyCount, seeValues ? values.DailyAmount : null,
            seeValues ? values.SingleAmount : null, settings?.LimitStartsOn, settings?.LimitChangedAt, changedBy, usage.Count, seeValues ? usage.Amount : null, pending,
            stats is null
                ? null
                : new PartnerLimitStatsView(stats.Days, stats.AverageCount, stats.MaxCount, stats.P95Count, seeValues ? stats.AverageAmount : null,
                    seeValues ? stats.MaxAmount : null, seeValues ? stats.P95Amount : null, seeValues ? stats.P95Single : null),
            suggestion is null
                ? null
                : new PartnerLimitSuggestionView(suggestion.DailyCount, seeValues ? suggestion.DailyAmount : null, seeValues ? suggestion.SingleAmount : null),
            stats is null ? NoHistoryMessage : null, !seeValues, canEdit, canEdit && seeValues, canLoosen);
    }
}
