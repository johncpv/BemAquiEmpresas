using System.Linq.Expressions;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>Uma escolha do filtro (FIN-11): um centro (com os filhos) ou "Sem centro de custo" (<see cref="CostCenterId"/> nulo).</summary>
public sealed record CostCenterChoice(string Key, Guid? CostCenterId, string Label, IReadOnlySet<Guid> Ids)
{
    public bool Matches(Guid? costCenterId) => costCenterId is { } id ? Ids.Contains(id) : CostCenterId is null;
}

/// <summary>
/// Filtro por centro de custo do DRE e do fluxo de caixa (FIN-11 CA 1 e 3): os centros escolhidos, cada um com os descendentes (a árvore é a do
/// plano de contas), e "Sem centro de custo" como opção. <see cref="Label"/> é o texto do filtro na tela e na exportação (CA 6).
/// </summary>
public sealed record CostCenterFilter(IReadOnlyList<CostCenterChoice> Choices)
{
    /// <summary>O valor de "Sem centro de custo" no parâmetro <c>costCenters</c>.</summary>
    public const string NoneToken = "none";

    public const string NoneLabel = "Sem centro de custo";

    /// <summary>Até quantas escolhas no filtro (e colunas na comparação).</summary>
    public const int MaxChoices = 12;

    public bool IncludesNone => Choices.Any(c => c.CostCenterId is null);

    public IReadOnlySet<Guid> Ids { get; } = Choices.SelectMany(c => c.Ids).ToHashSet();

    public string Label => string.Join(", ", Choices.Select(c => c.Label));

    public bool Matches(Guid? costCenterId) => costCenterId is { } id ? Ids.Contains(id) : IncludesNone;
}

/// <summary>Leitura do parâmetro <c>costCenters</c> (ids separados por vírgula e <c>none</c>): só centros do plano do tenant; fora dele, 422.</summary>
public sealed class CostCenterFilterReader(IFinanceDb db)
{
    public async Task<Result<CostCenterFilter?>> ReadAsync(string? raw, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Result<CostCenterFilter?>.Success(null);
        }

        var tokens = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (tokens.Count == 0)
        {
            return Result<CostCenterFilter?>.Success(null);
        }

        if (tokens.Count > CostCenterFilter.MaxChoices)
        {
            return ReceivableService.Invalid("costCenters", $"Escolha até {CostCenterFilter.MaxChoices} centros de custo.");
        }

        var ids = new List<Guid>();
        foreach (var token in tokens.Where(t => !string.Equals(t, CostCenterFilter.NoneToken, StringComparison.OrdinalIgnoreCase)))
        {
            if (!Guid.TryParse(token, out var id))
            {
                return ReceivableService.Invalid("costCenters", "Centro de custo inválido.");
            }

            ids.Add(id);
        }

        // Inclusive os inativos e excluídos: o documento antigo continua no centro dele.
        var all = ids.Count == 0 ? [] : await db.CostCenters.IgnoreQueryFilters().AsNoTracking().Select(c => new CostCenterNode(c.Id, c.Code, c.Name, c.ParentId)).ToListAsync(cancellationToken);
        var byId = all.ToDictionary(c => c.Id);
        if (ids.Any(id => !byId.ContainsKey(id)))
        {
            return ReceivableService.Invalid("costCenters", "Centro de custo não encontrado.");
        }

        var choices = new List<CostCenterChoice>();
        foreach (var token in tokens)
        {
            if (string.Equals(token, CostCenterFilter.NoneToken, StringComparison.OrdinalIgnoreCase))
            {
                choices.Add(None);
                continue;
            }

            var center = byId[Guid.Parse(token)];
            choices.Add(new CostCenterChoice(center.Id.ToString("D"), center.Id, $"{center.Code} {center.Name}", Subtree(center.Id, all)));
        }

        return new CostCenterFilter(choices);
    }

    /// <summary>Colunas padrão da comparação sem escolha (CA 2): os centros da raiz (com os filhos) e "Sem centro de custo".</summary>
    public async Task<(IReadOnlyList<CostCenterChoice> Choices, int TotalRoots)> RootsAsync(IEnumerable<Guid?> usedCostCenters, int maxRoots, CancellationToken cancellationToken = default)
    {
        var all = await db.CostCenters.IgnoreQueryFilters().AsNoTracking().Select(c => new CostCenterNode(c.Id, c.Code, c.Name, c.ParentId)).ToListAsync(cancellationToken);
        var active = (await db.CostCenters.AsNoTracking().Where(c => c.ParentId == null).Select(c => c.Id).ToListAsync(cancellationToken)).ToHashSet();
        var used = usedCostCenters.Where(id => id is not null).Select(id => id!.Value).ToHashSet();

        // Raiz excluída com movimento no período continua como coluna: sem ela as colunas não somariam o total.
        var roots = all.Where(c => c.ParentId is null)
            .Select(c => (Node: c, Subtree: Subtree(c.Id, all)))
            .Where(r => active.Contains(r.Node.Id) || r.Subtree.Overlaps(used))
            .OrderBy(r => r.Node.Code, StringComparer.Ordinal).ToList();
        var choices = roots.Take(maxRoots).Select(r => new CostCenterChoice(r.Node.Id.ToString("D"), r.Node.Id, $"{r.Node.Code} {r.Node.Name}", r.Subtree)).Append(None).ToList();
        return (choices, roots.Count);
    }

    public static CostCenterChoice None { get; } = new(CostCenterFilter.NoneToken, null, CostCenterFilter.NoneLabel, new HashSet<Guid>());

    internal sealed record CostCenterNode(Guid Id, string Code, string Name, Guid? ParentId);

    /// <summary>O centro e todos os descendentes.</summary>
    internal static HashSet<Guid> Subtree(Guid root, IReadOnlyCollection<CostCenterNode> all)
    {
        var children = all.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value, c => c.Id);
        var result = new HashSet<Guid> { root };
        var queue = new Queue<Guid>([root]);
        while (queue.Count > 0)
        {
            foreach (var child in children[queue.Dequeue()])
            {
                if (result.Add(child))
                {
                    queue.Enqueue(child);
                }
            }
        }

        return result;
    }
}

/// <summary>Filtro por centro de custo nas consultas do EF (FIN-11): vira <c>WHERE</c> no banco, com os ids como parâmetro.</summary>
public static class CostCenterQueryExtensions
{
    public static IQueryable<T> WhereCostCenter<T>(this IQueryable<T> query, CostCenterFilter? filter, Expression<Func<T, Guid?>> costCenter)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(costCenter);
        if (filter is null)
        {
            return query;
        }

        var ids = filter.Ids.ToList();
        var none = filter.IncludesNone;
        Expression<Func<Guid?, bool>> test = c => (c == null && none) || (c != null && ids.Contains(c.Value));
        var body = new Replace(test.Parameters[0], costCenter.Body).Visit(test.Body);
        return query.Where(Expression.Lambda<Func<T, bool>>(body, costCenter.Parameters));
    }

    private sealed class Replace(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
