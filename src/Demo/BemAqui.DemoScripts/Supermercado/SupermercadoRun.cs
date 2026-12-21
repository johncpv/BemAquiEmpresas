using BemAqui.BuildingBlocks.Paging;
using BemAqui.DemoScripts.Retail;
using BemAqui.Finance.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Application;
using BemAqui.Pos.Application;
using BemAqui.SharedKernel;

namespace BemAqui.DemoScripts.Supermercado;

/// <summary>
/// Um dia do roteiro do supermercado. Nada fica em memória entre os dias (só a cadeia de eventos dos caixas, em <see cref="RetailTill"/>): cada dia relê pelos
/// casos de uso o que precisa, e o índice do dia sai da data de corte da implantação financeira (dia 0 = o dia seguinte ao corte).
/// </summary>
internal sealed partial class SupermercadoRun(DemoDay day, CancellationToken ct)
{
    private Dictionary<string, ItemSummary>? items;
    private Dictionary<string, Guid>? parties;
    private int? index;

    private T Get<T>()
        where T : notnull => day.Get<T>();

    private static T Ok<T>(Result<T> result, string what)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro do supermercado: falha em {what}: [{result.Error!.Code}] {result.Error.Message}");
        }

        return result.Value;
    }

    private static void Ok(Result result, string what)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro do supermercado: falha em {what}: [{result.Error!.Code}] {result.Error.Message}");
        }
    }

    /// <summary>Registra um passo que não pôde ser feito (com o motivo), sem parar o roteiro: só para o que é complemento da história.</summary>
    private void Note(string what, Error? error) =>
        SupermercadoScript.Notes.GetOrAdd(day.TenantId, _ => new()).Enqueue($"{day.Date:yyyy-MM-dd} {what}: {(error is null ? "?" : "[" + error.Code + "] " + error.Message)}");

    private Guid As(string email) => day.As(email)!.Value;

    /// <summary>Dia da história: 0 é o primeiro dia (D-90); passa de 89 quando o modelo avança depois de gerado.</summary>
    private async Task<int> IndexAsync()
    {
        if (index is { } known)
        {
            return known;
        }

        var cutover = (await Get<OpeningService>().StatusAsync(ct)).CutoverDate
            ?? throw new InvalidOperationException("Roteiro do supermercado: a implantação financeira não tem data de corte (o cadastro não rodou).");
        index = day.Date.DayNumber - cutover.DayNumber - 1;
        return index.Value;
    }

    private async Task<DateOnly> FirstDayAsync() => day.Date.AddDays(-await IndexAsync());

    private async Task<Dictionary<string, ItemSummary>> ItemsAsync()
    {
        if (items is not null)
        {
            return items;
        }

        var codes = SupermercadoData.Products.Select(p => p.Code).ToList();
        items = [];
        foreach (var chunk in codes.Chunk(400))
        {
            foreach (var found in await Get<IItems>().FindByCodesAsync(chunk, ct))
            {
                items[found.Code] = found;
            }
        }

        return items;
    }

    private async Task<Guid> PartyAsync(string legalName)
    {
        if (parties is null)
        {
            parties = new Dictionary<string, Guid>(StringComparer.Ordinal);
            var page = 1;
            while (true)
            {
                var list = await Get<PartyService>().ListAsync(new PartyListQuery(null, null, false), new PageRequest(page, PageRequest.MaxPageSize), ct);
                foreach (var party in list.Items)
                {
                    parties.TryAdd(party.LegalName, party.Id);
                }

                if (list.Items.Count < PageRequest.MaxPageSize)
                {
                    break;
                }

                page++;
            }
        }

        return parties.TryGetValue(legalName, out var id) ? id : throw new InvalidOperationException("Roteiro do supermercado: terceiro não cadastrado: " + legalName);
    }

    private async Task<StoreView> StoreAsync() => (await Get<StoreService>().ListAsync(ct))[0];

    /// <summary>O dia da operação: compras e recebimento cedo, a loja aberta durante o dia, o fechamento e o financeiro à noite (o relógio só anda para a frente).</summary>
    public async Task RunDayAsync()
    {
        var at = await IndexAsync();
        var first = await FirstDayAsync();
        day.At(7, 0);
        await PurchasingDayAsync(at, first);
        await SalesDayAsync(at);
        await PromotionAndLossesAsync(at);
        await FinanceDayAsync(at, first);
    }

    /// <summary>A manhã da vitrine: os caixas 02 e 03 abertos com as primeiras vendas do dia (o 01 fechado para o visitante) e o que vence esta semana nos lotes.</summary>
    public async Task OpenTodayAsync()
    {
        try
        {
            await OpenTillsNowAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            Note("abertura do dia na vitrine", Error.Conflict("open_today", ex.Message));
        }
    }
}
