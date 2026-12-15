namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Seção <c>Marketplaces:Listings</c> (MKT-00e1 CA 6 e 9): os tetos técnicos da importação de anúncios. Regra de terceiro é configuração: nenhum número de canal mora
/// aqui, e o teto de anúncios por conta é técnico, não comercial (duvidas.md).
/// </summary>
public sealed class ListingImportOptions
{
    public const string Section = "Marketplaces:Listings";

    /// <summary>Teto de anúncios por conta. Acima disso a importação para e abre um evento de saúde (CA 9).</summary>
    public int MaxListingsPerAccount { get; set; } = 100_000;

    /// <summary>Teto de variações lidas por anúncio; o que passa é cortado (CA 6).</summary>
    public int MaxVariationsPerListing { get; set; } = 300;

    /// <summary>Teto de atributos por variação; o que passa é cortado (CA 6).</summary>
    public int MaxAttributesPerVariation { get; set; } = 30;

    /// <summary>Uma importação parada há mais que isto recomeça do zero em vez de retomar o cursor (o cursor do canal pode ter vencido).</summary>
    public int RunExpiryHours { get; set; } = 12;
}
