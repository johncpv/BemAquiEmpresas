using System.Collections.Concurrent;
using BemAqui.SharedKernel;
using Microsoft.Extensions.Options;

namespace BemAqui.Configurator.Application;

/// <summary>
/// À frente da prévia e da importação (CFG-02e, revisão I-2 e M-2): uma conferência por vez por tenant (ler, traduzir, validar e montar as regras de um arquivo
/// de até 2 MB custa CPU) e uma cota por minuto por tenant, somada à cota por usuário da rota. Quem chega com a vaga ocupada ou passa da cota recebe 429.
/// </summary>
public sealed class ConfiguratorImportGate(IOptions<ConfiguratorImportOptions> options, TimeProvider clock) : IDisposable
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly ConfiguratorImportOptions _options = options.Value;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _tenants = new();
    private readonly ConcurrentDictionary<Guid, Counter> _counters = new();

    /// <summary>Entra na conferência. O valor devolvido libera a vaga ao ser descartado (use <c>using</c>).</summary>
    public async Task<Result<IDisposable>> EnterAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (!Count(tenantId))
        {
            return Error.TooManyRequests("configurator_import_rate_limited", "Muitas importações seguidas neste ambiente. Aguarde um instante para importar de novo.") with
            {
                Data = new Dictionary<string, object?> { ["retryAfterSeconds"] = 60 },
            };
        }

        var semaphore = _tenants.GetOrAdd(tenantId, _ => new SemaphoreSlim(1));
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(_options.WaitTimeout);
        try
        {
            await semaphore.WaitAsync(wait.Token);
            return Result.Success<IDisposable>(new Lease(semaphore));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error.TooManyRequests("import_busy", "Já há uma importação em andamento neste ambiente. Tente de novo em instantes.") with
            {
                Data = new Dictionary<string, object?> { ["retryAfterSeconds"] = 1 },
            };
        }
    }

    private bool Count(Guid tenantId)
    {
        var now = clock.GetUtcNow();
        var counter = _counters.GetOrAdd(tenantId, _ => new Counter(now));
        lock (counter)
        {
            if (now - counter.Start >= Window)
            {
                counter.Start = now;
                counter.Used = 0;
            }

            return ++counter.Used <= Math.Max(1, _options.PermitPerMinutePerTenant);
        }
    }

    public void Dispose()
    {
        foreach (var tenant in _tenants.Values)
        {
            tenant.Dispose();
        }
    }

    private sealed class Counter(DateTimeOffset start)
    {
        public DateTimeOffset Start { get; set; } = start;

        public int Used { get; set; }
    }

    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}
