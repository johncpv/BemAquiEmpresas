using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>
/// Leitura das origens confiáveis de todos os canais (MKT-00c3), em memória por <see cref="MarketplaceNoticeOptions.SourcesCacheSeconds"/>: a rota de avisos
/// não lê o catálogo a cada aviso. Salvar pela tela chama <see cref="Invalidate"/> neste processo; outro processo enxerga a mudança no fim do prazo.
/// </summary>
public sealed class MarketplaceNoticeSourceCache(IServiceScopeFactory scopes, IOptions<MarketplacePlatformOptions> options, TimeProvider clock) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Snapshot? _snapshot;
    private long _generation;

    private sealed record Snapshot(IReadOnlyDictionary<string, IReadOnlyList<IPNetwork>> Networks, DateTimeOffset LoadedAt, long Generation);

    private bool Fresh([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] Snapshot? snapshot, TimeSpan ttl) =>
        snapshot is not null && snapshot.Generation == Interlocked.Read(ref _generation) && clock.GetUtcNow() - snapshot.LoadedAt < ttl;

    /// <summary>Descarta a lista em memória. O contador de geração impede que uma leitura do catálogo que começou antes de salvar grave a lista velha depois.</summary>
    public void Invalidate() => Interlocked.Increment(ref _generation);

    public void Dispose() => _gate.Dispose();

    /// <summary>As redes de cada canal com lista gravada; canal sem linha ou com a lista vazia não aparece.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<IPNetwork>>> GetAsync(CancellationToken cancellationToken = default)
    {
        var ttl = TimeSpan.FromSeconds(Math.Clamp(options.Value.Notices.SourcesCacheSeconds, 1, 3600));
        var current = Volatile.Read(ref _snapshot);
        if (Fresh(current, ttl))
        {
            return current.Networks;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            current = Volatile.Read(ref _snapshot);
            if (Fresh(current, ttl))
            {
                return current.Networks;
            }

            // A geração é lida antes do catálogo: se alguém salvar durante a leitura, esta lista já nasce vencida e a próxima leitura busca de novo.
            var generation = Interlocked.Read(ref _generation);
            var networks = await LoadAsync(cancellationToken);
            Volatile.Write(ref _snapshot, new Snapshot(networks, clock.GetUtcNow(), generation));
            return networks;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IReadOnlyDictionary<string, IReadOnlyList<IPNetwork>>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IMarketplaceCatalogDb>();
        var rows = await db.MarketplaceNoticeSources.AsNoTracking().Select(s => new { s.Channel, s.Entries }).ToListAsync(cancellationToken);
        return rows.Select(r => (r.Channel, Networks: NoticeSourceRules.Networks(r.Entries))).Where(r => r.Networks.Count > 0)
            .ToDictionary(r => r.Channel, r => r.Networks, StringComparer.Ordinal);
    }
}

/// <summary>Resultado da conferência da origem de um aviso: aceita, fora da lista, ou canal sem lista com a lista obrigatória (recepção desligada).</summary>
public enum NoticeSourceCheck
{
    Allowed,
    NotAllowed,
    ReceptionOff,
}

/// <summary>Situação da recepção dos avisos de um canal, para a tela da plataforma e a Saúde da empresa (MKT-00c3).</summary>
public static class NoticeReceptionStates
{
    /// <summary>Recepção ligada, com a lista de origens.</summary>
    public const string On = "on";

    /// <summary>Canal sem lista e a lista é obrigatória: os avisos dele são recusados.</summary>
    public const string NoList = "off_no_list";

    /// <summary>A recepção de avisos está desligada na plataforma inteira (<c>Marketplaces__Notices__Enabled</c>).</summary>
    public const string GlobalOff = "off_global";

    /// <summary>Canal sem lista fora de produção: sem filtro por endereço.</summary>
    public const string NoFilter = "no_filter";
}

/// <summary>
/// Regra da origem dos avisos (MKT-00c3): com lista, só aceita endereço dentro dela; sem lista, recusa tudo quando a lista é obrigatória (produção, ou
/// <c>Marketplaces__Notices__RequireAllowedSources=true</c>) e não filtra fora disso. Vale para todas as empresas do canal.
/// </summary>
public sealed class MarketplaceNoticeSourcePolicy(MarketplaceNoticeSourceCache cache, IOptions<MarketplacePlatformOptions> options, IHostEnvironment environment)
{
    /// <summary>A lista é obrigatória para o canal receber avisos?</summary>
    public bool Required => environment.IsProduction() || options.Value.Notices.RequireAllowedSources == true;

    public async Task<NoticeSourceCheck> CheckAsync(string channel, IPAddress? address, CancellationToken cancellationToken = default)
    {
        var all = await cache.GetAsync(cancellationToken);
        if (all.TryGetValue(channel, out var networks))
        {
            return NoticeSourceRules.Contains(networks, address) ? NoticeSourceCheck.Allowed : NoticeSourceCheck.NotAllowed;
        }

        return Required ? NoticeSourceCheck.ReceptionOff : NoticeSourceCheck.Allowed;
    }

    /// <summary>A situação da recepção do canal (<see cref="NoticeReceptionStates"/>).</summary>
    public async Task<string> StateAsync(string channel, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Notices.Enabled)
        {
            return NoticeReceptionStates.GlobalOff;
        }

        var all = await cache.GetAsync(cancellationToken);
        return all.ContainsKey(channel) ? NoticeReceptionStates.On : Required ? NoticeReceptionStates.NoList : NoticeReceptionStates.NoFilter;
    }
}
