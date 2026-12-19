namespace BemAqui.DemoScripts.Oficina;

internal enum PlannedOutcome
{
    Approved,
    Lost,
    Open,
}

/// <summary>O n-ésimo orçamento da história (0 = o primeiro): o veículo, os serviços (o principal e, às vezes, uma troca rápida a mais) e o desfecho.</summary>
internal sealed record PlannedQuote(int Number, WorkshopVehicle Vehicle, IReadOnlyList<WorkshopService> Services, PlannedOutcome Outcome)
{
    public bool Fleet => Vehicle.Owner < 0;

    /// <summary>Validade da proposta em dias (1 a 3), sem sorteio.</summary>
    public int ValidityDays => 1 + (Number % 3);
}

/// <summary>
/// O plano dos orçamentos da oficina, sem banco (calibragem de 19/12/2026). Antes, o sorteio era pela data do dia: o ticket dos últimos 30 dias ia de R$ 637 a
/// R$ 755 conforme o dia em que o modelo era gerado, e a reposição de segunda-feira deslocava o sorteio dos orçamentos. Agora a quantidade do dia sai do dia da
/// história (<see cref="DemoDay.Stream"/>) e o n-ésimo orçamento sai de baralhos fixos (serviço pelo peso, desfecho 78/14/8, troca rápida a mais em 1 de 4 e o
/// veículo em passo fixo pela frota inteira): qualquer janela de 30 dias tem a mistura do plano, e o ticket e o faturamento ficam no alvo em qualquer data.
/// O roteiro e o teste de unidade usam este mesmo plano.
/// </summary>
internal static class OficinaPlan
{
    public const string CountStream = "orcamentos";

    /// <summary>Tamanho do bloco de dias em que os acréscimos 0, 1 e 2 se embaralham.</summary>
    private const int CountBlock = 3;

    /// <summary>Passo do veículo: primo com os 210 veículos, então cada janela de 210 orçamentos passa por todos uma vez (frotas e classes na proporção).</summary>
    private const int VehicleStride = 97;

    private static readonly List<WorkshopService> ServiceDeck = Shuffle(OficinaData.Services.SelectMany(s => Enumerable.Repeat(s, s.Weight)), 8101);

    private static readonly List<WorkshopService> QuickDeck =
        Shuffle(OficinaData.Services.Where(s => s.Template == 'T').SelectMany(s => Enumerable.Repeat(s, s.Weight)), 8103);

    /// <summary>Troca rápida a mais em 5 de cada 20 orçamentos (os 25% do plano).</summary>
    private static readonly List<bool> ExtraDeck = Shuffle(Enumerable.Range(0, 20).Select(i => i < 5), 8107);

    /// <summary>A posição de cada troca rápida a mais dentro do bloco de 20 (a m-ésima troca a mais da história pega a m-ésima carta do baralho).</summary>
    private static readonly int[] ExtraRank = [.. Enumerable.Range(0, ExtraDeck.Count).Select(i => ExtraDeck.Take(i).Count(e => e))];

    /// <summary>Desfecho em blocos de 50: 39 aprovados (78%), 7 recusados (14%) e 4 sem resposta (8%), docs/demo/02 §4.</summary>
    private static readonly List<PlannedOutcome> OutcomeDeck =
        Shuffle(Enumerable.Range(0, 50).Select(i => i < 39 ? PlannedOutcome.Approved : i < 46 ? PlannedOutcome.Lost : PlannedOutcome.Open), 8109);

    /// <summary>
    /// Orçamentos do dia: de 5 a 7 no dia útil, de 2 a 4 no sábado e nenhum no domingo (cerca de 420 em 90 dias). A cada três dias da história o sorteio
    /// embaralha os acréscimos 0, 1 e 2: o dia varia, e a soma de qualquer trecho fica perto da média (a janela de 30 dias não depende da sorte).
    /// </summary>
    public static int QuotesOn(int version, int dayIndex, DayOfWeek weekday)
    {
        if (weekday == DayOfWeek.Sunday)
        {
            return 0;
        }

        var stream = DemoRandom.For(OficinaScript.BranchKey, version, dayIndex / CountBlock, CountStream);
        var order = Enumerable.Range(0, CountBlock).ToArray();
        for (var i = CountBlock - 1; i > 0; i--)
        {
            var j = stream.Between(0, i);
            (order[i], order[j]) = (order[j], order[i]);
        }

        var extra = order[dayIndex % CountBlock];
        return (weekday == DayOfWeek.Saturday ? 2 : 5) + extra;
    }

    /// <summary>Quantos orçamentos a história tem antes do dia (o número do primeiro orçamento do dia).</summary>
    public static int QuotesBefore(int version, DateOnly firstDay, int dayIndex)
    {
        var total = 0;
        for (var i = 0; i < dayIndex; i++)
        {
            total += QuotesOn(version, i, firstDay.AddDays(i).DayOfWeek);
        }

        return total;
    }

    public static PlannedQuote Quote(int number)
    {
        var vehicle = OficinaData.Vehicles[(int)((long)number * VehicleStride % OficinaData.Vehicles.Count)];
        var services = new List<WorkshopService> { ServiceDeck[number % ServiceDeck.Count] };
        if (ExtraDeck[number % ExtraDeck.Count])
        {
            var extra = QuickDeck[((number / ExtraDeck.Count * 5) + ExtraRank[number % ExtraDeck.Count]) % QuickDeck.Count];
            if (extra != services[0])
            {
                services.Add(extra);
            }
        }

        return new PlannedQuote(number, vehicle, services, OutcomeDeck[number % OutcomeDeck.Count]);
    }

    /// <summary>Na troca de óleo do cliente pessoa aprovada, 1 em 3 compra o óleo no balcão (o orçamento leva a mão de obra e o filtro; o óleo sai pelo caixa).</summary>
    public static bool OilAtCounter(PlannedQuote quote) =>
        quote.Outcome == PlannedOutcome.Approved && !quote.Fleet && quote.Services.Any(s => s.Code == OficinaData.OilChangeCode) && OficinaData.Hash(quote.Vehicle.Plate, quote.Number) % 3 == 0;

    /// <summary>Valor do orçamento: a mão de obra dos serviços e as peças pela classe do veículo (sem o óleo, quando ele sai pelo balcão).</summary>
    public static decimal Amount(PlannedQuote quote, bool oilAtCounter)
    {
        ArgumentNullException.ThrowIfNull(quote);
        var amount = 0m;
        foreach (var service in quote.Services)
        {
            amount += OficinaData.LaborPrice(service);
            foreach (var (family, qty) in service.Parts)
            {
                if (oilAtCounter && service.Code == OficinaData.OilChangeCode && family == OficinaData.OilFamily)
                {
                    continue;
                }

                amount += OficinaData.PartOf(family, quote.Vehicle.Class).Price * qty;
            }
        }

        return amount;
    }

    private static List<T> Shuffle<T>(IEnumerable<T> items, int seed)
    {
        var list = items.ToList();
        var random = new Random(seed);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }
}
