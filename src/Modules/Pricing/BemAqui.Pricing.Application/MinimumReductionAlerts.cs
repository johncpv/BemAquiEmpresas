using System.Globalization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Auditing;

namespace BemAqui.Pricing.Application;

/// <summary>
/// Revisão de segurança da PRC-04 (M5): baixar a margem mínima ou o mínimo fixo (política, exceção de categoria ou ficha) abre espaço para vender mais
/// barato sem aprovação. A cada redução, o Proprietário é avisado com o valor de antes e o de depois, e o histórico do registro ganha o evento legível
/// "Reduziu o preço mínimo". Tirar o mínimo (vazio) também é redução. Chamado depois de gravar.
/// </summary>
public sealed class MinimumReductionAlerts(IUserDirectory users, INotificationService notifications, IAuditWriter audit, ICurrentUser currentUser, TimeProvider clock)
{
    public const string AuditAction = "MinimumLowered";
    public const string NotificationType = "pricing.minimum_lowered";

    /// <summary>Redução: havia mínimo e agora não há, ou ficou menor.</summary>
    public static bool IsReduction(decimal? before, decimal? after) => before is { } b && (after is not { } a || a < b);

    /// <summary>Texto do valor: percentual (margem) ou reais (mínimo fixo); vazio = "sem mínimo".</summary>
    public static string Show(decimal? value, bool percent) => value is not { } v
        ? "sem mínimo"
        : percent ? v.ToString("0.##", CultureInfo.GetCultureInfo("pt-BR")) + "%" : v.ToString("C", CultureInfo.GetCultureInfo("pt-BR"));

    /// <summary>Confere uma mudança (campo e valores) e, se for redução, avisa e registra. <paramref name="where"/> diz onde ("Política de preço", "Ficha de X").</summary>
    public async Task CheckAsync(string entity, Guid entityId, string where, string field, decimal? before, decimal? after, bool percent, string link, CancellationToken ct)
    {
        if (!IsReduction(before, after))
        {
            return;
        }

        var text = $"{where}: {field} baixou de {Show(before, percent)} para {Show(after, percent)}.";
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            await notifications.NotifyOnceAsync(owner, NotificationType, text, link,
                $"pricing.minimum_lowered:{entityId:N}:{field}:{clock.GetUtcNow().UtcTicks}:{currentUser.UserId}", ct);
        }

        await audit.RecordEventAsync(entity, entityId.ToString(), AuditAction, new Dictionary<string, object?>
        {
            ["campo"] = field, ["antes"] = Show(before, percent), ["depois"] = Show(after, percent), ["descricao"] = text,
        }, ct);
    }
}
