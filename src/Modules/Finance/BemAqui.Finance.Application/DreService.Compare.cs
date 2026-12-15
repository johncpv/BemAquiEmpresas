using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Application;

/// <summary>Coluna da comparação (FIN-11 CA 2): um centro de custo (com os filhos) ou "Sem centro de custo" (<c>CostCenterId</c> nulo).</summary>
public sealed record DreCompareColumn(string Key, Guid? CostCenterId, string Label);

/// <summary>Linha da comparação: as mesmas chaves, rótulos e níveis do DRE; um valor do período por coluna e o total.</summary>
public sealed record DreCompareRow(
    string Key,
    DreRowKind Kind,
    string Label,
    DreGroup? Group,
    Guid? AccountId,
    string? Code,
    string? ParentKey,
    int Level,
    IReadOnlyList<decimal> Values,
    decimal Total,
    bool CriticalWhenNegative,
    bool HasChildren);

/// <summary>
/// "Comparar centros de custo" (FIN-11 CA 2): uma coluna por centro no período escolhido e o total. O total é o DRE com todos os centros
/// das colunas juntos (um documento conta uma vez, mesmo com o centro pai e o filho escolhidos); sem escolha, o DRE inteiro.
/// </summary>
public sealed record DreComparison(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<DreCompareColumn> Columns,
    IReadOnlyList<DreCompareRow> Rows,
    bool IsProvisional,
    bool HasEntries,
    string? CostCenterLabel,
    int? TruncatedRoots = null);

public sealed partial class DreService
{
    /// <summary>
    /// Uma coluna por centro escolhido; sem escolha, os centros da raiz e "Sem centro de custo". Usa as mesmas entradas agregadas do DRE (uma
    /// leitura do banco para todas as colunas) e a mesma montagem (<see cref="DreBuilder"/>) por coluna.
    /// </summary>
    public async Task<Result<DreComparison>> CompareAsync(DreQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var period = Period(query.From, query.To);
        if (period.Error is { } error)
        {
            return error;
        }

        var filtered = await costCenters.ReadAsync(query.CostCenters, cancellationToken);
        if (filtered.IsFailure)
        {
            return filtered.Error!;
        }

        var filter = filtered.Value;
        var (from, to, months) = (period.From, period.To, period.Months);
        var (accounts, _) = await AccountsAsync(cancellationToken);
        var (all, routed) = await LedgerAsync(from, to, cancellationToken);
        var partnerAdvances = await PartnerAdvancesAsync(to, cancellationToken);

        // Sem escolha: os primeiros centros da raiz (ordem do plano) cabem em MaxChoices com "Sem centro de custo"; o resto vira aviso.
        IReadOnlyList<CostCenterChoice> choices;
        int? truncatedRoots = null;
        if (filter is not null)
        {
            choices = filter.Choices;
        }
        else
        {
            var (roots, totalRoots) = await costCenters.RootsAsync(all.Select(e => e.CostCenterId), CostCenterFilter.MaxChoices - 1, cancellationToken);
            choices = roots;
            truncatedRoots = totalRoots > CostCenterFilter.MaxChoices - 1 ? totalRoots : null;
        }

        if (choices.Count > CostCenterFilter.MaxChoices)
        {
            return ReceivableService.Invalid("costCenters", $"Escolha até {CostCenterFilter.MaxChoices} centros de custo para comparar.");
        }

        DreStatement Statement(Func<Guid?, bool>? matches)
        {
            var entries = matches is null ? all : all.Where(e => matches(e.CostCenterId));
            var advances = months.Select(m => routed.AdvanceBalance(m, matches) + partnerAdvances.Balance(m, matches)).ToList();
            return DreBuilder.Build(months, accounts, entries.Select(e => new DreAmount(e.AccountId, DreBuilder.MonthOf(e.Date), e.Value)), advances);
        }

        var total = Statement(filter is null ? null : filter.Matches);
        var columns = choices.Select(c => Statement(c.Matches).Rows.ToDictionary(r => r.Key, r => r.Total)).ToList();
        var rows = total.Rows.Select(r => new DreCompareRow(r.Key, r.Kind, r.Label, r.Group, r.AccountId, r.Code, r.ParentKey, r.Level,
            columns.Select(c => c.GetValueOrDefault(r.Key)).ToList(), r.Total, r.CriticalWhenNegative, r.HasChildren)).ToList();
        var hasEntries = rows.Any(r => r.Total != 0 || r.Values.Any(v => v != 0));
        return new DreComparison(from, to, choices.Select(c => new DreCompareColumn(c.Key, c.CostCenterId, c.Label)).ToList(), rows,
            months.Any(routed.IsProvisional), hasEntries, filter?.Label, truncatedRoots);
    }
}
