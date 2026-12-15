using System.Reflection;
using System.Text.RegularExpressions;
using BemAqui.Sales.Contracts;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// MKT-00i1 CA 4 e 15 (A-5): o contrato do pedido pago fora é neutro e fechado. Só os módulos da lista permitida o referenciam, nenhuma rota o expõe e o
/// <c>Sales</c> não leva nome de canal (fora os valores de enum).
/// </summary>
public partial class ExternallyPaidOrderRulesTests
{
    /// <summary>Quem pode usar o contrato: o dono (Vendas) e o módulo de canais. A loja virtual entra aqui quando existir.</summary>
    private static readonly string[] AllowedModules = ["Sales", "Marketplaces"];

    /// <summary>
    /// Usos de "marketplace" no <c>Sales</c> que não são valor de enum, com o motivo. A lista não cresce sem revisão.
    /// </summary>
    private static readonly Dictionary<string, string> NameExceptions = new(StringComparer.Ordinal)
    {
        ["BemAqui.Sales.Application/SalesOrderService.Fulfillment.cs"] = "mensagem do cancelamento pelo canal (VND-02b-1 CA 12), anterior a esta história; revisar na MKT-00k1",
    };

    private static IEnumerable<(string File, string Source)> Sources(string folder) =>
        Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "Migrations" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllText(f)));

    [Fact]
    public void So_os_modulos_da_lista_permitida_referenciam_o_contrato_do_pedido_pago_fora()
    {
        var modules = Path.Combine(Solution.RootDirectory, "src", "Modules");
        var users = Directory.EnumerateDirectories(modules)
            .Where(d => !AllowedModules.Contains(Path.GetFileName(d)))
            .SelectMany(d => Sources(d).Where(s => s.Source.Contains(nameof(IExternallyPaidOrders), StringComparison.Ordinal)).Select(s => Path.GetFileName(d) + "/" + s.File))
            .Concat(Sources(Path.Combine(Solution.RootDirectory, "src", "Host")).Where(s => s.Source.Contains(nameof(IExternallyPaidOrders), StringComparison.Ordinal)).Select(s => "Host/" + s.File));
        users.Should().BeEmpty("só Vendas e o módulo de canais usam o contrato (MKT-00i1 CA 15)");
    }

    [Fact]
    public void Nenhuma_rota_expoe_o_pedido_pago_fora()
    {
        var endpoints = Directory.EnumerateDirectories(Path.Combine(Solution.RootDirectory, "src", "Modules"), "*.Endpoints", SearchOption.AllDirectories)
            .SelectMany(d => Sources(d).Where(s => ExternalWriter().IsMatch(s.Source)).Select(s => Path.GetFileName(d) + "/" + s.File));
        endpoints.Should().BeEmpty("origem, canal, fonte, \"pago fora\" e conta nunca vêm de corpo de requisição");
    }

    /// <summary>
    /// MKT-00i2 CA 16: a reserva do disponível, a venda sem movimento de estoque e o pedido "sem movimento" só são alcançáveis pelo contrato do pedido pago fora
    /// (o caixa, o backoffice e a API de integração não criam venda sem baixa nem pedido com falta). Fora dos donos, nenhum código usa os ganchos.
    /// </summary>
    [Fact]
    public void Reserva_do_disponivel_e_venda_sem_baixa_so_pelo_contrato_do_pedido_pago_fora()
    {
        var allowed = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["ReserveAvailableAsync"] = ["Inventory/BemAqui.Inventory.Contracts/Reservations.cs", "Inventory/BemAqui.Inventory.Application/SalesReservationsContract.cs",
                "Sales/BemAqui.Sales.Application/SalesOrderService.External.cs",
                // MKT-00j2 CA 7 (A-6): a reserva em nome do espelho do pedido "Aguardando vínculo", até o pedido de venda nascer.
                "Marketplaces/BemAqui.Marketplaces.Application/Orders/ChannelOrderImporter.cs"],
            ["ReserveAvailableForSourceAsync"] = ["Inventory/BemAqui.Inventory.Application/ReservationAllocator.cs", "Inventory/BemAqui.Inventory.Application/SalesReservationsContract.cs"],
            ["MarkWithoutStockMovement"] = ["Sales/BemAqui.Sales.Domain/Sale.cs", "Sales/BemAqui.Sales.Application/SalesOrderService.External.cs"],
            ["SalesOrderStockHandling.NoMovement"] = ["Sales/BemAqui.Sales.Domain/SalesOrder.cs", "Sales/BemAqui.Sales.Application/SalesOrderService.External.cs"],
            ["MarkSoldWithoutStock"] = ["Sales/BemAqui.Sales.Domain/SalesOrder.cs", "Sales/BemAqui.Sales.Application/SalesOrderService.External.cs"],
        };
        var root = Path.Combine(Solution.RootDirectory, "src");
        var sources = Sources(root).ToList();
        foreach (var (token, files) in allowed)
        {
            sources.Where(s => s.Source.Contains(token, StringComparison.Ordinal)).Select(s => s.File.Replace("Modules/", string.Empty, StringComparison.Ordinal))
                .Should().BeSubsetOf(files, token + " só nos donos (MKT-00i2 CA 16)");
        }

        Directory.EnumerateDirectories(Path.Combine(root, "Modules"), "*.Endpoints", SearchOption.AllDirectories)
            .SelectMany(d => Sources(d).Where(s => s.Source.Contains("StockHandling", StringComparison.Ordinal) || s.Source.Contains("WithoutStockMovement", StringComparison.Ordinal)))
            .Should().BeEmpty("nenhum corpo de requisição liga o modo sem movimento de estoque");
    }

    [Fact]
    public void Contrato_neutro_nao_leva_nome_de_canal()
    {
        var types = new[] { typeof(IExternallyPaidOrders), typeof(ExternallyPaidOrderImport), typeof(ExternallyPaidOrderLine), typeof(ExternallyPaidOrderImported),
            typeof(ExternallyPaidStockShortage), typeof(ExternallyPaidOrderOutcome), typeof(ExternallyPaidShipTo), typeof(ExternallyPaidDeliveryUpdate),
            typeof(ExternallyPaidStockHandling) };
        var names = types.SelectMany(t => new[] { t.Name }.Concat(t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => t.Name + "." + m.Name)));
        names.Where(n => n.Contains("marketplace", StringComparison.OrdinalIgnoreCase) || n.Replace("SaleChannel", string.Empty, StringComparison.Ordinal).Contains("channel", StringComparison.OrdinalIgnoreCase))
            .Should().BeEmpty();
    }

    [Fact]
    public void Sales_so_cita_marketplace_em_valor_de_enum()
    {
        var root = Path.Combine(Solution.RootDirectory, "src", "Modules", "Sales");
        var problems = Sources(root).Where(s => !NameExceptions.ContainsKey(s.File)).SelectMany(s => Violations(s.File, s.Source)).ToList();
        problems.Should().BeEmpty("o Vendas não conhece canal (A-5): fonte, conta e número são dados opacos");
        MarketplacesRules.ChannelNameViolations(Sources(root)).Should().BeEmpty("nenhum nome de canal no Vendas");
        NameExceptions.Keys.Should().OnlyContain(f => File.Exists(Path.Combine(root, f)), "exceção de arquivo que não existe sai da lista");
    }

    [Fact]
    public void Regra_do_nome_acusa_marketplace_fora_de_enum_e_ignora_comentario() =>
        new[] { ("A.cs", "var x = \"pedido do marketplace\";"), ("B.cs", "/// pedido de marketplace\nvar o = SalesOrderOrigin.Marketplace;"), ("C.cs", "class MarketplaceOrder {}") }
            .SelectMany(s => Violations(s.Item1, s.Item2)).Should().BeEquivalentTo("A.cs:1", "C.cs:1");

    private static IEnumerable<string> Violations(string file, string source)
    {
        var number = 0;
        foreach (var raw in source.Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('*'))
            {
                continue;
            }

            var code = AllowedEnumUse().Replace(line, string.Empty);
            if (code.Contains("marketplace", StringComparison.OrdinalIgnoreCase))
            {
                yield return file + ":" + number;
            }
        }
    }

    [GeneratedRegex(@"\b(SalesOrderOrigin|SaleChannel|SalesChannel)\.Marketplace\b|^Marketplace,$")]
    private static partial Regex AllowedEnumUse();

    [GeneratedRegex(@"\b(IExternallyPaidOrders|ImportExternalAsync|MarkPaidExternalAsync|UpdateDeliveryExternalAsync|ExternallyPaidOrderImport|ExternallyPaidDeliveryUpdate)\b")]
    private static partial Regex ExternalWriter();
}
