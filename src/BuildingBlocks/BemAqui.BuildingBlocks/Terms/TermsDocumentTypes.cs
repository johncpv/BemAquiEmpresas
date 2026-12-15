namespace BemAqui.BuildingBlocks.Terms;

/// <summary>Campo automático do texto de termos: código (<c>{cliente}</c>), rótulo para o editor e valor de exemplo para a prévia em Configurações.</summary>
public sealed record TermsField(string Code, string Label, string Example);

/// <summary>Tipo de documento que aceita termos, com a lista fechada de campos (COM-10a CA 7 e 8).</summary>
public sealed record TermsDocumentType(string Code, string Label, string Section, IReadOnlyList<TermsField> Fields, string? Module = null)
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

    public const string Amendment = "amendment";
    public const string SalesOrder = "sales_order";
    public const string PurchaseOrder = "purchase_order";
    public const string Rfq = "rfq";
    public const string InstallationOrder = "installation_order";
    public const string MaintenanceOrder = "maintenance_order";

    private static readonly TermsField Company = new("empresa", "Sua empresa (razão social)", "Sua Empresa Ltda.");

    // COM-10b: cada tipo com a sua lista fechada. A cotação não tem campo de fornecedor: o mesmo texto congelado vai para todos os fornecedores.
    private static readonly TermsField[] AmendmentFields =
    [
        new("cliente", "Cliente (razão social)", "Construtora Exemplo Ltda."),
        new("cnpj", "CNPJ/CPF do cliente", "12.345.678/0001-90"),
        Company,
        new("contrato", "Número do contrato", "CTR-2026-0007"),
        new("aditivo", "Número do aditivo", "Aditivo 2"),
        new("variacao_valor", "Variação do valor", "R$ 3.200,00"),
        new("variacao_prazo", "Variação do prazo", "15 dias"),
    ];

    private static readonly TermsField[] SalesOrderFields =
    [
        new("cliente", "Cliente (razão social)", "Construtora Exemplo Ltda."),
        new("cnpj", "CNPJ/CPF do cliente", "12.345.678/0001-90"),
        Company,
        new("pedido", "Número do pedido", "PV-2026-0042"),
        new("valor", "Valor total", "R$ 1.890,00"),
        new("data_pedido", "Data do pedido", "30/11/2026"),
    ];

    private static readonly TermsField[] PurchaseOrderFields =
    [
        new("fornecedor", "Fornecedor (razão social)", "Aços Exemplo Ltda."),
        new("cnpj", "CNPJ/CPF do fornecedor", "98.765.432/0001-10"),
        Company,
        new("pedido", "Número do pedido", "PC-2026-0015"),
        new("valor", "Valor total", "R$ 12.400,00"),
        new("condicao_pagamento", "Condição de pagamento", "30/60/90 dias"),
        new("entrega_prevista", "Entrega prevista", "15/12/2026"),
    ];

    private static readonly TermsField[] RfqFields =
    [
        Company,
        new("cotacao", "Número da cotação", "COT-2026-0009"),
        new("data_cotacao", "Data da cotação", "30/11/2026"),
    ];

    // Sem o valor combinado: o PDF da OS de instalação não mostra o valor do instalador (EXP-04), e o termo sai nele.
    private static readonly TermsField[] InstallationFields =
    [
        new("instalador", "Instalador (razão social)", "Instaladora Exemplo Ltda."),
        new("cnpj", "CNPJ/CPF do instalador", "11.222.333/0001-44"),
        Company,
        new("os", "Número da OS", "OS-2026-0031"),
        new("inicio_previsto", "Início previsto", "05/01/2027"),
        new("fim_previsto", "Fim previsto", "20/01/2027"),
    ];

    // Sem o valor combinado: na OS de manutenção o valor só aparece para quem vê custo, e o texto congelado é igual para todos.
    private static readonly TermsField[] MaintenanceFields =
    [
        new("prestador", "Prestador (razão social)", "Manutenção Exemplo Ltda."),
        new("cnpj", "CNPJ/CPF do prestador", "55.666.777/0001-88"),
        Company,
        new("os", "Número da OS", "MAN-2026-0012"),
        new("bem", "Bem", "Prensa hidráulica 40 t"),
        new("data_agendada", "Data agendada", "10/12/2026"),
    ];

    /// <summary>Tipos com o módulo dono (COM-10b): em Configurações, o tipo de módulo oculto no tenant não aparece (só apresentação).</summary>
    public static IReadOnlyList<TermsDocumentType> All { get; } =
    [
        new(Quote, "Orçamento", "Termos e condições", CommercialFields, "quotes"),
        new(Contract, "Contrato", "Cláusulas", CommercialFields, "quotes"),
        new(Amendment, "Aditivo", "Termos do aditivo", AmendmentFields, "projects"),
        new(SalesOrder, "Pedido de venda", "Termos e condições", SalesOrderFields, "sales"),
        new(PurchaseOrder, "Pedido de compra", "Condições gerais de compra", PurchaseOrderFields, "purchasing"),
        new(Rfq, "Cotação de compra", "Condições da cotação", RfqFields, "purchasing"),
        new(InstallationOrder, "OS de instalação", "Termos da instalação", InstallationFields, "production"),
        new(MaintenanceOrder, "OS de manutenção", "Termos do serviço", MaintenanceFields, "assets"),
    ];

    public static TermsDocumentType? Find(string? code) => All.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.Ordinal));
}
