using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.SharedKernel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Inventory.Application;

/// <summary>
/// Limites e alvos do aviso de disponível (MKT-00f), na seção <c>Inventory</c> da configuração: nenhum número espalhado no código.
/// </summary>
public sealed class StockAvailabilityOptions
{
    public const string Section = "Inventory";

    /// <summary>CA 9: acima deste número de posições com interessado num local, na mesma transação, sai um <see cref="StockAvailabilityBulkChanged"/>.</summary>
    public int AvailabilityBulkThreshold { get; set; } = 200;

    /// <summary>CA 10: alvo (percentil 95) do movimento à entrega do aviso, em segundos; a calibrar com a medição da MKT-01z.</summary>
    public int AvailabilityDispatchTargetSeconds { get; set; } = 10;

    /// <summary>CA 8: validade da resposta de interesse em cache, por empresa, em segundos.</summary>
    public int AvailabilityInterestCacheSeconds { get; set; } = 60;

    /// <summary>CA 10: orçamento da consulta de interesse no movimento, em milissegundos; acima dele, aviso no log (sem dado de negócio).</summary>
    public double AvailabilityInterestBudgetMilliseconds { get; set; } = 5;
}

/// <summary>Uma posição tocada na transação: o disponível de antes (no primeiro toque) e o de agora.</summary>
public readonly record struct AvailabilityTouch(Guid ItemId, Guid LocationId, decimal Before, decimal After);

/// <summary>
/// Regra pura do aviso (MKT-00f CA 4, 5, 7 e 9): só a posição cujo disponível mudou, só do item com interessado, um aviso por item e local; acima
/// do limite num local, um aviso do local inteiro.
/// </summary>
public static class StockAvailabilityPlanner
{
    /// <summary>Os itens cujo disponível mudou em alguma posição (é o lote da consulta de interesse).</summary>
    public static IReadOnlyList<Guid> ChangedItems(IEnumerable<AvailabilityTouch> touches) =>
        touches.Where(t => t.Before != t.After).Select(t => t.ItemId).Distinct().Order().ToList();

    public static IReadOnlyList<IIntegrationEvent> Plan(IEnumerable<AvailabilityTouch> touches, IReadOnlySet<Guid> wanted, int bulkThreshold)
    {
        ArgumentNullException.ThrowIfNull(touches);
        ArgumentNullException.ThrowIfNull(wanted);
        var limit = Math.Max(bulkThreshold, 1);
        var events = new List<IIntegrationEvent>();
        var changed = touches.Where(t => t.Before != t.After && wanted.Contains(t.ItemId))
            .Select(t => (t.ItemId, t.LocationId)).Distinct()
            .GroupBy(t => t.LocationId).OrderBy(g => g.Key);
        foreach (var location in changed)
        {
            if (location.Count() > limit)
            {
                events.Add(new StockAvailabilityBulkChanged(location.Key));
                continue;
            }

            events.AddRange(location.OrderBy(p => p.ItemId).Select(p => new StockAvailabilityChanged(p.ItemId, p.LocationId)));
        }

        return events;
    }
}

/// <summary>
/// Memória do interesse por empresa (MKT-00f CA 8 e 12), do processo: a chave é o tenant, nunca se lê a resposta de outro. Cada empresa guarda,
/// por item, se há interessado, até a validade; a invalidação troca a entrada inteira.
/// </summary>
public sealed class StockAvailabilityInterestStore : IDisposable
{
    public const string MeterName = "BemAqui.Inventory.Availability";

    private readonly ConcurrentDictionary<Guid, Entry> _tenants = new();
    private readonly Meter _meter = new(MeterName);
    private Histogram<double>? _lookup;

    public sealed class Entry(DateTimeOffset loadedAt)
    {
        public DateTimeOffset LoadedAt { get; } = loadedAt;

        public ConcurrentDictionary<Guid, bool> Items { get; } = new();
    }

    /// <summary>Tempo da consulta de interesse no movimento (com o cache), em ms, sem etiqueta de negócio.</summary>
    public Histogram<double> Lookup => _lookup ??= _meter.CreateHistogram<double>("stock_availability_interest_ms", "ms", "Consulta de interesse no aviso de disponível");

    public Entry For(Guid tenantId, DateTimeOffset now, TimeSpan validity) =>
        _tenants.AddOrUpdate(tenantId, _ => new Entry(now), (_, current) => now - current.LoadedAt >= validity ? new Entry(now) : current);

    public void Invalidate(Guid tenantId) => _tenants.TryRemove(tenantId, out _);

    public void Dispose() => _meter.Dispose();
}

/// <summary>
/// Consulta de interesse com cache (MKT-00f CA 8 e 12), no escopo do tenant da transação. Sem implementação registrada, nem consulta. Os itens que o
/// cache não conhece vão num lote só a cada interessado; a falha de um conta como "nenhum item" (aviso no log sem dado de negócio) e não fica em
/// cache. Dentro de transação, a consulta roda sob um savepoint: erro de banco do interessado não envenena a transação do movimento.
/// </summary>
public sealed partial class StockAvailabilityInterestCache(
    IEnumerable<IStockAvailabilityInterest> interests, StockAvailabilityInterestStore store, ITenantContext tenant, IInventoryDb db,
    IOptions<StockAvailabilityOptions> options, TimeProvider clock, ILogger<StockAvailabilityInterestCache> logger) : IStockAvailabilityInterestCache
{
    private readonly IStockAvailabilityInterest[] _interests = interests.ToArray();

    /// <summary>Há algum interessado registrado no processo? Sem nenhum, o Estoque não guarda nem consulta nada.</summary>
    public bool HasInterested => _interests.Length > 0;

    public void Invalidate()
    {
        if (tenant.Tenant?.Id is { } id)
        {
            store.Invalidate(id);
        }
    }

    public async Task<IReadOnlySet<Guid>> WantsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var wanted = new HashSet<Guid>();
        if (_interests.Length == 0 || itemIds.Count == 0)
        {
            return wanted;
        }

        var watch = Stopwatch.StartNew();
        var settings = options.Value;
        var entry = tenant.Tenant?.Id is { } tenantId ? store.For(tenantId, clock.GetUtcNow(), TimeSpan.FromSeconds(Math.Max(settings.AvailabilityInterestCacheSeconds, 0))) : null;
        var missing = new List<Guid>();
        foreach (var itemId in itemIds.Distinct())
        {
            if (entry is not null && entry.Items.TryGetValue(itemId, out var known))
            {
                if (known)
                {
                    wanted.Add(itemId);
                }
            }
            else
            {
                missing.Add(itemId);
            }
        }

        if (missing.Count > 0)
        {
            var (answered, failed) = await AskAsync(missing, cancellationToken);
            wanted.UnionWith(answered);
            if (!failed && entry is not null)
            {
                foreach (var itemId in missing)
                {
                    entry.Items[itemId] = answered.Contains(itemId);
                }
            }
        }

        var elapsed = watch.Elapsed.TotalMilliseconds;
        store.Lookup.Record(elapsed);
        if (elapsed > settings.AvailabilityInterestBudgetMilliseconds)
        {
            LogOverBudget(logger, Math.Round(elapsed, 1), settings.AvailabilityInterestBudgetMilliseconds, missing.Count > 0);
        }

        return wanted;
    }

    private async Task<(HashSet<Guid> Answered, bool Failed)> AskAsync(List<Guid> missing, CancellationToken ct)
    {
        var answered = new HashSet<Guid>();
        var failed = false;
        var asked = missing.ToHashSet();
        var transaction = db.Database.CurrentTransaction;
        foreach (var interest in _interests)
        {
            const string savepoint = "stock_availability_interest";
            if (transaction is not null)
            {
                await transaction.CreateSavepointAsync(savepoint, ct);
            }

            try
            {
                answered.UnionWith((await interest.WantsAsync(missing, ct)).Where(asked.Contains));
                if (transaction is not null)
                {
                    await transaction.ReleaseSavepointAsync(savepoint, ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed = true;
                if (transaction is not null)
                {
                    await transaction.RollbackToSavepointAsync(savepoint, ct);
                }

                LogInterestFailed(logger, interest.GetType().Name, ex.GetType().Name);
            }
        }

        return (answered, failed);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Interessado {Interest} falhou na consulta do aviso de disponível ({Error}); conta como nenhum item e a varredura de conferência cobre a diferença.")]
    private static partial void LogInterestFailed(ILogger logger, string interest, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Consulta de interesse do aviso de disponível levou {Elapsed} ms (orçamento {Budget} ms; consultou o interessado: {Asked}).")]
    private static partial void LogOverBudget(ILogger logger, double elapsed, double budget, bool asked);
}

/// <summary>
/// Um só lugar publica o aviso de disponível (MKT-00f): o <c>StockLedger</c> e o <c>ReservationAllocator</c> chamam <see cref="Touch"/> logo antes de
/// mudar o físico ou o reservado da posição; a primeira vez na transação guarda o disponível de antes. Logo antes do commit (dentro da
/// transação), compara com o de depois, pergunta o interesse uma vez com todos os itens que mudaram e publica no outbox: um aviso por item e
/// local, ou um do local inteiro acima do limite. Transação desfeita não publica nada. Sem interessado registrado, não guarda nada.
/// </summary>
public sealed class StockAvailabilityNotifier(
    IBeforeCommit beforeCommit, IEventPublisher events, StockAvailabilityInterestCache interest, IOptions<StockAvailabilityOptions> options)
{
    private readonly Dictionary<Guid, Dictionary<(Guid Item, Guid Location), (StockPosition Position, decimal Before)>> _byTransaction = [];
    private Dictionary<(Guid Item, Guid Location), (StockPosition Position, decimal Before)>? _withoutTransaction;

    public void Touch(StockPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);
        if (!interest.HasInterested)
        {
            return;
        }

        var transaction = beforeCommit.CurrentTransactionId;
        var touched = Pending(transaction);
        if (touched is null)
        {
            touched = [];
            if (transaction is { } id)
            {
                _byTransaction[id] = touched;
            }
            else
            {
                _withoutTransaction = touched;
            }

            beforeCommit.Register(this, ct => FlushAsync(transaction, ct), () => Forget(transaction));
        }

        touched.TryAdd((position.ItemId, position.LocationId), (position, position.Available));
    }

    private Dictionary<(Guid Item, Guid Location), (StockPosition Position, decimal Before)>? Pending(Guid? transaction) =>
        transaction is { } id ? _byTransaction.GetValueOrDefault(id) : _withoutTransaction;

    private void Forget(Guid? transaction)
    {
        if (transaction is { } id)
        {
            _byTransaction.Remove(id);
        }
        else
        {
            _withoutTransaction = null;
        }
    }

    private async Task FlushAsync(Guid? transaction, CancellationToken ct)
    {
        var touched = Pending(transaction);
        Forget(transaction);
        if (touched is null)
        {
            return;
        }

        var touches = touched.Values.Select(t => new AvailabilityTouch(t.Position.ItemId, t.Position.LocationId, t.Before, t.Position.Available)).ToList();
        var items = StockAvailabilityPlanner.ChangedItems(touches);
        if (items.Count == 0)
        {
            return;
        }

        var wanted = await interest.WantsAsync(items, ct);
        foreach (var integrationEvent in StockAvailabilityPlanner.Plan(touches, wanted, options.Value.AvailabilityBulkThreshold))
        {
            events.Publish(integrationEvent);
        }
    }
}
