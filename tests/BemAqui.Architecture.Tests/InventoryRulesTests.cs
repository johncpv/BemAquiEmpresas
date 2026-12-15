using System.Reflection;
using BemAqui.Inventory.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// EST-01a (ADR 0023 §2 a §4): só o motor (<c>StockLedger</c>) escreve na posição, no lote e no custo médio; o movimento de estoque
/// nunca é alterado nem apagado (sem setter público, sem <c>Update</c>/<c>Remove</c>); todo comando que cria movimento ou
/// lançamento exige <c>Idempotency-Key</c> (CA 22, 30 e 32).
/// </summary>
public class InventoryRulesTests
{
    private const string Ledger = "Inventory/BemAqui.Inventory.Application/StockLedger.cs";
    private const string Allocator = "Inventory/BemAqui.Inventory.Application/ReservationAllocator.cs";

    private static string Modules => Path.Combine(Solution.RootDirectory, "src", "Modules");

    private static List<string> FilesContaining(params string[] texts)
    {
        var sep = Path.DirectorySeparatorChar;
        return Directory.GetFiles(Modules, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal) && !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal))
            .Where(f => { var text = File.ReadAllText(f); return texts.Any(t => text.Contains(t, StringComparison.Ordinal)); })
            .Select(f => Path.GetRelativePath(Modules, f).Replace(sep, '/'))
            .ToList();
    }

    [Fact]
    public void So_o_motor_escreve_posicao_lote_e_custo_medio()
    {
        var writers = FilesContaining(
            ".ApplyOnHand(", ".ApplyAverageCost(", "StockPositions.Add", "StockBalances.Add", "INSERT INTO inventory.stock_positions", "INSERT INTO inventory.stock_balances",
            "UPDATE inventory.stock_positions", "UPDATE inventory.stock_balances", "SET average_cost");
        writers.Should().Contain(Ledger, "a regra precisa enxergar o motor");
        writers.Should().BeSubsetOf([Ledger], "posição, lote e custo médio mudam só pelo IStockMovements (CA 32)");
    }

    /// <summary>
    /// EST-02 (ADR 0023 §2 e §6): o reservado da posição e a reserva mudam só no <c>ReservationAllocator</c>, sob a trava do item; o
    /// motor e o resto do módulo pedem a ele.
    /// </summary>
    [Fact]
    public void So_o_alocador_escreve_reserva_e_reservado_da_posicao()
    {
        var writers = FilesContaining(".ApplyReserved(", "Reservations.Add", "ReservationChanges.Add", "INSERT INTO inventory.reservations", "UPDATE inventory.reservations", "quantity_reserved =");
        writers.Should().Contain(Allocator, "a regra precisa enxergar o alocador");
        writers.Should().BeSubsetOf([Allocator], "a reserva e o reservado da posição mudam só pelo ReservationAllocator (EST-02)");
    }

    /// <summary>
    /// MKT-00f CA 14: o físico e o reservado da posição mudam cada um num só ponto do motor e do alocador, e esse ponto registra a posição tocada no
    /// <c>StockAvailabilityNotifier</c> antes de mudar (senão o aviso de disponível perderia a mudança).
    /// </summary>
    [Theory]
    [InlineData(Ledger, "position.ApplyOnHand(")]
    [InlineData(Allocator, ".ApplyReserved(")]
    public void Fisico_e_reservado_mudam_num_so_ponto_que_registra_a_posicao_tocada(string file, string call)
    {
        var lines = File.ReadAllLines(Path.Combine(Modules, file.Replace('/', Path.DirectorySeparatorChar)));
        var calls = Enumerable.Range(0, lines.Length).Where(i => lines[i].Contains(call, StringComparison.Ordinal)).ToList();
        calls.Should().ContainSingle($"{call} só no ponto único de {file}");
        lines[calls[0] - 1].Trim().Should().Be("availability.Touch(position);", "a posição é registrada antes de mudar");
    }

    /// <summary>MKT-00f CA 14: o Estoque não conhece canal de venda; o contrato de interesse e os avisos ficam no Inventory.Contracts.</summary>
    [Fact]
    public void Estoque_nao_referencia_Marketplaces_e_o_contrato_de_interesse_fica_no_Inventory_Contracts()
    {
        Solution.Projects.Where(p => p.Module == "Inventory").SelectMany(p => p.ProjectReferences)
            .Should().NotContain(r => r.StartsWith("BemAqui.Marketplaces", StringComparison.Ordinal), "o aviso de disponível vale para qualquer interessado");
        Type[] contracts =
        [
            typeof(BemAqui.Inventory.Contracts.IStockAvailabilityInterest), typeof(BemAqui.Inventory.Contracts.IStockAvailabilityInterestCache),
            typeof(BemAqui.Inventory.Contracts.StockAvailabilityChanged), typeof(BemAqui.Inventory.Contracts.StockAvailabilityBulkChanged),
        ];
        contracts.Select(t => t.Assembly.GetName().Name).Should().AllBe("BemAqui.Inventory.Contracts");
    }

    [Fact]
    public void Movimento_de_estoque_nao_e_alterado_nem_apagado()
    {
        FilesContaining(
                "StockMovements.Remove", "StockMovements.Update", "StockMovements.Attach", "StockMovements.ExecuteUpdate", "StockMovements.ExecuteDelete",
                "UPDATE inventory.stock_movements", "DELETE FROM inventory.stock_movements")
            .Should().BeEmpty("movimento é imutável: estorno é movimento inverso (CA 22)");
        typeof(StockMovement).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { IsPublic: true }).Select(p => p.Name)
            .Should().BeEmpty("nenhum setter público no movimento");
        typeof(StockMovement).GetConstructors(BindingFlags.Public | BindingFlags.Instance).Should().BeEmpty("só a fábrica cria o movimento");
    }

    [Fact]
    public void Comandos_que_criam_movimento_ou_lancamento_exigem_Idempotency_Key()
    {
        var text = File.ReadAllText(Path.Combine(Modules, "Inventory", "BemAqui.Inventory.Endpoints", "StockEndpoints.cs"));
        var statements = text.Split(';');
        string[] commands = ["CreateOpeningBalance", "CreateOpeningBalanceBatch", "CreateManualPosting", "ApproveManualPosting", "ReverseStockMovement"];
        foreach (var name in commands)
        {
            var statement = statements.Single(s => s.Contains($".WithName(\"{name}\")", StringComparison.Ordinal));
            statement.Should().Contain(".RequireIdempotencyKey()", $"{name} cria movimento ou lançamento (CA 30)");
            statement.Should().MatchRegex(@"\.Require(Any)?Permission\(", $"{name} tem perm:");
        }
    }
}
