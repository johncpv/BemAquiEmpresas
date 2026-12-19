using System.Collections.Concurrent;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;

namespace BemAqui.DemoScripts.Industria;

/// <summary>
/// DEMO-10: roteiro da indústria sob encomenda (Amostra Plataformas e Estruturas, DEMO). Dois produtos configuráveis, 14 orçamentos, 5 contratos, 38 OS com
/// apontamento diário no app do operador, compras por projeto com o aço 12% mais caro a partir de D-50, recebimento em três marcos e o projeto PC-2, vendido
/// com 28% de margem, fechando perto de 17% (o aço e as 46 h de retrabalho da pintura). Tudo pelos casos de uso, com o relógio do roteiro.
/// </summary>
public sealed class IndustriaScript : IDemoScript
{
    public const string BranchKey = "industria";

    /// <summary>Notas do roteiro (o que não pôde ser feito e por quê), para o teste e o registro da execução; nunca dado de negócio.</summary>
    public static readonly ConcurrentDictionary<Guid, ConcurrentQueue<string>> Notes = new();

    /// <summary>As notas da última geração deste tenant (vazio se nada foi recusado).</summary>
    public static IReadOnlyList<string> NotesOf(Guid tenantId) => Notes.TryGetValue(tenantId, out var notes) ? [.. notes] : [];

    /// <summary>Conferências do roteiro (valores que explicam os números), para o relatório da execução; nunca dado de negócio.</summary>
    public static readonly ConcurrentQueue<string> Diagnostics = new();

    public string Branch => BranchKey;

    /// <summary>2 desde a calibragem de 19/12/2026 (contas fixas pelo dia da apresentação, compra do aço do MZ-2 no dia 71 e saldo inicial de R$ 106 mil).</summary>
    public int Version => 2;

    public string CompanyName => "Amostra Plataformas e Estruturas (DEMO)";

    public int HistoryDays => IndustriaData.HistoryDays;

    public IReadOnlyList<DemoUserSpec> Users { get; } = BuildUsers();

    public Task SeedAsync(DemoDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        Notes[day.TenantId] = new ConcurrentQueue<string>();
        Diagnostics.Clear();
        return new IndustriaRun(day, cancellationToken).SeedAsync();
    }

    /// <summary>Os números no fim do último dia rodado, por tenant (para o teste e o registro; nunca dado de negócio).</summary>
    public static readonly ConcurrentDictionary<Guid, IndustriaMetrics> Metrics = new();

    public async Task RunDayAsync(DemoDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        var run = new IndustriaRun(day, cancellationToken);
        await run.RunDayAsync();
        Metrics[day.TenantId] = await run.MetricsAsync();
    }

    public Task OpenTodayAsync(DemoDay day, CancellationToken cancellationToken) => new IndustriaRun(day, cancellationToken).OpenTodayAsync();

    private static List<DemoUserSpec> BuildUsers()
    {
        // Tabela de usuários por ramo (docs/demo/README.md): os mesmos e-mails em todos os ramos; na indústria, producao@. Compras e o recebimento do estoque
        // vêm de grupos criados pelo roteiro (pelo caso de uso de grupos), porque o pacote do perfil não tem grupo de compras.
        var users = new List<DemoUserSpec>
        {
            new(IndustriaData.Owner, "Ivo Modelo", [Group.OwnerSeedKey]),
            new(IndustriaData.Finance, "Helena Amostra", ["finance"]),
            new(IndustriaData.Sales, "Rafael Exemplo", ["commercial"]),
            new(IndustriaData.Buyer, "Sílvia Modelo", []),
            new(IndustriaData.Stock, "Bruno Amostra", ["warehouse"]),
            new(IndustriaData.Production, "Marcos Exemplo", ["production_supervision"]),
        };
        foreach (var (employee, i) in IndustriaData.Employees.Take(12).Select((e, i) => (e, i)))
        {
            users.Add(new(IndustriaData.Operator(i + 1), employee.Name, ["operators"]));
        }

        return users;
    }
}
