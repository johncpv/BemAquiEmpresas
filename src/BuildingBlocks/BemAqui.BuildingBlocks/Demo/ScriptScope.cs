using BemAqui.BuildingBlocks.Tenancy;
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

    /// <summary>
    /// Fechado ao sair do quadro. Um fluxo que capturou o contexto lá dentro (timer, tarefa solta) continua com a referência, mas ela deixa de valer (revisão de
    /// segurança do #484, B5).
    /// </summary>
    public bool Closed { get; internal set; }
}

/// <summary>
/// Relógio e ator do roteiro, por <see cref="AsyncLocal{T}"/>: valem no fluxo assíncrono que abriu o quadro e somem ao sair dele. O
/// <see cref="ScopedTimeProvider"/> devolve a hora do quadro quando há um, e a do sistema quando não há.
/// </summary>
public static class ScriptScope
{
    private static readonly AsyncLocal<ScriptFrame?> Frame = new();

    /// <summary>O quadro aberto neste fluxo; null fora de um roteiro ou depois que ele fechou.</summary>
    public static ScriptFrame? Current => Frame.Value is { Closed: false } frame ? frame : null;

    /// <summary>
    /// O quadro só para o tenant do escopo: vale se o tenant resolvido é de demonstração e é o do quadro (B5). Fora disso (outro tenant, empresa real, escopo sem
    /// tenant) devolve null, e o ator do roteiro não aparece.
    /// </summary>
    public static ScriptFrame? For(ResolvedTenant? tenant) =>
        Current is { } frame && tenant is { IsDemo: true } && tenant.Tenant.Id == frame.TenantId ? frame : null;

    /// <summary>
    /// Abre o quadro do roteiro no tenant do escopo, com a hora inicial. Só tenant de demonstração (B5). Quadro dentro de quadro é erro: o roteiro roda um dia
    /// por vez.
    /// </summary>
    public static IDisposable Enter(ResolvedTenant tenant, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        if (!tenant.IsDemo)
        {
            throw new InvalidOperationException("Roteiro só em tenant de demonstração.");
        }

        if (Current is not null)
        {
            throw new InvalidOperationException("Já existe um roteiro em execução neste fluxo.");
        }

        var frame = new ScriptFrame(tenant.Tenant.Id, now.ToUniversalTime());
        Frame.Value = frame;
        return new Exit(frame);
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
        Current ?? throw new InvalidOperationException("Nenhum roteiro em execução neste fluxo.");

    private sealed class Exit(ScriptFrame frame) : IDisposable
    {
        public void Dispose()
        {
            frame.Closed = true;
            Frame.Value = null;
        }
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
