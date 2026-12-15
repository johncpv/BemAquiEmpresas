using BemAqui.HR.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.Production.Contracts;

namespace BemAqui.Pricing.Application;

/// <summary>
/// Seletores do editor da ficha (PRC-02 CA 4), pelos contratos dos donos (ADR 0006): item, cargo com custo-hora, centro e instalador. As rotas
/// pedem <c>pricing.view</c> (ver = ver custo), por isso não dependem das permissões do Comercial.
/// </summary>
public sealed class PricingLookups(IItems items, IPositions positions, IHourlyCost hourlyCost, IWorkCenters workCenters, IParties parties)
{
    public const int Limit = 20;

    public const int TermMaxLength = 100;

    public async Task<IReadOnlyList<PricingItemOption>> ItemsAsync(string? q, CancellationToken cancellationToken = default) =>
        (await items.SearchAsync(null, Term(q), Limit, cancellationToken)).Select(i => new PricingItemOption(i.Id, i.Code, i.Name, i.UnitCode, i.Type)).ToList();

    public async Task<IReadOnlyList<PricingPositionOption>> PositionsAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<PricingPositionOption>();
        foreach (var p in await positions.ActiveAsync(cancellationToken))
        {
            list.Add(new PricingPositionOption(p.Id, p.Name, p.DefaultWorkCenterId, await hourlyCost.ForPositionAsync(p.Id, cancellationToken)));
        }

        return list;
    }

    public async Task<IReadOnlyList<PricingWorkCenterOption>> WorkCentersAsync(CancellationToken cancellationToken = default) =>
        (await workCenters.ActiveAsync(cancellationToken)).Select(w => new PricingWorkCenterOption(w.Id, w.Name)).ToList();

    public async Task<IReadOnlyList<PricingPartyOption>> InstallersAsync(string? q, CancellationToken cancellationToken = default) =>
        (await parties.SearchAsync(Term(q), PartyRoleKind.Installer, Limit, cancellationToken))
            .Select(p => new PricingPartyOption(p.Id, p.TradeName ?? p.LegalName, p.Kind == PartyKind.PJ ? p.Document : null)).ToList();

    private static string? Term(string? q)
    {
        var term = q?.Trim();
        return term is { Length: > TermMaxLength } ? term[..TermMaxLength] : term;
    }
}
