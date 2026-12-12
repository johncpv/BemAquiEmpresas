using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// A linha de <c>published_states</c> de cada vínculo nasce num lugar só (revisão M6 da MKT-00h): <c>INSERT ... ON CONFLICT (link_id) DO NOTHING</c> com o id v7
/// gerado aqui, e depois o EF lê a linha. Duas execuções ao mesmo tempo (o envio do estoque, o do preço, o aviso do produto e a tela) nunca disputam a chave única
/// <c>ux_published_states_link</c>. As colunas de estoque e as de preço não se sobrepõem: <see cref="SaveAsync"/> grava de novo, uma vez, só as colunas mudadas
/// quando outra execução mexeu na mesma linha (concorrência pelo <c>xmin</c>).
/// </summary>
public sealed class PublishedStateStore(IMarketplacesDb db, TimeProvider clock)
{
    /// <summary>Garante a linha de cada vínculo e devolve todas, rastreadas, por vínculo.</summary>
    public async Task<Dictionary<Guid, PublishedState>> EnsureAsync(IReadOnlyCollection<Guid> linkIds, CancellationToken cancellationToken = default)
    {
        var ids = linkIds.Distinct().ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var known = db.PublishedStates.Local.Where(s => ids.Contains(s.LinkId)).Select(s => s.LinkId).ToHashSet();
        var missing = ids.Where(i => !known.Contains(i)).ToArray();
        if (missing.Length > 0)
        {
            var rowIds = missing.Select(_ => Guid.CreateVersion7()).ToArray();
            var now = clock.GetUtcNow();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO marketplaces.published_states (id, link_id, stock_status, stock_calculated_at)
                SELECT u.id, u.link_id, 'Pending', {now} FROM unnest({rowIds}::uuid[], {missing}::uuid[]) AS u(id, link_id)
                ON CONFLICT (link_id) DO NOTHING
                """, cancellationToken);
        }

        return await db.PublishedStates.Where(s => ids.Contains(s.LinkId)).ToDictionaryAsync(s => s.LinkId, cancellationToken);
    }

    public async Task<PublishedState> EnsureAsync(Guid linkId, CancellationToken cancellationToken = default) =>
        (await EnsureAsync([linkId], cancellationToken))[linkId];

    /// <summary>
    /// Grava; se outra execução mudou a mesma linha no meio (o <c>xmin</c> não bate), relê a linha, reaplica só as colunas que esta execução mudou e grava de novo,
    /// uma vez. Estoque e preço mexem em colunas diferentes, então a releitura não desfaz o trabalho da outra.
    /// </summary>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException conflict) when (conflict.Entries.All(e => e.Entity is PublishedState))
        {
            foreach (var entry in conflict.Entries)
            {
                var mine = entry.Properties.Where(p => p.IsModified).Select(p => (p.Metadata.Name, p.CurrentValue)).ToList();
                await entry.ReloadAsync(cancellationToken);
                foreach (var (name, value) in mine)
                {
                    entry.Property(name).CurrentValue = value;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
