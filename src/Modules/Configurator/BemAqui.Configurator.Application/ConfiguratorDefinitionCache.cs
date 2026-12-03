using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace BemAqui.Configurator.Application;

public sealed class ConfiguratorCacheOptions
{
    public const string Section = "Configurator:Cache";

    /// <summary>Definições compiladas guardadas ao mesmo tempo, somados todos os tenants (premissa a calibrar).</summary>
    public int MaxEntries { get; set; } = 200;
}

/// <summary>
/// Cache em memória das definições compiladas das revisões liberadas (CA 10, revisão A-1), com teto de entradas. A chave é o tenant, o
/// <c>definition_hash</c> e a versão do motor: liberar outra revisão muda o hash, então nada precisa ser invalidado. É um singleton; quem lê e compila é o
/// <see cref="ConfiguratorDefinitionLoader"/>. O rascunho nunca entra.
/// </summary>
public sealed class ConfiguratorDefinitionCache : IDisposable
{
    private readonly MemoryCache _cache;

    public ConfiguratorDefinitionCache(IOptions<ConfiguratorCacheOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = Math.Max(1, options.Value.MaxEntries) });
    }

    public int Count => _cache.Count;

    public static string KeyOf(Guid tenantId, string definitionHash) => $"{tenantId:N}:{definitionHash}:{EngineLimits.EngineVersion}";

    public CompiledDefinition? Find(string key) => _cache.TryGetValue(key, out CompiledDefinition? found) ? found : null;

    public void Store(string key, CompiledDefinition compiled) => _cache.Set(key, compiled, new MemoryCacheEntryOptions { Size = 1 });

    public void Dispose() => _cache.Dispose();
}

/// <summary>Lê a revisão liberada vigente (ou um rascunho) e a entrega compilada, usando o cache só para a liberada (CA 10).</summary>
public sealed class ConfiguratorDefinitionLoader(IConfiguratorDb db, IItems items, ITenantContext tenant, ConfiguratorDefinitionCache cache)
{
    /// <summary>A definição compilada da revisão liberada vigente do configurador. A primeira leitura monta; as seguintes reutilizam.</summary>
    public async Task<Result<CompiledDefinition>> GetReleasedAsync(Guid configuratorId, CancellationToken cancellationToken = default)
    {
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.ConfiguratorId == configuratorId && r.Status == RevisionStatus.Released, cancellationToken);
        if (revision is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        var tenantId = tenant.Tenant?.Id ?? throw new InvalidOperationException("A leitura do configurador exige um tenant resolvido.");
        var key = ConfiguratorDefinitionCache.KeyOf(tenantId, revision.DefinitionHash);
        if (cache.Find(key) is { } hit)
        {
            return hit;
        }

        var compiled = await CompileAsync(revision, cancellationToken);
        if (compiled.IsSuccess)
        {
            cache.Store(key, compiled.Value);
        }

        return compiled;
    }

    /// <summary>O rascunho salvo, compilado a cada chamada: rascunho nunca entra no cache.</summary>
    public async Task<Result<CompiledDefinition>> CompileDraftAsync(Guid configuratorId, Guid revisionId, CancellationToken cancellationToken = default)
    {
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        if (revision is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        return await CompileAsync(revision, cancellationToken);
    }

    /// <summary>
    /// A definição de uma revisão já lida, para a simulação (CFG-02b CA 27): a liberada vigente vem do cache pelo <c>definition_hash</c>; as demais
    /// (rascunho e substituída) são montadas a cada chamada, e no rascunho o cálculo de uma regra "Com erro" entra como valor "Fora das regras" para o
    /// resto ser calculado (CA 5).
    /// </summary>
    public async Task<Result<CompiledDefinition>> CompileRevisionAsync(ConfiguratorRevision revision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revision);
        if (revision.Status != RevisionStatus.Released)
        {
            return await CompileAsync(revision, cancellationToken, includeBroken: revision.IsDraft);
        }

        var tenantId = tenant.Tenant?.Id ?? throw new InvalidOperationException("A leitura do configurador exige um tenant resolvido.");
        var key = ConfiguratorDefinitionCache.KeyOf(tenantId, revision.DefinitionHash);
        if (cache.Find(key) is { } hit)
        {
            return hit;
        }

        var compiled = await CompileAsync(revision, cancellationToken);
        if (compiled.IsSuccess)
        {
            cache.Store(key, compiled.Value);
        }

        return compiled;
    }

    private async Task<Result<CompiledDefinition>> CompileAsync(ConfiguratorRevision revision, CancellationToken cancellationToken, bool includeBroken = false)
    {
        var tables = (await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revision.Id).ToListAsync(cancellationToken))
            .Select(ConfiguratorRevisionService.ToDoc).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        var ids = ConfiguratorRevisionService.ItemIdsOf(tables);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var found = ids.Count == 0 ? [] : (await items.FindAsync(ids, cancellationToken)).Where(i => !i.IsDeleted).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        var engine = DefinitionMapper.ToEngine(revision.Definition, tables, id => found.GetValueOrDefault(id)?.Code, includeBroken);
        // Os itens que as fórmulas citam por código (ITEM("...")), vindos das regras prontas e das livres, também entram no Estoque lido.
        foreach (var formula in FormulasOf(engine))
        {
            if (FormulaParser.Parse(formula) is { IsSuccess: true, Tree: { } tree })
            {
                codes.UnionWith(ConfiguratorRevisionService.ItemCodes(tree));
            }
        }

        var extra = codes.Count == 0 ? [] : (await items.FindByCodesAsync(codes.ToList(), cancellationToken)).Where(i => !i.IsDeleted);
        foreach (var item in extra)
        {
            found.TryAdd(item.Id, item);
        }

        var byCode = found.Values.GroupBy(i => i.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new ItemInfo(g.First().Id, g.First().Code, g.First().IsActive, g.First().UnitId), StringComparer.Ordinal);
        var check = ConfiguratorEngine.Check(engine, new Lookup(byCode));
        return check.Compiled is { } compiled
            ? compiled
            : Error.Conflict("definition_invalid", "A definição deste configurador tem erro e não pode ser usada: " + (check.Errors is { Count: > 0 } ? check.Errors[0].Message : "confira os dados."));
    }

    private static IEnumerable<string> FormulasOf(ConfiguratorDefinition engine)
    {
        foreach (var calculation in engine.Calculations)
        {
            yield return calculation.Formula;
        }

        if (engine.Product is { } product)
        {
            yield return product.Formula;
        }

        foreach (var rule in engine.Rules)
        {
            yield return rule.Item;
            yield return rule.Quantity;
            if (rule.Condition is { } when)
            {
                yield return when;
            }

            if (rule.Scrap is { } scrap)
            {
                yield return scrap;
            }
        }

        foreach (var check in engine.Checks)
        {
            yield return check.Formula;
        }
    }

    private sealed class Lookup(IReadOnlyDictionary<string, ItemInfo> byCode) : IItemLookup
    {
        public ItemInfo? Find(string code) => byCode.GetValueOrDefault(code);
    }
}
