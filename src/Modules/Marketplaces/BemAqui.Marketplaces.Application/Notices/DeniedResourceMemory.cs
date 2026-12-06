using System.Collections.Concurrent;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Queue;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Notices;

/// <summary>
/// Guarda da memória curta de recurso negado (MKT-00c2 CA 16), um por processo: chave (empresa, conta, tipo, recurso) e o instante em que deixa de valer.
/// Só ids e o código do tipo, sem dado do comprador. Tem teto de entradas: cheia, as vencidas saem e, se ainda faltar lugar, a entrada nova não é guardada
/// (o pior caso é uma reconsulta a mais, nunca um aviso perdido).
/// </summary>
public sealed class DeniedResourceStore(TimeProvider clock)
{
    public const int MaxEntries = 50_000;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _until = new(StringComparer.Ordinal);

    public void Remember(string key, TimeSpan lifetime)
    {
        if (lifetime <= TimeSpan.Zero)
        {
            return;
        }

        var now = clock.GetUtcNow();
        if (_until.Count >= MaxEntries && !_until.ContainsKey(key))
        {
            foreach (var (k, until) in _until)
            {
                if (until <= now)
                {
                    _until.TryRemove(k, out _);
                }
            }

            if (_until.Count >= MaxEntries)
            {
                return;
            }
        }

        _until[key] = now + lifetime;
    }

    public bool IsDenied(string key)
    {
        if (!_until.TryGetValue(key, out var until))
        {
            return false;
        }

        if (until > clock.GetUtcNow())
        {
            return true;
        }

        _until.TryRemove(key, out _);
        return false;
    }
}

/// <summary>
/// Memória curta de recurso negado por empresa (MKT-00c2 CA 16): a fila lembra o recurso que o canal negou numa reconsulta de aviso e o handler do aviso
/// consulta antes de pedir outra. A chave leva o <c>tenantId</c> do escopo: uma empresa nunca vê a memória da outra. Decisão (pendente de confirmação do
/// PO): memória do processo, não do banco; reiniciar a API esquece, e o pior caso é uma reconsulta a mais.
/// </summary>
public sealed class DeniedResourceMemory(DeniedResourceStore store, ITenantContext tenant, IOptions<ChannelQueueOptions> options) : IDeniedResourceMemory
{
    public Task RememberAsync(Guid accountId, string kind, string key, CancellationToken cancellationToken = default)
    {
        if (Key(accountId, kind, key) is { } k)
        {
            store.Remember(k, TimeSpan.FromMinutes(Math.Max(0, options.Value.DeniedResourceMinutes)));
        }

        return Task.CompletedTask;
    }

    public Task<bool> IsDeniedAsync(Guid accountId, string kind, string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(options.Value.DeniedResourceMinutes > 0 && Key(accountId, kind, key) is { } k && store.IsDenied(k));

    private string? Key(Guid accountId, string kind, string key) =>
        tenant.Tenant?.Id is { } tenantId ? tenantId.ToString("N") + "|" + accountId.ToString("N") + "|" + kind + "|" + key : null;
}
