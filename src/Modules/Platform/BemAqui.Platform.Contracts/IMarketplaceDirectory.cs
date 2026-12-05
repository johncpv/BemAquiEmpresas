namespace BemAqui.Platform.Contracts;

/// <summary>Regra de corroboração da recusa do aplicativo: quantas empresas distintas, em que janela, e a pausa escalonada (começa em <see cref="FirstPause"/>, dobra a cada repetição até <see cref="MaxPause"/>).</summary>
public sealed record AppRefusalPolicy(int MinTenants, TimeSpan Window, TimeSpan FirstPause, TimeSpan MaxPause);

/// <summary>Resultado de registrar uma recusa do aplicativo: se a corroboração pausou o aplicativo (e até quando, em que degrau) e quantas empresas distintas recusaram na janela.</summary>
public sealed record AppRefusalOutcome(bool Paused, DateTimeOffset? PausedUntil, int DistinctTenants, int Level);

/// <summary>
/// Orçamento e pausa do aplicativo do ERP num canal de venda (MKT-00d1), lidos e gravados no catálogo da plataforma: valem para todas as empresas.
/// Só o código do canal e números; nunca credencial nem dado de empresa.
/// </summary>
public interface IMarketplaceDirectory
{
    /// <summary>
    /// Reserva até <paramref name="block"/> chamadas da janela <paramref name="window"/> numa escrita só, sem passar do <paramref name="appLimit"/> somado de todas as
    /// empresas. Devolve quantas foram reservadas (0 com o limite esgotado ou o aplicativo pausado).
    /// </summary>
    Task<int> ReserveQuotaAsync(string channel, int appLimit, int block, DateTimeOffset window, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Devolve a sobra não usada de uma reserva (nunca abaixo de zero). Com o aplicativo pausado não devolve: a cota da janela fica saturada até o fim dela.</summary>
    Task ReleaseQuotaAsync(string channel, int amount, DateTimeOffset window, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Até quando o aplicativo está pausado para todas as empresas (nulo: não está).</summary>
    Task<DateTimeOffset?> AppPausedUntilAsync(string channel, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pausa o aplicativo (todas as empresas daquele canal) até <paramref name="until"/> e <b>satura</b> a cota da janela corrente (<paramref name="appLimit"/>): o fim
    /// da pausa dentro da mesma janela não libera o limite inteiro de novo. <paramref name="appLimit"/> zero ou negativo: canal sem limite do aplicativo, nada a saturar.
    /// </summary>
    Task PauseAppAsync(string channel, DateTimeOffset until, string reason, DateTimeOffset window, int appLimit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registra que a empresa <paramref name="tenantId"/> teve a credencial do aplicativo recusada. Só quando <see cref="AppRefusalPolicy.MinTenants"/> empresas distintas
    /// recusam dentro da janela o aplicativo é pausado (pausa escalonada); uma recusa isolada não pausa nada.
    /// </summary>
    Task<AppRefusalOutcome> RecordAppRefusalAsync(string channel, Guid tenantId, int appLimit, DateTimeOffset window, DateTimeOffset now, AppRefusalPolicy policy, CancellationToken cancellationToken = default);

    /// <summary>Apaga as cotas de janelas encerradas há mais de <paramref name="olderThan"/> (a linha de controle da pausa fica) e as recusas já fora da janela de corroboração.</summary>
    Task<int> PurgeQuotasAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default);
}
