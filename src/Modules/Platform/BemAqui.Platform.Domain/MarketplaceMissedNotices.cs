using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>
/// A conferência dos avisos perdidos de um aplicativo (<c>catalog.marketplace_missed_notice_runs</c>, MKT-01b2): <b>uma linha por canal</b>, porque a lista de
/// perdidos é do aplicativo inteiro. Guarda só a posição na lista, quando a última conferência fechou, quando a última falhou (com o código do erro, lista
/// fixa) e a reserva de quem está conferindo agora. Sem vendedor, sem token e sem dado de negócio.
/// </summary>
public sealed class MarketplaceMissedNoticeRun : Entity
{
    public const string ChannelIndex = "ux_marketplace_missed_notice_runs_channel";

    public const int CursorMax = 80;
    public const int ErrorMax = 40;

    public required string Channel { get; init; }

    /// <summary>Onde a próxima conferência continua, quando a anterior parou no teto de páginas ou da cota (nulo: recomeça do início da lista).</summary>
    public string? Cursor { get; set; }

    /// <summary>Início da última conferência fechada (o intervalo conta daqui).</summary>
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>Última conferência que falhou (token do aplicativo recusado, lista recusada, canal fora): também conta para o intervalo.</summary>
    public DateTimeOffset? AttemptAt { get; set; }

    /// <summary>Código do último erro (lista fixa, sem texto do canal).</summary>
    public string? LastError { get; set; }

    /// <summary>Avisos levados à caixa de entrada na última conferência fechada.</summary>
    public int LastRecovered { get; set; }

    /// <summary>Reserva de quem está conferindo agora: dois trabalhadores nunca conferem o mesmo aplicativo ao mesmo tempo; vencida, a linha volta a valer.</summary>
    public DateTimeOffset? RunningUntil { get; set; }

    /// <summary>Token da reserva em andamento: só quem a reservou fecha a conferência (a reserva vencida e pega por outro não é fechada por quem a perdeu).</summary>
    public Guid? RunToken { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
