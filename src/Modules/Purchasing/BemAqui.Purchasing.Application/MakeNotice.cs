namespace BemAqui.Purchasing.Application;

/// <summary>
/// Linha de solicitação afetada por item que passou a Fabricado (CFG-05a CA 6): <c>Left</c> é a linha automática aberta que saiu; senão a
/// linha continua (editada à mão ou já cotada) e a pessoa decide.
/// </summary>
public sealed record MakeNotice(Guid ItemId, Guid RequestId, bool Left)
{
    /// <summary>Limite do título da notificação.</summary>
    public const int MaxTitle = 200;

    /// <summary>
    /// "O item X passou a Fabricado e saiu da solicitação SC-…" / "… continua na solicitação: decida se compra ou cancela a linha." A lista de itens é
    /// encurtada ("A, B e mais N itens") para que o número da solicitação e "alterado por" nunca sejam cortados pelo limite do título.
    /// </summary>
    public static string Text(IReadOnlyList<string> itemNames, string requestNumber, bool left, string? changedBy)
    {
        ArgumentNullException.ThrowIfNull(itemNames);
        var by = changedBy is null ? string.Empty : $" (alterado por {Cut(changedBy, 30)})";
        foreach (var (shown, width) in new[] { (3, 40), (2, 30), (1, 30), (1, 15) })
        {
            var text = Build(itemNames, shown, width, requestNumber, left, by);
            if (text.Length <= MaxTitle)
            {
                return text;
            }
        }

        return Build(itemNames, 1, 8, requestNumber, left, by);
    }

    private static string Build(IReadOnlyList<string> names, int shown, int width, string number, bool left, string by)
    {
        var many = names.Count > 1;
        var head = names.Take(shown).Select(n => Cut(n, width)).ToList();
        var tail = head.Count > 2 ? string.Join(", ", head.Take(head.Count - 1)) + " e " + head[^1] : string.Join(" e ", head);
        var list = names.Count > shown ? string.Join(", ", head) + $" e mais {names.Count - shown} {(names.Count - shown == 1 ? "item" : "itens")}" : tail;
        return left
            ? (many ? $"Os itens {list} passaram a Fabricado e saíram da solicitação {number}.{by}" : $"O item {list} passou a Fabricado e saiu da solicitação {number}.{by}")
            : (many
                ? $"Os itens {list} passaram a Fabricado e continuam na solicitação {number}: decida se compra ou cancela as linhas.{by}"
                : $"O item {list} passou a Fabricado e continua na solicitação {number}: decida se compra ou cancela a linha.{by}");
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";
}
