namespace BemAqui.Purchasing.Application;

/// <summary>
/// Linha de solicitação afetada por item que passou a Fabricado (CFG-05a CA 6): <c>Left</c> é a linha automática aberta que saiu; senão a
/// linha continua (editada à mão ou já cotada) e a pessoa decide.
/// </summary>
public sealed record MakeNotice(Guid ItemId, Guid RequestId, bool Left)
{
    /// <summary>"O item X passou a Fabricado e saiu da solicitação SC-…" / "… continua na solicitação: decida se compra ou cancela a linha."</summary>
    public static string Text(IReadOnlyList<string> itemNames, string requestNumber, bool left, string? changedBy)
    {
        ArgumentNullException.ThrowIfNull(itemNames);
        var by = changedBy is null ? string.Empty : $" (alterado por {changedBy})";
        var many = itemNames.Count > 1;
        var names = string.Join(", ", itemNames);
        return left
            ? (many ? $"Os itens {names} passaram a Fabricado e saíram da solicitação {requestNumber}.{by}" : $"O item {names} passou a Fabricado e saiu da solicitação {requestNumber}.{by}")
            : (many
                ? $"Os itens {names} passaram a Fabricado e continuam na solicitação {requestNumber}: decida se compra ou cancela as linhas.{by}"
                : $"O item {names} passou a Fabricado e continua na solicitação {requestNumber}: decida se compra ou cancela a linha.{by}");
    }
}
