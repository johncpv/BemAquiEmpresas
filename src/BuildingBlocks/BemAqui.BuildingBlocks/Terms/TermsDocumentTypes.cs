namespace BemAqui.BuildingBlocks.Terms;

/// <summary>Campo automático do texto de termos: código (<c>{cliente}</c>), rótulo para o editor e valor de exemplo para a prévia em Configurações.</summary>
public sealed record TermsField(string Code, string Label, string Example);

/// <summary>Tipo de documento que aceita termos, com a lista fechada de campos (COM-10a CA 7 e 8).</summary>
public sealed record TermsDocumentType(string Code, string Label, string Section, IReadOnlyList<TermsField> Fields)
{
    public IReadOnlyCollection<string> FieldCodes { get; } = Fields.Select(f => f.Code).ToHashSet(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string?> Examples => Fields.ToDictionary(f => f.Code, f => (string?)f.Example, StringComparer.Ordinal);
}

/// <summary>
/// Catálogo dos tipos de documento com termos (fonte única, como o <c>ModuleCatalog</c>). COM-10a: orçamento e contrato; a COM-10b acrescenta
/// aditivo, pedido de venda, pedido de compra, cotação de compra e as OS de instalação e de manutenção, cada uma com os seus campos.
/// </summary>
public static class TermsDocumentTypes
{
    public const string Quote = "quote";
    public const string Contract = "contract";

    private static readonly TermsField[] CommercialFields =
    [
        new("cliente", "Cliente (razão social)", "Construtora Exemplo Ltda."),
        new("cnpj", "CNPJ/CPF do cliente", "12.345.678/0001-90"),
        new("empresa", "Sua empresa (razão social)", "Sua Empresa Ltda."),
        new("valor", "Valor total", "R$ 48.500,00"),
        new("marcos", "Marcos de pagamento", "30% (R$ 14.550,00) na assinatura do contrato; 70% (R$ 33.950,00) na entrega"),
        new("mensalidade", "Mensalidade", "R$ 890,00"),
        new("fidelidade", "Fidelidade", "12 meses"),
        new("validade", "Validade do orçamento", "15/12/2026"),
        new("prazo_entrega", "Prazo de entrega", "60 dias corridos após a aprovação"),
    ];

    public static IReadOnlyList<TermsDocumentType> All { get; } =
    [
        new(Quote, "Orçamento", "Termos e condições", CommercialFields),
        new(Contract, "Contrato", "Cláusulas", CommercialFields),
    ];

    public static TermsDocumentType? Find(string? code) => All.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.Ordinal));
}
