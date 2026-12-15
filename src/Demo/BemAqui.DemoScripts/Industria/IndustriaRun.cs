using BemAqui.BuildingBlocks.Paging;
using BemAqui.Finance.Application;
using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Application;
using BemAqui.SharedKernel;

namespace BemAqui.DemoScripts.Industria;

/// <summary>
/// Um dia do roteiro da indústria. Nada fica em memória entre os dias: cada dia relê pelos casos de uso o que precisa (itens pelo código, terceiros pelo nome,
/// projetos pelo cliente), e o índice do dia sai da data de corte da implantação financeira (dia 0 = o dia seguinte ao corte).
/// </summary>
internal sealed partial class IndustriaRun(DemoDay day, CancellationToken ct)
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
            throw new InvalidOperationException($"Roteiro da indústria: falha em {what}: [{result.Error!.Code}] {result.Error.Message}");
        }

        return result.Value;
    }

    private static void Ok(Result result, string what)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro da indústria: falha em {what}: [{result.Error!.Code}] {result.Error.Message}");
        }
    }

    /// <summary>Registra um passo que não pôde ser feito (com o motivo), sem parar o roteiro: só para o que é complemento da história.</summary>
    private void Note(string what, Error? error) =>
        IndustriaScript.Notes.GetOrAdd(day.TenantId, _ => new()).Enqueue($"{day.Date:yyyy-MM-dd} {what}: {(error is null ? "?" : "[" + error.Code + "] " + error.Message)}");

    private Guid As(string email) => day.As(email)!.Value;

    /// <summary>Dia da história: 0 é D-90 (o primeiro dia); passa de 89 quando o modelo avança depois de gerado.</summary>
    private async Task<int> IndexAsync()
    {
        if (index is { } known)
        {
            return known;
        }

        var cutover = (await Get<OpeningService>().StatusAsync(ct)).CutoverDate
            ?? throw new InvalidOperationException("Roteiro da indústria: a implantação financeira não tem data de corte (o cadastro não rodou).");
        index = day.Date.DayNumber - cutover.DayNumber - 1;
        return index.Value;
    }

    private static DateOnly DayOf(int dayIndex, DateOnly first) => first.AddDays(dayIndex);

    private async Task<DateOnly> FirstDayAsync() => day.Date.AddDays(-await IndexAsync());

    private static bool IsWorkday(DateOnly date) => date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    private async Task<Dictionary<string, ItemSummary>> ItemsAsync()
    {
        if (items is not null)
        {
            return items;
        }

        var codes = IndustriaData.CoreItems.Select(i => i.Code).ToList();
        items = (await Get<IItems>().FindByCodesAsync(codes, ct)).ToDictionary(i => i.Code, StringComparer.Ordinal);
        return items;
    }

    private async Task<Guid> ItemAsync(string code) =>
        (await ItemsAsync()).TryGetValue(code, out var found) ? found.Id : throw new InvalidOperationException("Roteiro da indústria: item não cadastrado: " + code);

    private async Task<Guid> PartyAsync(string legalName)
    {
        if (parties is null)
        {
            var list = await Get<PartyService>().ListAsync(new PartyListQuery(null, null, false), new PageRequest(1, PageRequest.MaxPageSize), ct);
            parties = list.Items.GroupBy(p => p.LegalName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.Ordinal);
        }

        return parties.TryGetValue(legalName, out var id) ? id : throw new InvalidOperationException("Roteiro da indústria: terceiro não cadastrado: " + legalName);
    }

    /// <summary>CPF de teste sintético e válido (base 000.000.0NN): só da faixa reservada à demonstração, nunca de pessoa real.</summary>
    internal static string TestCpf(int seed)
    {
        var digits = seed.ToString("000000000", System.Globalization.CultureInfo.InvariantCulture).Select(c => c - '0').ToList();
        for (var round = 0; round < 2; round++)
        {
            var sum = 0;
            for (var i = 0; i < digits.Count; i++)
            {
                sum += digits[i] * (digits.Count + 1 - i);
            }

            var rest = sum % 11;
            digits.Add(rest < 2 ? 0 : 11 - rest);
        }

        return string.Concat(digits);
    }

    public async Task RunDayAsync()
    {
        var at = await IndexAsync();
        var first = await FirstDayAsync();
        day.At(7, 0);
        await CommercialDayAsync(at, first);
        await EngineeringDayAsync(at);
        await PurchasingDayAsync(at, first);
        if (IsWorkday(day.Date))
        {
            await ProductionDayAsync(at);
            await InstallationDayAsync(at, first);
        }

        await FinanceDayAsync(at, first);
        await PayrollDayAsync();
        await PlanAsync();
    }

    /// <summary>
    /// A manhã da vitrine (CA 10): o plano recalculado, os operadores retomando as etapas em andamento e um orçamento em rascunho para configurar ao vivo.
    /// </summary>
    public async Task OpenTodayAsync()
    {
        await ResumeShopfloorAsync();
        await DraftQuoteForTodayAsync();
        await PlanAsync();
    }
}
