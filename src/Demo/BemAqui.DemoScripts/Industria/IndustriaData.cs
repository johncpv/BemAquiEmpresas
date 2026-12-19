using BemAqui.Inventory.Contracts;
using BemAqui.Parties.Contracts;

namespace BemAqui.DemoScripts.Industria;

/// <summary>Tamanho do roteiro de fabricação (as mesmas 7 etapas, com horas padrão diferentes).</summary>
internal enum RoutingSize
{
    Heavy,
    Medium,
    Light,
}

/// <summary>Item do cadastro da empresa fictícia. <see cref="BaseCost"/> é o custo antes do aumento do aço; o saldo inicial entra por ele.</summary>
internal sealed record DemoItem(string Code, string Name, ItemType Type, string Unit, string? Ncm, string Category, decimal BaseCost, bool Steel, decimal OpeningQty, SupplyMode Supply = SupplyMode.Buy);

/// <summary>Componente fabricado (item "Fabricar") com a estrutura por unidade e o tamanho do roteiro.</summary>
internal sealed record DemoComponent(string Code, RoutingSize Size, bool Standard, IReadOnlyList<(string Item, decimal Qty)> Bom);

internal sealed record DemoParty(string Name, string? TradeName, PartyRoleKind Role, string City, string State, string Ibge, string Phone, string? Document = null);

/// <summary>Linha de componente no orçamento: o item fabricado, a quantidade e a descrição (uma OS por linha).</summary>
internal sealed record DemoQuoteLine(string Component, decimal Qty, string Description);

/// <summary>Como termina o orçamento no roteiro.</summary>
internal enum QuoteOutcome
{
    Contract,
    Refused,
    Negotiation,
}

/// <summary>
/// Um orçamento da história, com os dias relativos ao primeiro dia (dia 0 = D-90). Os que viram contrato trazem o plano do projeto: a compra do aço, o início
/// da fabricação, a instalação e o valor do instalador.
/// </summary>
internal sealed record DemoDeal(
    string Key, string Customer, string Configurator, IReadOnlyDictionary<string, string> Answers, IReadOnlyList<DemoQuoteLine> Components, int CreatedDay, int SentDay,
    QuoteOutcome Outcome, int DecisionDay, int DeliveryDays = 0, string? ProjectName = null, int PurchaseDay = 0, int FabricationFrom = 0, string? Installer = null,
    decimal InstallationValue = 0m, int? RevisionDay = null, bool Rework = false, int? OverdueFabricationParcelDay = null, int? SecondParcelDay = null);

internal sealed record DemoEmployee(string Name, string Position, decimal Salary, string? UserEmail, int CpfSeed, DateOnly Birth);

internal sealed record DemoPosition(string Name, string? Center, decimal HourlyCost, string Cbo);

/// <summary>Os dados da Amostra Plataformas e Estruturas (DEMO). Nomes inventados; nenhum parceiro, cliente ou fornecedor real.</summary>
internal static class IndustriaData
{
    public const string Domain = "@" + BemAqui.SharedKernel.DemoTenants.UserDomain;
    public const string Owner = BemAqui.SharedKernel.DemoTenants.OwnerEmail;
    public const string Finance = "financeiro" + Domain;
    public const string Sales = "vendas" + Domain;
    public const string Buyer = "compras" + Domain;
    public const string Stock = "estoque" + Domain;
    public const string Production = "producao" + Domain;

    public static string Operator(int i) => $"operador{i:00}{Domain}";

    /// <summary>Os 6 centros (postos) e as 7 etapas do roteiro; a etapa T (teste) é a de qualidade, no mesmo posto da expedição.</summary>
    public static readonly IReadOnlyList<string> Centers = ["Corte", "Solda", "Usinagem", "Pintura", "Montagem elétrica", "Teste e expedição"];

    public static readonly IReadOnlyList<(string Code, string Name, int Center, bool Quality)> Steps =
    [
        ("C", "Corte", 0, false), ("S", "Solda", 1, false), ("U", "Usinagem", 2, false), ("P", "Pintura", 3, false), ("M", "Montagem elétrica", 4, false),
        ("T", "Teste", 5, true), ("E", "Expedição", 5, false),
    ];

    /// <summary>Horas padrão por etapa (C, S, U, P, M, T, E). No pesado, P + M + T = 46 h: é o retrabalho do PC-2 quando o teste reprova a pintura.</summary>
    public static IReadOnlyList<decimal> Hours(RoutingSize size) => size switch
    {
        RoutingSize.Heavy => [14m, 28m, 8m, 24m, 16m, 6m, 4m],
        RoutingSize.Medium => [4m, 10m, 3m, 6m, 3m, 2m, 2m],
        _ => [2m, 3m, 1m, 2m, 2m, 1m, 1m],
    };

    public static string RoutingName(RoutingSize size) => size switch
    {
        RoutingSize.Heavy => "Roteiro de 7 etapas — equipamento",
        RoutingSize.Medium => "Roteiro de 7 etapas — conjunto médio",
        _ => "Roteiro de 7 etapas — conjunto leve",
    };

    public static readonly IReadOnlyList<DemoPosition> Positions =
    [
        new("Cortador", "Corte", 57m, "724315"),
        new("Soldador", "Solda", 66m, "724315"),
        new("Operador de usinagem", "Usinagem", 63m, "721215"),
        new("Pintor industrial", "Pintura", 57m, "723315"),
        new("Eletricista montador", "Montagem elétrica", 69m, "731305"),
        new("Expedidor", "Teste e expedição", 54m, "414215"),
        new("Supervisor de produção", "Teste e expedição", 87m, "720205"),
        new("Projetista", null, 78m, "318505"),
        new("Assistente administrativo", null, 45m, "411010"),
        new("Auxiliar de produção", "Corte", 42m, "784205"),
    ];

    /// <summary>Hora da etapa por cargo: as etapas de 0 a 5 e a expedição pelo cargo do posto; o teste (qualidade) pelo supervisor, que inspeciona.</summary>
    public static string PositionOfStep(int step) => step switch
    {
        5 => "Supervisor de produção",
        6 => "Expedidor",
        _ => Positions.First(p => p.Center == Centers[Steps[step].Center]).Name,
    };

    public static readonly IReadOnlyList<DemoEmployee> Employees =
    [
        new("Carlos Exemplo", "Cortador", 3_300m, Operator(1), 1, new(1988, 3, 12)),
        new("Diego Amostra", "Cortador", 3_200m, Operator(2), 2, new(1991, 7, 4)),
        new("Edson Modelo", "Soldador", 3_900m, Operator(3), 3, new(1985, 1, 22)),
        new("Fábio Exemplo", "Soldador", 3_800m, Operator(4), 4, new(1990, 11, 2)),
        new("Gilson Amostra", "Operador de usinagem", 3_700m, Operator(5), 5, new(1987, 5, 18)),
        new("Hugo Modelo", "Operador de usinagem", 3_600m, Operator(6), 6, new(1993, 9, 9)),
        new("Ícaro Exemplo", "Pintor industrial", 3_300m, Operator(7), 7, new(1989, 2, 27)),
        new("Jonas Amostra", "Pintor industrial", 3_250m, Operator(8), 8, new(1995, 6, 15)),
        new("Kléber Modelo", "Eletricista montador", 4_100m, Operator(9), 9, new(1984, 12, 3)),
        new("Leandro Exemplo", "Eletricista montador", 4_000m, Operator(10), 10, new(1992, 4, 21)),
        new("Mauro Amostra", "Expedidor", 3_100m, Operator(11), 11, new(1986, 8, 30)),
        new("Nélson Modelo", "Expedidor", 3_000m, Operator(12), 12, new(1994, 10, 11)),
        new("Marcos Exemplo", "Supervisor de produção", 5_500m, Production, 13, new(1980, 6, 1)),
        new("Rafael Exemplo", "Assistente administrativo", 4_200m, Sales, 14, new(1990, 1, 14)),
        new("Helena Amostra", "Assistente administrativo", 4_600m, Finance, 15, new(1983, 3, 8)),
        new("Sílvia Modelo", "Assistente administrativo", 3_900m, Buyer, 16, new(1991, 12, 19)),
        new("Bruno Amostra", "Assistente administrativo", 3_200m, Stock, 17, new(1996, 2, 5)),
        new("Paulo Modelo", "Projetista", 6_000m, null, 18, new(1982, 7, 25)),
        new("Lúcia Exemplo", "Assistente administrativo", 3_000m, null, 19, new(1997, 9, 13)),
        new("Otávio Amostra", "Auxiliar de produção", 2_400m, null, 20, new(1999, 4, 2)),
        new("Pedro Modelo", "Auxiliar de produção", 2_400m, null, 21, new(2000, 11, 28)),
        new("Quitéria Exemplo", "Assistente administrativo", 2_800m, null, 22, new(1985, 5, 6)),
    ];

    private const string Steel = "Aço";

    private static DemoItem S(string code, string name, string unit, decimal cost, string ncm = "72163100") => new(code, name, ItemType.RawMaterial, unit, ncm, Steel, cost, true, 2m);

    private static DemoItem R(string code, string name, string unit, decimal cost, string category, string ncm, decimal opening) => new(code, name, ItemType.RawMaterial, unit, ncm, category, cost, false, opening);

    private static DemoItem C(string code, string name, decimal cost, string category, string ncm, decimal opening) => new(code, name, ItemType.Component, "UN", ncm, category, cost, false, opening);

    private static DemoItem M(string code, string name) => new(code, name, ItemType.Component, "UN", "73089090", "Conjuntos fabricados", 0m, false, 0m, SupplyMode.Make);

    /// <summary>Os itens com papel na história (aço, componentes, acabamento, produtos e conjuntos); o resto do cadastro sai de <see cref="FillerItems"/>.</summary>
    public static readonly IReadOnlyList<DemoItem> CoreItems =
    [
        new("PC-STD", "Plataforma de carga PC", ItemType.Finished, "UN", "84281000", "Produtos", 0m, false, 0m),
        new("MZ-STD", "Mezanino metálico MZ", ItemType.Finished, "UN", "73089010", "Produtos", 0m, false, 0m),
        S("PERF-U150", "Perfil U 150 mm", "M", 150m),
        S("PERF-U200", "Perfil U 200 mm", "M", 220m),
        S("VIGA-W200", "Viga W 200", "M", 290m),
        S("VIGA-W250", "Viga W 250", "M", 380m),
        S("TUBO-Q80", "Tubo quadrado 80 mm", "M", 120m, "73066100"),
        S("TUBO-Q100", "Tubo quadrado 100 mm", "M", 165m, "73066100"),
        S("CANT-50", "Cantoneira 50 mm", "M", 45m),
        S("CANT-75", "Cantoneira 75 mm", "M", 70m),
        S("CHAPA-X475", "Chapa xadrez 4,75 mm", "M2", 430m, "72085100"),
        S("CHAPA-L63", "Chapa lisa 6,3 mm", "M2", 520m, "72085100"),
        S("CHAPA-L95", "Chapa lisa 9,5 mm", "M2", 760m, "72085100"),
        S("BARRA-CH", "Barra chata 2 pol.", "M", 38m, "72142000"),
        C("MOTOR-R5", "Motorredutor 5 cv", 9_800m, "Tração", "85015210", 6m),
        C("MOTOR-R75", "Motorredutor 7,5 cv", 12_600m, "Tração", "85015220", 3m),
        C("POLIA-300", "Polia 300 mm", 1_450m, "Tração", "84834010", 12m),
        R("CABO-A12", "Cabo de aço 12 mm", "M", 28m, "Tração", "73121090", 300m),
        C("CLP-12", "Controlador lógico 12 E/S", 4_200m, "Elétrica", "85371020", 6m),
        C("CONT-25", "Contator 25 A", 380m, "Elétrica", "85364900", 40m),
        C("FIM-CURSO", "Chave fim de curso", 160m, "Elétrica", "85365090", 50m),
        R("CABO-PP4", "Cabo elétrico PP 4 vias", "M", 14m, "Elétrica", "85444900", 600m),
        C("BOTAO-IND", "Botão industrial", 95m, "Elétrica", "85365090", 80m),
        C("SINALEIRO", "Sinaleiro de pavimento", 120m, "Elétrica", "85311090", 30m),
        R("TINTA-EP", "Tinta epóxi industrial", "L", 160m, "Acabamento", "32089010", 500m),
        R("PRIMER", "Fundo anticorrosivo", "L", 70m, "Acabamento", "32089010", 320m),
        R("DILUENTE", "Diluente epóxi", "L", 32m, "Acabamento", "38140090", 120m),
        R("ELETRODO", "Eletrodo de solda", "KG", 38m, "Solda", "83111000", 300m),
        C("DOBRADICA", "Dobradiça industrial", 65m, "Ferragens", "83021000", 60m),
        C("FECHO-PORTA", "Fecho eletromecânico de porta", 240m, "Ferragens", "83014000", 20m),
        M("TOR", "Torre de colunas"),
        M("EST", "Estrado da plataforma"),
        M("PPV", "Portão de pavimento"),
        M("BOT", "Botoeira de pavimento"),
        M("QCM", "Quadro de comando montado"),
        M("GCO", "Guarda-corpo modular"),
        M("ENC", "Enclausuramento da caixa"),
        M("VGP", "Viga principal do mezanino"),
        M("PIL", "Pilar do mezanino"),
        M("PSX", "Painel de piso em chapa xadrez"),
        M("ESC", "Escada com corrimão"),
        M("ROD", "Rodapé e rodameio"),
    ];

    /// <summary>Parafusaria, consumíveis e EPI até completar os 160 itens (sem papel na história; dão corpo ao cadastro).</summary>
    public static IReadOnlyList<DemoItem> FillerItems()
    {
        var list = new List<DemoItem>();
        foreach (var size in new[] { 8, 10, 12, 16, 20, 24 })
        {
            foreach (var length in new[] { 30, 50, 70, 100 })
            {
                list.Add(new($"PAR-M{size}X{length}", $"Parafuso sextavado M{size} x {length} mm", ItemType.Consumable, "UN", null, "Parafusaria", 0.4m * size + (0.02m * length), false, 400m));
            }

            list.Add(new($"POR-M{size}", $"Porca sextavada M{size}", ItemType.Consumable, "UN", null, "Parafusaria", 0.15m * size, false, 800m));
            list.Add(new($"ARR-M{size}", $"Arruela lisa M{size}", ItemType.Consumable, "UN", null, "Parafusaria", 0.06m * size, false, 800m));
            list.Add(new($"CHU-M{size}", $"Chumbador mecânico M{size}", ItemType.Consumable, "UN", null, "Parafusaria", 1.2m * size, false, 120m));
        }

        string[] consumables =
        [
            "Disco de corte 7 pol.", "Disco de desbaste 7 pol.", "Lixa grão 80", "Lixa grão 120", "Arame MIG 1,0 mm", "Gás de proteção (cilindro)", "Pincel 3 pol.", "Rolo de pintura",
            "Fita crepe", "Estopa", "Desengraxante", "Spray antirrespingo", "Broca HSS 10 mm", "Broca HSS 14 mm", "Serra copo 40 mm", "Rebite repuxo", "Abraçadeira de nylon",
            "Terminal elétrico", "Eletroduto corrugado", "Canaleta elétrica", "Trilho DIN", "Etiqueta de identificação", "Graxa de lítio", "Óleo de corte",
        ];
        list.AddRange(consumables.Select((n, i) => new DemoItem($"CON-{i + 1:000}", n, ItemType.Consumable, "UN", null, "Consumíveis", 8m + (i * 3.5m), false, 200m)));
        string[] epi = ["Luva de raspa", "Óculos de proteção", "Protetor auricular", "Máscara de solda", "Avental de raspa", "Capacete", "Botina de segurança", "Respirador PFF2", "Manga de raspa", "Cinto paraquedista"];
        list.AddRange(epi.Select((n, i) => new DemoItem($"EPI-{i + 1:000}", n, ItemType.Consumable, "UN", null, "EPI", 15m + (i * 9m), false, 60m)));
        var missing = 160 - CoreItems.Count - list.Count;
        for (var i = 0; i < missing; i++)
        {
            list.Add(new($"FER-{i + 1:000}", $"Ferramenta de bancada {i + 1}", ItemType.Consumable, "UN", null, "Ferramentas", 45m + (i * 11m), false, 4m));
        }

        return list.Take(160 - CoreItems.Count).ToList();
    }

    /// <summary>Componentes fabricados. Os três padrão (portão, quadro e guarda-corpo) têm estrutura padrão liberada no cadastro.</summary>
    public static readonly IReadOnlyList<DemoComponent> Components =
    [
        new("PPV", RoutingSize.Medium, true, [("TUBO-Q80", 10m), ("CHAPA-L63", 2m), ("CANT-50", 8m), ("DOBRADICA", 3m), ("FECHO-PORTA", 1m), ("TINTA-EP", 2m)]),
        new("QCM", RoutingSize.Light, true, [("CHAPA-L63", 0.8m), ("CLP-12", 1m), ("CONT-25", 6m), ("CABO-PP4", 40m), ("BOTAO-IND", 4m)]),
        new("GCO", RoutingSize.Light, true, [("TUBO-Q80", 12m), ("CANT-50", 10m), ("BARRA-CH", 12m), ("TINTA-EP", 2m)]),
        new("TOR", RoutingSize.Medium, false, [("PERF-U200", 18m), ("TUBO-Q80", 24m), ("CANT-75", 20m), ("CHAPA-L63", 1m), ("TINTA-EP", 6m), ("PRIMER", 4m)]),
        new("EST", RoutingSize.Medium, false, [("VIGA-W200", 10m), ("CHAPA-X475", 6m), ("CANT-50", 16m), ("BARRA-CH", 10m), ("TINTA-EP", 4m), ("PRIMER", 3m)]),
        new("BOT", RoutingSize.Light, false, [("CHAPA-L63", 0.25m), ("BOTAO-IND", 3m), ("SINALEIRO", 1m), ("CABO-PP4", 12m)]),
        new("ENC", RoutingSize.Medium, false, [("CHAPA-L63", 8m), ("CANT-50", 30m), ("TUBO-Q80", 16m), ("TINTA-EP", 5m), ("PRIMER", 4m)]),
        new("VGP", RoutingSize.Medium, false, [("VIGA-W250", 12m), ("CHAPA-L95", 0.5m), ("TINTA-EP", 3m)]),
        new("PIL", RoutingSize.Medium, false, [("TUBO-Q100", 4m), ("CHAPA-L95", 0.25m), ("TINTA-EP", 1m)]),
        new("PSX", RoutingSize.Medium, false, [("CHAPA-X475", 2m), ("CANT-50", 6m)]),
        new("ESC", RoutingSize.Medium, false, [("PERF-U150", 8m), ("CHAPA-X475", 1.5m), ("TUBO-Q80", 10m), ("TINTA-EP", 2m)]),
        new("ROD", RoutingSize.Light, false, [("BARRA-CH", 30m), ("CANT-50", 10m)]),
    ];

    public static DemoComponent Component(string code) => Components.First(c => c.Code == code);

    /// <summary>Material do equipamento configurado, pela mesma regra do configurador (para a compra do aço do projeto).</summary>
    public static IReadOnlyList<(string Item, decimal Qty)> EquipmentMaterial(string configurator, IReadOnlyDictionary<string, string> answers)
    {
        decimal A(string key) => decimal.Parse(answers[key], System.Globalization.CultureInfo.InvariantCulture);
        var painted = answers["acabamento"] == "Pintura";
        if (configurator == "PC")
        {
            var list = new List<(string, decimal)>
            {
                ("PERF-U200", A("curso") * 6), ("VIGA-W250", A("capacidade") * 0.008m), ("CHAPA-L95", A("capacidade") * 0.002m), ("TUBO-Q100", A("curso") * 4),
                ("CHAPA-X475", A("capacidade") * 0.003m), (A("capacidade") > 2000 ? "MOTOR-R75" : "MOTOR-R5", 1m), ("POLIA-300", 2m), ("CABO-A12", A("curso") * 5), ("FIM-CURSO", A("paradas") * 2),
            };
            if (painted)
            {
                list.Add(("TINTA-EP", A("curso") * 5));
                list.Add(("PRIMER", A("curso") * 3));
            }

            return list;
        }

        var mz = new List<(string, decimal)>
        {
            (A("carga") > 500 ? "VIGA-W250" : "VIGA-W200", A("area") * 0.9m), ("PERF-U200", A("area") * 0.6m), ("TUBO-Q100", A("altura") * 8), ("CHAPA-X475", A("area") * 0.2m),
            ("CHAPA-L95", 2m), ("ELETRODO", A("area") * 0.5m),
        };
        if (painted)
        {
            mz.Add(("TINTA-EP", A("area") * 0.4m));
            mz.Add(("PRIMER", A("area") * 0.25m));
        }

        return mz;
    }

    public static readonly IReadOnlyList<DemoParty> Customers =
    [
        new("Supermercado Fictício do Vale Ltda", "Supermercado Fictício do Vale", PartyRoleKind.Customer, "Taubaté", "SP", "3554102", "(11) 5550-0101"),
        new("Logística Exemplo Ltda", "Logística Exemplo", PartyRoleKind.Customer, "Jacareí", "SP", "3524402", "(11) 5550-0102"),
        new("Atacado Modelo do Norte Ltda", "Atacado Modelo do Norte", PartyRoleKind.Customer, "Guarulhos", "SP", "3518800", "(11) 5550-0103"),
        new("Frigorífico Amostra Sul Ltda", "Frigorífico Amostra Sul", PartyRoleKind.Customer, "Campinas", "SP", "3509502", "(11) 5550-0104"),
        new("Gráfica Exemplo Paulista Ltda", "Gráfica Exemplo Paulista", PartyRoleKind.Customer, "São Paulo", "SP", "3550308", "(11) 5550-0105"),
        new("Metalúrgica Fictícia Leste Ltda", "Metalúrgica Fictícia Leste", PartyRoleKind.Customer, "Mogi das Cruzes", "SP", "3530607", "(11) 5550-0106"),
        new("Distribuidora Modelo de Bebidas Ltda", "Bebidas Modelo", PartyRoleKind.Customer, "Sorocaba", "SP", "3552205", "(11) 5550-0107"),
        new("Hospital Amostra Central", "Hospital Amostra", PartyRoleKind.Customer, "São José dos Campos", "SP", "3549904", "(11) 5550-0108"),
        new("Autopeças Exemplo do Vale Ltda", "Autopeças Exemplo", PartyRoleKind.Customer, "Pindamonhangaba", "SP", "3538006", "(11) 5550-0109"),
        new("Moinho Fictício Ltda", "Moinho Fictício", PartyRoleKind.Customer, "Jundiaí", "SP", "3525904", "(11) 5550-0110"),
        new("Cooperativa Amostra Agrícola", "Coop Amostra", PartyRoleKind.Customer, "Ribeirão Preto", "SP", "3543402", "(11) 5550-0111"),
        new("Têxtil Modelo Ltda", "Têxtil Modelo", PartyRoleKind.Customer, "Americana", "SP", "3501608", "(11) 5550-0112"),
        new("Farmácia Exemplo Distribuição Ltda", "Farmácia Exemplo", PartyRoleKind.Customer, "Barueri", "SP", "3505708", "(11) 5550-0113"),
        new("Shopping Fictício Center", "Shopping Fictício", PartyRoleKind.Customer, "Santo André", "SP", "3547809", "(11) 5550-0114"),
        new("Laticínios Amostra Ltda", "Laticínios Amostra", PartyRoleKind.Customer, "Lorena", "SP", "3527207", "(11) 5550-0115"),
        new("Indústria de Embalagens Exemplo Ltda", "Embalagens Exemplo", PartyRoleKind.Customer, "Osasco", "SP", "3534401", "(11) 5550-0116"),
        new("Construtora Modelo Alta Ltda", "Construtora Modelo", PartyRoleKind.Customer, "Santos", "SP", "3548500", "(11) 5550-0117"),
        new("Centro de Distribuição Fictício Ltda", "CD Fictício", PartyRoleKind.Customer, "Cajamar", "SP", "3509205", "(11) 5550-0118"),
        new("Padaria Industrial Amostra Ltda", "Padaria Amostra", PartyRoleKind.Customer, "São Bernardo do Campo", "SP", "3548708", "(11) 5550-0119"),
        new("Química Exemplo Ltda", "Química Exemplo", PartyRoleKind.Customer, "Paulínia", "SP", "3536505", "(11) 5550-0120"),
        new("Móveis Modelo Ltda", "Móveis Modelo", PartyRoleKind.Customer, "Votuporanga", "SP", "3557105", "(11) 5550-0121"),
        new("Hotel Fictício Serra Azul", "Hotel Fictício", PartyRoleKind.Customer, "Campos do Jordão", "SP", "3509700", "(11) 5550-0122"),
        new("Escola Técnica Amostra", "Escola Amostra", PartyRoleKind.Customer, "Taubaté", "SP", "3554102", "(11) 5550-0123"),
        new("Transportadora Exemplo Rápido Ltda", "Exemplo Rápido", PartyRoleKind.Customer, "Caçapava", "SP", "3508504", "(11) 5550-0124"),
    ];

    public const string SteelNorth = "Distribuidora Fictícia de Aço Norte Ltda";
    public const string SteelSouth = "Distribuidora Fictícia de Aço Sul Ltda";
    public const string SteelEast = "Distribuidora Fictícia de Aço Leste Ltda";
    public const string Landlord = "Imobiliária Fictícia Galpões Ltda";
    public const string Energy = "Companhia Fictícia de Energia";

    public static readonly IReadOnlyList<DemoParty> Suppliers =
    [
        new(SteelNorth, "Aço Norte (fictícia)", PartyRoleKind.Supplier, "São Paulo", "SP", "3550308", "(11) 5550-0131"),
        new(SteelSouth, "Aço Sul (fictícia)", PartyRoleKind.Supplier, "São Bernardo do Campo", "SP", "3548708", "(11) 5550-0132"),
        new(SteelEast, "Aço Leste (fictícia)", PartyRoleKind.Supplier, "Mogi das Cruzes", "SP", "3530607", "(11) 5550-0133"),
        new("Distribuidora Fictícia de Aço Oeste Ltda", "Aço Oeste (fictícia)", PartyRoleKind.Supplier, "Sorocaba", "SP", "3552205", "(11) 5550-0134"),
        new("Distribuidora Fictícia de Motores Ltda", "Motores Fictícia", PartyRoleKind.Supplier, "Guarulhos", "SP", "3518800", "(11) 5550-0135"),
        new("Comercial Exemplo de Redutores Ltda", "Redutores Exemplo", PartyRoleKind.Supplier, "Diadema", "SP", "3513801", "(11) 5550-0136"),
        new("Distribuidora Fictícia de Material Elétrico Ltda", "Elétrica Fictícia", PartyRoleKind.Supplier, "Campinas", "SP", "3509502", "(11) 5550-0137"),
        new("Automação Modelo Ltda", "Automação Modelo", PartyRoleKind.Supplier, "São José dos Campos", "SP", "3549904", "(11) 5550-0138"),
        new("Distribuidora Fictícia de Tintas Ltda", "Tintas Fictícia", PartyRoleKind.Supplier, "Jundiaí", "SP", "3525904", "(11) 5550-0139"),
        new("Revestimentos Amostra Ltda", "Revestimentos Amostra", PartyRoleKind.Supplier, "Taubaté", "SP", "3554102", "(11) 5550-0140"),
        new("Distribuidora Fictícia de Parafusos Ltda", "Parafusos Fictícia", PartyRoleKind.Supplier, "Santo André", "SP", "3547809", "(11) 5550-0141"),
        new("Ferragens Exemplo Ltda", "Ferragens Exemplo", PartyRoleKind.Supplier, "Osasco", "SP", "3534401", "(11) 5550-0142"),
        new("Distribuidora Fictícia de Gases Ltda", "Gases Fictícia", PartyRoleKind.Supplier, "Paulínia", "SP", "3536505", "(11) 5550-0143"),
        new("Distribuidora Fictícia de EPI Ltda", "EPI Fictícia", PartyRoleKind.Supplier, "Barueri", "SP", "3505708", "(11) 5550-0144"),
        new("Cabos de Aço Modelo Ltda", "Cabos Modelo", PartyRoleKind.Supplier, "Americana", "SP", "3501608", "(11) 5550-0145"),
        new("Transportes Fictícios do Vale Ltda", "Transportes Fictícios", PartyRoleKind.Supplier, "Jacareí", "SP", "3524402", "(11) 5550-0146"),
        new(Landlord, "Imobiliária Fictícia", PartyRoleKind.Supplier, "Taubaté", "SP", "3554102", "(11) 5550-0147"),
        new(Energy, "Energia Fictícia", PartyRoleKind.Supplier, "Taubaté", "SP", "3554102", "(11) 5550-0148"),
        new("Contabilidade Exemplo Ltda", "Contabilidade Exemplo", PartyRoleKind.Supplier, "Taubaté", "SP", "3554102", "(11) 5550-0149"),
        new("Manutenção Industrial Amostra Ltda", "Manutenção Amostra", PartyRoleKind.Supplier, "Caçapava", "SP", "3508504", "(11) 5550-0150"),
    ];

    public const string InstallerA = "Montagens Amostra Ltda";
    public const string InstallerB = "Instaladora Exemplo Ltda";

    public static readonly IReadOnlyList<DemoParty> Installers =
    [
        new(InstallerA, "Montagens Amostra", PartyRoleKind.Installer, "Taubaté", "SP", "3554102", "(11) 5550-0161"),
        new(InstallerB, "Instaladora Exemplo", PartyRoleKind.Installer, "São José dos Campos", "SP", "3549904", "(11) 5550-0162"),
        new("Técnica Modelo Montagens Ltda", "Técnica Modelo", PartyRoleKind.Installer, "Campinas", "SP", "3509502", "(11) 5550-0163"),
    ];

    public static IEnumerable<DemoParty> AllParties => Customers.Concat(Suppliers).Concat(Installers);

    /// <summary>
    /// Despesas fixas do mês (contas a pagar recorrentes). O dia do vencimento não é fixo no calendário: sai do dia da apresentação (o dia seguinte ao último da
    /// história) mais <c>Offset</c> dias (<see cref="BillDueDay"/>). Com o dia fixo (10, 15 e 20), o vale do caixa mudava de R$ −43 mil a R$ −104 mil conforme o
    /// dia do mês em que a vitrine era refeita (calibragem de 19/12/2026).
    /// </summary>
    public static readonly IReadOnlyList<(string Party, string Description, decimal Amount, int Offset, string Account)> MonthlyBills =
    [
        (Landlord, "Aluguel do galpão", 18_000m, 36, "3.2"),
        (Energy, "Energia elétrica da fábrica", 7_400m, 38, "3.2"),
        ("Contabilidade Exemplo Ltda", "Honorários da contabilidade", 2_900m, 40, "3.3"),
    ];

    /// <summary>
    /// Dia do mês do vencimento da conta fixa: o dia de (apresentação + <paramref name="offset"/>), limitado a 28 (fevereiro). Com o deslocamento de 34 a 41 dias,
    /// cada conta vence duas vezes antes da segunda parcela do aço do MZ-2 (apresentação + 43), nenhuma no vale e a terceira depois da parcela do MZ-2
    /// (apresentação + 52), qualquer que seja o dia da apresentação.
    /// </summary>
    public static int BillDueDay(DateOnly presentation, int offset) => Math.Min(presentation.AddDays(offset).Day, 28);

    private static Dictionary<string, string> Pc(int kg, int curso, int paradas, string acabamento = "Pintura") => new()
    {
        ["capacidade"] = kg.ToString(System.Globalization.CultureInfo.InvariantCulture), ["curso"] = curso.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["paradas"] = paradas.ToString(System.Globalization.CultureInfo.InvariantCulture), ["acabamento"] = acabamento,
    };

    private static Dictionary<string, string> Mz(int area, decimal altura, int carga, string acabamento = "Pintura") => new()
    {
        ["area"] = area.ToString(System.Globalization.CultureInfo.InvariantCulture), ["altura"] = altura.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["carga"] = carga.ToString(System.Globalization.CultureInfo.InvariantCulture), ["acabamento"] = acabamento,
    };

    private static readonly DemoQuoteLine[] PcFull =
    [
        new("TOR", 1m, "Torre de colunas"), new("EST", 1m, "Estrado da plataforma"), new("PPV", 3m, "Portões de pavimento"), new("BOT", 3m, "Botoeiras de pavimento"),
        new("QCM", 1m, "Quadro de comando"), new("GCO", 2m, "Guarda-corpos"), new("ENC", 1m, "Enclausuramento da caixa"),
    ];

    private static readonly DemoQuoteLine[] PcCompact =
    [
        new("TOR", 1m, "Torre de colunas"), new("EST", 1m, "Estrado da plataforma"), new("PPV", 2m, "Portões de pavimento"), new("BOT", 2m, "Botoeiras de pavimento"),
        new("QCM", 1m, "Quadro de comando"), new("GCO", 2m, "Guarda-corpos"),
    ];

    private static readonly DemoQuoteLine[] MzFull =
    [
        new("VGP", 2m, "Vigas principais"), new("PIL", 6m, "Pilares"), new("PSX", 12m, "Painéis de piso"), new("ESC", 1m, "Escada com corrimão"),
        new("GCO", 4m, "Guarda-corpos"), new("PPV", 1m, "Portão de carga"), new("ROD", 1m, "Rodapé e rodameio"),
    ];

    private static readonly DemoQuoteLine[] MzCompact =
    [
        new("VGP", 2m, "Vigas principais"), new("PIL", 4m, "Pilares"), new("PSX", 10m, "Painéis de piso"), new("ESC", 1m, "Escada com corrimão"),
        new("GCO", 3m, "Guarda-corpos"), new("PPV", 1m, "Portão de carga"),
    ];

    public const string Pc2Name = "PC-2 Logística Exemplo";

    /// <summary>
    /// Os 14 orçamentos: 5 contratos (PC-1 e PC-2 com o preço antigo do aço, que sobe 12% no dia 40 = D-50), 3 recusados e 6 em negociação. PC-1 e PC-2 entregues e
    /// instalados; MZ-1 em fabricação e atrasado (o aço chegou tarde); PC-3 em fabricação no prazo; MZ-2 em engenharia (BOM em revisão).
    /// </summary>
    public static readonly IReadOnlyList<DemoDeal> Deals =
    [
        new("PC-1", Customers[0].Name, "PC", Pc(2000, 6, 3), PcFull, 1, 2, QuoteOutcome.Contract, 5, DeliveryDays: 45, ProjectName: "PC-1 Supermercado Fictício do Vale",
            PurchaseDay: 6, FabricationFrom: 10, Installer: InstallerA, InstallationValue: 8_500m),
        new("PC-2", Customers[1].Name, "PC", Pc(2000, 6, 3), PcFull, 15, 16, QuoteOutcome.Contract, 20, DeliveryDays: 58, ProjectName: Pc2Name,
            PurchaseDay: 40, FabricationFrom: 42, Installer: InstallerA, InstallationValue: 8_500m, Rework: true, OverdueFabricationParcelDay: 80),
        new("R-1", Customers[5].Name, "PC", Pc(1000, 4, 2), PcCompact, 7, 8, QuoteOutcome.Refused, 18),
        new("R-2", Customers[6].Name, "MZ", Mz(80, 4.5m, 500), MzCompact, 26, 28, QuoteOutcome.Refused, 40),
        new("MZ-1", Customers[2].Name, "MZ", Mz(70, 4m, 750), MzFull, 44, 45, QuoteOutcome.Contract, 47, DeliveryDays: 38, ProjectName: "MZ-1 Atacado Modelo do Norte",
            PurchaseDay: 48, FabricationFrom: 72, Installer: InstallerB, InstallationValue: 12_000m),
        new("PC-3", Customers[3].Name, "PC", Pc(1500, 5, 2), PcCompact, 49, 50, QuoteOutcome.Contract, 53, DeliveryDays: 60, ProjectName: "PC-3 Frigorífico Amostra Sul",
            PurchaseDay: 66, FabricationFrom: 70, Installer: InstallerA, InstallationValue: 7_500m),
        new("R-3", Customers[7].Name, "PC", Pc(1000, 5, 3), PcCompact, 56, 58, QuoteOutcome.Refused, 72),
        new("N-1", Customers[8].Name, "PC", Pc(1500, 4, 2), PcCompact, 61, 62, QuoteOutcome.Negotiation, 0),
        new("MZ-2", Customers[4].Name, "MZ", Mz(60, 4m, 500), MzCompact, 65, 67, QuoteOutcome.Contract, 70, DeliveryDays: 70, ProjectName: "MZ-2 Gráfica Exemplo Paulista",
            PurchaseDay: 71, FabricationFrom: 999, Installer: InstallerB, InstallationValue: 11_000m, SecondParcelDay: 142),
        new("N-2", Customers[9].Name, "MZ", Mz(100, 5m, 750), MzFull, 64, 66, QuoteOutcome.Negotiation, 0, RevisionDay: 76),
        new("N-3", Customers[10].Name, "MZ", Mz(50, 3.5m, 500), MzCompact, 73, 74, QuoteOutcome.Negotiation, 0),
        new("N-4", Customers[11].Name, "PC", Pc(3000, 8, 3), PcFull, 78, 79, QuoteOutcome.Negotiation, 0),
        new("N-5", Customers[12].Name, "PC", Pc(2000, 5, 2), PcCompact, 82, 83, QuoteOutcome.Negotiation, 0, RevisionDay: 86),
        new("N-6", Customers[13].Name, "MZ", Mz(40, 3m, 500), MzCompact, 86, 87, QuoteOutcome.Negotiation, 0),
    ];

    /// <summary>Dia (índice) em que o aço sobe 12%: D-50, depois dos contratos do PC-1 e do PC-2.</summary>
    public const int SteelIncreaseDay = 40;

    public const decimal SteelIncrease = 1.12m;

    /// <summary>Fatores de preço das três distribuidoras de aço na cotação (Norte é a mais barata).</summary>
    public static readonly IReadOnlyList<(string Supplier, decimal Factor)> SteelQuotes = [(SteelNorth, 1.00m), (SteelSouth, 1.035m), (SteelEast, 1.06m)];

    /// <summary>Margem sobre o preço que a empresa aplica (modo margem): 28%.</summary>
    public const decimal TargetMarginPct = 28m;

    public const int HistoryDays = 90;

    /// <summary>Quanto a solda e a montagem dos conjuntos do PC-2 passam do padrão (a revisão do projeto engrossou a chapa).</summary>
    public const decimal Pc2LaborOverrun = 0.90m;

    /// <summary>Horas produtivas por posto por dia no roteiro (o resto do turno é preparação, limpeza e espera).</summary>
    public const decimal ProductiveHoursPerCenter = 6m;

    /// <summary>
    /// Saldo da conta na implantação financeira (dia 0). Era R$ 40 mil. Com a compra do aço do MZ-2 no dia 71 (era o 76), a segunda parcela abre o vale sempre 43 dias depois
    /// da apresentação, 9 dias antes da parcela do MZ-2; com as contas fixas pelo dia da apresentação, o vale fica em saldo inicial − R$ 143.775, e os R$ 106 mil o
    /// levam aos R$ −37.775 do roteiro em qualquer data (calibragem de 19/12/2026; antes ia de R$ −43 mil a R$ −104 mil).
    /// </summary>
    public const decimal OpeningCash = 106_000m;

    /// <summary>O investimento do trimestre: a dobradeira usada, em duas parcelas (dias 55 e 75).</summary>
    public const int InvestmentDay = 50;

    public const decimal InvestmentAmount = 150_000m;

    public const string InvestmentSupplier = "Manutenção Industrial Amostra Ltda";
}
