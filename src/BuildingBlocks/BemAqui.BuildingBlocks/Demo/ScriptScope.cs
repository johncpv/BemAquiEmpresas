using BemAqui.BuildingBlocks.Time;

namespace BemAqui.BuildingBlocks.Demo;

/// <summary>
/// Quadro de execução de um roteiro de demonstração (DEMO-03, ADR 0063 §3): o tenant, a hora simulada e quem está agindo. Só o motor de
/// roteiros abre um quadro; request de usuário e job comum nunca enxergam um (o <see cref="ScriptScope.Current"/> fica null).
/// </summary>
public sealed class ScriptFrame
{
    internal ScriptFrame(Guid tenantId, DateTimeOffset now)
    {
        TenantId = tenantId;
        Now = now;
    }

    public Guid TenantId { get; }

    /// <summary>Hora simulada (UTC). Avança só pelo roteiro (<see cref="ScriptScope.At"/> e <see cref="ScriptScope.Advance"/>).</summary>
    public DateTimeOffset Now { get; internal set; }

    /// <summary>Usuário do roteiro que está agindo (auditoria e regras de quem aprova); null age como sistema.</summary>
    public Guid? ActorUserId { get; internal set; }
}

/// <summary>
/// Relógio e ator do roteiro, por <see cref="AsyncLocal{T}"/>: valem no fluxo assíncrono que abriu o quadro e somem ao sair dele. O
/// <see cref="ScopedTimeProvider"/> devolve a hora do quadro quando há um, e a do sistema quando não há.
/// </summary>
public static class ScriptScope
{
    private static readonly AsyncLocal<ScriptFrame?> Frame = new();

    public static ScriptFrame? Current => Frame.Value;

    /// <summary>Abre o quadro do roteiro no tenant, com a hora inicial. Quadro dentro de quadro é erro: o roteiro roda um dia por vez.</summary>
    public static IDisposable Enter(Guid tenantId, DateTimeOffset now)
    {
        if (Frame.Value is not null)
        {
            throw new InvalidOperationException("Já existe um roteiro em execução neste fluxo.");
        }

        Frame.Value = new ScriptFrame(tenantId, now.ToUniversalTime());
        return new Exit();
    }

    /// <summary>Hora local de São Paulo no dia simulado (ex.: 9h30 do dia), gravada em UTC. Nunca volta no tempo.</summary>
    public static void At(DateOnly day, int hour, int minute = 0)
    {
        var frame = Require();
        var local = new DateTime(day, new TimeOnly(hour, minute), DateTimeKind.Unspecified);
        var utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, BusinessTime.Zone), TimeSpan.Zero);
        if (utc > frame.Now)
        {
            frame.Now = utc;
        }
    }

    public static void Advance(TimeSpan by)
    {
        if (by < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(by), "O relógio do roteiro não volta.");
        }

        Require().Now += by;
    }

    /// <summary>Troca quem está agindo (o vendedor, o caixa, o financeiro). null volta a ser o sistema.</summary>
    public static void ActAs(Guid? userId) => Require().ActorUserId = userId;

    private static ScriptFrame Require() =>
        Frame.Value ?? throw new InvalidOperationException("Nenhum roteiro em execução neste fluxo.");

    private sealed class Exit : IDisposable
    {
        public void Dispose() => Frame.Value = null;
    }
}

/// <summary>
/// <see cref="TimeProvider"/> da aplicação: a hora do roteiro dentro de um quadro (DEMO-03), a do sistema fora dele. Registrado uma vez no
/// Host, antes dos módulos, para que todo <c>TryAddSingleton(TimeProvider.System)</c> vire nada.
/// </summary>
public sealed class ScopedTimeProvider : TimeProvider
{
    public static readonly ScopedTimeProvider Instance = new();

    private ScopedTimeProvider()
    {
    }

    public override DateTimeOffset GetUtcNow() => ScriptScope.Current?.Now ?? System.GetUtcNow();

    public override TimeZoneInfo LocalTimeZone => System.LocalTimeZone;
}
