using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Situação do pedido de chamada (fluxos §6.4). Gravada como texto.</summary>
public enum SyncRequestStatus
{
    Pending,
    Running,
    Done,
    Failed,
    DeadLettered,
}

/// <summary>De onde o pedido nasceu: só <see cref="Webhook"/> gasta a fatia de aviso do orçamento da conta (S-2).</summary>
public enum SyncRequestOrigin
{
    System,
    Webhook,
    Manual,
}

/// <summary>Ordem de atendimento dentro da conta (CA 7): menor número sai primeiro. Pedido do canal, estoque, preço, importação e varredura por último.</summary>
public enum SyncPriority : short
{
    ChannelOrder = 0,
    Stock = 1,
    Price = 2,
    Import = 3,
    Sweep = 4,
}

/// <summary>Tipos de pedido que o núcleo conhece; cada história dona acrescenta o seu registrando um executor (<c>ISyncExecutor</c>).</summary>
public static class SyncKinds
{
    /// <summary>Varredura de um assunto (CA 15): relê tudo o que mudou desde a última marca. Chave e <c>subject</c> são o assunto.</summary>
    public const string Sweep = "sweep";

    public const int KindMax = 40;
    public const int KeyMax = 120;

    public static readonly IReadOnlyCollection<string> PayloadKeys = ["subject"];

    private static readonly Regex KindPattern = new("^[a-z][a-z0-9_.]{1,39}$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    public static bool IsKind(string? value) => value is not null && KindPattern.IsMatch(value);

    /// <summary>Chave do pedido: de 1 a 120 caracteres, só letras, dígitos e <c>- _ . : |</c> (id do recurso, nunca texto livre).</summary>
    public static bool IsKey(string? value) => value is { Length: > 0 and <= KeyMax } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '|');
}

/// <summary>
/// Esquema do <c>payload</c> (CA 6): objeto JSON plano, só com as chaves que o tipo declara, valores texto de id (letras, dígitos, <c>- _ . :</c>), até
/// 120 caracteres, ou número inteiro. Nunca dado pessoal, token nem texto livre; chave fora do esquema é recusada, não cortada.
/// </summary>
public static class SyncPayload
{
    public const int MaxLength = 1000;

    public static Result<string> Validate(IReadOnlyDictionary<string, string>? payload, IReadOnlyCollection<string> allowedKeys)
    {
        ArgumentNullException.ThrowIfNull(allowedKeys);
        payload ??= new Dictionary<string, string>();
        foreach (var (key, value) in payload)
        {
            if (!allowedKeys.Contains(key, StringComparer.Ordinal))
            {
                return Error.Validation(Error.Codes.Validation, "O pedido leva um campo que o tipo não aceita.", new Dictionary<string, string[]> { ["payload"] = [$"Campo \"{key}\" fora do esquema."] });
            }

            if (!SyncKinds.IsKey(value))
            {
                return Error.Validation(Error.Codes.Validation, "O pedido leva um valor que não é um identificador.", new Dictionary<string, string[]> { ["payload"] = [$"Valor do campo \"{key}\" inválido."] });
            }
        }

        var json = JsonSerializer.Serialize(payload.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value));
        return json.Length <= MaxLength ? json : Error.Validation(Error.Codes.Validation, "O pedido leva dados demais.");
    }

    public static IReadOnlyDictionary<string, string> Read(string? json) =>
        string.IsNullOrWhiteSpace(json) ? new Dictionary<string, string>() : JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
}

/// <summary>
/// Pedido de chamada ao canal (<c>marketplaces.sync_requests</c>, modelo §2.3): o que conferir, para qual conta, com qual chave; nunca o valor (a execução
/// lê o valor do momento). Só um <c>Pending</c> por conta, tipo e chave (índice único parcial: a junção, CA 4); dois da mesma chave nunca rodam juntos (CA 5).
/// Tipo é texto conferido no domínio, sem <c>CHECK</c> fechado (A-10). Não é auditado linha a linha (volume): "Reenviar" grava um evento de auditoria próprio.
/// </summary>
public sealed class SyncRequest : Entity
{
    public const string PendingIndex = "ux_sync_requests_pending";

    public Guid AccountId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    public string Key { get; private set; } = string.Empty;

    public string Payload { get; private set; } = "{}";

    public SyncPriority Priority { get; private set; }

    public SyncRequestOrigin Origin { get; private set; }

    public SyncRequestStatus Status { get; private set; } = SyncRequestStatus.Pending;

    public DateTimeOffset NotBefore { get; private set; }

    public int Attempts { get; private set; }

    /// <summary>Só o código e a mensagem segura, até 300 caracteres; nunca o corpo da resposta do canal (CA 18).</summary>
    public string? LastError { get; private set; }

    /// <summary>Quando a reserva de quem executa vence (trabalhador que morreu não prende a chave para sempre).</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public static Result<SyncRequest> Create(
        Guid accountId, string kind, string key, string payloadJson, SyncPriority priority, SyncRequestOrigin origin, DateTimeOffset notBefore, DateTimeOffset now)
    {
        if (!SyncKinds.IsKind(kind))
        {
            return Error.Validation(Error.Codes.Validation, "Tipo de pedido desconhecido.");
        }

        if (!SyncKinds.IsKey(key))
        {
            return Error.Validation(Error.Codes.Validation, "Chave de pedido inválida.");
        }

        return new SyncRequest
        {
            AccountId = accountId, Kind = kind, Key = key, Payload = payloadJson, Priority = priority, Origin = origin, NotBefore = notBefore, CreatedAt = now, UpdatedAt = now,
        };
    }

    public void StartRunning(DateTimeOffset lockedUntil, DateTimeOffset now)
    {
        Status = SyncRequestStatus.Running;
        LockedUntil = lockedUntil;
        UpdatedAt = now;
    }

    /// <summary>
    /// Junta a este pendente um pedido igual (mesma conta, tipo e chave) que voltaria à fila enquanto este nasceu (um aviso chegou durante a execução): fica a espera
    /// mais longa e a maior contagem de tentativas, para a nova tentativa não perder a espera nem fugir do registro morto.
    /// </summary>
    public void Absorb(DateTimeOffset notBefore, int attempts, string? error, DateTimeOffset now)
    {
        if (notBefore > NotBefore)
        {
            NotBefore = notBefore;
        }

        Attempts = Math.Max(Attempts, attempts);
        if (error is not null)
        {
            LastError = Truncate(error);
        }

        UpdatedAt = now;
    }

    /// <summary>Volta a pendente (adiado ou nova tentativa). <paramref name="countAttempt"/> falso é o "sem contar tentativa" (conta pausada, acesso vencido, orçamento).</summary>
    public void Defer(DateTimeOffset notBefore, DateTimeOffset now, bool countAttempt, string? error = null)
    {
        Status = SyncRequestStatus.Pending;
        NotBefore = notBefore;
        LockedUntil = null;
        UpdatedAt = now;
        if (countAttempt)
        {
            Attempts++;
        }

        if (error is not null)
        {
            LastError = Truncate(error);
        }
    }

    public void Complete(DateTimeOffset now)
    {
        Status = SyncRequestStatus.Done;
        LockedUntil = null;
        LastError = null;
        CompletedAt = now;
        UpdatedAt = now;
    }

    /// <summary>Recusado pelo canal: sem nova tentativa até mudar (CA 18).</summary>
    public void Fail(string error, DateTimeOffset now)
    {
        Status = SyncRequestStatus.Failed;
        LockedUntil = null;
        LastError = Truncate(error);
        CompletedAt = now;
        UpdatedAt = now;
    }

    /// <summary>Esgotou as tentativas (CA 16).</summary>
    public void DeadLetter(string error, DateTimeOffset now)
    {
        Attempts++;
        Status = SyncRequestStatus.DeadLettered;
        LockedUntil = null;
        LastError = Truncate(error);
        CompletedAt = now;
        UpdatedAt = now;
    }

    /// <summary>"Reenviar" (CA 20): só <c>Failed</c> ou <c>DeadLettered</c>, com as tentativas zeradas.</summary>
    public Result Resend(DateTimeOffset now)
    {
        if (Status is not (SyncRequestStatus.Failed or SyncRequestStatus.DeadLettered))
        {
            return Error.Conflict(Error.Codes.Conflict, "Só um pedido que falhou pode ser reenviado.");
        }

        Status = SyncRequestStatus.Pending;
        Attempts = 0;
        NotBefore = now;
        LockedUntil = null;
        CompletedAt = null;
        UpdatedAt = now;
        return Result.Success();
    }

    public static string Truncate(string text) => text.Length <= ChannelValues.SafeMessageMax ? text : text[..ChannelValues.SafeMessageMax];
}
