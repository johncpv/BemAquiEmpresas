using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>Em que momento a trava é conferida: ao enviar ou ao aprovar o orçamento.</summary>
public enum ConfigurationGateStage
{
    Send,
    Approve,
}

public enum ConfigurationVerdict
{
    Ok,
    NotValidated,
    NotApplied,
}

/// <summary>
/// A trava de validação do memorial (CFG-03b, E-8, A-7, A-8): o orçamento exige o memorial validado pela Engenharia antes de enviar (padrão), antes de
/// aprovar ou só antes da BOM. A situação é lida na fonte (<see cref="IProductConfigurations.ForQuoteItemsAsync"/>) e comparada com o que está aplicado
/// no item; estado guardado no orçamento não basta. Com o módulo desligado, o item conta como não validado (falha fechada). Item que depende da Engenharia
/// (sem produto) não segue em nenhuma opção.
/// </summary>
public sealed class QuoteConfigurationGate(ICommercialDb db, IProductConfigurations configurations, TenantContextHolder tenant)
{
    public const string ModuleOffMessage = "O módulo Configurador de produto está desligado; ligue-o ou remova o memorial do item.";
    public const string UnvalidatedNotice = "Preço calculado sobre sugestão ainda não validada.";

    private bool ModuleReleased => tenant.Resolved?.IsReleased("configurator") == true;

    public async Task<ConfigurationGateMode> ModeAsync(CancellationToken cancellationToken) =>
        QuoteConfigurationGateModes.Parse(await db.CommercialParameters.AsNoTracking().Where(p => p.Key == QuoteConfigurationGateModes.Key).Select(p => p.TextValue).FirstOrDefaultAsync(cancellationToken));

    /// <summary>A regra pura: o que está aplicado no item contra a situação do memorial na fonte.</summary>
    public static ConfigurationVerdict Evaluate(QuoteItem item, ConfigurationGate? gate)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (gate is null || item.ConfigurationRootId != gate.RootId)
        {
            return ConfigurationVerdict.NotValidated;
        }

        var applied = item.AppliedConfigurationRevision;
        if (gate.IsValidated && applied == gate.Revision && item.AppliedResultHash == gate.ResultHash && item.AppliedContentHash is { } content && content == gate.ValidatedHash)
        {
            return ConfigurationVerdict.Ok;
        }

        // Aplicou a sugestão mais nova e ela ainda não foi validada: falta validar, não atualizar o item.
        if (applied == gate.LatestRevision && gate.LatestStatus == "Suggested")
        {
            return ConfigurationVerdict.NotValidated;
        }

        return gate.IsValidated ? ConfigurationVerdict.NotApplied : ConfigurationVerdict.NotValidated;
    }

    /// <summary>
    /// 422 <c>item_needs_engineering</c> (qualquer opção da trava) e, conforme a opção, 409 <c>configuration_not_validated</c> ou
    /// <c>configuration_not_applied</c> com os itens. Sem item configurado, nada muda.
    /// </summary>
    public async Task<Error?> CheckAsync(Guid quoteId, ConfigurationGateStage stage, CancellationToken cancellationToken)
    {
        var items = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId && i.ConfigurationRootId != null).OrderBy(i => i.Sequence).ToListAsync(cancellationToken);
        if (items.Count == 0)
        {
            return null;
        }

        var needs = items.Where(i => i.ItemId is null).ToList();
        if (needs.Count > 0)
        {
            var message = string.Join(" ", needs.Select(i => $"O item {i.Sequence} depende da Engenharia: peça a definição do produto e atualize o item."));
            return Error.Validation("item_needs_engineering", message) with
            {
                Data = new Dictionary<string, object?> { ["items"] = needs.Select(i => new { sequence = i.Sequence, itemId = i.Id }).ToList() },
            };
        }

        var mode = await ModeAsync(cancellationToken);
        if (mode == ConfigurationGateMode.BeforeBom || (mode == ConfigurationGateMode.BeforeApprove && stage == ConfigurationGateStage.Send))
        {
            return null;
        }

        if (!ModuleReleased)
        {
            return Error.Conflict("configuration_module_off", ModuleOffMessage) with
            {
                Data = new Dictionary<string, object?> { ["items"] = items.Select(i => new { sequence = i.Sequence, itemId = i.Id, reason = "module_off" }).ToList() },
            };
        }

        var gates = await configurations.ForQuoteItemsAsync(items.Select(i => i.Id).ToList(), cancellationToken);
        var failing = items.Select(i => (Item: i, Verdict: Evaluate(i, gates.GetValueOrDefault(i.Id)))).Where(x => x.Verdict != ConfigurationVerdict.Ok).ToList();
        if (failing.Count == 0)
        {
            return null;
        }

        var text = string.Join("; ", failing.Select(x => x.Verdict == ConfigurationVerdict.NotApplied
            ? $"O item {x.Item.Sequence} precisa ser atualizado com o memorial validado"
            : $"O item {x.Item.Sequence} tem memorial ainda não validado pela Engenharia")) + ".";
        var code = failing.Any(x => x.Verdict == ConfigurationVerdict.NotValidated) ? "configuration_not_validated" : "configuration_not_applied";
        return Error.Conflict(code, text) with
        {
            Data = new Dictionary<string, object?>
            {
                ["items"] = failing.Select(x => new { sequence = x.Item.Sequence, itemId = x.Item.Id, reason = x.Verdict == ConfigurationVerdict.NotApplied ? "not_applied" : "not_validated" }).ToList(),
            },
        };
    }

    /// <summary>
    /// O aviso do diálogo de envio quando a trava foi afrouxada ("Antes de aprovar" ou "Só antes da BOM") e há item cujo preço sai de memorial não validado
    /// ou diferente do aplicado; nulo quando não há o que avisar ou quando a trava de envio já impede.
    /// </summary>
    public async Task<string?> SendNoticeAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        if (await ModeAsync(cancellationToken) == ConfigurationGateMode.BeforeSend || !await db.QuoteItems.AnyAsync(i => i.QuoteId == quoteId && i.ConfigurationRootId != null, cancellationToken))
        {
            return null;
        }

        var items = await db.QuoteItems.AsNoTracking().Where(i => i.QuoteId == quoteId && i.ConfigurationRootId != null && i.ItemId != null).ToListAsync(cancellationToken);
        var gates = ModuleReleased ? await configurations.ForQuoteItemsAsync(items.Select(i => i.Id).ToList(), cancellationToken) : new Dictionary<Guid, ConfigurationGate>();
        return items.Any(i => Evaluate(i, gates.GetValueOrDefault(i.Id)) != ConfigurationVerdict.Ok) ? UnvalidatedNotice : null;
    }
}
