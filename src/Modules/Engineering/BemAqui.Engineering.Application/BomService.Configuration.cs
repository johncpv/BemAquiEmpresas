using BemAqui.Engineering.Domain;
using BemAqui.Inventory.Contracts;
using BemAqui.Production.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Engineering.Application;

/// <summary>
/// CFG-04a na BOM da OS: o memorial de cálculo validado do item do projeto vira o ponto de partida ("Criar pelo memorial" e "Copiar do memorial"). A
/// Engenharia só lê o <c>Configurator.Contracts</c> (A-12), pelo item do projeto da própria OS (A-4); a BOM nasce em rascunho, é cópia (não vínculo) e
/// segue a liberação de sempre. Nada aqui libera BOM nem mexe em estoque.
/// </summary>
public sealed partial class BomService
{
    /// <summary>Quem lê o memorial na BOM precisa da Engenharia (a rota) e de <c>configurator.view</c> (CA 17).</summary>
    private async Task<bool> CanReadMemorialAsync(CancellationToken ct) => await permissions.HasPermissionAsync("configurator", "view", ct);

    /// <summary>
    /// O memorial validado vigente do item do projeto da OS para a aba (CA 5, 12, 13, 15, 16). Nulo sem <c>configurator.view</c>, com o módulo desligado ou
    /// sem memorial validado: a aba fica a de antes (CA 1 e 2).
    /// </summary>
    private async Task<BomConfigurationOffer?> ConfigurationOfferAsync(ProductionOrderInfo order, CancellationToken ct)
    {
        // M-4: a BOM é da OS de fabricação; a oferta do memorial não aparece em OS de instalação (o contrato da Produção já filtra, a conferência é defensiva).
        if (order.Type != ProductionOrderKind.Fabrication || !await CanReadMemorialAsync(ct))
        {
            return null;
        }

        // CFG-05b (ADR 0061 §5, linha 6): a OS do conjunto não tem item de projeto e nunca oferece memorial; a ação é a estrutura padrão do conjunto.
        var memorial = order.ProjectItemId is { } projectItem ? await configurations.ValidatedForProjectItemAsync(projectItem, ct) : null;
        if (memorial is null)
        {
            return null;
        }

        var found = await MemorialItemsAsync(memorial, ct);
        var (lines, excluded) = BomConfigurationRules.Map(memorial.Lines, found, order.ProductId);
        var product = memorial.ProductItemId is { } p ? found.GetValueOrDefault(p) : null;
        return new BomConfigurationOffer(memorial.ConfigurationId, memorial.RootId, memorial.Number, memorial.Revision, memorial.ValidatedHash, memorial.ValidatedByName,
            memorial.ValidatedAt, memorial.ProductItemId, product?.Code, product?.Name, memorial.ProductItemId != order.ProductId, memorial.CommercialChanged, lines.Count,
            lines.Count > BomRules.MaxLines, BomRules.MaxLines, excluded);
    }

    private async Task<Dictionary<Guid, ItemSummary>> MemorialItemsAsync(Configurator.Contracts.ValidatedMemorial memorial, CancellationToken ct)
    {
        var ids = memorial.Lines.Select(l => l.ItemId).Concat(memorial.ProductItemId is { } p ? [p] : []).Distinct().ToList();
        return ids.Count == 0 ? [] : (await items.FindAsync(ids, ct)).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>
    /// As linhas do memorial como origem da cópia, depois de conferir (CA 14, 17, 11): <c>configurator.view</c> (senão 403 <c>forbidden</c>); o id pedido é o do
    /// memorial validado vigente do item do projeto desta OS, conferido no Configurador pelo <c>project_item_id</c> gravado (outro projeto, outro item,
    /// sugestão, substituído ou cancelado: 422 no campo); até <see cref="BomRules.MaxLines"/> linhas (422 com o teto). Devolve também as linhas deixadas de fora.
    /// </summary>
    private async Task<Result<(IReadOnlyList<BomLine> Lines, IReadOnlyList<BomExcludedLine> Excluded)>> MemorialSourceAsync(
        ProductionOrderInfo order, Guid configurationId, string field, CancellationToken ct)
    {
        if (!await CanReadMemorialAsync(ct))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Criar a BOM pelo memorial pede acesso para ver memoriais de cálculo.");
        }

        var memorial = order.ProjectItemId is { } projectItem ? await configurations.ValidatedForProjectItemAsync(projectItem, ct) : null;
        if (memorial is null || memorial.ConfigurationId != configurationId)
        {
            return BomRules.Invalid(field, "Use o memorial validado vigente do item desta OS. Recarregue a tela.");
        }

        // M-1: o teto conta as linhas que a BOM de fato teria (depois de deixar de fora o que não entra), não os itens do memorial.
        var (lines, excluded) = BomConfigurationRules.Map(memorial.Lines, await MemorialItemsAsync(memorial, ct), order.ProductId);
        if (lines.Count > BomRules.MaxLines)
        {
            return BomRules.Invalid(field, $"O memorial gera {lines.Count} linhas e a BOM aceita no máximo {BomRules.MaxLines} linhas. Divida o produto em conjuntos ou monte a BOM à mão.");
        }

        return (lines.Select(l => new BomLine { ItemId = l.ItemId, Quantity = l.Quantity, UnitId = l.UnitId, ScrapPct = l.ScrapPct, Notes = l.Notes, FromConfigurationOverride = l.FromOverride })
            .ToList(), excluded);
    }

    /// <summary>
    /// "Copiar do memorial" para dentro do rascunho (CA 9): as linhas do memorial substituem as do rascunho, com a necessidade desta OS; a origem passa a ser
    /// o memorial (revisão exata). Mesmas conferências da criação (CA 14, 17, 11).
    /// </summary>
    public async Task<Result<BomDetail>> CopyConfigurationAsync(Guid id, BomCopyConfigurationInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(id, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (bom, order) = loaded.Value;
        var source = await MemorialSourceAsync(order, input.ConfigurationId, "configurationId", cancellationToken);
        if (source.IsFailure)
        {
            return source.Error!;
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            db.Entry(bom).Property(b => b.Version).OriginalValue = input.Version;
            bom.CopiedFromBomId = null;
            bom.CopiedFromStandardBomId = null;
            bom.CopiedFromConfigurationId = input.ConfigurationId;
            db.BomLines.RemoveRange(await db.BomLines.Where(l => l.BomId == id).ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
            await CopyLinesAsync(bom, order, source.Value.Lines, cancellationToken, keepOverride: true);
            db.Entry(bom).State = EntityState.Modified;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return (await DetailAsync(bom, cancellationToken)) with { ConfigurationExcluded = source.Value.Excluded };
    }

    /// <summary>
    /// A OS do item do projeto e a BOM dela (CA 20), para a tela do memorial compor o atalho "BOM da OS {número}" e o próximo passo "Criar a BOM da OS": só
    /// as OS de fabricação do projeto pedido que são daquele item (a Engenharia lê a Produção; o Configurador não referencia a Engenharia).
    /// </summary>
    public async Task<IReadOnlyList<BomMemorialLink>> MemorialLinksAsync(Guid projectId, Guid projectItemId, CancellationToken cancellationToken = default)
    {
        var mine = (await orders.ByProjectAsync(projectId, cancellationToken))
            .Where(o => o.ProjectItemId == projectItemId && o.Status != ProductionOrderState.Cancelled).ToList();
        if (mine.Count == 0)
        {
            return [];
        }

        var ids = mine.Select(o => o.Id).ToList();
        var boms = (await db.Boms.AsNoTracking().Where(b => ids.Contains(b.ProductionOrderId) && b.Status != BomStatus.Superseded).ToListAsync(cancellationToken))
            .ToLookup(b => b.ProductionOrderId);
        return mine.OrderBy(o => o.Number, StringComparer.Ordinal).Select(o =>
        {
            var current = boms[o.Id].OrderByDescending(b => b.Revision).FirstOrDefault();
            var situation = boms[o.Id].Any(b => b.Status == BomStatus.Released) ? BomSituation.Released : current is not null ? BomSituation.Draft : BomSituation.None;
            return new BomMemorialLink(o.Id, o.Number, situation, current?.Id, current?.Revision, current?.CopiedFromConfigurationId);
        }).ToList();
    }
}
