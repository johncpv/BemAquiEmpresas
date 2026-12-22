using System.Collections.Concurrent;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;

namespace BemAqui.DemoScripts.Oficina;

/// <summary>
/// DEMO-08: roteiro da oficina mecânica (Oficina Roda Fictícia, DEMO). 30 serviços, 220 peças, 180 clientes pessoa e 4 frotas, 420 orçamentos em 90 dias que viram
/// projeto de serviço (modelo de etapas, checklist), compra de peça sob encomenda, recebimento no ato, faturas mensais das frotas (uma vencida há 20 dias) e dois
/// retornos em garantia. Desde a DEMO-08b, o balcão de peças vende pelo caixa do PDV (perfil Comércio junto do Serviços). Tudo pelos casos de uso, com o relógio do roteiro.
/// Veículo e placa não existem no produto: vão no título do orçamento e do projeto.
/// </summary>
public sealed class OficinaScript : IDemoScript
{
    public const string BranchKey = "oficina";

    /// <summary>Notas do roteiro (o que não pôde ser feito e por quê), para o teste e o registro da execução; nunca dado de negócio.</summary>
    public static readonly ConcurrentDictionary<Guid, ConcurrentQueue<string>> Notes = new();

    public static IReadOnlyList<string> NotesOf(Guid tenantId) => Notes.TryGetValue(tenantId, out var notes) ? [.. notes] : [];

    /// <summary>Os números no fim do último dia rodado, por tenant (para o teste e o registro; nunca dado de negócio).</summary>
    public static readonly ConcurrentDictionary<Guid, OficinaMetrics> Metrics = new();

    public string Branch => BranchKey;

    /// <summary>3 (19/12/2026): o plano de orçamentos pelo dia da história (<see cref="OficinaPlan"/>), no lugar do sorteio pela data.
    /// 4 (22/12/2026): a atendente (vendas@) também é Fiscal de caixa (<c>cash_supervisor</c>) e nasce com o PIN de supervisor e o código sem internet: o
    /// encerramento do turno de outro operador e o descarte da venda no balcão (PDV-18 e PDV-19) pediam um supervisor que a oficina não tinha.</summary>
    public const int ScriptVersion = 4;

    public int Version => ScriptVersion;

    public string CompanyName => "Oficina Roda Fictícia (DEMO)";

    public int HistoryDays => OficinaData.HistoryDays;

    public IReadOnlyList<DemoUserSpec> Users { get; } =
    [
        // Os mesmos e-mails de todos os ramos (docs/demo/README.md); na oficina, mecanico@ e caixa@. Compras, Recebimento e Mecânica vêm de grupos criados pelo roteiro.
        new(OficinaData.Owner, "Beto Exemplo", [Group.OwnerSeedKey]),
        new(OficinaData.Finance, "Gisele Amostra", ["finance"]),
        new(OficinaData.Sales, "Fabiana Exemplo", ["commercial", "cash_supervisor"]), // a supervisora do caixa do balcão (PIN de supervisor)
        new(OficinaData.Buyer, "Sílvia Modelo", []),
        new(OficinaData.Stock, "Heitor Modelo", ["warehouse"]),
        new(OficinaData.Mechanic, "Carlos Exemplo", ["operators"]),
        new(OficinaData.Cashier, "Joana Amostra", ["cashier"]), // DEMO-08b: o caixa do balcão de peças (grupo Operador de caixa do perfil Comércio)
    ];

    public Task SeedAsync(DemoDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        Notes[day.TenantId] = new ConcurrentQueue<string>();
        Retail.RetailTill.Forget(day.TenantId);
        return new OficinaRun(day, cancellationToken).SeedAsync();
    }

    public async Task RunDayAsync(DemoDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        var run = new OficinaRun(day, cancellationToken);
        await run.RunDayAsync();
        // Os números do fim do dia com os eventos do dia entregues: sem isso, o título dos orçamentos aprovados no último dia ficava fora do faturamento de
        // 30 dias (de 3 a 7 orçamentos, conforme o dia da semana; calibragem de 19/12/2026).
        await day.DeliverEventsAsync();
        Metrics[day.TenantId] = await run.MetricsAsync();
    }

    public Task OpenTodayAsync(DemoDay day, CancellationToken cancellationToken) => new OficinaRun(day, cancellationToken).OpenTodayAsync();
}
