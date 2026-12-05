namespace BemAqui.Platform.Contracts;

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

    /// <summary>Até quando o aplicativo está pausado para todas as empresas (nulo: não está).</summary>
    Task<DateTimeOffset?> AppPausedUntilAsync(string channel, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Pausa o aplicativo (todas as empresas daquele canal) até <paramref name="until"/> e zera as cotas da janela corrente.</summary>
    Task PauseAppAsync(string channel, DateTimeOffset until, string reason, DateTimeOffset window, CancellationToken cancellationToken = default);

    /// <summary>Apaga as cotas de janelas encerradas há mais de <paramref name="olderThan"/> (a linha de controle da pausa fica).</summary>
    Task<int> PurgeQuotasAsync(DateTimeOffset olderThan, CancellationToken cancellationToken = default);
}
