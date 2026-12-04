namespace BemAqui.Configurator.Domain.RuleKinds;

/// <summary>
/// Os tipos de regra pronta do produto, na ordem de exibição (plano §4.1 com os ajustes da revisão §3.1). Cada um é versão 1; quando um
/// gerador mudar, a versão nova entra ao lado e a antiga continua aqui (CA 6). Conteúdo estático do produto, igual para todo tenant.
/// </summary>
internal static class RuleKindDefinitions
{
    private static readonly RuleSite[] CalcAndQuantity = [RuleSite.Calculation, RuleSite.Quantity];
    private static readonly RuleSite[] Lookups = [RuleSite.Calculation, RuleSite.Quantity, RuleSite.Item, RuleSite.Product];
    private static readonly RuleSite[] ItemSites = [RuleSite.Item, RuleSite.Product];
    private static readonly RuleSite[] AllSites = [RuleSite.Calculation, RuleSite.Quantity, RuleSite.Item, RuleSite.Product, RuleSite.Condition, RuleSite.Check];

    private static readonly ChoiceSpec[] Operators =
    [
        new("eq", "é igual a"),
        new("ne", "é diferente de"),
        new("lt", "é menor que"),
        new("le", "é menor ou igual a"),
        new("gt", "é maior que"),
        new("ge", "é maior ou igual a"),
    ];

    private static readonly ChoiceSpec[] Links = [new("all", "todas"), new("any", "qualquer uma")];

    private static FieldSpec Operand(string name, string label, bool required = true, string? @default = null, string? hint = null) =>
        new(name, label, "operand", required, @default, Hint: hint);

    private static FieldSpec[] ConditionFields() =>
    [
        new("left", "Pergunta, constante ou cálculo", "reference"),
        new("op", "Comparação", "choice", Choices: Operators),
        new("right", "Comparar com", "value", Hint: "Um número, um texto, sim ou não, ou outra pergunta, constante ou cálculo."),
    ];

    private static FieldSpec Conditions(int max = 3) =>
        new("conditions", "Condições", "list", MinItems: 1, MaxItems: max, Fields: ConditionFields());

    private static FieldSpec Link() =>
        new("link", "Ligação das condições", "choice", false, "all", Choices: Links);

    private static FieldSpec[] CaseFields(string valueType) =>
    [
        Conditions(),
        Link(),
        new("value", "Valor do caso", valueType),
    ];

    public static IReadOnlyList<RuleKindDefinition> All { get; } =
    [
        new()
        {
            Kind = "Always", Version = 1, Name = "Sempre", Explanation = "A linha entra em todo cálculo.", Example = "sempre",
            Sites = [RuleSite.Condition], Fields = [], IsReadyRule = false, Build = RuleGenerators.Always,
        },
        new()
        {
            Kind = "FixedItem", Version = 1, Name = "Item fixo", Explanation = "Sempre o mesmo item do Estoque.", Example = "PAR-0001 - Parafuso",
            Sites = ItemSites, Fields = [new("item", "Item", "value")], IsReadyRule = false, Build = RuleGenerators.FixedItem,
        },
        new()
        {
            Kind = "Fixed", Version = 1, Name = "Quantidade fixa", Explanation = "Sempre a mesma quantidade.", Example = "4",
            Sites = CalcAndQuantity,
            Fields = [new("quantity", "Quantidade", "number", Min: 0, MinExclusive: true, Max: 999_999_999_999m, Decimals: 4)],
            Build = RuleGenerators.Fixed,
        },
        new()
        {
            Kind = "PerUnit", Version = 1, Name = "Uma por…", Explanation = "Multiplica uma pergunta ou cálculo por um número (multiplicar por).", Example = "2 por folha",
            Sites = CalcAndQuantity,
            Fields =
            [
                new("base", "Uma por", "reference"),
                new("multiplier", "Multiplicar por", "number", false, "1", Min: 0, MinExclusive: true, Max: 999_999_999_999m, Decimals: 4),
            ],
            Build = RuleGenerators.PerUnit,
        },
        new()
        {
            Kind = "SimpleMath", Version = 1, Name = "Conta simples",
            Explanation = "Soma, subtrai, multiplica ou divide até 3 valores, com um par de parênteses opcional.", Example = "(paradas − 1) × pé-direito",
            Sites = CalcAndQuantity,
            Fields =
            [
                new("terms", "Valores", "operand_list", MinItems: 2, MaxItems: 3),
                new("operators", "Operações entre os valores", "choice_list", MinItems: 1, MaxItems: 2,
                    Choices: [new("add", "+"), new("subtract", "−"), new("multiply", "×"), new("divide", "÷")]),
                new("group", "Calcular primeiro", "choice", false, "none",
                    Choices: [new("none", "Na ordem de sempre"), new("first_two", "Os dois primeiros"), new("last_two", "Os dois últimos")],
                    Hint: "Só com 3 valores."),
            ],
            Build = RuleGenerators.SimpleMath,
        },
        new()
        {
            Kind = "LengthWithAllowance", Version = 1, Name = "Comprimento com folga",
            Explanation = "Uma medida com folga, multiplicada, com margem em %.", Example = "(largura + 0,2) × 2, com 10% de margem",
            Sites = CalcAndQuantity,
            Fields =
            [
                Operand("measure", "Medida"),
                Operand("allowance", "Folga", false, "0"),
                Operand("multiplier", "Multiplicador", false, "1"),
                Operand("margin", "Margem (%)", false, "0"),
            ],
            Build = RuleGenerators.LengthWithAllowance,
        },
        new()
        {
            Kind = "PiecesPerLength", Version = 1, Name = "Peças por comprimento",
            Explanation = "Quantas peças inteiras cobrem um comprimento, em uma ou mais linhas, com peças extras.", Example = "peças de 6 para cobrir a largura, em 2 linhas",
            Sites = CalcAndQuantity,
            Fields =
            [
                Operand("length", "Comprimento a cobrir"),
                Operand("size", "Tamanho da peça"),
                Operand("lines", "Linhas", false, "1"),
                Operand("extras", "Peças extras", false, "0"),
            ],
            Build = RuleGenerators.PiecesPerLength,
        },
        new()
        {
            Kind = "Area", Version = 1, Name = "Área", Explanation = "Largura por altura, com quantidade e perda em %.", Example = "largura × altura, com 8% de perda",
            Sites = CalcAndQuantity,
            Fields =
            [
                Operand("width", "Largura"),
                Operand("height", "Altura"),
                Operand("quantity", "Quantidade", false, "1"),
                Operand("loss", "Perda (%)", false, "0"),
            ],
            Build = RuleGenerators.Area,
        },
        new()
        {
            Kind = "BasePlusFactor", Version = 1, Name = "Fixo mais proporcional", Explanation = "Um valor fixo mais um fator vezes uma medida.", Example = "20 + 0,5 × peso",
            Sites = CalcAndQuantity,
            Fields = [Operand("fixed", "Valor fixo"), Operand("factor", "Fator"), Operand("measure", "Medida")],
            Build = RuleGenerators.BasePlusFactor,
        },
        new()
        {
            Kind = "MaxMin", Version = 1, Name = "O maior / o menor entre", Explanation = "O maior ou o menor de 2 a 4 valores.", Example = "o maior entre a polia do motor e 508",
            Sites = CalcAndQuantity,
            Fields =
            [
                new("mode", "Qual", "choice", Choices: [new("max", "O maior"), new("min", "O menor")]),
                new("values", "Valores", "operand_list", MinItems: 2, MaxItems: 4),
            ],
            Build = RuleGenerators.MaxMin,
        },
        new()
        {
            Kind = "ItemByCondition", Version = 1, Name = "Item conforme a condição", Explanation = "Um item ou outro, conforme até 3 condições, com \"senão\".",
            Example = "Freio progressivo quando velocidade > 1; senão Freio instantâneo",
            Sites = ItemSites,
            Fields =
            [
                new("cases", "Casos", "list", MinItems: 1, MaxItems: 3, Fields: CaseFields("value")),
                new("otherwise", "Senão", "value"),
            ],
            Build = RuleGenerators.ItemByCondition,
        },
        new()
        {
            Kind = "PickByRange", Version = 1, Name = "Escolher pela faixa", Explanation = "Lê de uma tabela por faixa a linha do valor comparado.",
            Example = "da tabela Motores, coluna Motor, pelo peso",
            Sites = Lookups,
            Fields = [new("table", "Tabela", "id"), new("column", "Coluna do resultado", "column"), Operand("value", "Valor comparado")],
            Build = RuleGenerators.PickByRange,
        },
        new()
        {
            Kind = "PickByCombination", Version = 1, Name = "Escolher pela combinação", Explanation = "Lê de uma tabela exata a linha da combinação das colunas \"Procurar por\".",
            Example = "da tabela Trilhos, por tipo de abertura e material",
            Sites = Lookups,
            Fields =
            [
                new("table", "Tabela", "id"),
                new("column", "Coluna do resultado", "column"),
                new("keys", "Valor de cada coluna \"Procurar por\"", "operand_list", MinItems: 1, MaxItems: 8, Hint: "Na ordem das colunas da tabela."),
            ],
            Build = RuleGenerators.PickByCombination,
        },
        new()
        {
            Kind = "ValueByCondition", Version = 1, Name = "Valor conforme a condição", Explanation = "Escolhe um número, texto ou sim/não por até 3 condições, com \"senão\".",
            Example = "2 quando Acabamento é Premium e largura ≤ 8; senão 1",
            Sites = CalcAndQuantity,
            Fields =
            [
                new("cases", "Casos", "list", MinItems: 1, MaxItems: 3, Fields: CaseFields("value")),
                new("otherwise", "Senão", "value"),
            ],
            Build = RuleGenerators.ValueByCondition,
        },
        new()
        {
            Kind = "InformedOrSuggested", Version = 1, Name = "Usar o informado ou o sugerido", Explanation = "A resposta de uma pergunta opcional, ou a sugestão quando ela não for respondida.",
            Example = "a velocidade informada ou a sugerida pela tabela",
            Sites = CalcAndQuantity,
            Fields = [new("question", "Pergunta opcional", "reference"), Operand("suggestion", "Valor sugerido")],
            Build = RuleGenerators.InformedOrSuggested,
        },
        new()
        {
            Kind = "OnlyWhen", Version = 1, Name = "Quando entra", Explanation = "A linha só entra quando até 3 condições são verdadeiras.", Example = "só quando Abertura é Automática",
            Sites = [RuleSite.Condition], Fields = [Conditions(), Link()], Build = RuleGenerators.OnlyWhen,
        },
        new()
        {
            Kind = "AtLeastTimes", Version = 1, Name = "A é pelo menos N vezes B", Explanation = "Confere que um valor é, no mínimo, N vezes outro.",
            Example = "o diâmetro da roldana é pelo menos 40 vezes o do cabo",
            Sites = [RuleSite.Check],
            Fields = [Operand("a", "A"), Operand("times", "N vezes"), Operand("b", "B")],
            Build = RuleGenerators.AtLeastTimes,
        },
        new()
        {
            Kind = "WithinRange", Version = 1, Name = "Valor dentro da faixa", Explanation = "Confere que um valor fica entre um mínimo e um máximo (um dos limites pode ficar vazio).",
            Example = "a largura fica entre 1 e 6",
            Sites = [RuleSite.Check],
            Fields = [Operand("value", "Valor"), Operand("min", "Mínimo", false), Operand("max", "Máximo", false)],
            Build = RuleGenerators.WithinRange,
        },
        new()
        {
            Kind = "ForbiddenCombination", Version = 1, Name = "Combinação não permitida", Explanation = "Barra uma combinação de 2 a 3 respostas.",
            Example = "não pode Abertura = Basculante com Material = Vidro",
            Sites = [RuleSite.Check],
            Fields =
            [
                new("pairs", "Respostas que não podem vir juntas", "list", MinItems: 2, MaxItems: 3,
                    Fields: [new("question", "Pergunta", "reference"), new("value", "Valor", "value")]),
            ],
            Build = RuleGenerators.ForbiddenCombination,
        },
        new()
        {
            Kind = "Free", Version = 1, Name = "Fórmula livre", Explanation = "Avançado: a expressão digitada, para o que nenhum tipo pronto cobre.",
            Example = "potencia * 1,2",
            Sites = AllSites, Fields = [new("formula", "Fórmula", "formula")], Build = RuleGenerators.Free,
        },
    ];
}
