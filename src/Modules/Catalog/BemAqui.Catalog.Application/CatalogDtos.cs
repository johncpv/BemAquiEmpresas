using System.Text.Json.Serialization;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Catalog.Application;

/// <summary>Categoria (CA 14). A tela monta a árvore pelo <c>ParentId</c>.</summary>
public sealed record ProductCategoryInput(string Name, Guid? ParentId, int SortOrder, decimal? DefaultMarginPercent, decimal? DefaultMarkupPercent);

public sealed record ProductCategoryDetail(
    Guid Id, string Name, Guid? ParentId, int SortOrder, decimal? DefaultMarginPercent, decimal? DefaultMarkupPercent, bool IsActive, bool IsDefault, int ProductCount);

/// <summary>Item novo do tipo Mercadoria, criado no mesmo formulário do produto (CA 3): nome, unidade e NCM digitados uma vez só.</summary>
public sealed record NewItemInput(string? Code, Guid UnitId, string? Ncm);

/// <summary>
/// Criação do produto (CA 3): um item existente (<c>ItemId</c>) <b>ou</b> um item novo (<c>NewItem</c>), nunca os dois. O nome do item novo é o
/// nome de venda. <c>Price</c> só com <c>catalog.edit_price</c> (CA 9); <c>Barcodes</c> já com o produto.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProductCreateInput(
    string SaleName,
    Guid? CategoryId,
    Guid? ItemId,
    NewItemInput? NewItem,
    string? Plu,
    bool IsWeighable,
    bool SellablePos,
    bool SellableOnline,
    decimal? Price,
    IReadOnlyList<BarcodeInput>? Barcodes,
    ProductSaleDataInput? SaleData = null);

/// <summary>Edição do produto (CA 9 e 16). <c>Price</c> preenchido sem <c>catalog.edit_price</c> = 403 e nada muda.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProductUpdateInput(
    string SaleName, Guid? CategoryId, string? Plu, bool IsWeighable, bool SellablePos, bool SellableOnline, decimal? Price, uint Version, ProductSaleDataInput? SaleData = null);

public sealed record BarcodeInput(string Gtin, decimal? PackQuantity);

public sealed record BarcodeView(Guid Id, string Gtin, decimal PackQuantity, DateTimeOffset CreatedAt);

/// <summary>Preço novo (CA 8). No pai de grade, <c>ApplyToVariants</c> grava o mesmo preço em todas as variações (CA 16).</summary>
public sealed record PriceInput(decimal Price, Guid? PriceListId, bool ApplyToVariants);

/// <summary>Atributo da grade (CA 15): nome ("Cor") e valores ("Azul", "Preto").</summary>
public sealed record VariantAttributeInput(string Name, IReadOnlyList<string> Values);

/// <summary>Gerar a grade (CA 15): as combinações que ainda não existem viram variações; <c>Price</c> opcional vale para todas (com <c>edit_price</c>).</summary>
public sealed record VariantsInput(IReadOnlyList<VariantAttributeInput> Attributes, decimal? Price);

/// <summary>Custo médio (por <c>IItemCosts</c>, <c>numeric(18,6)</c>), margem e markup sobre o preço vigente (CA 11). Só com <c>catalog.view_cost</c>.</summary>
public sealed record ProductCostView(decimal AverageCost, decimal? MarginPercent, decimal? MarkupPercent, decimal? SuggestedPrice);

/// <summary>
/// Linha da lista (CA 15: o pai mostra as variações agrupadas, em <c>VariantCount</c>). <c>Cost</c> fica <b>ausente</b> da resposta sem
/// <c>catalog.view_cost</c> (CA 10).
/// </summary>
public sealed record ProductListItem(
    Guid Id,
    string SaleName,
    Guid CategoryId,
    string? CategoryName,
    Guid ItemId,
    string ItemCode,
    string UnitCode,
    string? Plu,
    string? FirstGtin,
    int BarcodeCount,
    decimal? Price,
    Guid? VariantOfProductId,
    int VariantCount,
    bool IsActive,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProductCostView? Cost);

/// <summary>Variação na ficha do pai (CA 15).</summary>
public sealed record VariantView(
    Guid Id,
    string SaleName,
    IReadOnlyDictionary<string, string> Attributes,
    Guid ItemId,
    string ItemCode,
    string? FirstGtin,
    decimal? Price,
    bool IsActive,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProductCostView? Cost);

/// <summary>Ficha do produto (padrão da ADR 0044): Dados, Variações, Códigos de barras, Preço e o painel de custo e margem (só com <c>view_cost</c>).</summary>
public sealed record ProductDetail(
    Guid Id,
    string SaleName,
    Guid CategoryId,
    string? CategoryName,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    Guid UnitId,
    string UnitCode,
    string? Ncm,
    string? Plu,
    bool IsWeighable,
    bool SellablePos,
    bool SellableOnline,
    Guid? VariantOfProductId,
    string? ParentName,
    IReadOnlyDictionary<string, string>? VariantAttributes,
    bool HasVariants,
    bool IsActive,
    decimal? Price,
    Guid PriceListId,
    string PriceListName,
    long PriceListVersion,
    IReadOnlyList<BarcodeView> Barcodes,
    IReadOnlyList<VariantView> Variants,
    DateTimeOffset CreatedAt,
    uint Version,
    Guid? PhotoId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProductCostView? Cost,
    bool IsKit = false,
    ProductSaleDataView? SaleData = null,
    IReadOnlyList<ProductWarning>? Warnings = null);

public sealed record ProductListQuery(string? Q, Guid? CategoryId, bool IncludeInactive, bool WithoutPrice);

/// <summary>Item do Estoque que ainda não tem produto, para o seletor do formulário (CA 3).</summary>
public sealed record ItemChoice(Guid Id, string Code, string Name, string UnitCode, string? Ncm, string Type);

public sealed record UnitChoiceView(Guid Id, string Code, string Name);

/// <summary>
/// Tabela de preço (CA 8 e CAT-03a): tipo, canal, aplicativo, vigência, regra (fixa, derivada da base com ± % ou ± R$, ou pelo custo com margem),
/// arredondamento, situação, se vale hoje (<c>InForce</c>), nº de produtos com preço próprio e de clientes vinculados.
/// </summary>
public sealed record PriceListView(
    Guid Id, string Name, PriceChannel Channel, Guid? StoreId, bool IsDefault, long Version, int ProductCount, PriceListKind Kind, bool IsActive, bool AllChannels,
    Guid? AppId, string? AppName, DateOnly? ValidFrom, DateOnly? ValidTo, PriceRuleKind RuleKind, Guid? BaseListId, string? BaseListName, decimal? AdjustPct,
    decimal? AdjustAmount, decimal? MarginPct, PriceRounding Rounding, int CustomerCount, bool InForce);

/// <summary>
/// Criar ou alterar tabela (CAT-03a CA 2 a 4). <c>Channel</c> vale no tipo Canal e na Promoção (sem <c>AllChannels</c>); <c>AppId</c> só no canal
/// Aplicativo conectado; <c>BaseListId</c> e <c>AdjustPct</c> ou <c>AdjustAmount</c> só na derivada; <c>MarginPct</c> só na tabela pelo custo.
/// Na padrão, só o nome muda.
/// </summary>
public sealed record PriceListInput(
    string Name, PriceListKind Kind, PriceChannel? Channel, bool AllChannels, Guid? AppId, DateOnly? ValidFrom, DateOnly? ValidTo, PriceRuleKind RuleKind,
    Guid? BaseListId, decimal? AdjustPct, decimal? AdjustAmount, decimal? MarginPct, PriceRounding? Rounding);

/// <summary>
/// Produto na tabela (CAT-03a CA 5): preço efetivo, preço da base (derivada), se tem preço próprio e se é exceção da regra.
/// </summary>
public sealed record PriceListItemView(Guid ProductId, string Description, bool IsActive, decimal? Price, decimal? BasePrice, bool HasOwnPrice, bool IsException);

/// <summary>Cliente vinculado à tabela (CAT-03a CA 6): só id e nome (o documento não é preciso aqui).</summary>
public sealed record PriceListCustomerView(Guid PartyId, string Name);

/// <summary>Vincular cliente (CA 6): <c>Replace</c> move o cliente de outra tabela para esta.</summary>
public sealed record PriceListCustomerInput(Guid PartyId, bool Replace);

/// <summary>Preço fixo do produto na tabela (CA 5).</summary>
public sealed record PriceListItemInput(decimal Price);

/// <summary>Linha da prévia "Gerar preços pelo custo" (CA 4): preço atual e novo; sem custo, o motivo e nenhum preço novo.</summary>
public sealed record CostPriceRow(Guid ProductId, string Description, decimal? CurrentPrice, decimal? NewPrice, decimal? ReferenceCost, bool IsException, string? Reason);

/// <summary>
/// Prévia da geração pelo custo (CA 4): a margem e o arredondamento da tabela, as linhas da página e quantas delas mudam, a versão da tabela (a
/// confirmação a devolve) e a paginação (até 500 produtos por página, revisão A2).
/// </summary>
public sealed record CostPricePreview(
    Guid PriceListId, decimal MarginPct, PriceRounding Rounding, IReadOnlyList<CostPriceRow> Rows, int Changes, long Version, int Page, int PageSize, int Total);

/// <summary>
/// Confirmação da geração (CA 4): o preço novo que a pessoa viu, por produto (até 500), e a versão da tabela que a prévia mostrou (mudou: 409).
/// </summary>
public sealed record CostPriceApplyInput(IReadOnlyList<CostPriceApplyLine> Lines, long Version);

public sealed record CostPriceApplyLine(Guid ProductId, decimal ExpectedPrice);

/// <summary>Resultado da geração: quantos preços mudaram e a versão nova da tabela.</summary>
public sealed record CostPriceApplyResult(int Changed, long Version);

/// <summary>Opções do formulário (CA 13): aplicativos conectados, tabelas que podem ser base, o arredondamento da política (centavo sem política) e, com o módulo de canais liberado, o canal Marketplace (MKT-00h).</summary>
public sealed record PriceListFormOptions(IReadOnlyList<PriceListAppOption> Apps, IReadOnlyList<PriceListBaseOption> BaseLists, PriceRounding DefaultRounding, bool MarketplaceAvailable = false);

public sealed record PriceListAppOption(Guid Id, string Name);

public sealed record PriceListBaseOption(Guid Id, string Name, bool IsDefault);

/// <summary>"Qual preço o cliente paga?" (CA 14): o preço resolvido, a tabela, a versão e a origem; sem preço, tudo nulo.</summary>
public sealed record PriceResolutionView(Guid ProductId, decimal? Price, Guid? PriceListId, string? PriceListName, long? PriceListVersion, PriceOrigin? Origin);

/// <summary>Uma mudança de preço (CA 8): anterior, novo, versão da tabela, quem e quando.</summary>
public sealed record PriceChangeView(Guid Id, string PriceListName, decimal? PreviousPrice, decimal NewPrice, long ListVersion, DateTimeOffset ChangedAt, string? ChangedByName);

/// <summary>Resultado da consulta rápida na tela (CA 12).</summary>
public sealed record LookupView(Guid ProductId, string Description, string? Gtin, decimal PackQuantity, string Match, decimal? Price, string UnitCode);

/// <summary>
/// Formação de preço do produto (CAT-08) na tabela escolhida: preço na tabela, versão da ficha (nula = sem ficha gravada), custo de referência,
/// sugerido e mínimo (da Precificação), margem do preço da tabela e do sugerido e o tom da margem. Só com <c>pricing.view</c>.
/// </summary>
public sealed record ProductPriceSuggestionView(
    Guid ProductId,
    Guid ItemId,
    Guid PriceListId,
    string PriceListName,
    long PriceListVersion,
    decimal? CurrentPrice,
    int? SheetRevision,
    decimal? ReferenceCost,
    decimal? SuggestedPrice,
    decimal? MinimumPrice,
    decimal? CurrentMarginPct,
    decimal? SuggestedMarginPct,
    decimal VariablePct,
    PriceMarginTone MarginTone);

/// <summary>"Aplicar sugerido" (CAT-08 CA 5 e 6): a tabela (nula = padrão) e o sugerido que a pessoa viu na prévia.</summary>
public sealed record ApplySuggestedInput(Guid? PriceListId, decimal ExpectedPrice);

/// <summary>
/// Dados de venda do produto (CAT-10a): marca (ou "Sem marca"), embalagem para envio (gramas e cm; as quatro ou nenhuma), prazo de fabricação
/// (dias) e descrição de venda em texto simples. Na criação e na edição, <c>null</c> = não mexe; presente = grava tudo como veio. Na variação,
/// marca e descrição vêm do pai e são ignoradas.
/// </summary>
public sealed record ProductSaleDataInput(
    Guid? BrandId, bool BrandNone, int? PackageWeightG, decimal? PackageHeightCm, decimal? PackageWidthCm, decimal? PackageLengthCm, int? ManufacturingDays, string? SaleDescription);

/// <summary>Embalagem para envio: peso bruto em gramas e medidas em cm.</summary>
public sealed record ProductPackageView(int WeightG, decimal HeightCm, decimal WidthCm, decimal LengthCm);

/// <summary>
/// Dados de venda na ficha (CAT-10a): <c>Package</c> e <c>ManufacturingDays</c> são os do próprio produto; os <c>Effective*</c> já resolvem a
/// herança da variação ("Igual ao produto principal"). Marca e descrição, na variação, são as do pai.
/// </summary>
public sealed record ProductSaleDataView(
    Guid? BrandId,
    string? BrandName,
    bool BrandNone,
    ProductPackageView? Package,
    ProductPackageView? EffectivePackage,
    int? ManufacturingDays,
    int? EffectiveManufacturingDays,
    string? SaleDescription);

/// <summary>Aviso que não bloqueia (CAT-10a CA 9 e 11): contato no nome ou na descrição, embalagem irreal.</summary>
public sealed record ProductWarning(string Code, string Field, string Message);

/// <summary>Marca (CAT-10a): nome, situação e quantos produtos a usam.</summary>
public sealed record BrandView(Guid Id, string Name, bool IsActive, int ProductCount);

/// <summary>Criar ou renomear marca: o nome, de 1 a 60 caracteres.</summary>
public sealed record BrandInput(string Name);
