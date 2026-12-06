using BemAqui.BuildingBlocks.Export;
using BemAqui.Finance.Domain;

namespace BemAqui.Finance.Application.Exports;

/// <summary>Colunas e notas da exportação por centro de custo (FIN-11 CA 6).</summary>
public static class CostCenterExports
{
    public const string CashFlowNote = "Filtrado por centro de custo: o saldo parte de zero (o saldo das contas não é de nenhum centro) e as transferências entre contas não entram.";

    /// <summary>"Comparar centros de custo": Código, Linha com recuo, uma coluna por centro com o nome dele e o total; subtotais em negrito.</summary>
    public static ExportSpec<DreCompareRow> DreComparison(DreComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        var spec = new ExportSpec<DreCompareRow>("Dre", "dre-centros-de-custo", "DRE por centro de custo")
            .Text("Código", r => r.Code)
            .Text("Linha", r => r.Label).Indented();
        for (var i = 0; i < comparison.Columns.Count; i++)
        {
            var index = i;
            spec.Money(comparison.Columns[i].Label, r => index < r.Values.Count ? r.Values[index] : 0m);
        }

        return spec
            .Money("Total", r => r.Total)
            .Style(r => new ExportRowStyle(r.Level, r.Kind != DreRowKind.Account, r.CriticalWhenNegative));
    }
}
