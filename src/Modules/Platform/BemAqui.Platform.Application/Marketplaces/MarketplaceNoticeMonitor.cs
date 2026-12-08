using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using BemAqui.BuildingBlocks.Observability;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>Motivos de descarte de aviso de canal (MKT-00c2), lista fixa: viram etiqueta de métrica e texto do alerta, nunca vendedor nem corpo.</summary>
public static class NoticeDiscardReasons
{
    public const string UnknownChannel = "canal_desconhecido";
    public const string Illegible = "ilegivel";
    public const string OtherApp = "outro_aplicativo";
    public const string SellerLimit = "limite_do_vendedor";
    public const string SourceNotAllowed = "origem_fora_da_lista";
    public const string UnknownSeller = "vendedor_desconhecido";
    public const string TenantInactive = "empresa_inativa";
    public const string InboxFull = "caixa_cheia";
    public const string MaxAttempts = "max_attempts";

    /// <summary>O canal ainda não tem a lista de origens confiáveis e ela é obrigatória (MKT-00c3): a recepção dos avisos dele está desligada.</summary>
    public const string SourcesMissing = "sem_origens";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        UnknownChannel, Illegible, OtherApp, SellerLimit, SourceNotAllowed, UnknownSeller, TenantInactive, InboxFull, MaxAttempts, SourcesMissing,
    };
}

/// <summary>Alerta de plataforma dos avisos de canal descartados (CA 18): separado do <c>webhook_rejections</c>, que é por tenant.</summary>
public static class NoticeAlerts
{
    public const string Discards = "marketplace_notice_discards";

    /// <summary>MKT-00c3: primeiro aviso do dia recusado porque o canal está sem a lista de origens confiáveis (recepção desligada em produção).</summary>
    public const string SourcesMissing = "marketplace_notice_sources_missing";
}

/// <summary>
/// Monitor dos descartes de aviso de canal, na rota e no job de entrega (MKT-00c2 CA 18). O contador <c>marketplace_notice_discarded{channel,reason}</c> sobe a cada
/// descarte; a partir do limiar configurado na janela, por canal e motivo, sai o alerta de plataforma <see cref="NoticeAlerts.Discards"/> uma vez por janela, com
/// o canal, o motivo e a contagem, <b>sem corpo nem vendedor</b>. Canal que não tem conector conta como "-" (o código da URL não vira etiqueta nem chave).
/// </summary>
public sealed class MarketplaceNoticeMonitor(IAlertSink alerts, IOptions<MarketplacePlatformOptions> options, TimeProvider clock) : IDisposable
{
    public const string MeterName = "BemAqui.Marketplaces.Notices";
    public const int MaxKeys = 500;

    private readonly Meter _meter = new(MeterName);
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private Counter<long>? _counter;

    private sealed class Bucket
    {
        public DateTimeOffset Start;
        public int Count;
        public bool Alerted;
    }

    private readonly ConcurrentDictionary<string, DayBucket> _days = new(StringComparer.Ordinal);

    private sealed class DayBucket
    {
        public DateOnly Day;
        public int Count;
        public DateTimeOffset? LastAt;
    }

    /// <summary>
    /// Descartes de hoje (dia de Brasília) do canal pelo motivo, neste processo, e o instante do último (MKT-00c3: a Saúde das origens confiáveis mostra os
    /// recusados por origem fora da lista e os recusados com a recepção desligada). Só contagens: nunca endereço, vendedor nem corpo. Zera na virada do dia e
    /// ao reiniciar a API; a métrica <c>marketplace_notice_discarded</c> guarda a série.
    /// </summary>
    public (int Count, DateTimeOffset? LastAt) Today(string channel, string reason)
    {
        if (!_days.TryGetValue(channel + "|" + reason, out var bucket))
        {
            return (0, null);
        }

        lock (bucket)
        {
            return bucket.Day == BemAqui.BuildingBlocks.Time.BusinessTime.Today(clock) ? (bucket.Count, bucket.LastAt) : (0, null);
        }
    }

    private int CountToday(string key, DateTimeOffset now)
    {
        if (!_days.ContainsKey(key) && _days.Count >= MaxKeys)
        {
            return 0;
        }

        var today = BemAqui.BuildingBlocks.Time.BusinessTime.Today(clock);
        var bucket = _days.GetOrAdd(key, _ => new DayBucket { Day = today });
        lock (bucket)
        {
            if (bucket.Day != today)
            {
                bucket.Day = today;
                bucket.Count = 0;
            }

            bucket.Count++;
            bucket.LastAt = now;
            return bucket.Count;
        }
    }

    private Counter<long> Counter => _counter ??=_meter.CreateCounter<long>("marketplace_notice_discarded", description: "Avisos de canal descartados por canal e motivo");

    /// <summary>Registra o descarte; devolve verdadeiro quando este descarte disparou o alerta da janela.</summary>
    public async Task<bool> RecordAsync(string? knownChannel, string reason, CancellationToken cancellationToken = default)
    {
        var channel = knownChannel ?? "-";
        var motive = NoticeDiscardReasons.All.Contains(reason) ? reason : "-";
        Counter.Add(1, new KeyValuePair<string, object?>("channel", channel), new KeyValuePair<string, object?>("reason", motive));
        var settings = options.Value.Notices;
        var window = TimeSpan.FromMinutes(Math.Max(1, settings.DiscardAlertWindowMinutes));
        var threshold = Math.Max(1, settings.DiscardAlertThreshold);
        var key = channel + "|" + motive;
        var now = clock.GetUtcNow();
        var today = CountToday(key, now);
        if (today == 1 && motive == NoticeDiscardReasons.SourcesMissing)
        {
            // MKT-00c3: o canal está mandando aviso e a recepção dele está desligada por falta da lista: avisa no primeiro do dia, sem esperar o limiar.
            await alerts.RaiseAsync(new Alert(NoticeAlerts.SourcesMissing, null,
                $"Avisos do canal {channel} recusados: falta a lista de origens confiáveis",
                "Em produção, canal sem lista fica com a recepção dos avisos desligada (o canal recebe 503 e reenvia). Cadastre a lista em Plataforma > Canais de venda > Origens confiáveis."), cancellationToken);
        }

        if (!_buckets.ContainsKey(key) && _buckets.Count >= MaxKeys)
        {
            Prune(now, window);
        }

        var bucket = _buckets.GetOrAdd(key, _ => new Bucket { Start = now });
        bool alert;
        int count;
        lock (bucket)
        {
            if (now - bucket.Start >= window)
            {
                bucket.Start = now;
                bucket.Count = 0;
                bucket.Alerted = false;
            }

            bucket.Count++;
            count = bucket.Count;
            alert = bucket.Count >= threshold && !bucket.Alerted;
            if (alert)
            {
                bucket.Alerted = true;
            }
        }

        if (alert)
        {
            await alerts.RaiseAsync(new Alert(NoticeAlerts.Discards, null,
                $"{count} avisos do canal {channel} descartados em {window.TotalMinutes:0} minutos ({motive})",
                "Pode ser aviso falso, vendedor que saiu do sistema ou mudança no formato do canal. Nenhum dado do aviso é guardado."), cancellationToken);
        }

        return alert;
    }

    private void Prune(DateTimeOffset now, TimeSpan window)
    {
        foreach (var (key, bucket) in _buckets)
        {
            if (now - bucket.Start >= window)
            {
                _buckets.TryRemove(key, out _);
            }
        }
    }

    public void Dispose() => _meter.Dispose();
}
