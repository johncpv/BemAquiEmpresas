using System.Globalization;
using BemAqui.DemoScripts.Retail;

namespace BemAqui.DemoScripts.Supermercado;

/// <summary>Produto do roteiro do supermercado: tudo calculado na carga, sem sorteio (o cadastro é igual em toda geração).</summary>
internal sealed record SmProduct(
    int Index, string Code, string Name, string Category, string Unit, bool Weighable, string? Plu, string Gtin, string Ncm, decimal Price, decimal Cost, bool TracksLot, double Popularity,
    int Supplier, bool Perishable, double DailyDemand);

internal sealed record SmSupplier(string Name, IReadOnlyList<string> Categories, int TermDays, bool Weekly);

internal sealed record SmEmployee(string Name, string Position, decimal Salary, int CpfSeed, DateOnly Birth);

/// <summary>
/// Os dados do Mercado Bairro Modelo (DEMO), docs/demo/02 §3. Nomes inventados; marcas genéricas (linha econômica, tradicional e premium); nenhum parceiro,
/// cliente ou fornecedor real. O cadastro (1.200 produtos) é calculado aqui, sem sorteio, e calibrado para o ticket e a margem do mês fechado.
/// </summary>
internal static class SupermercadoData
{
    public const string BranchKey = "supermercado";
    public const string Domain = RetailDemo.Domain;

    public const int HistoryDays = 90;

    /// <summary>
    /// Cupons por dia, em média. A story pede 300; se o avanço de um dia passar de 2 minutos na VPS ou a geração dos 90 dias passar de 45, cai para 150 e o
    /// ticket dobra (mesmo faturamento), com a decisão registrada no PR (DEMO-07 CA 8, pergunta D9).
    /// </summary>
    public const int SalesPerDay = 300;

    /// <summary>Itens por cupom: 2.700 linhas por dia em qualquer volume (a carga do caixa não muda, só o número de cupons).</summary>
    public const int LinesPerSale = 2_700 / SalesPerDay;

    public const decimal TargetTicket = 46m;

    /// <summary>Teto de vendas por cupom (centavos) e outros limites de realismo.</summary>
    public const int MaxLinesPerSale = 60;

    /// <summary>Quanto a procura cai com o preço relativo à categoria (calibrado para o ticket e os preços de mercado).</summary>
    private const double PriceElasticity = 1.1;

    public const string StoreName = "Mercado Bairro Modelo (DEMO)";

    public static readonly IReadOnlyList<string> Categories =
    [
        "Mercearia", "Bebidas", "Limpeza", "Higiene", "Frios e laticínios", "Açougue", "Hortifrúti", "Padaria", "Congelados", "Biscoitos e doces", "Enlatados e conservas",
        "Massas e molhos", "Pet", "Utilidades",
    ];

    private sealed record Variant(string Label, double Mult, double Pop, bool Weighed = false);

    private sealed record Noun(string Name, double RefPrice);

    private sealed record Group(string Category, int Count, double Margin, double RevenueShare, string Ncm, IReadOnlyList<Noun> Nouns, IReadOnlyList<Variant> Variants, string Unit = "UN");

    private static readonly string[] Tiers = ["linha econômica", "linha tradicional", "linha premium"];
    private static readonly double[] TierMult = [0.85, 1.0, 1.35];
    private static readonly double[] TierPop = [1.3, 1.0, 0.45];

    private static IReadOnlyList<Variant> Cross(string[] sizes, double[] mult, double[] pop) =>
        [.. sizes.Select((s, i) => (s, i)).SelectMany(si => Tiers.Select((t, k) => new Variant($"{t} {si.s}", mult[si.i] * TierMult[k], pop[si.i] * TierPop[k])))];

    private static readonly IReadOnlyList<Variant> Weight = Cross(["200 g", "500 g", "1 kg", "2 kg", "5 kg"], [0.30, 0.55, 1, 1.9, 4.4], [0.7, 1.0, 1.4, 0.6, 0.25]);
    private static readonly IReadOnlyList<Variant> Liquid = Cross(["350 ml", "600 ml", "1 L", "2 L", "5 L"], [0.45, 0.65, 1, 1.7, 3.9], [0.8, 1.0, 1.3, 0.8, 0.2]);
    private static readonly IReadOnlyList<Variant> Count = Cross(["c/ 4", "c/ 8", "c/ 12", "c/ 16", "c/ 30"], [0.4, 0.7, 1, 1.3, 2.3], [0.7, 1.0, 1.2, 0.5, 0.2]);
    private static readonly IReadOnlyList<Variant> Pack = Cross(["70 g", "90 g", "120 g", "180 g", "300 g"], [0.6, 0.8, 1, 1.5, 2.3], [0.7, 1.0, 1.2, 0.6, 0.3]);

    private static readonly IReadOnlyList<Variant> Bread =
        [.. new[] { ("pequeno", 0.6, 0.6), ("médio", 1.0, 1.2), ("grande", 1.5, 0.8), ("família", 2.1, 0.4), ("c/ 2", 1.8, 0.3) }.Select(v => new Variant(v.Item1, v.Item2, v.Item3))];

    private static readonly IReadOnlyList<Variant> Meat =
        [new("a granel (kg)", 1.0, 1.0, true), new("a granel premium (kg)", 1.2, 0.35, true), new("bandeja 500 g", 0.53, 0.5), new("bandeja 1 kg", 1.05, 0.5)];

    private static readonly IReadOnlyList<Variant> Greens =
        [new("a granel (kg)", 1.0, 1.0, true), new("a granel selecionado (kg)", 1.25, 0.35, true), new("bandeja 500 g", 0.55, 0.5), new("bandeja 1 kg", 1.05, 0.5)];

    private static Noun[] N(params (string, double)[] items) => [.. items.Select(i => new Noun(i.Item1, i.Item2))];

    private static readonly IReadOnlyList<Group> Groups =
    [
        new("Mercearia", 160, 0.18, 0.24, "10063021", N(("Arroz tipo 1", 6.2), ("Feijão carioca", 7.9), ("Açúcar refinado", 4.4), ("Sal refinado", 2.6), ("Farinha de trigo", 5.1), ("Fubá", 3.9),
            ("Café torrado e moído", 19), ("Macarrão espaguete", 5.6), ("Aveia em flocos", 9.5), ("Lentilha", 11), ("Farinha de mandioca", 6.8)), Weight),
        new("Bebidas", 130, 0.19, 0.11, "22021000", N(("Refrigerante cola", 7.4), ("Refrigerante laranja", 6.9), ("Refrigerante guaraná", 6.9), ("Água mineral sem gás", 2.9), ("Suco de uva integral", 11.5),
            ("Suco de laranja", 8.9), ("Cerveja pilsen", 9.9), ("Bebida energética", 18), ("Chá gelado", 6.5)), Liquid),
        new("Limpeza", 100, 0.27, 0.06, "34022000", N(("Detergente líquido", 2.9), ("Amaciante de roupas", 11.9), ("Água sanitária", 4.9), ("Desinfetante floral", 7.2), ("Limpador multiuso", 8.5),
            ("Sabão líquido", 22), ("Lustra-móveis", 14)), Liquid),
        new("Higiene", 110, 0.24, 0.07, "33049990", N(("Creme dental", 5.2), ("Desodorante aerossol", 12.9), ("Sabonete em barra", 14.4), ("Papel higiênico", 19.9), ("Absorvente com abas", 8.9),
            ("Fralda descartável", 49.9), ("Xampu", 9.9), ("Condicionador", 10.5)), Pack),
        new("Frios e laticínios", 110, 0.22, 0.10, "04069090", N(("Queijo mussarela fatiado", 44), ("Presunto cozido fatiado", 33), ("Requeijão cremoso", 18), ("Iogurte natural", 9.8),
            ("Manteiga com sal", 42), ("Margarina cremosa", 12.5), ("Leite integral longa vida", 5.2), ("Creme de leite", 14)), Weight),
        new("Açougue", 60, 0.31, 0.14, "02013000", N(("Patinho bovino", 39.9), ("Acém bovino", 31.9), ("Alcatra bovina", 54.9), ("Coxão mole", 42.9), ("Músculo bovino", 29.9), ("Costela bovina", 28.9),
            ("Fraldinha", 52.9), ("Linguiça toscana", 24.9), ("Frango inteiro", 11.9), ("Coxa e sobrecoxa de frango", 13.9), ("Peito de frango", 19.9), ("Lombo suíno", 21.9),
            ("Costelinha suína", 26.9), ("Bisteca suína", 18.9), ("Carne moída", 34.9)), Meat),
        new("Hortifrúti", 60, 0.34, 0.07, "07099990", N(("Banana prata", 6.9), ("Maçã nacional", 9.9), ("Laranja pera", 4.9), ("Tomate", 7.9), ("Cebola", 5.5), ("Batata lavada", 5.9), ("Cenoura", 6.5),
            ("Alface crespa", 3.5), ("Limão", 6.9), ("Mamão formosa", 7.5), ("Melancia", 3.9), ("Abobrinha", 6.9), ("Pimentão verde", 9.9), ("Cheiro-verde", 2.9), ("Alho", 38.9)), Greens),
        new("Padaria", 50, 0.28, 0.05, "19059090", N(("Pão de forma", 7.9), ("Pão integral", 8.9), ("Pão de hot dog", 6.9), ("Pão de hambúrguer", 7.5), ("Bolo de cenoura", 12.9), ("Bolo de milho", 11.9),
            ("Bolo de chocolate", 14.9), ("Rosca doce", 9.9), ("Broa de milho", 6.5), ("Sonho recheado", 4.9)), Bread),
        new("Congelados", 60, 0.22, 0.04, "16023200", N(("Empanado de frango", 38), ("Batata pré-frita", 22), ("Polpa de frutas", 24), ("Peixe empanado", 41)), Weight),
        new("Biscoitos e doces", 120, 0.20, 0.05, "19053100", N(("Biscoito cream cracker", 15), ("Biscoito recheado chocolate", 18), ("Biscoito maisena", 16), ("Bolacha água e sal", 14.5), ("Wafer", 24),
            ("Chocolate em barra", 62), ("Bombom sortido", 55), ("Bala mastigável", 28)), Weight),
        new("Enlatados e conservas", 80, 0.20, 0.02, "20019000", N(("Milho verde em conserva", 11), ("Ervilha em conserva", 11), ("Atum em óleo", 48), ("Sardinha em óleo", 32), ("Palmito", 58),
            ("Azeitona verde", 36)), Weight),
        new("Massas e molhos", 70, 0.20, 0.02, "19021900", N(("Macarrão parafuso", 5.9), ("Macarrão penne", 6.4), ("Lasanha seca", 9.5), ("Molho de tomate tradicional", 8.5), ("Extrato de tomate", 14.9)), Weight),
        new("Pet", 40, 0.25, 0.015, "23091000", N(("Ração para cães adultos", 14), ("Ração para gatos", 21), ("Petisco para cães", 40), ("Areia higiênica", 3.6)), Weight),
        new("Utilidades", 50, 0.30, 0.015, "39232990", N(("Saco para lixo", 12.5), ("Guardanapo de papel", 6.9), ("Copo descartável", 8.9), ("Filtro de papel para café", 5.9)), Count),
    ];

    /// <summary>Quantas unidades vão no carrinho de uma linha: quantidade de venda sorteada (inteiros) ou o peso (kg).</summary>
    public static readonly double[] UnitQty = [1, 2, 3];

    public static IReadOnlyList<SmProduct> Products { get; }

    /// <summary>Participação de cada categoria nas linhas (calibrada para a participação no faturamento) e a calibração dos preços.</summary>
    public static (double[] CategoryLineShare, double PriceScale, double AvgLine) Calibration { get; }

    static SupermercadoData()
    {
        Products = BuildProducts(out var calibration);
        Calibration = calibration;
    }

    public static readonly IReadOnlyList<SmSupplier> Suppliers =
    [
        new("Atacado Fictício Central", ["Mercearia"], 28, false),
        new("Distribuidora Fictícia de Grãos", ["Mercearia"], 21, false),
        new("Distribuidora Fictícia de Cereais", ["Mercearia"], 14, false),
        new("Moinho Exemplo", ["Mercearia"], 28, false),
        new("Bebidas Amostra", ["Bebidas"], 21, false),
        new("Distribuidora Fictícia de Bebidas", ["Bebidas"], 28, false),
        new("Cervejaria e Sucos Exemplo", ["Bebidas"], 14, false),
        new("Higiene e Limpeza Modelo", ["Limpeza"], 21, false),
        new("Distribuidora Fictícia de Limpeza", ["Limpeza"], 28, false),
        new("Perfumaria Amostra", ["Higiene"], 14, false),
        new("Distribuidora Fictícia de Higiene", ["Higiene"], 21, false),
        new("Papéis e Descartáveis Exemplo", ["Higiene", "Utilidades"], 28, false),
        new("Laticínios Amostra", ["Frios e laticínios"], 14, true),
        new("Frios e Embutidos Exemplo", ["Frios e laticínios"], 14, true),
        new("Frigorífico Exemplo", ["Açougue"], 7, true),
        new("Aves e Suínos Amostra", ["Açougue"], 7, true),
        new("Hortifrúti Atacadista Fictício", ["Hortifrúti"], 7, true),
        new("Produtores Rurais Modelo", ["Hortifrúti"], 0, true),
        new("Panificadora Exemplo", ["Padaria"], 7, true),
        new("Congelados Amostra", ["Congelados"], 21, false),
        new("Doces e Biscoitos Modelo", ["Biscoitos e doces"], 28, false),
        new("Distribuidora Fictícia de Biscoitos", ["Biscoitos e doces"], 21, false),
        new("Conservas Exemplo", ["Enlatados e conservas"], 28, false),
        new("Massas Amostra", ["Massas e molhos"], 21, false),
        new("Pet Shop Atacado Modelo", ["Pet"], 14, false),
        new("Utilidades Fictícias", ["Utilidades"], 28, false),
        new("Mercearia Atacado Exemplo", ["Enlatados e conservas", "Massas e molhos"], 14, false),
        new("Importadora Fictícia de Alimentos", ["Mercearia", "Congelados"], 21, false),
    ];

    /// <summary>Prazos de pagamento a fornecedor (dias): as condições que o roteiro cadastra (a partir do recebimento).</summary>
    public static readonly IReadOnlyList<int> TermDays = [0, 7, 14, 21, 28];

    private static readonly string[] FirstNames =
    [
        "Ana", "Bruno", "Carla", "Diego", "Elisa", "Fábio", "Giovana", "Hugo", "Isabela", "João", "Karina", "Lucas", "Marta", "Nelson", "Olívia", "Paulo", "Quitéria", "Rafael", "Sandra", "Tiago",
        "Úrsula", "Vítor", "Wanda", "Xavier", "Yara", "Zeca", "Alice", "Bento", "Cecília", "Davi", "Eva", "Félix", "Gisele", "Heitor", "Irene", "Jorge", "Lívia", "Mateus", "Nair", "Otávio",
        "Patrícia", "Renan", "Sílvia", "Túlio", "Valéria", "Wagner", "Yasmin", "Zélia", "Adriana", "Breno", "Cláudia", "Danilo", "Eduarda", "Flávio", "Gabriela", "Henrique", "Ingrid", "Jéssica",
        "Kleber", "Luana",
    ];

    private static readonly string[] LastNames = ["Exemplo", "Amostra", "Modelo"];

    /// <summary>Os 120 clientes cadastrados (28 fornecedores à parte); os 30 primeiros têm fiado (os 6 últimos deles pagam devagar).</summary>
    public static readonly IReadOnlyList<string> Customers = [.. Enumerable.Range(0, 120).Select(i => $"{FirstNames[i % FirstNames.Length]} {LastNames[(i / FirstNames.Length) % LastNames.Length]}")];

    public const int FiadoCustomers = 30;

    public const int SlowFiadoCustomers = 6;

    public static readonly IReadOnlyList<SmEmployee> Employees = BuildEmployees();

    public static readonly IReadOnlyList<string> Positions =
        ["Gerente de loja", "Operador de caixa", "Açougueiro", "Auxiliar de hortifrúti", "Repositor", "Padeiro", "Estoquista", "Auxiliar de limpeza", "Assistente administrativo"];

    /// <summary>Despesas fixas do mês: o que fecha o resultado de 3,5% (R$ 14,3 mil) com a margem de 23% e as perdas (docs/demo/02 §3).</summary>
    public static readonly IReadOnlyList<(string Party, string Description, decimal Amount, int DueDay, string Account)> MonthlyBills =
    [
        ("Imobiliária Fictícia Exemplo", "Aluguel do ponto comercial", 17_500m, 5, "4.1"),
        ("Energia Elétrica Fictícia", "Energia elétrica", 9_800m, 12, "4.1"),
        ("Folha de Pagamento (provisão)", "Salários e encargos", 33_000m, 5, "4.1"),
        ("Contabilidade Amostra", "Honorários contábeis", 1_400m, 10, "4.1"),
        ("Segurança e Monitoramento Exemplo", "Monitoramento e alarme", 1_300m, 15, "4.1"),
        ("Telefonia e Internet Modelo", "Internet e telefonia", 650m, 20, "4.1"),
        ("Impostos sobre vendas (provisão)", "PIS, COFINS e ICMS do mês", 8_900m, 20, "4.1"),
        ("Embalagens e Sacolas Exemplo", "Sacolas e bobinas", 1_100m, 8, "4.1"),
    ];

    public static decimal Cost(SmProduct product, double factor = 1.0) => Math.Round(product.Cost * (decimal)factor, 6);

    private static List<SmProduct> BuildProducts(out (double[] CategoryLineShare, double PriceScale, double AvgLine) calibration)
    {
        var raw = new List<(Group Group, string Name, Variant Variant, int NounIndex, Noun Noun, double Pop, double Price)>();
        foreach (var group in Groups)
        {
            var added = 0;
            foreach (var variant in group.Variants)
            {
                for (var n = 0; n < group.Nouns.Count && added < group.Count; n++)
                {
                    var noun = group.Nouns[n];
                    var pop = Math.Max(0.3, 1.0 - (0.07 * n)) * variant.Pop;
                    raw.Add((group, $"{noun.Name} {variant.Label}", variant, n, noun, pop, noun.RefPrice * variant.Mult));
                    added++;
                }
            }
        }

        // Quem compra leva mais do que é barato: a popularidade cai com o preço relativo à categoria (é o que mantém o ticket de R$ 46 com os preços de mercado).
        var means = Groups.ToDictionary(g => g, g => raw.Where(r => r.Group == g).Average(r => r.Price));
        raw = [.. raw.Select(r => (r.Group, r.Name, r.Variant, r.NounIndex, r.Noun, r.Pop * Math.Pow(r.Price / means[r.Group], -PriceElasticity), r.Price))];

        // Preço médio da linha por categoria, para repartir as linhas de modo que a participação no faturamento seja a do plano.
        double MeanLine(Group g) =>
            raw.Where(r => r.Group == g).Sum(r => r.Pop * r.Price * (r.Variant.Weighed ? 0.75 : 1.3)) / raw.Where(r => r.Group == g).Sum(r => r.Pop);
        var shares = Groups.Select(g => g.RevenueShare / MeanLine(g)).ToArray();
        var total = shares.Sum();
        var lineShare = shares.Select(s => s / total).ToArray();
        var avgLine = 1.0 / total; // valor médio de uma linha com a repartição calibrada (receita total = soma das participações = 1)
        var scale = (double)TargetTicket / (LinesPerSale * avgLine);
        calibration = (lineShare, scale, avgLine);

        var products = new List<SmProduct>(raw.Count);
        var pluNext = 1;
        var lotCount = 0;
        for (var i = 0; i < raw.Count; i++)
        {
            var (group, name, variant, nounIndex, _, pop, price) = raw[i];
            var cents = Math.Max(0.99, Math.Round(price * scale * 10) / 10 - 0.01);
            var sale = (decimal)Math.Round(cents, 2);
            var margin = group.Margin + (variant.Label.Contains("premium", StringComparison.Ordinal) ? 0.03 : variant.Label.Contains("econômica", StringComparison.Ordinal) ? -0.03 : 0);
            var cost = Math.Round(sale * (decimal)(1 - margin), 6);
            var weighed = variant.Weighed;
            var groupIndex = Groups.ToList().IndexOf(group);
            var supplier = SupplierOf(group.Category, i);
            var perishable = group.Category is "Açougue" or "Hortifrúti" or "Padaria" or "Frios e laticínios";
            var lot = group.Category == "Frios e laticínios" && lotCount < 24;
            lotCount += lot ? 1 : 0;
            var share = pop / raw.Where(r => r.Group == group).Sum(r => r.Pop);
            var daily = SalesPerDay * LinesPerSale * lineShare[groupIndex] * share * (weighed ? 0.75 : 1.3);
            products.Add(new SmProduct(
                i + 1, "MB" + (i + 1).ToString("00000", CultureInfo.InvariantCulture), name, group.Category, weighed ? "KG" : "UN", weighed, weighed ? (pluNext++).ToString(CultureInfo.InvariantCulture) : null,
                RetailDemo.InternalGtin13(i + 1), group.Ncm, sale, cost, lot, pop * (lot ? 0.3 : 1.0), supplier, perishable, daily));
        }

        return products;
    }

    private static int SupplierOf(string category, int productIndex)
    {
        var candidates = Suppliers.Select((s, i) => (s, i)).Where(x => x.s.Categories.Contains(category)).Select(x => x.i).ToList();
        return candidates[productIndex % candidates.Count];
    }

    private static List<SmEmployee> BuildEmployees()
    {
        var names = new[]
        {
            ("Nilo Modelo", "Gerente de loja", 6_200m), ("Marlene Exemplo", "Assistente administrativo", 3_100m), ("Sônia Amostra", "Operador de caixa", 2_050m), ("Bruna Exemplo", "Operador de caixa", 2_050m),
            ("Caio Amostra", "Operador de caixa", 2_050m), ("Débora Modelo", "Operador de caixa", 2_050m), ("Emerson Exemplo", "Operador de caixa", 2_000m), ("Fátima Amostra", "Operador de caixa", 2_000m),
            ("Geraldo Modelo", "Açougueiro", 3_300m), ("Humberto Exemplo", "Açougueiro", 2_900m), ("Ivone Amostra", "Auxiliar de hortifrúti", 2_100m), ("Jair Modelo", "Auxiliar de hortifrúti", 2_100m),
            ("Kátia Exemplo", "Repositor", 2_050m), ("Leandro Amostra", "Repositor", 2_050m), ("Mônica Modelo", "Repositor", 2_050m), ("Nivaldo Exemplo", "Padeiro", 2_800m),
            ("Osmar Amostra", "Estoquista", 2_300m), ("Priscila Modelo", "Auxiliar de limpeza", 1_950m),
        };
        return [.. names.Select((n, i) => new SmEmployee(n.Item1, n.Item2, n.Item3, 101 + i, new DateOnly(1978 + ((i * 7) % 22), 1 + ((i * 5) % 12), 1 + ((i * 11) % 27))))];
    }
}
