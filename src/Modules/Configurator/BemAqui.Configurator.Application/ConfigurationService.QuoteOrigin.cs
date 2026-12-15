using System.Text.Json;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Operações do memorial pelo item do orçamento (CFG-03b), chamadas só pelo contrato <see cref="IProductConfigurations"/>: quem chama (o Comercial) já
/// conferiu as permissões dele; aqui vale a origem gravada no memorial, nunca o id que o chamador passa (A-8). Sem a visibilidade por autor da tela do
/// módulo: o vendedor que reconfigura o item pode não ser quem salvou o memorial.
/// </summary>
public sealed partial class ConfigurationService
{
    /// <summary>
    /// "Aplicar ao item": sem memorial no item, nasce um (revisão 0); com memorial em sugestão, o mesmo é recalculado; com o validado vigente, nasce a
    /// revisão seguinte da mesma raiz (a validada continua a vigente). Outro configurador no item: 422.
    /// </summary>
    internal async Task<Result<Configuration>> UpsertForQuoteItemAsync(
        Guid configuratorId, IReadOnlyDictionary<string, JsonElement>? answers, Guid quoteItemId, Guid? rootId, bool discardAdjustments, CancellationToken cancellationToken)
    {
        var rows = rootId is not { } root
            ? []
            : await db.Configurations.Where(c => c.RootId == root && c.QuoteItemId == quoteItemId && (c.Status == ConfigurationStatus.Suggested || c.Status == ConfigurationStatus.Validated))
                .ToListAsync(cancellationToken);
        if (rootId is not null && rows.Count == 0)
        {
            return ConfigurationRules.NotFound();
        }

        var existing = rows.OrderByDescending(c => c.Revision).FirstOrDefault();
        if (existing is null)
        {
            return await CreateAsync(configuratorId, answers, ConfigurationOrigin.Quote, quoteItemId, cancellationToken);
        }

        if (existing.ConfiguratorId != configuratorId)
        {
            return ConfigurationRules.Invalid("configuratorId", "Este item já foi configurado com outro configurador. Desvincule o memorial antes de escolher outro.");
        }

        return existing.IsSuggested
            ? await RecalculateCoreAsync(existing, answers ?? new Dictionary<string, JsonElement>(), discardAdjustments, cancellationToken)
            : await ReviseCoreAsync(existing, answers ?? new Dictionary<string, JsonElement>(), cancellationToken);
    }

    /// <summary>Cópia do orçamento: o memorial do item de origem vira um novo (número e raiz novos, mesmas respostas, em sugestão).</summary>
    internal async Task<Result<Configuration>> CloneForQuoteItemAsync(Guid rootId, Guid fromQuoteItemId, Guid toQuoteItemId, CancellationToken cancellationToken)
    {
        var source = (await db.Configurations.AsNoTracking().Where(c => c.RootId == rootId && c.QuoteItemId == fromQuoteItemId && c.Status != ConfigurationStatus.Cancelled)
            .ToListAsync(cancellationToken)).OrderByDescending(c => c.Revision).FirstOrDefault();
        return source is null
            ? ConfigurationRules.NotFound()
            : await CreateAsync(source.ConfiguratorId, (doc, _) => StoredAnswers(doc, source), ConfigurationOrigin.Quote, toQuoteItemId, cancellationToken);
    }

    /// <summary>Revisão do orçamento: a origem de todas as revisões da raiz passa para o item novo (sem gravar: vai junto com o orçamento).</summary>
    internal async Task<Result> RebindAsync(Guid rootId, Guid fromQuoteItemId, Guid toQuoteItemId, CancellationToken cancellationToken)
    {
        var rows = await db.Configurations.Where(c => c.RootId == rootId && c.QuoteItemId == fromQuoteItemId).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return ConfigurationRules.NotFound();
        }

        foreach (var row in rows)
        {
            row.RebindQuoteItem(toQuoteItemId);
        }

        return Result.Success();
    }

    /// <summary>"Pedir validação" do item: marca o memorial em sugestão da raiz, daquele item.</summary>
    internal async Task<Result> RequestValidationForQuoteItemAsync(Guid rootId, Guid quoteItemId, CancellationToken cancellationToken)
    {
        var rows = await db.Configurations.Where(c => c.RootId == rootId && c.QuoteItemId == quoteItemId).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return ConfigurationRules.NotFound();
        }

        var suggested = rows.Where(c => c.IsSuggested).OrderByDescending(c => c.Revision).FirstOrDefault();
        if (suggested is null)
        {
            return rows.Any(c => c.Status == ConfigurationStatus.Validated) ? ConfigurationRules.Validated() : ConfigurationRules.Closed();
        }

        var previous = suggested.ValidationRequestedAt;
        suggested.RequestValidation(clock.GetUtcNow(), currentUser.UserId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfigurationRules.Stale();
        }

        await notifier.ValidationRequestedAsync(suggested, previous, currentUser.UserId, cancellationToken);
        return Result.Success();
    }
}
