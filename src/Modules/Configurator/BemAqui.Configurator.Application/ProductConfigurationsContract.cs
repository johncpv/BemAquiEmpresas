using System.Text.Json;
using BemAqui.BuildingBlocks.Web;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Memorials;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Implementação de <see cref="IProductConfigurations"/> (CFG-03a, A-8). O módulo desligado fecha: leitura vazia, escrita recusada com
/// <c>module_not_released</c>. A origem é a gravada no memorial: o <c>quoteItemId</c> do chamador só serve para conferir, nunca para achar outro memorial.
/// </summary>
public sealed class ProductConfigurationsContract(ConfigurationService service, IConfiguratorDb db, IItems items, TenantContextHolder tenant, TimeProvider clock) : IProductConfigurations
{
    private const string Module = "configurator";

    private bool Released => tenant.Resolved?.IsReleased(Module) == true;

    private static Error NotReleased() => Error.Forbidden(Error.Codes.ModuleNotReleased, ModuleEndpoints.NotReleasedMessage);

    public async Task<Result<ConfigurationSummary>> CalculateAsync(Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        // S-1: outro módulo nunca recebe a explicação, nem quando o usuário dele tem configurator.view.
        var view = await service.CalculateAsync(new CalculateConfigurationInput(configuratorId, answers), canSee: false, cancellationToken);
        return view.IsFailure ? view.Error! : Summary(view.Value);
    }

    public async Task<Result<ConfigurationSummary>> SaveAsync(
        Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, ConfigurationSource source, Guid? quoteItemId, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        // M5: a origem projeto só chega com o id do projeto (CFG-03d); até lá é recusada, para nenhum memorial nascer sem origem que o ache de volta.
        if (source != ConfigurationSource.Quote)
        {
            return ConfigurationRules.Invalid("source", "Memorial pelo projeto ainda não é aceito: grave pelo item do orçamento.");
        }

        if (quoteItemId is not { } item || item == Guid.Empty)
        {
            return ConfigurationRules.Invalid("quoteItemId", "Informe o item do orçamento.");
        }

        var created = await service.CreateAsync(configuratorId, answers, ConfigurationOrigin.Quote, item, cancellationToken);
        return created.IsFailure ? created.Error! : await SummaryAsync(created.Value, cancellationToken);
    }

    public async Task<ConfigurationSummary?> GetAsync(Guid rootId, Guid quoteItemId, int? revision = null, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return null;
        }

        // M4 (A-8): a origem é sempre conferida pela gravada; memorial sem item do orçamento (o do módulo) não sai pelo contrato.
        var query = db.Configurations.AsNoTracking().Where(c => c.RootId == rootId && c.QuoteItemId == quoteItemId);
        var configuration = revision is { } r
            ? await query.FirstOrDefaultAsync(c => c.Revision == r, cancellationToken)
            : await query.FirstOrDefaultAsync(c => c.IsCurrent, cancellationToken);
        if (configuration is null)
        {
            return null;
        }

        return await SummaryAsync(configuration, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, ConfigurationGate>> ForQuoteItemsAsync(IReadOnlyCollection<Guid> quoteItemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quoteItemIds);
        var ids = quoteItemIds.Distinct().ToList();
        if (ids.Count == 0 || !Released)
        {
            return new Dictionary<Guid, ConfigurationGate>();
        }

        var rows = await db.Configurations.AsNoTracking().Where(c => c.QuoteItemId != null && ids.Contains(c.QuoteItemId.Value) && c.IsCurrent)
            .OrderByDescending(c => c.CreatedAt).ToListAsync(cancellationToken);
        return rows.GroupBy(c => c.QuoteItemId!.Value).ToDictionary(g => g.Key, g =>
        {
            var c = g.First();
            return new ConfigurationGate(c.RootId, c.Number, c.Revision, c.Status.ToString(), c.Status == ConfigurationStatus.Validated, c.ResultHash, c.ValidatedHash,
                c.ValidationRequestedAt is not null);
        });
    }

    public async Task<Result> CancelAsync(Guid rootId, Guid quoteItemId, string reason, CancellationToken cancellationToken = default)
    {
        if (!Released)
        {
            return NotReleased();
        }

        var configuration = await db.Configurations.Where(c => c.RootId == rootId && c.QuoteItemId == quoteItemId)
            .OrderByDescending(c => c.Revision).FirstOrDefaultAsync(cancellationToken);
        if (configuration is null)
        {
            return ConfigurationRules.NotFound();
        }

        if (!configuration.IsSuggested)
        {
            // Validado é documento: não é cancelado nem pelo contrato (imutabilidade); o Comercial desfaz só o vínculo dele.
            return configuration.Status == ConfigurationStatus.Validated ? ConfigurationRules.Validated() : ConfigurationRules.Closed();
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return ConfigurationRules.Invalid("reason", "Informe o motivo.");
        }

        var text = reason.Trim();
        configuration.Cancel(text.Length > Configuration.ReasonMax ? text[..Configuration.ReasonMax] : text, clock.GetUtcNow(), null);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // M3: alguém mudou o memorial entre a leitura e a gravação (xmin): 409, sem exceção para quem chama.
            return ConfigurationRules.Stale();
        }

        return Result.Success();
    }

    private async Task<ConfigurationSummary> SummaryAsync(Configuration c, CancellationToken cancellationToken)
    {
        var lines = await db.ConfigurationLines.AsNoTracking().Where(l => l.ConfigurationId == c.Id && !l.IsRemoved).OrderBy(l => l.Sequence).ToListAsync(cancellationToken);
        var checks = await db.ConfigurationChecks.AsNoTracking().Where(k => k.ConfigurationId == c.Id).ToListAsync(cancellationToken);
        var ids = lines.Where(l => l.ItemId is not null).Select(l => l.ItemId!.Value).Concat(c.ProductItemId is { } p ? [p] : []).Distinct().ToList();
        var found = ids.Count == 0 ? [] : (await items.FindAsync(ids, cancellationToken)).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        // S-1 e M1: o contrato mostra o que vê quem só tem configurator.configure (mensagem do autor, motivos genéricos, sem frase de regra nem chave).
        var spec = (JsonSerializer.Deserialize<List<ConfigurationSpecLine>>(c.Specification, ConfiguratorRevisionService.Json) ?? []).Select(MemorialRedaction.Spec).ToList();
        var problems = checks.Where(k => k.State != CheckState.Passed).Select(k => MemorialRedaction.CheckMessage(k, canSee: false) ?? MemorialRules.Plain(k.Label))
            .Concat(lines.Where(l => l.Pending != PendingKind.None).Select(l => "Depende da Engenharia: " + MemorialRedaction.Reason(l.Pending))).ToList();
        return new ConfigurationSummary(c.Id, c.RootId, c.Number, c.Revision, c.Status.ToString(), c.ConfiguratorId, c.ConfiguratorRevision, c.ProductItemId,
            c.ProductItemId is { } pid ? found.GetValueOrDefault(pid)?.Code : null, c.HasPending, c.Blocked, problems,
            spec.Select(s => new ConfigurationSpecSummary(s.Label, s.Value, s.Unit, s.Estimated)).ToList(),
            lines.Select(l =>
            {
                var item = l.ItemId is { } id ? found.GetValueOrDefault(id) : null;
                return new ConfigurationLineSummary(l.Sequence, l.GroupName, l.ItemId, item?.Code, item?.Name, l.Quantity, item?.UnitCode, l.Pending != PendingKind.None,
                    MemorialRedaction.Reason(l.Pending));
            }).ToList(),
            c.ResultHash, c.ValidatedHash);
    }

    private static ConfigurationSummary Summary(ConfigurationView v) =>
        new(null, null, null, 0, v.Status.ToString(), v.ConfiguratorId, v.ConfiguratorRevision, v.Product.Item?.Id, v.Product.Item?.Code, v.HasPending, v.Blocked,
            v.Checks.Where(k => k.State != CheckState.Passed).Select(k => k.Message ?? k.Label).ToList(),
            v.Specification.Select(s => new ConfigurationSpecSummary(s.Label, s.Value, s.Unit, s.Estimated)).ToList(),
            v.Lines.Select(l => new ConfigurationLineSummary(l.Sequence, l.Group, l.Item?.Id, l.Item?.Code, l.Item?.Name, l.Quantity, l.Item?.UnitCode, l.Pending != PendingKind.None,
                l.PendingReason)).ToList(),
            v.ResultHash, null);
}
