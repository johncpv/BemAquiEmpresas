using BemAqui.BuildingBlocks.Paging;
using BemAqui.DemoScripts.Retail;
using BemAqui.Finance.Application;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Application;
using BemAqui.Pos.Application;
using BemAqui.SharedKernel;

namespace BemAqui.DemoScripts.Lanchonete;

/// <summary>
/// Um dia do roteiro da lanchonete. Nada fica em memória entre os dias (só a cadeia de eventos do caixa, em <see cref="RetailTill"/>). Cada dia relê pelos casos de uso o
/// que precisa, e o índice do dia sai da data de corte da implantação financeira (dia 0 = o dia seguinte ao corte).
/// </summary>
internal sealed partial class LanchoneteRun(DemoDay day, CancellationToken ct)
{
    private Dictionary<string, ItemSummary>? items;
    private Dictionary<string, Guid>? parties;
    private int? index;

    private T Get<T>()
        where T : notnull => day.Get<T>();

    private static T Ok<T>(Result<T> result, string what) =>
        result.IsFailure ? throw new InvalidOperationException($"Roteiro da lanchonete: falha em {what}: [{result.Error!.Code}] {result.Error.Message}") : result.Value;

    private static void Ok(Result result, string what)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro da lanchonete: falha em {what}: [{result.Error!.Code}] {result.Error.Message}");
        }
    }

    /// <summary>Registra um passo que não pôde ser feito (com o motivo), sem parar o roteiro: só para o que é complemento da história.</summary>
    private void Note(string what, Error? error) =>
        LanchoneteScript.Notes.GetOrAdd(day.TenantId, _ => new()).Enqueue($"{day.Date:yyyy-MM-dd} {what}: {(error is null ? "?" : "[" + error.Code + "] " + error.Message)}");

    private Guid As(string email) => day.As(email)!.Value;

    /// <summary>Dia da história: 0 é o primeiro dia (D-90); passa de 89 quando o modelo avança depois de gerado.</summary>
    private async Task<int> IndexAsync()
    {
        if (index is { } known)
        {
            return known;
        }

        var cutover = (await Get<OpeningService>().StatusAsync(ct)).CutoverDate
            ?? throw new InvalidOperationException("Roteiro da lanchonete: a implantação financeira não tem data de corte (o cadastro não rodou).");
        index = day.Date.DayNumber - cutover.DayNumber - 1;
        return index.Value;
    }

    private async Task<DateOnly> FirstDayAsync() => day.Date.AddDays(-await IndexAsync());

    /// <summary>Insumos e itens dos produtos, pelo código.</summary>
    private async Task<Dictionary<string, ItemSummary>> ItemsAsync()
    {
        if (items is not null)
        {
            return items;
        }

        var codes = LanchoneteData.Supplies.Select(s => s.Code).Concat(LanchoneteData.Products.Where(p => p.Kind != LcKind.Drink).Select(p => p.Code)).ToList();
        items = [];
        foreach (var found in await Get<IItems>().FindByCodesAsync(codes, ct))
        {
            items[found.Code] = found;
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

        return parties.TryGetValue(legalName, out var id) ? id : throw new InvalidOperationException("Roteiro da lanchonete: terceiro não cadastrado: " + legalName);
    }

    private async Task<StoreView> StoreAsync() => (await Get<StoreService>().ListAsync(ct))[0];

    /// <summary>O aparelho do caixa 01, registrado de novo quando a cadeia em memória não é a do aparelho ativo (outro processo, modelo restaurado).</summary>
    private async Task<TillState> TillAsync()
    {
        As(LanchoneteData.Owner);
        var store = await StoreAsync();
        var register = store.Registers.Where(r => r.IsActive).OrderBy(r => r.Number).First();
        if (RetailTill.TryGet(day.TenantId, register.Id, out var state) && RetailTill.IsCurrent(state, register))
        {
            return state;
        }

        return await RetailTill.RegisterAsync(Get<RegisterDeviceService>(), day.TenantId, day.UserId(LanchoneteData.Owner), store.Code, store.Id, register.Id, register.Number, ct);
    }

    /// <summary>Quem abre o caixa no dia: a caixa de terça a sábado; no domingo, o atendente (sem sangria).</summary>
    private string OperatorOf() => day.Date.DayOfWeek == DayOfWeek.Sunday ? LanchoneteData.Attendant : LanchoneteData.Cashier;

    private async Task<Guid> LoginAsync(TillState till, string email)
    {
        var id = day.UserId(email);
        Ok(await Get<PosPinService>().LoginAsync(till.Identity, new PosPinLoginInput(id, RetailDemo.OperatorPin), RetailCounter.DemoHost, null, ct), "entrada no caixa de " + email);
        return id;
    }

    /// <summary>O dia: as compras da manhã (terça e sexta), o inventário de D-30, o caixa de terça a domingo e o financeiro à noite (o relógio só anda para a frente).</summary>
    public async Task RunDayAsync()
    {
        var at = await IndexAsync();
        day.At(8, 0);
        await PurchasingDayAsync(at);
        await StockCountAsync(at);
        await SalesDayAsync(at);
        await FinanceDayAsync(at);
    }

    /// <summary>A manhã da vitrine: o caixa de hoje aberto, com as vendas até agora (proporcionais à hora).</summary>
    public async Task OpenTodayAsync()
    {
        try
        {
            await OpenTillNowAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            Note("abertura do dia na vitrine", Error.Conflict("open_today", ex.Message));
        }
    }
}
