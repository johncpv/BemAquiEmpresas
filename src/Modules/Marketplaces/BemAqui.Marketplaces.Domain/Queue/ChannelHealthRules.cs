namespace BemAqui.Marketplaces.Domain;

/// <summary>Chip único de saúde por conta (MKT-00d2): "Tudo certo", "Atenção", "Parado" e, com o módulo do canal desligado, "Canal não liberado" (não é "Parado").</summary>
public enum HealthChip
{
    Ok,
    Attention,
    Stopped,
    NotReleased,
}

/// <summary>Códigos do motivo do chip. O texto de cada um é fixo no front; a API só manda o código e, quando couber, um número ou um instante.</summary>
public static class HealthReasons
{
    public const string Ok = "ok";
    public const string NotReleased = "not_released";
    public const string AccessExpired = "access_expired";
    public const string AccountPaused = "account_paused";
    public const string QueueStopped = "queue_stopped";
    public const string AppPaused = "app_paused";
    public const string Throttled = "throttled";
    public const string CallsFailed = "calls_failed";
    public const string AccessExpiring = "access_expiring";
    public const string QueueDelayed = "queue_delayed";
}

/// <summary>O que o chip lê de uma conta: só números, instantes e situações (nada de texto do canal). <see cref="DelayMinutes"/> é a idade do pedido vencido mais antigo.</summary>
public sealed record HealthInputs(
    ChannelAccountStatus Status, bool ChannelReleased, bool AppPaused, DateTimeOffset? ThrottledUntil, int PendingDue, int DelayMinutes, int OpenProblems, int? AccessDaysLeft);

/// <summary>Resposta do chip: o chip, o motivo (código) e, no máximo, um número ou um instante para o texto fixo.</summary>
public sealed record HealthVerdict(HealthChip Chip, string Reason, int? Count = null, DateTimeOffset? At = null);

/// <summary>Limites do chip, de configuração: a partir de quantos minutos de atraso a fila pede "Atenção" ou "Parado", e quantos dias antes o acesso a vencer avisa.</summary>
public sealed record HealthThresholds(int QueueAttentionMinutes, int QueueStoppedMinutes, int AccessWarningDays);

/// <summary>
/// Regra pura do chip de saúde (testada em unidade). Ordem de precedência, da mais grave para a mais leve: canal não liberado, acesso vencido, conta pausada,
/// fila parada, aplicativo pausado, canal pediu para ir devagar, chamadas que falharam, acesso a vencer, fila atrasada, tudo certo. O aplicativo pausado é do
/// nosso lado (S-1): fica em "Atenção", nunca muda a situação da conta.
/// </summary>
public static class ChannelHealthRules
{
    public static HealthVerdict Evaluate(HealthInputs i, HealthThresholds t, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(i);
        ArgumentNullException.ThrowIfNull(t);
        if (!i.ChannelReleased)
        {
            return new HealthVerdict(HealthChip.NotReleased, HealthReasons.NotReleased);
        }

        if (i.Status == ChannelAccountStatus.AccessExpired)
        {
            return new HealthVerdict(HealthChip.Stopped, HealthReasons.AccessExpired);
        }

        if (i.Status == ChannelAccountStatus.Paused)
        {
            return new HealthVerdict(HealthChip.Stopped, HealthReasons.AccountPaused);
        }

        if (i.PendingDue > 0 && i.DelayMinutes >= t.QueueStoppedMinutes)
        {
            return new HealthVerdict(HealthChip.Stopped, HealthReasons.QueueStopped, i.PendingDue);
        }

        if (i.AppPaused)
        {
            return new HealthVerdict(HealthChip.Attention, HealthReasons.AppPaused);
        }

        if (i.ThrottledUntil is { } until && until > now)
        {
            return new HealthVerdict(HealthChip.Attention, HealthReasons.Throttled, null, until);
        }

        if (i.OpenProblems > 0)
        {
            return new HealthVerdict(HealthChip.Attention, HealthReasons.CallsFailed, i.OpenProblems);
        }

        if (i.AccessDaysLeft is { } days && days < t.AccessWarningDays)
        {
            return new HealthVerdict(HealthChip.Attention, HealthReasons.AccessExpiring, Math.Max(0, days));
        }

        if (i.PendingDue > 0 && i.DelayMinutes >= t.QueueAttentionMinutes)
        {
            return new HealthVerdict(HealthChip.Attention, HealthReasons.QueueDelayed, i.PendingDue);
        }

        return new HealthVerdict(HealthChip.Ok, HealthReasons.Ok);
    }

    /// <summary>Dias inteiros que faltam para o acesso vencer (arredonda para cima: "vence em 1 dia" até o último instante); nulo quando não há data conhecida.</summary>
    public static int? DaysLeft(DateTimeOffset? expiresAt, DateTimeOffset now) =>
        expiresAt is { } at ? (at <= now ? 0 : (int)Math.Ceiling((at - now).TotalDays)) : null;
}
