namespace BemAqui.Finance.Application.Reconciliation;

/// <summary>Lançamento resumido do lote (INT-14b): a transação, o dia, o que falta ligar (o valor menos o já ligado por grupo parcial) e quantos movimentos resume.</summary>
public sealed record GroupEntry(Guid TransactionId, DateOnly Date, decimal Remaining, int Count);

/// <summary>Linha pendente do extrato que pode entrar num grupo.</summary>
public sealed record GroupLine(Guid Id, DateOnly Date, decimal Amount, int Sequence);

/// <summary>
/// Sugestão de grupo (INT-14b CA 1): as linhas candidatas (mesmo dia e sentido), as que o sistema já marcou, a soma delas e a diferença para o lançamento.
/// <see cref="Exact"/> quando a soma das marcadas é exatamente o que falta.
/// </summary>
public sealed record GroupSuggestion(Guid TransactionId, IReadOnlyList<Guid> Candidates, IReadOnlyList<Guid> Selected, decimal Sum, decimal Difference, bool Exact);

/// <summary>
/// Motor de sugestão de grupo (INT-14b), puro e testável: liga N linhas do extrato a um lançamento resumido do lote. Por dia e sentido, cada lançamento (o que resume
/// mais movimentos primeiro) procura entre as linhas que sobraram: (1) todas somam o que falta; (2) tirando até <see cref="MaxRemoved"/> linhas que não são da
/// operação, a soma bate. Sem soma exata, o único lançamento do dia e sentido leva todas as linhas que sobraram e mostra a diferença; havendo mais de um, a pessoa
/// escolhe as linhas. O sistema só sugere: confirmar é sempre da pessoa. Linear no número de linhas (quadrático só na busca de três linhas, até
/// <see cref="MaxLinesForThree"/>), para 500 linhas no dia responder bem abaixo de 2 s (CA 7).
/// </summary>
public static class SettlementGroupSuggester
{
    public const int MaxRemoved = 3;
    public const int MaxLinesForThree = 600;

    public static IReadOnlyList<GroupSuggestion> Suggest(IEnumerable<GroupEntry> entries, IEnumerable<GroupLine> lines)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(lines);
        var pool = lines.Where(l => l.Amount != 0).ToList();
        var result = new List<GroupSuggestion>();
        foreach (var bucket in entries.Where(e => e.Remaining != 0).GroupBy(e => (e.Date, Out: e.Remaining < 0)).OrderBy(g => g.Key.Date).ThenBy(g => g.Key.Out))
        {
            var available = pool.Where(l => l.Date == bucket.Key.Date && l.Amount < 0 == bucket.Key.Out).OrderBy(l => l.Sequence).ThenBy(l => l.Id).ToList();
            var taken = new HashSet<Guid>();
            var withoutExact = new List<GroupEntry>();
            foreach (var entry in bucket.OrderByDescending(e => e.Count).ThenByDescending(e => Math.Abs(e.Remaining)).ThenBy(e => e.TransactionId))
            {
                var candidates = available.Where(l => !taken.Contains(l.Id)).ToList();
                if (Exact(candidates, entry.Remaining) is { } selected)
                {
                    taken.UnionWith(selected.Select(l => l.Id));
                    result.Add(Make(entry, candidates, selected));
                }
                else
                {
                    withoutExact.Add(entry);
                }
            }

            foreach (var entry in withoutExact)
            {
                var candidates = available.Where(l => !taken.Contains(l.Id)).ToList();
                if (candidates.Count > 0)
                {
                    result.Add(Make(entry, candidates, withoutExact.Count == 1 ? candidates : []));
                }
            }
        }

        return result;
    }

    /// <summary>As linhas cuja soma é exatamente <paramref name="target"/>: todas, ou todas menos 1, 2 ou 3 (as que não são da operação); nulo quando não há.</summary>
    public static List<GroupLine>? Exact(List<GroupLine> candidates, decimal target)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0 || target == 0)
        {
            return null;
        }

        var total = candidates.Sum(l => l.Amount);
        if (total == target)
        {
            return candidates;
        }

        // Só dá para tirar linhas quando elas passam do alvo no mesmo sentido.
        var excess = total - target;
        if (Math.Sign(excess) != Math.Sign(target))
        {
            return null;
        }

        var removed = Remove(candidates, excess);
        return removed is null ? null : candidates.Where((_, i) => !removed.Contains(i)).ToList();
    }

    /// <summary>Índices de 1 a <see cref="MaxRemoved"/> linhas que somam <paramref name="excess"/> (as primeiras pela ordem do extrato), deixando ao menos uma.</summary>
    private static HashSet<int>? Remove(List<GroupLine> lines, decimal excess)
    {
        var n = lines.Count;
        var byAmount = new Dictionary<decimal, List<int>>();
        for (var i = 0; i < n; i++)
        {
            if (!byAmount.TryGetValue(lines[i].Amount, out var list))
            {
                byAmount[lines[i].Amount] = list = [];
            }

            list.Add(i);
        }

        if (n >= 2 && byAmount.TryGetValue(excess, out var one))
        {
            return [one[0]];
        }

        if (n >= 3)
        {
            for (var i = 0; i < n; i++)
            {
                if (byAmount.TryGetValue(excess - lines[i].Amount, out var others) && After(others, i) is var j and >= 0)
                {
                    return [i, j];
                }
            }
        }

        if (n >= 4 && n <= MaxLinesForThree)
        {
            for (var i = 0; i < n; i++)
            {
                for (var j = i + 1; j < n; j++)
                {
                    if (byAmount.TryGetValue(excess - lines[i].Amount - lines[j].Amount, out var others) && After(others, j) is var k and >= 0)
                    {
                        return [i, j, k];
                    }
                }
            }
        }

        return null;
    }

    /// <summary>O primeiro índice da lista (em ordem) depois de <paramref name="index"/>, ou -1.</summary>
    private static int After(List<int> sorted, int index)
    {
        var position = sorted.BinarySearch(index + 1);
        position = position < 0 ? ~position : position;
        return position < sorted.Count ? sorted[position] : -1;
    }

    private static GroupSuggestion Make(GroupEntry entry, List<GroupLine> candidates, List<GroupLine> selected)
    {
        var sum = selected.Sum(l => l.Amount);
        return new GroupSuggestion(entry.TransactionId, candidates.Select(l => l.Id).ToList(), selected.Select(l => l.Id).ToList(), sum, entry.Remaining - sum, sum == entry.Remaining && selected.Count > 0);
    }
}
