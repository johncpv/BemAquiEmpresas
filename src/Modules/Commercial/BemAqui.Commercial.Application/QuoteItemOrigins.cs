using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Implementa a porta do Configurador (CFG-03b CA 22): o memorial de um item de orçamento só muda pelas rotas do módulo enquanto o orçamento é a revisão corrente
/// em rascunho. Item que não existe mais não trava (o memorial órfão pode ser cancelado).
/// </summary>
public sealed class QuoteItemOrigins(ICommercialDb db) : IQuoteItemOrigins
{
    public async Task<bool> AcceptsChangesAsync(Guid quoteItemId, CancellationToken cancellationToken = default)
    {
        var quote = await (from i in db.QuoteItems.AsNoTracking()
                           join q in db.Quotes.AsNoTracking() on i.QuoteId equals q.Id
                           where i.Id == quoteItemId
                           select new { q.Status, q.IsCurrent }).FirstOrDefaultAsync(cancellationToken);
        return quote is null || (quote.Status == QuoteStatus.Draft && quote.IsCurrent);
    }

    public async Task<Guid?> QuoteIdAsync(Guid quoteItemId, CancellationToken cancellationToken = default) =>
        await db.QuoteItems.AsNoTracking().Where(i => i.Id == quoteItemId).Select(i => (Guid?)i.QuoteId).FirstOrDefaultAsync(cancellationToken);
}

/// <summary>Porta do Configurador (CFG-03d): o item do projeto existe, é daquele projeto e o projeto está ativo (não encerrado nem cancelado); o memorial de projeto nasce só para ele.</summary>
public sealed class ProjectItemOrigins(ICommercialDb db) : IProjectItemOrigins
{
    public Task<bool> ExistsAsync(Guid projectId, Guid projectItemId, CancellationToken cancellationToken = default) =>
        projectId == Guid.Empty || projectItemId == Guid.Empty
            ? Task.FromResult(false)
            : (from i in db.ProjectItems.AsNoTracking()
               join p in db.Projects.AsNoTracking() on i.ProjectId equals p.Id
               where i.Id == projectItemId && i.ProjectId == projectId && p.Status != ProjectStatus.Closed && p.Status != ProjectStatus.Cancelled
               select i.Id).AnyAsync(cancellationToken);
}

/// <summary>
/// Consumidor de <see cref="ConfigurationValidated"/> (CFG-03b CA 25, A-11): só marca o item quando o conteúdo validado difere do que está aplicado nele, para a
/// faixa "O memorial mudou depois de aplicado" aparecer. Não altera custo, preço, composição nem a situação do orçamento. Idempotente pela inbox.
/// </summary>
public sealed class ConfigurationValidatedConsumer(ICommercialDb db, TimeProvider clock) : IIntegrationEventConsumer<ConfigurationValidated>
{
    public async Task HandleAsync(ConfigurationValidated integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.QuoteItemId is not { } itemId)
        {
            return;
        }

        var item = await db.QuoteItems.FirstOrDefaultAsync(i => i.Id == itemId && i.ConfigurationRootId == integrationEvent.RootId, cancellationToken);
        if (item is null || item.ConfigurationChangedAt is not null)
        {
            return;
        }

        if (item.AppliedConfigurationRevision == integrationEvent.Revision && item.AppliedContentHash == integrationEvent.ValidatedHash)
        {
            return;
        }

        item.ConfigurationChangedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
    }
}
