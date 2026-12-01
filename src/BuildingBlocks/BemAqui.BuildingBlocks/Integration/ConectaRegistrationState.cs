namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// O que os registros do ambiente no Conecta (INT-05) acrescentam à configuração <c>Integrations:Conecta</c>: os SHA-256 aceitos no
/// <c>/oauth/token</c> (atual, pendente e anterior dentro dos 10 min) e os endereços que o Conecta informou. Nunca o segredo.
/// </summary>
public sealed record ConectaRegistrationSnapshot(IReadOnlyList<string> AcceptedSecretHashes, string? StartUrl, string? RedirectUri, string? WebhookUrl)
{
    public static readonly ConectaRegistrationSnapshot Empty = new([], null, null, null);
}

/// <summary>
/// Estado dos registros em memória (INT-05 CA 17): recarregado a cada 30 s e na hora em que esta instância muda um registro, para o
/// <c>/oauth/token</c> não consultar o catálogo a cada chamada. Com várias instâncias, uma mudança leva até 30 s para valer nas outras (ADR 0053 §11).
/// </summary>
public interface IConectaRegistrationState
{
    ConectaRegistrationSnapshot Current { get; }

    Task RefreshAsync(CancellationToken cancellationToken = default);
}
