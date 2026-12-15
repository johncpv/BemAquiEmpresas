namespace BemAqui.Platform.Contracts;

/// <summary>Regra de corroboração da recusa do aplicativo: quantas empresas distintas, em que janela, e a pausa escalonada (começa em <see cref="FirstPause"/>, dobra a cada repetição até <see cref="MaxPause"/>).</summary>
public sealed record AppRefusalPolicy(int MinTenants, TimeSpan Window, TimeSpan FirstPause, TimeSpan MaxPause);

/// <summary>Resultado de registrar uma recusa do aplicativo: se a corroboração pausou o aplicativo (e até quando, em que degrau) e quantas empresas distintas recusaram na janela.</summary>
public sealed record AppRefusalOutcome(bool Paused, DateTimeOffset? PausedUntil, int DistinctTenants, int Level);

/// <summary>
/// Disjuntor de contas do canal (MKT-00b2 CA 11, revisão de segurança do PR #364): mais de <see cref="MaxSellers"/> vendedores diferentes com erro da conta, vindos
/// de pelo menos <see cref="MinTenants"/> empresas distintas, dentro da <see cref="Window"/>, param o canal com a pausa temporária escalonada da MKT-00d1
/// (<see cref="FirstPause"/> dobrando até <see cref="MaxPause"/>). Uma empresa sozinha nunca abre o disjuntor.
/// </summary>
public sealed record AccountFailurePolicy(int MaxSellers, int MinTenants, TimeSpan Window, TimeSpan FirstPause, TimeSpan MaxPause);

/// <summary>
/// Resultado de registrar um erro da conta: <see cref="Tripped"/> diz se o disjuntor abriu (o aplicativo ficou em pausa temporária e a conta NÃO deve ser marcada),
/// até quando, e as contagens da janela (vendedores e empresas distintos), só números, para o alerta da plataforma.
/// </summary>
public sealed record AccountFailureOutcome(bool Tripped, DateTimeOffset? PausedUntil, int DistinctSellers, int DistinctTenants);

/// <summary>
/// Catálogo de canais da plataforma (modelo §5.8): (1) MKT-00d1, orçamento e pausa do aplicativo do ERP num canal, que valem para todas as empresas (só o código do
/// canal e números); (2) MKT-00b1, o aplicativo do canal e o índice de vendedores, que diz em qual empresa uma conta de vendedor está ativa (<b>sem</b> nome, apelido,
/// e-mail nem documento). Implementado pelo módulo de plataforma; as tabelas são do catálogo.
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

    /// <summary>
    /// Pausa o aplicativo do canal até a plataforma retomar (MKT-00b2 CA 10 e 11): credencial do aplicativo recusada com corroboração ou disjuntor de contas.
    /// Devolve verdadeiro só para quem pausou (o aplicativo já pausado não muda o motivo nem repete o alerta).
    /// </summary>
    Task<bool> HoldAppAsync(string channel, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registra o erro da conta (já relido) para o disjuntor do canal (MKT-00b2 CA 11). Conta vendedores distintos (uma linha por vendedor na janela) e empresas
    /// distintas; aberto, aplica a pausa temporária escalonada da linha de controle (a mesma da recusa do aplicativo) e devolve <c>Tripped</c>. Nunca pausa por
    /// tempo indeterminado.
    /// </summary>
    Task<AccountFailureOutcome> RecordAccountFailureAsync(
        string channel, Guid tenantId, string sellerId, int appLimit, DateTimeOffset window, DateTimeOffset now, AccountFailurePolicy policy, CancellationToken cancellationToken = default);

    /// <summary>O aplicativo do canal, sem o segredo; nulo se não há cadastro.</summary>
    Task<MarketplaceAppInfo?> AppAsync(string channel, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reserva o vendedor para a conta da empresa. Ativo na mesma empresa (entrada sem conta, por exemplo de uma compensação que falhou) passa a apontar para a
    /// conta nova, <b>comparando e trocando</b>: só troca se a entrada ainda aponta para a conta que acabou de ler (senão <see cref="SellerClaimOutcome.Contended"/>);
    /// ativo em outra empresa recusa. A unicidade é garantida pelo índice único parcial do catálogo: duas reservas simultâneas, uma vence.
    /// </summary>
    Task<SellerClaimOutcome> ClaimSellerAsync(string channel, string sellerId, Guid tenantId, Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Aponta a entrada ativa do vendedor desta empresa para a conta que ficou conectada (quando duas conclusões do mesmo vendedor correram e a outra venceu no
    /// banco da empresa). Só mexe na entrada ativa da própria empresa.
    /// </summary>
    Task RepointSellerAsync(string channel, string sellerId, Guid tenantId, Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>Solta a reserva da conta (compensação de uma conexão que não gravou). Só a entrada ativa desta empresa e desta conta; as demais não mudam.</summary>
    Task ReleaseSellerAsync(string channel, string sellerId, Guid tenantId, Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>Empresa e conta em que o vendedor está ativo, ou nulo.</summary>
    Task<(Guid TenantId, Guid AccountId)?> ResolveSellerAsync(string channel, string sellerId, CancellationToken cancellationToken = default);

    /// <summary>O host do tenant sob o domínio da plataforma (onde a conexão começa e termina, premissa da S-5); nulo se o tenant não tem um.</summary>
    Task<string?> PlatformHostAsync(Guid tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Grava um aviso do canal na caixa de entrada do catálogo (MKT-00c2 CA 6 e 11): <b>só</b> canal, vendedor, tópico neutro e id do recurso, já conferidos.
    /// Não consulta o índice de vendedores nem abre banco de empresa. Verdadeiro para linha nova; falso quando o mesmo aviso já esperava a entrega (uma linha só).
    /// </summary>
    Task<bool> EnqueueNoticeAsync(string channel, string sellerId, string topic, string resourceId, DateTimeOffset receivedAt, CancellationToken cancellationToken = default);

    /// <summary>A caixa de entrada dos avisos já tem <paramref name="cap"/> linhas pendentes ou mais (teto global da MKT-00c2; contagem limitada, barata).</summary>
    Task<bool> NoticeInboxFullAsync(int cap, CancellationToken cancellationToken = default);

    /// <summary>
    /// A recepção dos avisos está ligada na plataforma, mas o canal ainda não tem a lista de origens confiáveis e ela é obrigatória (MKT-00c3): os avisos do canal
    /// são recusados para todas as empresas. A Saúde da integração mostra isso como informação; a conferência periódica continua trazendo as novidades. Nulo quando o catálogo não respondeu: a Saúde segue sem essa informação, nunca com erro.
    /// </summary>
    Task<bool?> NoticeReceptionOffAsync(string channel, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reserva a conferência dos avisos perdidos do aplicativo do canal (MKT-01b2) quando ela é devida: nem a última conferência fechada nem a última falha estão
    /// dentro de <paramref name="interval"/> e ninguém a está fazendo agora. Numa escrita só: dois trabalhadores nunca conferem o mesmo aplicativo. Nulo quando não
    /// é devida ou já está reservada; senão, a posição onde continuar (cursor nulo: do início da lista).
    /// </summary>
    Task<MissedNoticeRunClaim?> ClaimMissedNoticeRunAsync(string channel, TimeSpan interval, TimeSpan lease, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fecha a conferência: a marca anda para <paramref name="startedAt"/>, a posição fica em <paramref name="cursor"/> (nulo: a próxima recomeça do início) e a
    /// reserva sai. Só vale com o <paramref name="token"/> da própria reserva: reserva vencida e pega por outro trabalhador não é fechada por quem a perdeu (falso).
    /// </summary>
    Task<bool> FinishMissedNoticeRunAsync(string channel, Guid token, string? cursor, int recovered, DateTimeOffset startedAt, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Registra a falha da conferência (código de lista fixa): conta como tentativa para o intervalo e a reserva sai. A posição não muda, salvo com
    /// <paramref name="resetCursor"/> (posição recusada pelo conector): a próxima recomeça do início da lista. Só vale com o <paramref name="token"/> da reserva.
    /// </summary>
    Task<bool> FailMissedNoticeRunAsync(string channel, Guid token, string errorCode, bool resetCursor, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Leva um aviso recuperado da lista de perdidos à caixa de entrada (MKT-01b2), com os mesmos quatro campos da rota e a impressão digital
    /// <paramref name="missedKey"/>. Não entra quando o mesmo aviso já foi levado (mesma impressão digital), quando a caixa já tem o mesmo recurso esperando a
    /// entrega, ou quando a rota já trouxe o mesmo recurso depois de <paramref name="since"/> (o envio do aviso perdido): a reconsulta que esse aviso pediria já
    /// foi pedida. Não consulta o índice de vendedores: quem decide a empresa é o job de entrega.
    /// </summary>
    Task<MissedNoticeOutcome> EnqueueMissedNoticeAsync(
        string channel, string sellerId, string topic, string resourceId, string missedKey, DateTimeOffset since, DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>A conferência reservada (MKT-01b2): onde continuar na lista de perdidos do aplicativo e o token da reserva, exigido para fechá-la.</summary>
public sealed record MissedNoticeRunClaim(string? Cursor, Guid Token);

/// <summary>O que aconteceu com um aviso recuperado da lista de perdidos (MKT-01b2).</summary>
public enum MissedNoticeOutcome
{
    /// <summary>Nova linha na caixa de entrada.</summary>
    Queued,

    /// <summary>O mesmo aviso já tinha sido levado por outra conferência (mesma impressão digital), ou o mesmo recurso já esperava a entrega.</summary>
    Duplicate,

    /// <summary>A rota (ou outra conferência) já trouxe o mesmo recurso depois do envio deste aviso, e ele foi ou será entregue: a reconsulta já foi pedida.</summary>
    AlreadyReceived,
}
