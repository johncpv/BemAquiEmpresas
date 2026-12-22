using System.Collections.Concurrent;
using BemAqui.DemoScripts.Retail;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;

namespace BemAqui.DemoScripts.Supermercado;

/// <summary>
/// DEMO-07: roteiro do supermercado de bairro (Mercado Bairro Modelo, DEMO), com 1.200 produtos, 3 caixas vendendo pelo PDV (a mesma subida de eventos do
/// aparelho real), compras mensais e semanais com recebimento, perdas do hortifrúti e do açougue, fiado e as contas do mês. Tudo pelos casos de uso, com o
/// relógio do roteiro. A base do varejo (caixa, usuários, tabelas) fica em <c>Retail/</c>, para a loja e a lanchonete reaproveitarem.
/// </summary>
public sealed class SupermercadoScript : IDemoScript
{
    public const string BranchKey = SupermercadoData.BranchKey;

    /// <summary>Notas do roteiro (o que não pôde ser feito e por quê), para o teste e o registro da execução; nunca dado de negócio.</summary>
    public static readonly ConcurrentDictionary<Guid, ConcurrentQueue<string>> Notes = new();

    /// <summary>As notas da última geração deste tenant (vazio se nada foi recusado).</summary>
    public static IReadOnlyList<string> NotesOf(Guid tenantId) => Notes.TryGetValue(tenantId, out var notes) ? [.. notes] : [];

    /// <summary>Os números no fim do último dia rodado, por tenant (para o teste e o registro; nunca dado de negócio).</summary>
    public static readonly ConcurrentDictionary<Guid, SupermercadoMetrics> Metrics = new();

    public string Branch => BranchKey;

    /// <summary>2 (17/12): a correção de preço da nota acima da tolerância é reaprovada pelo dono antes do recebimento; o modelo da versão 1 parou no meio do dia
    /// 21/10 da história (pedido em reaprovação) e só se refaz do zero (o dia não é atômico: retomar repetiria o que já foi gravado).
    /// 3 (20/12): o avanço diário de 17/12 mandou as vendas para a quarentena (a criação da loja, com a hora real do build, apagava o modo não fiscal no
    /// histórico da auditoria) e deixou o dia pela metade; as tentativas seguintes repetiam a abertura do caixa. O modelo só se refaz do zero.
    /// 4 (21/12): a manhã da vitrine deixa o caixa 01 fechado (o turno aberto pelo aparelho do roteiro travava o caixa no aparelho do visitante); o build do zero
    /// garante que o modelo e as cópias saiam da versão nova.
    /// 5 (22/12): o gerente (vendas@) nasce com o PIN de supervisor e o código sem internet (PDV-18 e PDV-19 pediam um supervisor que a demo não tinha).</summary>
    public int Version => 5;

    public string CompanyName => SupermercadoData.StoreName;

    public int HistoryDays => SupermercadoData.HistoryDays;

    public IReadOnlyList<DemoUserSpec> Users { get; } =
    [
        new(RetailDemo.Owner, "Olga Modelo", [Group.OwnerSeedKey]),
        new(RetailDemo.Finance, "Helena Amostra", ["finance"]),
        new(RetailDemo.Manager, "Rafael Exemplo", ["store_manager"]),
        new(RetailDemo.Buyer, "Sílvia Modelo", []),
        new(RetailDemo.Stock, "Bruno Amostra", ["stock_clerk"]),
        new(RetailDemo.Cashier, "Marta Exemplo", ["cashier"]),
    ];

    public Task SeedAsync(DemoDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        Notes[day.TenantId] = new ConcurrentQueue<string>();
        RetailTill.Forget(day.TenantId);
        return new SupermercadoRun(day, cancellationToken).SeedAsync();
    }

    public async Task RunDayAsync(DemoDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        var run = new SupermercadoRun(day, cancellationToken);
        await run.RunDayAsync();
        if (await run.MetricsAsync() is { } metrics)
        {
            Metrics[day.TenantId] = metrics;
        }
    }

    public Task OpenTodayAsync(DemoDay day, CancellationToken cancellationToken) => new SupermercadoRun(day, cancellationToken).OpenTodayAsync();
}
