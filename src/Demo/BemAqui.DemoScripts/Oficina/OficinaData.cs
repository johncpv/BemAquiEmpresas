using System.Globalization;

namespace BemAqui.DemoScripts.Oficina;

/// <summary>Serviço do catálogo da oficina: mão de obra, horas, modelo de etapas (R revisão, P reparo, T troca rápida), peso na escolha do dia e as peças (família e quantidade).</summary>
internal sealed record WorkshopService(string Code, string Name, decimal Labor, decimal Hours, char Template, int Weight, IReadOnlyList<(int Family, decimal Qty)> Parts, bool OnDemand = false);

/// <summary>Família de peça: nome, custo-base (classe Hatch), unidade e se é peça de pedido sob demanda (não fica no estoque).</summary>
internal sealed record PartFamily(string Name, decimal BaseCost, string Unit, bool OnDemand = false);

internal sealed record WorkshopPart(string Code, string Name, int Family, int Class, string Unit, decimal Cost, decimal Price, bool OnDemand);

internal sealed record WorkshopVehicle(string Plate, int Class, int Year, int Owner)
{
    public string Label => $"{Plate} — {OficinaData.Classes[Class]} {Year}";
}

internal sealed record WorkshopEmployee(string Name, string Position, decimal Salary, string? UserEmail, int CpfSeed, DateOnly Birth);

/// <summary>
/// Os dados da Oficina Roda Fictícia (DEMO, docs/demo/02 §4). Nomes inventados; nenhum parceiro, cliente ou fornecedor real; placas, CPFs e CNPJs são
/// sintéticos (placa na faixa "ZZ", CPF na base 000.000.xxx e CNPJ na base 99.990.xxx, só com os dígitos verificadores válidos), nunca de veículo ou pessoa real.
/// Sem dependência de módulo: o arquivo só tem catálogo e contas.
/// </summary>
internal static class OficinaData
{
    public const string Domain = "@demo.bemaquiapp.com.br";
    public const string Owner = "dono" + Domain;
    public const string Finance = "financeiro" + Domain;
    public const string Sales = "vendas" + Domain;
    public const string Buyer = "compras" + Domain;
    public const string Stock = "estoque" + Domain;
    public const string Mechanic = "mecanico" + Domain;

    /// <summary>Usuário padrão do caixa do balcão (DEMO-08b): o mesmo e-mail do caixa dos ramos do varejo.</summary>
    public const string Cashier = Retail.RetailDemo.Cashier;

    public const int HistoryDays = 90;

    /// <summary>Conta bancária da oficina: a "Conta bancária principal" do perfil Comércio, renomeada no cadastro (Pix e cartões do balcão caem nela).</summary>
    public const string BankAccountName = "Conta movimento (DEMO)";

    /// <summary>A loja do perfil Comércio vira o balcão de peças, tirando do mesmo estoque da oficina.</summary>
    public const string CounterStoreName = "Balcão de peças";

    /// <summary>Famílias vendidas no balcão (óleo, filtros, fluido de freio, aditivo, palheta e lâmpada), em todas as classes de veículo: 48 produtos no caixa.</summary>
    public static readonly IReadOnlyList<int> CounterFamilies = [4, 0, 1, 3, 5, 6, 30, 31];

    public const int OilFamily = 4;
    public const string OilChangeCode = "SV-01";

    /// <summary>Fundo de troco do caixa do balcão e o que fica no cofre na implantação.</summary>
    public const long CounterFloatCents = 15_000;

    public const decimal SafeOpening = 1_000m;

    /// <summary>Balcão aberto de segunda a sexta das 8h às 18h e no sábado das 8h às 12h (minutos do dia, hora de São Paulo).</summary>
    public const int CounterOpenMinute = 8 * 60;

    public static int CounterCloseMinute(DateOnly date) => date.DayOfWeek == DayOfWeek.Saturday ? 12 * 60 : 18 * 60;

    /// <summary>Peças do balcão abaixo do ponto de pedido entram na reposição de segunda-feira, até o máximo (litros: 16 e 40; unidades: 6 e 14).</summary>
    public static (decimal ReorderPoint, decimal Target) CounterStock(WorkshopPart part) => part.Unit == "L" ? (16m, 40m) : (6m, 14m);

    /// <summary>As 48 peças do balcão (família × classe).</summary>
    public static IReadOnlyList<WorkshopPart> CounterParts => [.. CounterFamilies.SelectMany(f => Enumerable.Range(0, Classes.Count).Select(c => PartOf(f, c))).Distinct()];

    /// <summary>
    /// Na troca de óleo do cliente pessoa aprovada, 1 em 3 compra o óleo no balcão (o orçamento leva a mão de obra e o filtro; o óleo sai pelo caixa). A decisão sai
    /// da placa e do dia, sem mexer no sorteio do roteiro.
    /// </summary>
    public static bool OilAtCounter(string plate, DateOnly date) => Hash(plate, date.DayNumber) % 3 == 0;
    public const decimal PartsMarginPct = 32m;
    public const decimal MechanicHourlyCost = 62m;

    /// <summary>Ajustes de escala do catálogo para os números-alvo (mão de obra 45% e peças 55% do faturamento; ticket perto de R$ 685).</summary>
    public const decimal LaborScale = 1.55m;

    public const decimal PartScale = 0.80m;
    public const string RevisionTemplate = "Revisão";
    public const string RepairTemplate = "Reparo";
    public const string QuickTemplate = "Troca rápida";

    /// <summary>Taxas de desfecho do orçamento (docs/demo/02 §4): 78% aprovados, 14% recusados, 8% sem resposta.</summary>
    public const double ApprovedRate = 0.78;
    public const double LostRate = 0.14;

    /// <summary>Fração dos serviços que geram pedido de compra de peça (os 35% do plano): os de peça sob encomenda e mais uma parte dos demais.</summary>
    public const int ExtraOnDemandPct = 27;

    /// <summary>Valor semanal da reposição do estoque de peças de giro (pedido de estoque geral, às segundas).</summary>
    public const decimal WeeklyReplenishment = 6_000m;

    /// <summary>Sem resposta há mais de N dias o orçamento é dado como perdido (deixa só os mais recentes em aberto, os "8 sem resposta" da vitrine).</summary>
    public const int QuoteExpiryDays = 24;

    /// <summary>Dias da história (a partir do primeiro) em que as 4 frotas recebem a fatura mensal; vence 10 dias depois (a última da Transportes Amostra fica vencida há 20 dias).</summary>
    public static readonly IReadOnlyList<int> FleetInvoiceDays = [0, 30, 60];

    /// <summary>Retornos em garantia (dia da história, custo da peça): serviço refeito sem cobrança.</summary>
    public static readonly IReadOnlyList<(int Day, decimal Cost)> Warranty = [(66, 590m), (81, 590m)];

    public static readonly IReadOnlyList<string> Classes = ["Hatch 1.0", "Sedã 1.6", "SUV 2.0", "Picape 2.8 diesel", "Utilitário 1.5", "Van 2.2"];

    private static readonly decimal[] ClassFactor = [1.00m, 1.10m, 1.35m, 1.60m, 1.15m, 1.50m];

    public static readonly IReadOnlyList<PartFamily> Families =
    [
        new("Filtro de óleo", 22m, "UN"), new("Filtro de ar", 28m, "UN"), new("Filtro de combustível", 34m, "UN"), new("Filtro de cabine", 26m, "UN"),
        new("Óleo de motor 5W30 (litro)", 31m, "L"), new("Fluido de freio DOT4 (500 ml)", 24m, "UN"), new("Aditivo de radiador (litro)", 19m, "L"),
        new("Pastilha de freio dianteira (jogo)", 98m, "UN"), new("Pastilha de freio traseira (jogo)", 84m, "UN"), new("Disco de freio dianteiro (par)", 260m, "UN"),
        new("Lona de freio traseira (jogo)", 110m, "UN"), new("Vela de ignição (jogo)", 120m, "UN"), new("Cabo de vela (jogo)", 140m, "UN"), new("Correia poli-V", 48m, "UN"),
        new("Kit de correia dentada com tensor", 420m, "UN", true), new("Bomba d'água", 210m, "UN", true), new("Kit de embreagem", 780m, "UN", true),
        new("Amortecedor dianteiro", 285m, "UN", true), new("Amortecedor traseiro", 210m, "UN", true), new("Mola helicoidal", 190m, "UN"), new("Bieleta", 38m, "UN"),
        new("Pivô de suspensão", 72m, "UN"), new("Terminal de direção", 64m, "UN"), new("Bucha da bandeja (jogo)", 56m, "UN"), new("Coxim do motor", 135m, "UN"),
        new("Homocinética lado roda", 230m, "UN"), new("Bateria 60 Ah", 420m, "UN"), new("Alternador", 640m, "UN", true), new("Motor de partida", 590m, "UN", true),
        new("Radiador", 520m, "UN", true), new("Palheta do limpador (par)", 52m, "UN"), new("Lâmpada de farol (par)", 36m, "UN"), new("Silencioso do escapamento", 340m, "UN"),
        new("Sonda lambda", 190m, "UN"), new("Bico injetor", 160m, "UN"), new("Gás refrigerante do ar-condicionado (carga)", 85m, "UN"), new("Rolamento de roda", 120m, "UN"),
    ];

    /// <summary>As 220 peças: as 37 famílias nas 6 classes de veículo (menos as duas últimas combinações). Custo pela classe; preço de venda pela margem das peças.</summary>
    public static IReadOnlyList<WorkshopPart> Parts { get; } = BuildParts();

    private static List<WorkshopPart> BuildParts()
    {
        var list = new List<WorkshopPart>();
        for (var f = 0; f < Families.Count; f++)
        {
            for (var c = 0; c < Classes.Count; c++)
            {
                if (list.Count == 220)
                {
                    return list;
                }

                var family = Families[f];
                var cost = Math.Round(family.BaseCost * ClassFactor[c] * PartScale, 2, MidpointRounding.AwayFromZero);
                var price = Math.Round(cost / (1m - (PartsMarginPct / 100m)), 2, MidpointRounding.AwayFromZero);
                list.Add(new WorkshopPart($"PC-{list.Count + 1:000}", $"{family.Name} — {Classes[c]}", f, c, family.Unit, cost, price, family.OnDemand));
            }
        }

        return list;
    }

    public static WorkshopPart PartOf(int family, int vehicleClass) =>
        Parts.FirstOrDefault(p => p.Family == family && p.Class == vehicleClass) ?? Parts.First(p => p.Family == family && p.Class == 0);

    /// <summary>Preço da mão de obra do serviço, na escala do catálogo, em múltiplos de R$ 5.</summary>
    public static decimal LaborPrice(WorkshopService service) => Math.Round(service.Labor * LaborScale / 5m, 0, MidpointRounding.AwayFromZero) * 5m;

    public static readonly IReadOnlyList<WorkshopService> Services =
    [
        new("SV-01", "Troca de óleo e filtro", 70m, 0.5m, 'T', 22, [(4, 4m), (0, 1m)]),
        new("SV-02", "Alinhamento e balanceamento", 120m, 1m, 'T', 10, []),
        new("SV-03", "Revisão preventiva (10 mil km)", 180m, 1.5m, 'R', 14, [(4, 4m), (0, 1m), (1, 1m), (3, 1m)]),
        new("SV-04", "Revisão completa (40 mil km)", 340m, 3m, 'R', 4, [(4, 4m), (0, 1m), (1, 1m), (2, 1m), (3, 1m), (11, 1m)]),
        new("SV-05", "Diagnóstico eletrônico", 160m, 1.5m, 'R', 6, []),
        new("SV-06", "Revisão de freios", 150m, 1.5m, 'R', 5, [(7, 1m), (5, 1m)]),
        new("SV-07", "Revisão de suspensão", 140m, 1.5m, 'R', 3, [(20, 2m), (23, 1m)]),
        new("SV-08", "Troca de pastilhas dianteiras", 130m, 1.2m, 'T', 9, [(7, 1m)]),
        new("SV-09", "Troca de pastilhas traseiras", 130m, 1.2m, 'T', 4, [(8, 1m)]),
        new("SV-10", "Troca de discos e pastilhas dianteiros", 260m, 2m, 'P', 4, [(9, 1m), (7, 1m)]),
        new("SV-11", "Troca de bateria", 60m, 0.4m, 'T', 5, [(26, 1m)]),
        new("SV-12", "Troca de palhetas e lâmpadas", 40m, 0.3m, 'T', 4, [(30, 1m), (31, 1m)]),
        new("SV-13", "Troca de embreagem", 650m, 5.5m, 'P', 4, [(16, 1m)], true),
        new("SV-14", "Troca de correia dentada e bomba d'água", 560m, 4.5m, 'P', 3, [(14, 1m), (15, 1m)], true),
        new("SV-15", "Troca de correia poli-V", 90m, 0.8m, 'T', 3, [(13, 1m)]),
        new("SV-16", "Troca de amortecedores dianteiros", 300m, 2.5m, 'P', 3, [(17, 2m)], true),
        new("SV-17", "Troca de amortecedores traseiros", 260m, 2m, 'P', 2, [(18, 2m)], true),
        new("SV-18", "Troca de molas e coxins", 320m, 3m, 'P', 1, [(19, 2m), (24, 2m)]),
        new("SV-19", "Troca de radiador", 300m, 2.5m, 'P', 1, [(29, 1m), (6, 2m)], true),
        new("SV-20", "Troca de alternador", 320m, 2.5m, 'P', 1, [(27, 1m)], true),
        new("SV-21", "Troca de motor de partida", 280m, 2m, 'P', 1, [(28, 1m)], true),
        new("SV-22", "Troca de velas e cabos", 120m, 1m, 'T', 3, [(11, 1m), (12, 1m)]),
        new("SV-23", "Troca de pivôs e terminais", 190m, 1.8m, 'P', 3, [(21, 2m), (22, 2m)]),
        new("SV-24", "Troca de bieletas e buchas", 170m, 1.5m, 'P', 2, [(20, 2m), (23, 1m)]),
        new("SV-25", "Troca de homocinética", 270m, 2.2m, 'P', 2, [(25, 1m)]),
        new("SV-26", "Troca de escapamento (silencioso)", 180m, 1.5m, 'P', 2, [(32, 1m)]),
        new("SV-27", "Limpeza de bicos injetores", 190m, 1.5m, 'P', 3, [(34, 1m)]),
        new("SV-28", "Troca de sonda lambda", 110m, 0.8m, 'T', 2, [(33, 1m)]),
        new("SV-29", "Carga de gás do ar-condicionado", 160m, 1.2m, 'T', 3, [(35, 1m), (3, 1m)]),
        new("SV-30", "Troca de rolamento de roda", 200m, 2m, 'P', 2, [(36, 2m)]),
    ];

    public static string TemplateName(char template) => template switch
    {
        'R' => RevisionTemplate,
        'P' => RepairTemplate,
        _ => QuickTemplate,
    };

    /// <summary>Etapas dos três modelos: letra, nome, papel (E = Execução, D = Entrega), horas por unidade e itens do checklist.</summary>
    public static IReadOnlyList<(string Code, string Name, char Role, decimal Hours, string[] Checklist)> Steps(char template) => template switch
    {
        'R' =>
        [
            ("R", "Recepção e checklist", 'E', 0.3m, ["Níveis de óleo, água e fluido conferidos", "Pneus e lataria vistoriados", "Quilometragem anotada", "Pertences retirados do carro"]),
            ("D", "Diagnóstico", 'E', 0.7m, ["Scanner ligado e códigos lidos", "Teste de rodagem feito"]),
            ("X", "Execução", 'E', 2m, ["Peças conferidas com o orçamento", "Serviço executado", "Peças trocadas separadas para o cliente"]),
            ("T", "Teste", 'E', 0.3m, ["Teste de rodagem após o serviço", "Sem vazamento ou luz de alerta"]),
            ("E", "Entrega", 'D', 0.2m, ["Carro lavado e conferido com o cliente"]),
        ],
        'P' =>
        [
            ("R", "Recepção e checklist", 'E', 0.3m, ["Níveis conferidos", "Pneus e lataria vistoriados", "Pertences retirados do carro"]),
            ("X", "Execução", 'E', 2m, ["Peças conferidas com o orçamento", "Serviço executado", "Peças trocadas separadas para o cliente"]),
            ("T", "Teste", 'E', 0.3m, ["Teste de rodagem após o serviço", "Sem vazamento ou luz de alerta"]),
            ("E", "Entrega", 'D', 0.2m, ["Carro conferido com o cliente"]),
        ],
        _ =>
        [
            ("R", "Recepção e checklist", 'E', 0.2m, ["Níveis conferidos", "Pertences retirados do carro"]),
            ("X", "Execução", 'E', 0.5m, ["Serviço executado", "Teste feito"]),
            ("E", "Entrega", 'D', 0.1m, ["Carro conferido com o cliente"]),
        ],
    };

    /// <summary>Quantas etapas o projeto avança por dia (a troca rápida fecha no mesmo dia; a revisão e o reparo levam dois ou três).</summary>
    public static int StagesPerDay(char template) => template switch
    {
        'T' => 3,
        'P' => 2,
        _ => 2,
    };

    private static readonly string[] FirstNames =
    [
        "Adriana", "Alberto", "Aline", "Amanda", "André", "Antônio", "Bianca", "Bruno", "Camila", "Carla", "Cláudio", "Cristina", "Daniel", "Débora", "Diego", "Eduardo",
        "Elaine", "Fábio", "Fernanda", "Flávio", "Gabriela", "Gustavo", "Helena", "Igor", "Inês", "Jorge", "Juliana", "Karina", "Leandro", "Letícia", "Lucas", "Márcia",
        "Marcelo", "Natália", "Nelson", "Olívia", "Otávio", "Patrícia", "Paulo", "Priscila", "Rafaela", "Renato", "Rita", "Rodrigo", "Sandra", "Sérgio", "Tatiana",
        "Thiago", "Valéria", "Vítor", "Wagner", "Yara", "Ademir", "Beatriz", "Caio", "Denise", "Emerson", "Fátima", "Geraldo", "Heloísa",
    ];

    private static readonly string[] LastNames = ["Exemplo", "Amostra", "Modelo"];

    /// <summary>180 clientes pessoa (60 nomes × 3 sobrenomes de teste).</summary>
    public static IReadOnlyList<string> People { get; } = [.. LastNames.SelectMany(last => FirstNames.Select(first => $"{first} {last}"))];

    /// <summary>As 4 frotas (razão social, quantidade de veículos, fatura mensal de manutenção preventiva).</summary>
    public static readonly IReadOnlyList<(string Name, string Trade, int Vehicles, decimal Monthly)> Fleets =
    [
        ("Transportes Amostra Ltda", "Transportes Amostra", 9, 7_200m),
        ("Entregas Modelo Ltda", "Entregas Modelo", 6, 6_000m),
        ("Locadora Exemplo Ltda", "Locadora Exemplo", 5, 4_500m),
        ("Serviços de Campo Fictícia Ltda", "Serviços de Campo", 4, 3_600m),
    ];

    public static readonly IReadOnlyList<string> Suppliers =
    [
        "Autopeças Fictícia Distribuidora Ltda", "Baterias Modelo Ltda", "Pneus e Rodas Amostra Ltda", "Lubrificantes Exemplo Ltda", "Freios e Embreagens Fictícia Ltda",
        "Suspensão Modelo Distribuidora Ltda", "Elétrica Automotiva Amostra Ltda", "Filtros Exemplo Distribuidora Ltda", "Peças Importadas Fictícia Ltda",
    ];

    public const string Landlord = "Imobiliária Exemplo Ltda";
    public const string Energy = "Companhia de Energia Exemplo S.A.";
    public const string Accountant = "Contabilidade Exemplo Ltda";
    public const string Payroll = "Folha de pagamento (lançamento mensal)";
    public const string Taxes = "Guias de impostos (lançamento mensal)";

    /// <summary>Despesas fixas do mês: parte, descrição, valor, dia de vencimento, conta do plano (3.1 pessoal, 3.2 ocupação, 3.3 administrativas, 3.6 impostos).</summary>
    public static readonly IReadOnlyList<(string Party, string Description, decimal Amount, int DueDay, string Account)> MonthlyBills =
    [
        (Payroll, "Folha dos 6 funcionários, encargos e comissão dos mecânicos", 24_500m, 5, "3.1"),
        (Landlord, "Aluguel da oficina", 6_000m, 10, "3.2"),
        (Energy, "Energia elétrica", 1_800m, 15, "3.2"),
        (Accountant, "Honorários da contabilidade", 900m, 20, "3.3"),
        (Taxes, "DAS do Simples Nacional", 5_800m, 20, "3.6"),
    ];

    public static readonly IReadOnlyList<WorkshopEmployee> Employees =
    [
        new("Carlos Exemplo", "Mecânico", 3_800m, Mechanic, 1, new DateOnly(1986, 3, 12)),
        new("Dario Amostra", "Mecânico", 3_600m, null, 2, new DateOnly(1990, 7, 21)),
        new("Edson Modelo", "Mecânico", 3_400m, null, 3, new DateOnly(1993, 11, 2)),
        new("Fabiana Exemplo", "Atendente", 2_600m, Sales, 4, new DateOnly(1995, 5, 30)),
        new("Gisele Amostra", "Auxiliar administrativo", 2_900m, Finance, 5, new DateOnly(1989, 1, 17)),
        new("Heitor Modelo", "Auxiliar de estoque", 2_500m, Stock, 6, new DateOnly(1998, 9, 8)),
    ];

    public static readonly IReadOnlyList<(string Name, string Cbo)> Positions =
    [
        ("Mecânico", "9141-05"), ("Atendente", "4221-05"), ("Auxiliar administrativo", "4110-05"), ("Auxiliar de estoque", "4141-05"),
    ];

    /// <summary>Os 210 veículos: 24 das frotas (9, 6, 5 e 4) e 186 dos clientes pessoa (um para cada, e um segundo para os 6 primeiros). Placas Mercosul na faixa "ZZ" (fictícias).</summary>
    public static IReadOnlyList<WorkshopVehicle> Vehicles { get; } = BuildVehicles();

    private static List<WorkshopVehicle> BuildVehicles()
    {
        var list = new List<WorkshopVehicle>();
        var rnd = new Random(8008);
        string Plate(int n) => string.Create(CultureInfo.InvariantCulture, $"ZZ{(char)('A' + (n % 26))}{n % 10}{(char)('A' + ((n / 26) % 26))}{(n * 7) % 100:00}");
        for (var f = 0; f < Fleets.Count; f++)
        {
            for (var v = 0; v < Fleets[f].Vehicles; v++)
            {
                list.Add(new(Plate(list.Count + 1), f == 3 ? 3 : (f == 1 ? 5 : rnd.Next(0, 6)), 2014 + rnd.Next(0, 9), -(f + 1)));
            }
        }

        for (var p = 0; list.Count < 210; p++)
        {
            list.Add(new(Plate(list.Count + 1), rnd.Next(0, 6), 2010 + rnd.Next(0, 14), p % People.Count));
        }

        return list;
    }

    /// <summary>Hash estável (FNV-1a) para decisões por projeto sem estado entre os dias.</summary>
    public static int Hash(string text, int salt = 0)
    {
        unchecked
        {
            var h = (int)2166136261 ^ salt;
            foreach (var c in text)
            {
                h = (h ^ c) * 16777619;
            }

            return h & 0x7FFFFFFF;
        }
    }
}
