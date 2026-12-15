using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application.PartnerLimits;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BemAqui.Finance.Application.PartnerReceivables;

/// <summary>
/// INT-18: o teto de baixas automáticas na escrita do título. A conferência e a reserva do consumo correm na transação do título (sob a trava dele); acima do teto,
/// ou num cancelamento acima da alçada, a operação é gravada aguardando aprovação e o título não muda.
/// </summary>
public sealed partial class PartnerReceivableService
{
    /// <summary>Aviso (sino) a quem tem <c>finance.approve</c> da primeira operação aguardando do dia; as seguintes num resumo por hora (CA 20).</summary>
    public const string PendingNotification = "finance.partner_operation_pending";

    /// <summary>Aviso aos Proprietários do teto que nasceu (CA 6) e do que foi alterado (CA 11).</summary>
    public const string LimitNotification = "finance.partner_limit";

    /// <summary>Aviso dos 80% em 5 dias do mês (CA 19), também categoria da Minha pauta.</summary>
    public const string LimitNearNotification = "finance.partner_limit_near";

    public const string AwaitingMessage =
        "Este título tem uma operação do aplicativo aguardando aprovação no ERP. Aguarde a decisão (GET /pending-operations/{id}) antes de enviar outra mudança.";

    /// <summary>Fila de aprovação no ERP.</summary>
    public const string QueueLink = "/app/financeiro/baixas-de-aplicativos";

    internal static readonly JsonSerializerOptions BodyJson = new(JsonSerializerDefaults.Web);

    /// <summary>Página do aplicativo, aba "Limites de baixa".</summary>
    public static string LimitsLink(string clientId) => "/app/configuracoes/integracoes/aplicativos/" + Uri.EscapeDataString(clientId) + "?aba=limites-de-baixa";

    /// <summary>O que o teto decidiu: <c>Reason</c> nulo = passou (com o consumo reservado, se o teto vale).</summary>
    internal sealed record LimitDecision(string? Reason, bool Active, bool Born, PartnerLimitReservation? Reservation, PartnerLimitValues Values);

    private async Task<LimitDecision> GateAsync(ConnectedAppGrant grant, decimal amount, CancellationToken ct)
    {
        var state = await limits.StateAsync(grant.ClientId, ct);
        if (!state.Active)
        {
            return new LimitDecision(null, false, state.Born, null, state.Values);
        }

        var reservation = await limits.ReserveAsync(grant.ClientId, state.Values, amount, ct);
        return new LimitDecision(reservation.Reason, true, state.Born, reservation, state.Values);
    }

    /// <summary>
    /// A operação já registrada para este corpo (CA 10 e 23): a aguardando (com <paramref name="kind"/> de cancelamento, qualquer cancelamento aguardando) ou a recusada
    /// com o mesmo corpo. A não executada não volta: o reenvio é avaliado de novo.
    /// </summary>
    private async Task<PartnerPendingOperation?> ReplayAsync(PartnerReceivable partner, string? kind, string hash, CancellationToken ct)
    {
        var ops = db.PartnerPendingOperations.AsNoTracking().Where(o => o.PartnerReceivableId == partner.Id);
        ops = kind is null ? ops.Where(o => o.Kind != PartnerOperationKinds.Cancel) : ops.Where(o => o.Kind == kind);
        if (kind == PartnerOperationKinds.Cancel
            && await ops.Where(o => o.Status == PartnerOperationStatuses.Pending).FirstOrDefaultAsync(ct) is { } waiting)
        {
            return waiting;
        }

        return await ops.Where(o => o.BodyHash == hash && (o.Status == PartnerOperationStatuses.Pending || o.Status == PartnerOperationStatuses.Rejected))
            .OrderByDescending(o => o.RequestedAt).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Revisão de segurança (M1): existe alguma operação recusada deste tipo no título? Então a nova do mesmo tipo (outro corpo, valor ou teto livre) vai sempre para
    /// aprovação (<c>after_rejection</c>): uma recusa não se contorna reenviando de outro jeito. Reenvio com <c>externalId</c> novo é risco aceito (INT-18, story).
    /// </summary>
    private Task<bool> RejectedBeforeAsync(PartnerReceivable partner, string kind, CancellationToken ct) =>
        db.PartnerPendingOperations.AsNoTracking().AnyAsync(o => o.PartnerReceivableId == partner.Id && o.Kind == kind && o.Status == PartnerOperationStatuses.Rejected, ct);

    private static string CancelHash(PartnerReceivableCancelBody body) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("cancel:" + body.Reason!.Trim())));

    private PartnerPendingOperation NewOperation(ConnectedAppGrant grant, PartnerReceivable partner, Receivable receivable, string kind, bool createsTitle, string reason,
        decimal amount, Guid? bankAccountId, DateOnly? paidOn, object body, string hash, DateTimeOffset now)
    {
        var operation = new PartnerPendingOperation
        {
            AppId = grant.AppId, ClientId = grant.ClientId, AppName = grant.AppName, ConnectionId = grant.ConnectionId, GrantorId = grant.GrantorId, ExternalId = partner.ExternalId,
            PartnerReceivableId = partner.Id, ReceivableId = receivable.Id, Kind = kind, CreatesTitle = createsTitle, Reason = reason, Amount = amount, BankAccountId = bankAccountId,
            PaidOn = paidOn, Competence = partner.Competence, Body = JsonSerializer.Serialize(body, body.GetType(), BodyJson), BodyHash = hash, RequestedAt = now,
        };
        db.PartnerPendingOperations.Add(operation);
        return operation;
    }

    /// <summary>Grava a operação aguardando (o título não muda), confirma e avisa (CA 7 e 20). Duas iguais ao mesmo tempo: o índice único parcial barra a segunda.</summary>
    private async Task<Result<(PartnerReceivableOutcome Outcome, PartnerReceivableView View)>> SavePendingAsync(ConnectedAppGrant grant, PartnerReceivable partner,
        PartnerPendingOperation operation, LimitDecision? gate, IDbContextTransaction? transaction, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            return Error.Conflict(NotEditableCode, AwaitingMessage);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        await AfterLimitAsync(grant, gate, operation, ct);
        return (PartnerReceivableOutcome.PendingApproval, await ViewAsync(partner, operation, ct));
    }

    /// <summary>Depois do commit: o teto que nasceu (CA 6), os 80% em 5 dias do mês (CA 19) e a operação aguardando (CA 20). Avisos gravam já, uma vez por chave.</summary>
    private async Task AfterLimitAsync(ConnectedAppGrant grant, LimitDecision? gate, PartnerPendingOperation? pending, CancellationToken ct)
    {
        if (gate is { Born: true })
        {
            await NotifyBornAsync(notifications, users, grant.ClientId, grant.AppName, gate.Values, ct);
        }

        if (gate is { Reservation.BecameNear: true })
        {
            await NotifyNearAsync(grant, gate.Values, ct);
        }

        if (pending is not null)
        {
            await NotifyPendingAsync(grant, pending, ct);
        }
    }

    /// <summary>O teto nasceu ligado (CA 6): os Proprietários sabem que podem ajustar. Uma vez por aplicativo.</summary>
    internal static async Task NotifyBornAsync(BemAqui.BuildingBlocks.Notifications.INotificationService notifications, BemAqui.BuildingBlocks.Identity.IUserDirectory users,
        string clientId, string appName, PartnerLimitValues values, CancellationToken ct)
    {
        var title = $"O teto de baixas automáticas do aplicativo {appName} foi ligado: {PartnerLimitRules.Describe(values)}. Acima disso, a baixa espera a sua aprovação. Você pode ajustar.";
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            await notifications.NotifyOnceAsync(owner, LimitNotification, title, LimitsLink(clientId), "partner-limit-born:" + clientId, ct);
        }
    }

    private async Task NotifyNearAsync(ConnectedAppGrant grant, PartnerLimitValues values, CancellationToken ct)
    {
        var today = BusinessTime.Today(clock);
        var days = await limits.NearDaysAsync(grant.ClientId, today, ct);
        if (days < PartnerLimitRules.NearDaysPerMonth)
        {
            return;
        }

        var suggestion = await limits.SuggestionAsync(grant.ClientId, ct);
        var trend = PartnerLimitRules.Trend(await limits.MonthlyAveragesAsync(grant.ClientId, today, ct));
        var basic = $"O aplicativo {grant.AppName} passou de 80% do teto de baixas em {days.ToString(CultureInfo.InvariantCulture)} dias deste mês. {trend}";
        var withMoney = basic
            + (suggestion is null ? string.Empty : $" Sugestão de teto: {PartnerLimitRules.Describe(new PartnerLimitValues(true, suggestion.DailyCount, suggestion.DailyAmount, suggestion.SingleAmount))}.");
        // Revisão de segurança (B1): quem não vê o Financeiro recebe só as quantidades, sem R$.
        var seeMoney = new HashSet<Guid>(await users.UsersWithPermissionAsync("finance.view", ct));
        var key = "partner-limit-near:" + grant.ClientId + ":" + today.ToString("yyyyMM", CultureInfo.InvariantCulture);
        foreach (var user in await users.UsersWithPermissionAsync("partner_apps.set_limits", ct))
        {
            await notifications.NotifyOnceAsync(user, LimitNearNotification, seeMoney.Contains(user) ? withMoney : basic, LimitsLink(grant.ClientId) + "&sugestao=1", key, ct);
        }
    }

    private async Task NotifyPendingAsync(ConnectedAppGrant grant, PartnerPendingOperation operation, CancellationToken ct)
    {
        var recipients = await users.UsersWithPermissionAsync("finance.approve", ct);
        if (recipients.Count == 0)
        {
            return;
        }

        // Revisão de segurança (B1): o aviso sem R$ vai a quem não vê o Financeiro.
        var seeMoney = new HashSet<Guid>(await users.UsersWithPermissionAsync("finance.view", ct));

        var today = BusinessTime.Today(clock);
        var since = BusinessTime.StartOfDayUtc(today);
        var count = await db.PartnerPendingOperations.AsNoTracking().CountAsync(o => o.AppId == grant.AppId && o.RequestedAt >= since, ct);
        if (count <= 1)
        {
            var number = await db.Receivables.AsNoTracking().Where(r => r.Id == operation.ReceivableId).Select(r => r.Number).FirstOrDefaultAsync(ct);
            var reasonText = PartnerLimitRules.ReasonText(operation.Reason).ToLowerInvariant();
            var title = $"{grant.AppName}: {PartnerOperationTexts.Kind(operation.Kind)} de {ReceivableService.Money(operation.Amount)} no título {number} aguarda aprovação ({reasonText}).";
            var plain = $"{grant.AppName}: {PartnerOperationTexts.Kind(operation.Kind)} no título {number} aguarda aprovação ({reasonText}).";
            var key = "partner-pending-day:" + grant.AppId.ToString("N") + ":" + today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            foreach (var user in recipients)
            {
                await notifications.NotifyOnceAsync(user, PendingNotification, seeMoney.Contains(user) ? title : plain, QueueLink, key, ct);
            }

            return;
        }

        var hour = BusinessTime.ToBusiness(clock.GetUtcNow()).ToString("yyyyMMddHH", CultureInfo.InvariantCulture);
        var summary = $"{grant.AppName}: {count.ToString(CultureInfo.InvariantCulture)} operações aguardando aprovação hoje. Confira a fila.";
        foreach (var user in recipients)
        {
            await notifications.NotifyGroupedAsync(user, PendingNotification, summary, QueueLink, "partner-pending-hour:" + grant.AppId.ToString("N") + ":" + hour, ct);
        }
    }
}

/// <summary>Textos das operações do aplicativo (fila, avisos e ajuda).</summary>
public static class PartnerOperationTexts
{
    public static string Kind(string kind) => kind switch
    {
        PartnerOperationKinds.Settle => "baixa",
        PartnerOperationKinds.Cancel => "cancelamento",
        PartnerOperationKinds.Reduce => "redução de valor",
        _ => kind,
    };

    public static string Status(string status) => status switch
    {
        PartnerOperationStatuses.Pending => "Aguardando aprovação",
        PartnerOperationStatuses.Approved => "Aprovada",
        PartnerOperationStatuses.Rejected => "Recusada",
        PartnerOperationStatuses.NotExecuted => "Não executada",
        _ => status,
    };
}
