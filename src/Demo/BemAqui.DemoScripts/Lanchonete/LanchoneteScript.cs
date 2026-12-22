using System.Collections.Concurrent;
using BemAqui.DemoScripts.Retail;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;

namespace BemAqui.DemoScripts.Lanchonete;

/// <summary>
/// DEMO-05: roteiro da lanchonete de bairro (Lanches Faz de Conta, DEMO). São 42 produtos, 5 combos e 35 insumos; um caixa de terça a domingo, vendendo pelo PDV (a mesma
/// subida de eventos do aparelho real), com sangria e fechamento cego. Há compras duas vezes por semana com recebimento, o inventário de D-30 com perda e as contas do mês.
/// Em D-40, o reajuste dos frios (o bacon à frente) leva o custo da mercadoria de 33% para 37%. Tudo pelos casos de uso, com o relógio do roteiro.
/// A base do varejo (caixa, usuários, taxas) fica em <c>Retail/</c>.
/// </summary>
public sealed class LanchoneteScript : IDemoScript
{
    public const string BranchKey = LanchoneteData.BranchKey;

    /// <summary>Notas do roteiro (o que não pôde ser feito e por quê), para o teste e o registro da execução; nunca dado de negócio.</summary>
    public static readonly ConcurrentDictionary<Guid, ConcurrentQueue<string>> Notes = new();

    public static IReadOnlyList<string> NotesOf(Guid tenantId) => Notes.TryGetValue(tenantId, out var notes) ? [.. notes] : [];

    /// <summary>Os números no fim do último dia rodado, por tenant (para o teste e o registro; nunca dado de negócio).</summary>
    public static readonly ConcurrentDictionary<Guid, LanchoneteMetrics> Metrics = new();

    public string Branch => BranchKey;

    /// <summary>2 (22/12): a gerente (vendas@) nasce com o PIN de supervisor e o código sem internet, para o encerramento do turno de outro operador e o descarte
    /// da venda (PDV-18 e PDV-19) terem quem aprove.</summary>
    public int Version => 2;

    public string CompanyName => LanchoneteData.StoreName;

    public int HistoryDays => LanchoneteData.HistoryDays;

    public IReadOnlyList<DemoUserSpec> Users { get; } =
    [
        new(LanchoneteData.Owner, "Zeca Exemplo", [Group.OwnerSeedKey]),
        new(LanchoneteData.Finance, "Helena Amostra", ["finance"]),
        new(LanchoneteData.Manager, "Renata Modelo", ["store_manager"]),
        new(LanchoneteData.Cashier, "Lúcia Exemplo", ["cashier"]),
        new(LanchoneteData.Attendant, "Diego Amostra", ["cashier"]),
    ];

    public Task SeedAsync(DemoDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        Notes[day.TenantId] = new ConcurrentQueue<string>();
        RetailTill.Forget(day.TenantId);
        return new LanchoneteRun(day, cancellationToken).SeedAsync();
    }

    public async Task RunDayAsync(DemoDay day, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(day);
        var run = new LanchoneteRun(day, cancellationToken);
        await run.RunDayAsync();
        if (await run.MetricsAsync() is { } metrics)
        {
            Metrics[day.TenantId] = metrics;
        }
    }

    public Task OpenTodayAsync(DemoDay day, CancellationToken cancellationToken) => new LanchoneteRun(day, cancellationToken).OpenTodayAsync();
}
