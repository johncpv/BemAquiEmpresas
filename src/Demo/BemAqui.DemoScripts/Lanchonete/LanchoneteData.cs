using System.Globalization;
using BemAqui.DemoScripts.Retail;

namespace BemAqui.DemoScripts.Lanchonete;

/// <summary>Insumo do estoque: comprado do fornecedor (índice), com custo de compra antes do reajuste e, para a bebida de revenda, vendido como está.</summary>
internal sealed record LcSupply(string Code, string Name, string Unit, decimal Cost, int Supplier, bool Resale = false);

/// <summary>Como o produto é vendido: lanche, porção, açaí, suco (kits de insumos), bebida de revenda (o item é o próprio insumo) ou combo.</summary>
internal enum LcKind
{
    Burger,
    Portion,
    Acai,
    Juice,
    Drink,
    Combo,
}

/// <summary>
/// Produto de venda. Sem ficha técnica no sistema (lacuna CAT-06, docs/demo/01 §1): o lanche, a porção, o açaí, o suco e o combo são <b>kits</b> do catálogo cujos
/// componentes são os insumos (o contorno da lacuna: a venda baixa o pão, o hambúrguer e a bebida do estoque, e o custo do kit é o custo médio dos insumos).
/// A bebida de revenda é o próprio insumo. <paramref name="Weight"/> é a procura relativa dentro do tipo.
/// </summary>
internal sealed record LcProduct(string Code, string Name, string Category, LcKind Kind, decimal Price, double Weight, IReadOnlyList<(string Supply, decimal Qty)> Parts);

internal sealed record LcEmployee(string Name, string Position, decimal Salary, int CpfSeed, string? Email);

/// <summary>
/// Os dados da Lanches Faz de Conta (DEMO), docs/demo/02 §1. Nomes inventados e marcas genéricas; nenhum parceiro, cliente ou fornecedor real. O cardápio é fixo (sem
/// sorteio) e os números do mês fechado saem da procura de cada produto (<see cref="ExpectedTicket"/>, <see cref="ExpectedCostShare"/>), conferidos no teste.
/// </summary>
internal static class LanchoneteData
{
    public const string BranchKey = "lanchonete";

    public const int HistoryDays = 90;

    public const string StoreName = "Lanches Faz de Conta (DEMO)";

    public const string Owner = RetailDemo.Owner;
    public const string Finance = RetailDemo.Finance;
    public const string Cashier = RetailDemo.Cashier;

    /// <summary>A gerente (vendas@, Gerente de loja): o supervisor do caixa, com o PIN de supervisor e o código sem internet; não entra na folha.</summary>
    public const string Manager = RetailDemo.Manager;
    public const string Attendant = "atendente" + RetailDemo.Domain;

    /// <summary>
    /// Vendas num dia aberto de peso 1 (quinta). O plano fala em "média de 76", mas com o ticket de R$ 27 o faturamento de R$ 62 mil pede cerca de 88 vendas por dia aberto
    /// (26 dias no mês); valem os números do mês fechado (decisão registrada na story).
    /// </summary>
    public const int SalesPerDay = 83;

    /// <summary>Funcionamento: das 11h às 23h, de terça a domingo; o almoço (11h30 às 14h) com 35% das vendas e a noite (19h às 22h) com 45%.</summary>
    public const int OpenMinute = 11 * 60;
    public const int CloseMinute = 23 * 60;

    /// <summary>Troca de turno (nova entrada por PIN, porque a sessão vale 12 horas).</summary>
    public const int ShiftMinute = 17 * 60;

    public const long FloatCents = 15_000;

    /// <summary>NCM dos itens do cardápio (o item acabado exige NCM): 2106.90.90, preparações alimentícias.</summary>
    public const string MenuNcm = "21069090";

    /// <summary>O bacon (o insumo do reajuste, com mínimo alto) e o saldo do banco na implantação.</summary>
    public const string BaconCode = "IN010";

    public const decimal OpeningBank = 18_000m;

    /// <summary>Dia da história (0 = D-90) do reajuste da Distribuidora Fictícia de Frios, puxado pelo bacon (D-40).</summary>
    public const int PriceRiseDay = 50;

    /// <summary>Reajuste da tabela de frios em D-40: 18% (o bacon à frente; sozinho, o bacon não move o custo da mercadoria em 5 pontos).</summary>
    public const decimal PriceRise = 1.18m;

    /// <summary>Dias da história com quebra no fechamento cego e o valor (centavos): −38,00 no último dia da história, −12,50 e +5,00 antes.</summary>
    public static readonly IReadOnlyDictionary<int, long> CashBreaks = new Dictionary<int, long> { [33] = -1_250, [61] = 500, [HistoryDays - 1] = -3_800 };

    public static readonly IReadOnlyList<string> Suppliers =
    [
        "Distribuidora Fictícia de Frios", "Padaria Amostra", "Bebidas Modelo", "Hortifrúti Exemplo", "Atacado Fictício de Mercearia", "Congelados Amostra",
    ];

    /// <summary>Prazo de pagamento de cada fornecedor (dias, a partir do recebimento).</summary>
    public static readonly IReadOnlyList<int> SupplierTerms = [14, 7, 21, 0, 21, 14];

    public static readonly IReadOnlyList<string> Categories = ["Lanches", "Porções", "Açaí e sobremesas", "Sucos", "Bebidas", "Combos"];

    public static readonly IReadOnlyList<LcSupply> Supplies =
    [
        new("IN001", "Pão de hambúrguer", "UN", 0.85m, 1), new("IN002", "Pão de forma (fatia)", "UN", 0.22m, 1), new("IN003", "Pão de hot dog", "UN", 0.70m, 1),
        new("IN004", "Hambúrguer bovino 120 g", "UN", 4.20m, 0), new("IN005", "Filé de frango", "KG", 24.00m, 0), new("IN006", "Salsicha", "KG", 17.00m, 0),
        new("IN007", "Presunto fatiado", "KG", 34.00m, 0), new("IN008", "Queijo prato fatiado", "KG", 50.00m, 0), new("IN009", "Queijo mussarela", "KG", 42.00m, 0),
        new("IN010", "Bacon em fatias", "KG", 52.00m, 0), new("IN011", "Calabresa defumada", "KG", 27.00m, 0), new("IN012", "Ovo", "UN", 0.70m, 4),
        new("IN013", "Alface", "UN", 2.60m, 3), new("IN014", "Tomate", "KG", 7.50m, 3), new("IN015", "Cebola", "KG", 5.50m, 3),
        new("IN016", "Milho verde em conserva", "KG", 11.00m, 4), new("IN017", "Batata palha", "KG", 30.00m, 4), new("IN018", "Maionese", "KG", 16.00m, 4),
        new("IN019", "Batata congelada pré-frita", "KG", 11.00m, 5), new("IN020", "Óleo de soja", "L", 8.50m, 4), new("IN021", "Molho cheddar", "KG", 34.00m, 4),
        new("IN022", "Polpa de açaí", "KG", 17.00m, 5), new("IN023", "Granola", "KG", 22.00m, 4), new("IN024", "Banana", "KG", 6.00m, 3),
        new("IN025", "Leite condensado", "KG", 17.00m, 4), new("IN026", "Laranja para suco", "KG", 3.80m, 3), new("IN027", "Polpa de maracujá", "KG", 18.00m, 5),
        new("IN028", "Refrigerante cola 350 ml", "UN", 2.70m, 2, true), new("IN029", "Refrigerante guaraná 350 ml", "UN", 2.50m, 2, true),
        new("IN030", "Refrigerante cola 2 L", "UN", 7.50m, 2, true), new("IN031", "Água mineral sem gás 500 ml", "UN", 1.10m, 2, true),
        new("IN032", "Água mineral com gás 500 ml", "UN", 1.30m, 2, true), new("IN033", "Chá gelado 450 ml", "UN", 3.20m, 2, true),
        new("IN034", "Suco de uva integral 300 ml", "UN", 3.90m, 2, true), new("IN035", "Cerveja long neck 355 ml", "UN", 4.40m, 2, true),
    ];

    private static (string, decimal)[] P(params (string, decimal)[] parts) => parts;

    private static readonly (string Name, decimal Price, double Weight, (string, decimal)[] Parts)[] Burgers =
    [
        ("X-salada", 21.90m, 1.6, P(("IN001", 1), ("IN004", 1), ("IN008", 0.030m), ("IN013", 0.08m), ("IN014", 0.040m), ("IN018", 0.015m))),
        ("X-bacon", 25.90m, 1.9, P(("IN001", 1), ("IN004", 1), ("IN008", 0.030m), ("IN010", 0.060m), ("IN018", 0.015m))),
        ("X-tudo", 31.90m, 1.2, P(("IN001", 1), ("IN004", 1), ("IN008", 0.030m), ("IN010", 0.050m), ("IN007", 0.030m), ("IN012", 1), ("IN013", 0.08m), ("IN014", 0.040m), ("IN016", 0.030m))),
        ("X-egg", 22.90m, 0.8, P(("IN001", 1), ("IN004", 1), ("IN008", 0.030m), ("IN012", 1), ("IN018", 0.015m))),
        ("X-calabresa", 24.90m, 0.6, P(("IN001", 1), ("IN011", 0.090m), ("IN008", 0.030m), ("IN015", 0.030m))),
        ("X-frango", 24.90m, 0.9, P(("IN001", 1), ("IN005", 0.120m), ("IN008", 0.030m), ("IN013", 0.08m), ("IN018", 0.015m))),
        ("Duplo bacon", 34.90m, 0.7, P(("IN001", 1), ("IN004", 2), ("IN008", 0.060m), ("IN010", 0.090m), ("IN021", 0.030m))),
        ("Cheese burger", 19.90m, 1.0, P(("IN001", 1), ("IN004", 1), ("IN008", 0.040m))),
        ("Misto quente", 12.90m, 1.0, P(("IN002", 2), ("IN007", 0.040m), ("IN009", 0.040m))),
        ("Bauru", 15.90m, 0.5, P(("IN002", 2), ("IN007", 0.040m), ("IN009", 0.040m), ("IN014", 0.040m))),
        ("Hot dog simples", 13.90m, 0.7, P(("IN003", 1), ("IN006", 0.100m), ("IN016", 0.020m), ("IN017", 0.020m))),
        ("Hot dog completo", 18.90m, 0.7, P(("IN003", 1), ("IN006", 0.100m), ("IN009", 0.030m), ("IN010", 0.030m), ("IN016", 0.020m), ("IN017", 0.025m))),
        ("Americano", 17.90m, 0.5, P(("IN002", 2), ("IN007", 0.040m), ("IN009", 0.040m), ("IN012", 1), ("IN013", 0.05m))),
        ("Vegetariano de ovo", 18.90m, 0.3, P(("IN001", 1), ("IN012", 2), ("IN008", 0.030m), ("IN013", 0.08m), ("IN014", 0.040m))),
    ];

    private static readonly (string Name, decimal Price, double Weight, (string, decimal)[] Parts)[] Portions =
    [
        ("Porção de fritas", 24.90m, 1.5, P(("IN019", 0.400m), ("IN020", 0.050m))),
        ("Fritas com cheddar e bacon", 34.90m, 1.0, P(("IN019", 0.400m), ("IN020", 0.050m), ("IN021", 0.080m), ("IN010", 0.060m))),
        ("Calabresa acebolada", 32.90m, 0.6, P(("IN011", 0.350m), ("IN015", 0.150m), ("IN020", 0.030m))),
        ("Frango a passarinho", 36.90m, 0.6, P(("IN005", 0.450m), ("IN020", 0.080m))),
        ("Batata média individual", 12.90m, 1.2, P(("IN019", 0.180m), ("IN020", 0.025m))),
        ("Anéis de cebola", 22.90m, 0.4, P(("IN015", 0.300m), ("IN020", 0.060m))),
    ];

    private static readonly (string Name, decimal Price, double Weight, (string, decimal)[] Parts)[] Acai =
    [
        ("Açaí 300 ml", 15.90m, 1.4, P(("IN022", 0.220m), ("IN023", 0.025m))),
        ("Açaí 500 ml", 21.90m, 1.2, P(("IN022", 0.360m), ("IN023", 0.035m))),
        ("Açaí 500 ml com banana", 23.90m, 0.8, P(("IN022", 0.360m), ("IN023", 0.035m), ("IN024", 0.080m))),
        ("Açaí 700 ml", 28.90m, 0.5, P(("IN022", 0.500m), ("IN023", 0.050m), ("IN025", 0.040m))),
        ("Banana com leite condensado", 11.90m, 0.4, P(("IN024", 0.200m), ("IN025", 0.050m))),
        ("Açaí na tigela 400 g", 26.90m, 0.5, P(("IN022", 0.300m), ("IN023", 0.050m), ("IN024", 0.100m), ("IN025", 0.030m))),
    ];

    private static readonly (string Name, decimal Price, double Weight, (string, decimal)[] Parts)[] Juices =
    [
        ("Suco de laranja 400 ml", 10.90m, 1.5, P(("IN026", 0.700m))),
        ("Suco de laranja 700 ml", 15.90m, 0.6, P(("IN026", 1.200m))),
        ("Suco de maracujá 400 ml", 10.90m, 0.8, P(("IN027", 0.120m))),
        ("Suco de açaí 400 ml", 12.90m, 0.4, P(("IN022", 0.150m))),
        ("Vitamina de banana 400 ml", 11.90m, 0.5, P(("IN024", 0.200m), ("IN025", 0.030m))),
        ("Suco de laranja com maracujá 400 ml", 11.90m, 0.4, P(("IN026", 0.400m), ("IN027", 0.060m))),
    ];

    private static readonly (string Name, decimal Price, double Weight, string Supply)[] Drinks =
    [
        ("Refrigerante cola 350 ml", 6.50m, 2.2, "IN028"), ("Refrigerante guaraná 350 ml", 6.00m, 1.4, "IN029"), ("Refrigerante cola 2 L", 15.90m, 0.4, "IN030"),
        ("Água mineral sem gás 500 ml", 4.00m, 1.0, "IN031"), ("Água mineral com gás 500 ml", 4.50m, 0.4, "IN032"), ("Chá gelado 450 ml", 8.00m, 0.5, "IN033"),
        ("Suco de uva integral 300 ml", 9.00m, 0.4, "IN034"), ("Cerveja long neck 355 ml", 11.00m, 0.9, "IN035"),
    ];

    /// <summary>Os dois de procura baixa que completam os 42 de venda.</summary>
    private static readonly (string Name, string Category, LcKind Kind, decimal Price, (string, decimal)[] Parts)[] Extras =
    [
        ("Pastel de queijo", "Lanches", LcKind.Burger, 9.90m, P(("IN009", 0.050m), ("IN020", 0.030m))),
        ("Pudim de leite condensado", "Açaí e sobremesas", LcKind.Acai, 9.90m, P(("IN025", 0.080m), ("IN012", 1))),
    ];

    /// <summary>Os 5 combos: o lanche, a batata média e o refrigerante, a preço fechado (lacuna: não troca item do combo).</summary>
    private static readonly (string Name, decimal Price, double Weight, string Burger, string Drink)[] Combos =
    [
        ("Combo X-salada + fritas + refrigerante", 31.90m, 1.4, "X-salada", "IN028"),
        ("Combo X-bacon + fritas + refrigerante", 35.90m, 1.7, "X-bacon", "IN028"),
        ("Combo X-tudo + fritas + refrigerante", 41.90m, 0.9, "X-tudo", "IN029"),
        ("Combo Cheese burger + fritas + refrigerante", 29.90m, 1.0, "Cheese burger", "IN028"),
        ("Combo X-frango + fritas + refrigerante", 34.90m, 0.8, "X-frango", "IN029"),
    ];

    public static IReadOnlyList<LcProduct> Products { get; } = BuildProducts();

    public static readonly IReadOnlyDictionary<string, LcSupply> SupplyByCode = Supplies.ToDictionary(s => s.Code, StringComparer.Ordinal);

    /// <summary>
    /// Quem pede o quê, por pessoa: combo 20%, lanche 42%, porção 10%, açaí 14%, suco 8% e só bebida 6%; com lanche, porção ou açaí, leva bebida em 55% das vezes. A
    /// venda é de 1 pessoa (95%) ou 2 (5%).
    /// </summary>
    public static readonly IReadOnlyList<(LcKind Kind, double Share)> MainShare =
        [(LcKind.Combo, 0.20), (LcKind.Burger, 0.42), (LcKind.Portion, 0.10), (LcKind.Acai, 0.14), (LcKind.Juice, 0.08), (LcKind.Drink, 0.06)];

    public const double DrinkWithMain = 0.55;

    public const double TwoPeople = 0.05;

    /// <summary>Os clientes identificados (o resto da venda é "consumidor"); os 4 primeiros têm fiado.</summary>
    public static readonly IReadOnlyList<string> Customers =
    [
        "Aline Exemplo", "Bruno Amostra", "Celso Modelo", "Dalva Exemplo", "Edson Amostra", "Fernanda Modelo", "Gustavo Exemplo", "Helena Amostra", "Ivan Modelo", "Joana Exemplo",
        "Kauê Amostra", "Lígia Modelo", "Murilo Exemplo", "Nádia Amostra", "Orlando Modelo", "Paula Exemplo", "Raul Amostra", "Simone Modelo", "Teodoro Exemplo", "Vera Amostra",
        "Wilson Modelo", "Yolanda Exemplo", "Zilda Amostra", "Arnaldo Modelo", "Beatriz Exemplo",
    ];

    public const int FiadoCustomers = 4;

    public static readonly IReadOnlyList<LcEmployee> Employees =
    [
        new("Rosa Amostra", "Cozinheira", 2_600m, 301, null), new("Tadeu Modelo", "Chapeiro", 2_400m, 302, null), new("Lúcia Exemplo", "Operadora de caixa", 2_000m, 303, RetailDemo.Cashier),
        new("Diego Amostra", "Atendente", 1_850m, 304, Attendant), new("Pietra Modelo", "Atendente", 1_850m, 305, null),
    ];

    /// <summary>
    /// Contas fixas do mês (aluguel, energia, gás, contador, folha, DAS e o resto): com a margem do cardápio e as taxas de cartão, fecham o resultado de R$ 6.200 (10%). A
    /// folha e o aluguel vencem no dia 5.
    /// </summary>
    public static readonly IReadOnlyList<(string Party, string Description, decimal Amount, int DueDay)> MonthlyBills =
    [
        ("Imobiliária Fictícia do Bairro", "Aluguel do ponto", 6_500m, 5),
        ("Folha de Pagamento (provisão)", "Salários e encargos", 15_100m, 5),
        ("Energia Elétrica Fictícia", "Energia elétrica", 2_400m, 12),
        ("Gás Fictício Distribuidora", "Gás de cozinha (P45)", 950m, 15),
        ("Contabilidade Amostra", "Honorários contábeis", 650m, 10),
        ("Simples Nacional (DAS)", "DAS do mês", 4_950m, 20),
        ("Telefonia e Internet Modelo", "Internet e telefone", 250m, 20),
        ("Embalagens Exemplo", "Embalagens e guardanapos", 1_400m, 8),
    ];

    /// <summary>A conta de energia que é paga com 6 dias de atraso: a do mês do dia 45 da história.</summary>
    public const int LateEnergyDay = 45;

    public const int LateEnergyDays = 6;

    /// <summary>Custo do insumo no dia da história (o reajuste dos frios a partir de <see cref="PriceRiseDay"/>).</summary>
    public static decimal CostAt(LcSupply supply, int dayIndex) =>
        Math.Round(supply.Cost * (supply.Supplier == 0 && dayIndex >= PriceRiseDay ? PriceRise : 1m), 4);

    /// <summary>Custo do produto pelos insumos, no dia da história.</summary>
    public static decimal CostOf(LcProduct product, int dayIndex) => product.Parts.Sum(p => p.Qty * CostAt(SupplyByCode[p.Supply], dayIndex));

    /// <summary>Probabilidade de cada produto por pessoa (a soma por pessoa dá 1 prato principal ou bebida, mais a bebida que acompanha).</summary>
    public static IReadOnlyDictionary<string, double> PerPerson { get; } = BuildPerPerson();

    /// <summary>Ticket esperado (R$) e participação do custo esperada, antes e depois do reajuste, pela procura do cardápio.</summary>
    public static double ExpectedTicket => (1 + TwoPeople) * Products.Sum(p => PerPerson[p.Code] * (double)p.Price);

    public static double ExpectedCostShare(int dayIndex) =>
        Products.Sum(p => PerPerson[p.Code] * (double)CostOf(p, dayIndex)) / Products.Sum(p => PerPerson[p.Code] * (double)p.Price);

    /// <summary>Consumo diário esperado de cada insumo num dia de peso 1.</summary>
    public static double DailyUse(LcSupply supply) =>
        SalesPerDay * (1 + TwoPeople) * Products.Sum(p => PerPerson[p.Code] * (double)p.Parts.Where(x => x.Supply == supply.Code).Sum(x => x.Qty));

    private static List<LcProduct> BuildProducts()
    {
        var list = new List<LcProduct>();
        var n = 0;
        string Code() => "LC" + (++n).ToString("000", CultureInfo.InvariantCulture);
        foreach (var b in Burgers)
        {
            list.Add(new LcProduct(Code(), b.Name, "Lanches", LcKind.Burger, b.Price, b.Weight, b.Parts));
        }

        foreach (var b in Portions)
        {
            list.Add(new LcProduct(Code(), b.Name, "Porções", LcKind.Portion, b.Price, b.Weight, b.Parts));
        }

        foreach (var b in Acai)
        {
            list.Add(new LcProduct(Code(), b.Name, "Açaí e sobremesas", LcKind.Acai, b.Price, b.Weight, b.Parts));
        }

        foreach (var b in Juices)
        {
            list.Add(new LcProduct(Code(), b.Name, "Sucos", LcKind.Juice, b.Price, b.Weight, b.Parts));
        }

        foreach (var d in Drinks)
        {
            list.Add(new LcProduct(Code(), d.Name, "Bebidas", LcKind.Drink, d.Price, d.Weight, [(d.Supply, 1m)]));
        }

        foreach (var c in Combos)
        {
            var burger = list.First(p => p.Name == c.Burger);
            var fries = list.First(p => p.Name == "Batata média individual");
            list.Add(new LcProduct(Code(), c.Name, "Combos", LcKind.Combo, c.Price, c.Weight, [.. burger.Parts, .. fries.Parts, (c.Drink, 1m)]));
        }

        foreach (var e in Extras)
        {
            list.Add(new LcProduct(Code(), e.Name, e.Category, e.Kind, e.Price, 0.15, e.Parts));
        }

        return list;
    }

    private static Dictionary<string, double> BuildPerPerson()
    {
        var result = Products.ToDictionary(p => p.Code, _ => 0.0, StringComparer.Ordinal);
        foreach (var (kind, share) in MainShare)
        {
            var group = Products.Where(p => p.Kind == kind).ToList();
            var total = group.Sum(p => p.Weight);
            foreach (var p in group)
            {
                result[p.Code] += share * p.Weight / total;
            }
        }

        var withDrink = MainShare.Where(m => m.Kind is LcKind.Burger or LcKind.Portion or LcKind.Acai).Sum(m => m.Share) * DrinkWithMain;
        var drinks = Products.Where(p => p.Kind == LcKind.Drink).ToList();
        var weight = drinks.Sum(p => p.Weight);
        foreach (var d in drinks)
        {
            result[d.Code] += withDrink * d.Weight / weight;
        }

        return result;
    }
}
