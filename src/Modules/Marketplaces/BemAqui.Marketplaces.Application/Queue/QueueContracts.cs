using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Application.Queue;

/// <summary>Resultado de enfileirar: o pedido novo, o repetido que se juntou ao que já esperava, ou a varredura que tomou o lugar dos avisos em excesso (CA 4 e 15).</summary>
public enum SyncEnqueueOutcome
{
    Created,
    Merged,
    SweepInstead,
}

/// <summary>
/// O que enfileirar. <see cref="Subject"/> é o assunto do aviso (ex.: pedido, anúncio): com o teto de pendentes de aviso atingido, o pedido de recurso vira um pedido
/// de varredura do assunto (CA 15). <see cref="Payload"/> só leva as chaves que o tipo declara.
/// </summary>
public sealed record SyncEnqueueRequest(
    Guid AccountId, string Kind, string Key, SyncRequestOrigin Origin = SyncRequestOrigin.System, IReadOnlyDictionary<string, string>? Payload = null,
    SyncPriority? Priority = null, string? Subject = null, DateTimeOffset? NotBefore = null);

/// <summary>Fila de chamadas ao canal (ADR 0060 §6): toda chamada ao canal passa por aqui. Só enfileira; quem chama o canal é o executor da fila.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711", Justification = "Nome do contrato definido pela história MKT-00d1 (ISyncQueue).")]
public interface ISyncQueue
{
    Task<Result<SyncEnqueueOutcome>> EnqueueAsync(SyncEnqueueRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// O que um executor recebe: o pedido (tipo, chave e <c>payload</c> só de ids), a conta e a chamada montada pela fila (conta, limites e autenticador). O token nunca
/// passa por aqui: o autenticador aplica a credencial na requisição.
/// </summary>
public sealed record SyncContext(Guid RequestId, string Kind, string Key, IReadOnlyDictionary<string, string> Payload, SyncRequestOrigin Origin, ChannelCall Call, IMarketplaceConnector Connector);

/// <summary>Resultado de um executor: concluído ou o erro neutro do conector (a fila decide a espera, a nova tentativa e o aviso).</summary>
public sealed record SyncExecution(ConnectorError? Error)
{
    public static SyncExecution Ok { get; } = new((ConnectorError?)null);

    public static SyncExecution Fail(ConnectorError error) => new(error ?? throw new ArgumentNullException(nameof(error)));

    /// <summary>Falhou sem usar <paramref name="unused"/> das chamadas declaradas: a fila devolve ao orçamento também na falha (MKT-01d, revisão B3).</summary>
    public static SyncExecution Fail(ConnectorError error, int unused) => Fail(error) with { CallsUnused = Math.Max(0, unused) };

    /// <summary>
    /// Chamadas do custo declarado (<see cref="ISyncExecutor.CallCost"/>) que a execução <b>não</b> fez: a fila devolve ao orçamento da conta (revisão M3 da MKT-00g2).
    /// A execução que decide "sem chamada" (em dia, retido, esperando pedidos) não gasta a janela de quem precisa chamar.
    /// </summary>
    public int CallsUnused { get; init; }

    /// <summary>
    /// Chamadas feitas <b>além</b> do custo declarado, que só se conhecem depois de ler (MKT-01e, revisão M4: os membros do carrinho). A fila cobra do orçamento da
    /// conta depois da execução, sem barrar (elas já aconteceram).
    /// </summary>
    public int CallsExtra { get; init; }

    /// <summary>Terminou bem sem usar <paramref name="calls"/> das chamadas declaradas.</summary>
    public static SyncExecution Unused(int calls) => new((ConnectorError?)null) { CallsUnused = Math.Max(0, calls) };

    /// <summary>Terminou bem sem chamar o canal: o custo inteiro volta ao orçamento.</summary>
    public static SyncExecution NoCall { get; } = Unused(int.MaxValue);
}

/// <summary>
/// Executor de um tipo de pedido, registrado pela história dona do tipo (importar anúncios, publicar estoque, buscar pedido...). É o único lugar, além do fluxo
/// de autorização, que chama o conector (CA 22). Lê o valor do momento: o pedido diz o que conferir, não o valor.
/// </summary>
public interface ISyncExecutor
{
    string Kind { get; }

    SyncPriority Priority { get; }

    /// <summary>Chaves aceitas no <c>payload</c> do tipo (CA 6).</summary>
    IReadOnlyCollection<string> PayloadKeys { get; }

    /// <summary>
    /// Lista fechada de assuntos que o tipo aceita como "assunto do aviso" ao virar pedido de varredura (CA 15). Por padrão, só o próprio tipo; um valor fora da lista
    /// é recusado (o assunto vem de aviso do canal, entrada não confiável).
    /// </summary>
    IReadOnlyCollection<string> Subjects => [Kind];

    /// <summary>
    /// Quantas chamadas ao canal uma execução gasta, no máximo (revisão de segurança M4 da MKT-01c). A fila desconta esse número do orçamento da conta e do
    /// aplicativo <b>antes</b> de executar; gastar menos é inofensivo, gastar mais não. Padrão: uma.
    /// </summary>
    int CallCost(IMarketplaceConnector connector) => 1;

    Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken);

    /// <summary>
    /// Varredura própria do tipo que substitui o aviso acima do teto de pendentes (MKT-00j1 CA 16, S-2): tipo e chave do pedido que confere tudo de uma vez. Nulo
    /// (padrão): a varredura genérica do assunto.
    /// </summary>
    (string Kind, string Key)? Overflow => null;

    /// <summary>
    /// Chamado quando um pedido do tipo esgota as tentativas e vai a <c>DeadLettered</c> (MKT-00j1 CA 16): o tipo marca o que for dele e dá o alerta próprio. Padrão:
    /// nada além do alerta genérico da fila.
    /// </summary>
    Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Resultado do pedido de renovação do acesso à porta de tokens.</summary>
public enum TokenRenewal
{
    /// <summary>Renovado: a chamada pode ser repetida uma vez.</summary>
    Renewed,

    /// <summary>A conta foi a "Acesso vencido": o pedido fica pendente, sem contar tentativa.</summary>
    AccessExpired,

    /// <summary>Não foi possível renovar agora (falha passageira): conta como tentativa.</summary>
    Failed,

    /// <summary>Outra execução está renovando (MKT-00b2): a fila não espera a trava; o pedido é adiado sem contar tentativa.</summary>
    Deferred,
}

/// <summary>
/// Porta de tokens (CA 17), implementada pela MKT-00b2: entrega o autenticador de cada chamada e renova o acesso. O token só existe em memória, na hora da chamada;
/// a fila nunca o grava nem o lê. Sem implementação registrada, a fila deixa os pedidos pendentes.
/// </summary>
public interface IChannelTokens
{
    /// <summary>Autenticador da chamada da conta, ou nulo se a conta não tem acesso utilizável agora.</summary>
    Task<IChannelAuthenticator?> AuthenticatorAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<TokenRenewal> RenewAsync(Guid accountId, CancellationToken cancellationToken = default);
}

/// <summary>Sem a MKT-00b2 ligada, nenhuma conta tem acesso: os pedidos ficam pendentes (e visíveis na Saúde da integração).</summary>
public sealed class NoChannelTokens : IChannelTokens
{
    public Task<IChannelAuthenticator?> AuthenticatorAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.FromResult<IChannelAuthenticator?>(null);

    public Task<TokenRenewal> RenewAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.FromResult(TokenRenewal.AccessExpired);
}

/// <summary>Saúde da integração (CA 16 e 19): registra o problema somando ocorrências na linha aberta e fecha quando a causa some.</summary>
public interface IChannelHealth
{
    Task RecordAsync(Guid accountId, string kind, string reference, HealthSeverity severity, string message, CancellationToken cancellationToken = default);

    Task ResolveAsync(Guid accountId, string kind, string reference, CancellationToken cancellationToken = default);
}

/// <summary>
/// Memória curta de recurso negado (MKT-00c2 CA 16): recurso que o canal diz não existir (ou ser de outro vendedor) numa reconsulta de aviso. Enquanto vale,
/// aviso do mesmo recurso não pede nova reconsulta. A implementação de verdade é <c>DeniedResourceMemory</c>; esta, sem memória, fica para os testes da fila.
/// </summary>
public interface IDeniedResourceMemory
{
    Task RememberAsync(Guid accountId, string kind, string key, CancellationToken cancellationToken = default);

    Task<bool> IsDeniedAsync(Guid accountId, string kind, string key, CancellationToken cancellationToken = default);
}

public sealed class NoDeniedResourceMemory : IDeniedResourceMemory
{
    public Task RememberAsync(Guid accountId, string kind, string key, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<bool> IsDeniedAsync(Guid accountId, string kind, string key, CancellationToken cancellationToken = default) => Task.FromResult(false);
}

/// <summary>
/// Põe o job da conta na fila de jobs (<c>channels</c>). Separado para o teste medir a ordem de atendimento sem servidor de jobs. Só se chama com a reserva do job
/// já feita (<c>ChannelBudget.TryReserveJobAsync</c>): <paramref name="reservedUntil"/> é a reserva própria desse job, e é ela que ele solta ou renova no fim.
/// </summary>
public interface IChannelQueueDispatcher
{
    void Dispatch(Guid tenantId, Guid accountId, DateTimeOffset reservedUntil);
}
