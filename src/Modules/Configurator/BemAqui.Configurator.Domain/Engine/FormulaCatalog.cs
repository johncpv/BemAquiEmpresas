namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Uma função da linguagem como a tela e a ajuda a mostram: assinatura, o que faz, um exemplo e o tipo do resultado (CFG-02d CA 3).</summary>
public sealed record FormulaFunctionDoc(string Name, string Signature, string Summary, string Example, string ResultType);

/// <summary>
/// Referência das funções da linguagem (03 §5), a fonte única do editor da fórmula livre e da ajuda. A lista é fechada e igual à do motor: o teste de
/// referência confere que cada função daqui existe no motor e que a ajuda cita todas.
/// </summary>
public static class FormulaCatalog
{
    private static readonly FormulaFunctionDoc[] Functions =
    [
        new("SE", "SE(condição; então; senão)", "Escolhe um dos dois resultados. Os dois têm o mesmo tipo.", "SE(largura > 2000; 2; 1)", "Any"),
        new("E", "E(a; b; …)", "Verdadeiro quando todas as condições são verdadeiras (2 a 8).", "E(largura > 1000; altura > 1000)", "Logical"),
        new("OU", "OU(a; b; …)", "Verdadeiro quando ao menos uma condição é verdadeira (2 a 8).", "OU(carga > limite; uso = \"Carga\")", "Logical"),
        new("NAO", "NAO(condição)", "Inverte a condição: verdadeiro vira falso e falso vira verdadeiro.", "NAO(INFORMADO(cor))", "Logical"),
        new("ARREDONDAR", "ARREDONDAR(x; casas)", "Arredonda para as casas decimais pedidas (0 a 6), meio para longe do zero.", "ARREDONDAR(area; 2)", "Number"),
        new("ARREDONDAR_PARA_CIMA", "ARREDONDAR_PARA_CIMA(x; casas)", "Sempre arredonda para longe do zero. Serve para contar peças inteiras.", "ARREDONDAR_PARA_CIMA(vao / barra; 0)", "Number"),
        new("ARREDONDAR_PARA_BAIXO", "ARREDONDAR_PARA_BAIXO(x; casas)", "Sempre arredonda para perto do zero.", "ARREDONDAR_PARA_BAIXO(vao / barra; 0)", "Number"),
        new("MINIMO", "MINIMO(a; b; …)", "O menor entre 2 e 8 números.", "MINIMO(altura; altura_maxima)", "Number"),
        new("MAXIMO", "MAXIMO(a; b; …)", "O maior entre 2 e 8 números.", "MAXIMO(largura; largura_minima)", "Number"),
        new("ABS", "ABS(x)", "O valor sem o sinal.", "ABS(diferenca)", "Number"),
        new("INFORMADO", "INFORMADO(pergunta)", "Verdadeiro quando a pergunta opcional foi respondida.", "INFORMADO(velocidade)", "Logical"),
        new("PADRAO", "PADRAO(pergunta; sugestão)", "A resposta da pergunta, se houver; senão a sugestão.", "PADRAO(velocidade; velocidade_sugerida)", "Any"),
        new("BUSCAR", "BUSCAR(tabela; coluna; chave1; …)", "O valor da coluna na linha cujas colunas \"Procurar por\" são iguais às chaves, na ordem da tabela.", "BUSCAR(dobradicas; peso; tipo; largura)", "Any"),
        new("BUSCAR_FAIXA", "BUSCAR_FAIXA(tabela; coluna; valor)", "O valor da coluna na primeira linha cujo limite \"até\" é maior ou igual ao valor.", "BUSCAR_FAIXA(motores; hp; potencia)", "Any"),
        new("ITEM", "ITEM(\"código\")", "Um item do Estoque, pelo código.", "ITEM(\"PRD-0001\")", "Item"),
        new("CONSULTAR", "CONSULTAR(\"motivo\")", "Manda o caso para a Engenharia, com o motivo escrito.", "SE(paradas > 30; CONSULTAR(\"Acima de 30 paradas\"); 1)", "Any"),
    ];

    /// <summary>As funções da linguagem, na ordem da referência.</summary>
    public static IReadOnlyList<FormulaFunctionDoc> All => Functions;
}
