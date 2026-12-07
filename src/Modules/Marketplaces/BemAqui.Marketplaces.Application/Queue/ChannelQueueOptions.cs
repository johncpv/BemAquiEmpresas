using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;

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

    /// <summary>
    /// Prazo da memória curta de recurso negado (MKT-00c2 CA 16), em minutos: enquanto vale, aviso do mesmo recurso que o canal negou à conta numa reconsulta
    /// fica "Ignorado" sem pedir nova reconsulta. Zero desliga a memória.
    /// </summary>
    public int DeniedResourceMinutes { get; set; } = 10;

    /// <summary>
    /// Liga a conferência dos avisos perdidos por conta (MKT-01b CA 9; variável <c>Marketplaces__Queue__MissedNoticesEnabled</c>). <b>Desligada por padrão</b>
    /// (revisão de segurança M1): a lista de perdidos do canal é do aplicativo inteiro, e lê-la uma vez por conta custa O(contas). Desligada, o recorrente não
    /// enfileira <c>notices.missed</c>, o executor não chama o canal e a causa <c>webhook_gap</c> não nasce. O desenho definitivo é uma conferência por
    /// aplicativo (MKT-01b2), que só liga depois de a MKT-000b confirmar quem pode ler a lista.
    /// </summary>
    public bool MissedNoticesEnabled { get; set; }

    /// <summary>Tentativas antes do registro morto (CA 16).</summary>
    public int MaxAttempts { get; set; } = 5;

    public int BackoffBaseSeconds { get; set; } = 30;

    public int BackoffMaxSeconds { get; set; } = 900;

    /// <summary>Piso e teto do tempo de espera que o canal pede (entrada não confiável, CA 12).</summary>
    public int RetryAfterFloorSeconds { get; set; } = 5;

    public int RetryAfterCeilingSeconds { get; set; } = 3600;

    /// <summary>Quanto tempo um pedido "em execução" vale antes de ser tratado como perdido (trabalhador que morreu).</summary>
    public int LeaseSeconds { get; set; } = 300;

    /// <summary>
    /// Teto, em horas, da pausa do aplicativo depois de a credencial dele ser recusada (a plataforma retoma antes, se quiser). A pausa é escalonada: começa em
    /// <see cref="AppUnauthorizedFirstPauseMinutes"/> e dobra a cada repetição até este teto.
    /// </summary>
    public int AppUnauthorizedPauseHours { get; set; } = 24;

    /// <summary>Primeira pausa do aplicativo, em minutos (dobra a cada repetição até <see cref="AppUnauthorizedPauseHours"/>).</summary>
    public int AppUnauthorizedFirstPauseMinutes { get; set; } = 15;

    /// <summary>Quantas empresas distintas precisam ter a credencial do aplicativo recusada, dentro da janela, para o aplicativo ser pausado para todas (corroboração).</summary>
    public int AppUnauthorizedMinTenants { get; set; } = 3;

    /// <summary>Janela, em minutos, em que as recusas de empresas distintas se somam.</summary>
    public int AppUnauthorizedWindowMinutes { get; set; } = 15;

    /// <summary>Tempo máximo, em segundos, de uma chamada ao canal. Sempre bem abaixo da reserva do pedido (<see cref="LeaseSeconds"/>): ver <see cref="EffectiveCallTimeout"/>.</summary>
    public int CallTimeoutSeconds { get; set; } = 60;

    /// <summary>Teto geral de pedidos pendentes por conta, de qualquer origem (a fila não cresce sem limite).</summary>
    public int PendingCeilingPerAccount { get; set; } = 1000;

    /// <summary>
    /// Invariante: a chamada ao canal acaba (por tempo) bem antes de a reserva do pedido vencer; senão outro trabalhador recuperaria um pedido ainda em voo e a
    /// chamada se repetiria. O tempo efetivo nunca passa de um terço da reserva.
    /// </summary>
    public TimeSpan EffectiveCallTimeout => TimeSpan.FromSeconds(Math.Max(1, Math.Min(CallTimeoutSeconds, LeaseSeconds / 3)));

    public AppRefusalPolicy AppRefusal => new(
        Math.Max(1, AppUnauthorizedMinTenants), TimeSpan.FromMinutes(Math.Max(1, AppUnauthorizedWindowMinutes)),
        TimeSpan.FromMinutes(Math.Max(1, AppUnauthorizedFirstPauseMinutes)), TimeSpan.FromHours(Math.Max(1, AppUnauthorizedPauseHours)));

    /// <summary>Espera de um pedido sem acesso utilizável da conta ou com o tipo sem executor registrado.</summary>
    public int NotReadyDelaySeconds { get; set; } = 300;

    public int DoneRetentionDays { get; set; } = 7;

    public int DeadLetteredRetentionDays { get; set; } = 90;

    public int HealthResolvedRetentionDays { get; set; } = 180;

    /// <summary>Saúde da integração (MKT-00d2): a partir de quantos minutos de atraso do pedido vencido mais antigo o chip pede "Atenção".</summary>
    public int HealthQueueAttentionMinutes { get; set; } = 15;

    /// <summary>A partir de quantos minutos de atraso o chip vira "Parado".</summary>
    public int HealthQueueStoppedMinutes { get; set; } = 120;

    /// <summary>Quantos dias antes do vencimento do acesso o chip avisa ("O acesso à conta vence em N dias").</summary>
    public int HealthAccessWarningDays { get; set; } = 7;

    /// <summary>Janela, em minutos, do agrupamento dos e-mails de evento urgente: no máximo um e-mail por conta e tipo dentro dela (U-13).</summary>
    public int UrgentMailWindowMinutes { get; set; } = 15;

    public HealthThresholds Health => new(
        Math.Max(1, HealthQueueAttentionMinutes), Math.Max(Math.Max(1, HealthQueueAttentionMinutes), HealthQueueStoppedMinutes), Math.Max(1, HealthAccessWarningDays));
}

/// <summary>Números da corroboração da recusa do aplicativo, já normalizados.</summary>
public sealed record AppRefusalSettings(int MinTenants, TimeSpan Window, TimeSpan FirstPause, TimeSpan MaxPause);
