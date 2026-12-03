using System.Collections.Concurrent;
using BemAqui.SharedKernel;
using Microsoft.Extensions.Options;

namespace BemAqui.Configurator.Application;

/// <summary>Limites de concorrência e de tempo do cálculo (CA 33 e 34, revisão M-6). Premissas a calibrar no teste de carga da CFG-E1.</summary>
public sealed class ConfiguratorCalculationOptions
{
    public const string Section = "Configurator:Calculation";

    /// <summary>Cálculos simultâneos por tenant.</summary>
    public int MaxPerTenant { get; set; } = 2;

    /// <summary>Cálculos simultâneos no processo, somados todos os tenants.</summary>
    public int MaxGlobal { get; set; } = 8;

    /// <summary>Quanto quem chega espera por uma vaga antes de receber 429 <c>calculation_busy</c>.</summary>
    public TimeSpan WaitTimeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Teto de tempo de um cálculo completo; vira o prazo do <see cref="CancellationToken"/> entregue ao motor (o domínio não lê relógio).</summary>
    public TimeSpan CalculationTimeout { get; set; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>
/// Dois semáforos (por tenant e global) à frente do cálculo. Quem não entra no prazo recebe 429 <c>calculation_busy</c> com a sugestão de
/// espera (<c>retryAfterSeconds</c>, que a rota traduz em <c>Retry-After</c>). O componente é desta história; as rotas que o usam chegam nas CFG-02b e CFG-03a.
/// </summary>
public sealed class ConfiguratorCalculationGate(IOptions<ConfiguratorCalculationOptions> options) : IDisposable
{
    private readonly ConfiguratorCalculationOptions _options = options.Value;
    private readonly SemaphoreSlim _global = new(Math.Max(1, options.Value.MaxGlobal));
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _tenants = new();

    /// <summary>Entra no cálculo. O valor devolvido libera as vagas ao ser descartado (use <c>using</c>).</summary>
    public async Task<Result<IDisposable>> EnterAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = _tenants.GetOrAdd(tenantId, _ => new SemaphoreSlim(Math.Max(1, _options.MaxPerTenant)));
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(_options.WaitTimeout);
        var tenantHeld = false;
        try
        {
            await tenant.WaitAsync(wait.Token);
            tenantHeld = true;
            await _global.WaitAsync(wait.Token);
            return Result.Success<IDisposable>(new Lease(tenant, _global));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (tenantHeld)
            {
                tenant.Release();
            }

            return Error.TooManyRequests("calculation_busy", "Há muitos cálculos em andamento. Tente de novo em instantes.") with
            {
                Data = new Dictionary<string, object?> { ["retryAfterSeconds"] = 1 },
            };
        }
        catch (OperationCanceledException)
        {
            if (tenantHeld)
            {
                tenant.Release();
            }

            throw;
        }
    }

    public void Dispose()
    {
        _global.Dispose();
        foreach (var tenant in _tenants.Values)
        {
            tenant.Dispose();
        }
    }

    private sealed class Lease(SemaphoreSlim tenant, SemaphoreSlim global) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                global.Release();
                tenant.Release();
            }
        }
    }
}
