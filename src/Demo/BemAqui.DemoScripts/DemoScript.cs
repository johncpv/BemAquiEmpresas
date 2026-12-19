using BemAqui.BuildingBlocks.Demo;
using BemAqui.Identity.Application;
using BemAqui.SharedKernel;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.DemoScripts;

/// <summary>
/// Roteiro de dados de um ramo (DEMO-03, ADR 0063 §3): monta a empresa fictícia e a história dia a dia, <b>só pelos casos de uso</b> (serviços de aplicação
/// dos módulos), com o relógio do dia simulado. Mudou o roteiro, suba a <see cref="Version"/>: o modelo é refeito do zero na madrugada seguinte.
/// </summary>
public interface IDemoScript
{
    /// <summary>Ramo de <see cref="DemoTenants.Branches"/>.</summary>
    string Branch { get; }

    int Version { get; }

    /// <summary>Razão social fictícia da empresa do ramo (nome claramente inventado).</summary>
    string CompanyName { get; }

    /// <summary>Dias de história até ontem (padrão do plano: 90).</summary>
    int HistoryDays => 90;

    /// <summary>Usuários do ramo, um por papel (tabela em <c>docs/demo/README.md</c>), com a chave de seed dos grupos.</summary>
    IReadOnlyList<DemoUserSpec> Users { get; }

    /// <summary>Cadastros do primeiro dia (empresa, produtos, terceiros, contas, grupos que faltam). Roda dentro do quadro, no primeiro dia.</summary>
    Task SeedAsync(DemoDay day, CancellationToken cancellationToken);

    /// <summary>A operação de um dia passado. Determinística: mesmo ramo, versão e dia, mesmo resultado (CA 3).</summary>
    Task RunDayAsync(DemoDay day, CancellationToken cancellationToken);

    /// <summary>Deixa o dia de hoje pronto para a apresentação (caixa aberto, pedidos do dia) na vitrine restaurada (CA 10).</summary>
    Task OpenTodayAsync(DemoDay day, CancellationToken cancellationToken);
}

/// <summary>
/// O dia do roteiro: o escopo de DI do tenant (só serviços de aplicação), a data, o sorteio determinístico e os usuários pelo e-mail. Hora e ator mudam pelo
/// <see cref="At"/> e pelo <see cref="As"/>, que mexem no quadro do <see cref="ScriptScope"/>.
/// </summary>
public sealed class DemoDay
{
    private readonly IServiceProvider services;
    private readonly IReadOnlyDictionary<string, Guid> users;
    private readonly string branch;
    private readonly int version;
    private readonly Func<Task>? deliverEvents;

    internal DemoDay(IServiceProvider services, Guid tenantId, string branch, int version, DateOnly date, bool isFirstDay, IReadOnlyDictionary<string, Guid> users,
        Func<Task>? deliverEvents = null)
    {
        this.services = services;
        this.deliverEvents = deliverEvents;
        this.users = users;
        this.branch = branch;
        this.version = version;
        TenantId = tenantId;
        Date = date;
        IsFirstDay = isFirstDay;
        Random = DemoRandom.For(branch, version, date);
    }

    public Guid TenantId { get; }

    public DateOnly Date { get; }

    public bool IsFirstDay { get; }

    /// <summary>Sorteio pela data do dia (os roteiros do varejo). A história muda com a data em que o modelo é gerado: o roteiro que mira número da apresentação usa o <see cref="Stream"/>.</summary>
    public DemoRandom Random { get; }

    /// <summary>
    /// Sorteio de um fluxo do roteiro (orçamentos, balcão, reposição) pelo dia da história, 0 = o primeiro dia, e não pela data (19/12/2026): o modelo refeito
    /// em qualquer dia tem o mesmo sorteio no mesmo ponto da história, e um fluxo não desloca o outro (a reposição de segunda não muda os orçamentos do dia).
    /// </summary>
    public DemoRandom Stream(int dayIndex, string name) => DemoRandom.For(branch, version, dayIndex, name);

    public T Get<T>()
        where T : notnull => services.GetRequiredService<T>();

    /// <summary>
    /// Entrega agora os eventos do dia (o outbox do modelo), como o motor faz no fim do dia: para os números do fim do dia verem o que os eventos criam (o
    /// título do orçamento aprovado hoje nasce do evento do contrato). Fora do motor, não faz nada.
    /// </summary>
    public Task DeliverEventsAsync() => deliverEvents?.Invoke() ?? Task.CompletedTask;

    /// <summary>Hora de São Paulo no dia (o relógio só anda para a frente).</summary>
    public void At(int hour, int minute = 0) => ScriptScope.At(Date, hour, minute);

    /// <summary>Age como o usuário do papel (e-mail da tabela); null volta ao sistema.</summary>
    public Guid? As(string? email)
    {
        Guid? id = email is null ? null : users.TryGetValue(email, out var found) ? found : throw new InvalidOperationException("Usuário do roteiro desconhecido: " + email);
        ScriptScope.ActAs(id);
        return id;
    }

    public Guid UserId(string email) => users[email];
}

/// <summary>
/// Sorteio determinístico do roteiro (CA 3): semente pelo ramo, pela versão e pelo dia, com hash estável (o <c>string.GetHashCode</c> muda a cada processo).
/// </summary>
public sealed class DemoRandom
{
    private readonly Random random;

    private DemoRandom(int seed) => random = new Random(seed);

    public static DemoRandom For(string branch, int version, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(branch);
        unchecked
        {
            var hash = 17;
            foreach (var c in branch)
            {
                hash = (hash * 31) + c;
            }

            return new DemoRandom((hash * 397) ^ (version * 7919) ^ date.DayNumber);
        }
    }

    /// <summary>Semente pelo ramo, pela versão, pelo dia da história e pelo nome do fluxo (<see cref="DemoDay.Stream"/>).</summary>
    public static DemoRandom For(string branch, int version, int dayIndex, string stream)
    {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(stream);
        unchecked
        {
            var hash = 17;
            foreach (var c in branch + "/" + stream)
            {
                hash = (hash * 31) + c;
            }

            return new DemoRandom((hash * 397) ^ (version * 7919) ^ (dayIndex * 104729));
        }
    }

    /// <summary>Inteiro em [min, max].</summary>
    public int Between(int min, int max) => random.Next(min, max + 1);

    public bool Chance(double probability) => random.NextDouble() < probability;

    public T Pick<T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items[random.Next(items.Count)];
    }

    /// <summary>Valor em reais com centavos, entre os limites.</summary>
    public decimal Money(decimal min, decimal max) => Math.Round(min + ((max - min) * (decimal)random.NextDouble()), 2, MidpointRounding.AwayFromZero);
}
