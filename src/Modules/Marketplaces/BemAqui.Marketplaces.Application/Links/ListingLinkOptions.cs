namespace BemAqui.Marketplaces.Application.Links;

/// <summary>
/// Seção <c>Marketplaces:Links</c> (MKT-00e2): os tetos do vínculo. Técnicos, não comerciais; nenhum número de canal mora aqui.
/// </summary>
public sealed class ListingLinkOptions
{
    public const string Section = "Marketplaces:Links";

    /// <summary>Teto da quantidade por unidade vendida (S-4): inteira, de 1 até este valor.</summary>
    public int MaxUnitsPerSale { get; set; } = Domain.ListingLinkRules.DefaultUnitsMax;

    /// <summary>Teto de itens por chamada do lote de sugestões (CA 8).</summary>
    public int MaxBatchItems { get; set; } = 500;

    /// <summary>Por quantos minutos o lote aplicado pode ser desfeito (CA 9).</summary>
    public int UndoMinutes { get; set; } = 10;

    /// <summary>Tamanho máximo da planilha enviada, em bytes (CA 16).</summary>
    public long MaxSheetBytes { get; set; } = 2L * 1024 * 1024;

    /// <summary>Linhas de dados máximas da planilha (CA 16); é também o teto do lote da planilha.</summary>
    public int MaxSheetRows { get; set; } = 2000;

    /// <summary>Teto do conteúdo descompactado da planilha (o xlsx é um zip): protege de arquivo pequeno que explode ao abrir. 4 MB bastam para 2.000 linhas (revisão de segurança B3).</summary>
    public long MaxSheetUncompressedBytes { get; set; } = 4L * 1024 * 1024;

    /// <summary>Teto de produtos lidos do Catálogo para o "Quase igual" (a comparação sem maiúsculas e espaços precisa ver os códigos).</summary>
    public int MaxCatalogScan { get; set; } = 20_000;

    /// <summary>Teto de anúncios lidos para ordenar a aba "Sem vínculo" pelas vendas (a ordem é feita em memória).</summary>
    public int MaxSalesOrdering { get; set; } = 20_000;
}
