namespace BemAqui.Marketplaces.Application.Queue;

/// <summary>
/// Seção <c>Marketplaces:Queue</c> (CA 3, 9, 11, 12, 14 a 16 e 21): tudo que a fila decide por configuração. Nenhum número de canal mora aqui: o limite de taxa
/// de cada canal vem do <c>Limits</c> do conector (CA 13). Valores iniciais prudentes para o processo único de jobs com dois trabalhadores (ADR 0060 §6).
/// </summary>
public sealed class ChannelQueueOptions
{
    public const string Section = "Marketplaces:Queue";

    /// <summary>Quantas chamadas uma execução do job da conta faz, no máximo, antes de voltar ao fim da vez (rodízio, CA 9).</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>Tempo máximo de uma execução do job da conta, em segundos.</summary>
    public int MaxRunSeconds { get; set; } = 20;

    /// <summary>Tamanho do bloco de chamadas que a conta reserva no catálogo, por escrita (CA 11).</summary>
    public int QuotaBlock { get; set; } = 20;

    /// <summary>Fatia do orçamento da conta que pedidos nascidos de aviso podem gastar na janela (CA 14), de 0 a 1.</summary>
    public double NoticeSlice { get; set; } = 0.25;

    /// <summary>Teto de pedidos pendentes nascidos de aviso por conta; acima, vira um pedido de varredura (CA 15).</summary>
    public int NoticePendingCeiling { get; set; } = 200;

    /// <summary>Tentativas antes do registro morto (CA 16).</summary>
    public int MaxAttempts { get; set; } = 5;

    public int BackoffBaseSeconds { get; set; } = 30;

    public int BackoffMaxSeconds { get; set; } = 900;

    /// <summary>Piso e teto do tempo de espera que o canal pede (entrada não confiável, CA 12).</summary>
    public int RetryAfterFloorSeconds { get; set; } = 5;

    public int RetryAfterCeilingSeconds { get; set; } = 3600;

    /// <summary>Quanto tempo um pedido "em execução" vale antes de ser tratado como perdido (trabalhador que morreu).</summary>
    public int LeaseSeconds { get; set; } = 300;

    /// <summary>Quanto o aplicativo fica pausado depois de a credencial dele ser recusada (a plataforma retoma antes, se quiser).</summary>
    public int AppUnauthorizedPauseHours { get; set; } = 24;

    /// <summary>Espera de um pedido sem acesso utilizável da conta ou com o tipo sem executor registrado.</summary>
    public int NotReadyDelaySeconds { get; set; } = 300;

    public int DoneRetentionDays { get; set; } = 7;

    public int DeadLetteredRetentionDays { get; set; } = 90;

    public int HealthResolvedRetentionDays { get; set; } = 180;
}
