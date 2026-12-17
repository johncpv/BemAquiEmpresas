using System.Globalization;
using System.Text.Json;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Situação de uma variação da ficha na publicação (MKT-06e): a enviar, conferindo no canal (criação sem resposta certa), publicada ou com erro.</summary>
public enum DraftVariationStatus
{
    Pending,
    Checking,
    Published,
    Failed,
}

/// <summary>
/// A ligação de um valor da grade a um valor do canal (MKT-06e CA 2), escolhida pela pessoa: o atributo e o valor da grade (Cor = Grafite) e o valor do canal
/// (id da lista) ou o texto (quando o canal aceita texto).
/// </summary>
public sealed record VariationValueChoice(string Name, string Value, string? ValueId, string? Text);

/// <summary>
/// Os números do canal para variações (MKT-06e, R-18), declarados pelo conector, nunca no núcleo: teto de variações por anúncio (a categoria em cache pode dizer
/// outro), teto de anúncios por produto no formato "um anúncio por variação", se o formato "anúncio com variações" exige o mesmo preço para todas e quantas fotos
/// cada variação leva. Nulo: o canal não diz.
/// </summary>
public sealed record VariationPublishRules(int? MaxPerListing, int? MaxPerFamily, bool SamePriceInListing, int? MaxPicturesPerVariation)
{
    public static VariationPublishRules None { get; } = new(null, null, false, null);
}

/// <summary>
/// Uma variação da grade na ficha do anúncio (<c>marketplaces.listing_draft_variations</c>, MKT-06e): o produto da variação (só o id, ADR 0006), se está marcada,
/// as ligações de valor escolhidas pela pessoa e, na publicação, a chave da tentativa, a situação e o id no canal (o anúncio, no formato "um anúncio por
/// variação"; a variação, no "anúncio com variações"). Variação sem linha segue o padrão (marcada se pode publicar). Auditada.
/// </summary>
[DocumentName("Variação da ficha do anúncio")]
public sealed class ListingDraftVariation : Entity, IAuditable, IConcurrencyVersioned
{
    /// <summary>xmin (ADR 0019): duas execuções da mesma variação nunca gravam a marca de criação as duas (R-05, revisão M3).</summary>
    public uint Version { get; set; }

    public const string DraftProductIndex = "ux_listing_draft_variations_draft_product";

    public const int ChoicesMax = 8000;

    public Guid DraftId { get; private set; }

    public Guid ProductId { get; private set; }

    public bool Selected { get; private set; }

    /// <summary>As ligações de valor escolhidas (JSON fechado <c>[{name, value, valueId, text}]</c>), lidas e conferidas em C#; nada de consulta dentro dele.</summary>
    public string Choices { get; private set; } = "[]";

    public DraftVariationStatus Status { get; private set; } = DraftVariationStatus.Pending;

    /// <summary>Chave da tentativa de criar desta variação (R-05, "não publicar duas vezes" por variação): trocada a cada nova tentativa.</summary>
    public Guid? AttemptKey { get; private set; }

    /// <summary>A criação desta variação saiu para o canal e a resposta ainda não foi gravada: a próxima execução procura, nunca cria de novo.</summary>
    [NotAudited]
    public DateTimeOffset? CreateSentAt { get; private set; }

    /// <summary>
    /// A primeira vez que a criação desta variação saiu para o canal. Permanente (revisão A1): nem o erro nem uma tentativa nova apagam, e a ficha com variação
    /// já enviada nunca volta a Rascunho nem cria às cegas.
    /// </summary>
    [NotAudited]
    public DateTimeOffset? FirstSentAt { get; private set; }

    /// <summary>Quantas conferências no canal já foram feitas nesta tentativa (1 a 4).</summary>
    [NotAudited]
    public int CheckRound { get; private set; }

    /// <summary>A próxima execução procura esta variação no canal antes de criar ("Tentar de novo").</summary>
    [NotAudited]
    public bool SearchFirst { get; private set; }

    /// <summary>Id no canal (anúncio no formato família; variação no anúncio com variações).</summary>
    public string? ExternalId { get; private set; }

    /// <summary>Motivo do erro desta variação (texto do sistema; o do canal só limpo).</summary>
    public string? Note { get; private set; }

    /// <summary>O preço da prévia confirmada para esta variação: a execução nunca publica outro (06d CA 6, por variação).</summary>
    public decimal? PreviewPrice { get; private set; }

    /// <summary>A quantidade da prévia confirmada: a execução para se o estoque publicado ficou menor.</summary>
    public int? PreviewQuantity { get; private set; }

    /// <summary>
    /// Quando a tentativa desta variação começou ("Publicar", "Tentar de novo" ou "só as que faltam"; MKT-06g, revisão M2): no formato um anúncio por variação,
    /// o teto do dia, o limite de lote e o resumo diário contam cada variação pela sua tentativa. Marca técnica, fora da auditoria.
    /// </summary>
    [NotAudited]
    public DateTimeOffset? AttemptAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsPublished => Status == DraftVariationStatus.Published && ExternalId is not null;

    /// <summary>Já foi ao canal (marca de criação, conferindo ou publicada): nunca volta a ser criada às cegas nem deixa a ficha voltar a Rascunho (revisão A1).</summary>
    public bool IsSent => FirstSentAt is not null || CreateSentAt is not null || Status is DraftVariationStatus.Checking or DraftVariationStatus.Published;

    public static ListingDraftVariation Create(Guid draftId, Guid productId, bool selected, DateTimeOffset at) =>
        new() { DraftId = draftId, ProductId = productId, Selected = selected, CreatedAt = at, UpdatedAt = at };

    /// <summary>Marcar ou desmarcar. Sem mudança, nada (falso).</summary>
    public bool Select(bool selected, DateTimeOffset at)
    {
        if (Selected == selected)
        {
            return false;
        }

        Selected = selected;
        UpdatedAt = at;
        return true;
    }

    public IReadOnlyList<VariationValueChoice> ReadChoices()
    {
        if (string.IsNullOrWhiteSpace(Choices) || Choices.Length > ChoicesMax)
        {
            return [];
        }

        try
        {
            return (JsonSerializer.Deserialize<List<VariationValueChoice>>(Choices, ListingVariationRules.Json) ?? [])
                .Where(c => c is not null && !string.IsNullOrWhiteSpace(c.Name) && !string.IsNullOrWhiteSpace(c.Value)).Take(ListingVariationRules.MaxGradeNames).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Troca a ligação de um valor da grade (ou tira, com <paramref name="choice"/> nulo). Sem mudança, nada (falso).</summary>
    public bool SetChoice(string name, string value, VariationValueChoice? choice, DateTimeOffset at)
    {
        var current = ReadChoices().Where(c => !(c.Name == name && c.Value == value)).ToList();
        if (choice is not null)
        {
            current.Add(choice);
        }

        var json = JsonSerializer.Serialize(current.OrderBy(c => c.Name, StringComparer.Ordinal), ListingVariationRules.Json);
        if (json == Choices || json.Length > ChoicesMax)
        {
            return false;
        }

        Choices = json;
        UpdatedAt = at;
        return true;
    }

    /// <summary>"Publicar" confirmado (CA 6 e 7): a variação marcada entra na tentativa com chave própria e a prévia vista.</summary>
    public bool StartAttempt(Guid attemptKey, decimal price, int quantity, DateTimeOffset at)
    {
        if (IsSent)
        {
            return false; // revisão A1: a publicada ou a que pode ter sido criada nunca recomeça
        }

        Selected = true;
        Status = DraftVariationStatus.Pending;
        SearchFirst = AttemptKey is not null; // já tentou antes: procura no canal antes de criar
        AttemptKey = attemptKey;
        CreateSentAt = null;
        CheckRound = 0;
        ExternalId = null;
        Note = null;
        PreviewPrice = price;
        PreviewQuantity = quantity;
        AttemptAt = at;
        UpdatedAt = at;
        return true;
    }

    /// <summary>"Tentar de novo só as que faltam" (CA 8): a variação com erro volta à fila com chave nova e procura antes de criar. A publicada não muda.</summary>
    public bool Retry(Guid attemptKey, DateTimeOffset at)
    {
        if (!Selected || AttemptKey is null || Status == DraftVariationStatus.Published)
        {
            return false;
        }

        Status = DraftVariationStatus.Pending;
        AttemptKey = attemptKey;
        CreateSentAt = null;
        CheckRound = 0;
        SearchFirst = true;
        Note = null;
        AttemptAt = at;
        UpdatedAt = at;
        return true;
    }

    public void MarkCreateSent(DateTimeOffset at)
    {
        CreateSentAt = at;
        FirstSentAt ??= at;
    }

    public void CreateNotSent()
    {
        if (FirstSentAt == CreateSentAt)
        {
            FirstSentAt = null; // recusado antes de criar e era o primeiro envio: nada ficou no canal
        }

        CreateSentAt = null;
    }

    public void SearchDone() => SearchFirst = false;

    /// <summary>Sem resposta certa da criação: "Conferindo no canal" (nunca recria).</summary>
    public void MarkChecking(DateTimeOffset at)
    {
        Status = DraftVariationStatus.Checking;
        UpdatedAt = at;
    }

    /// <summary>Uma conferência feita sem achar: devolve a rodada atual.</summary>
    public int NextRound() => ++CheckRound;

    public void MarkPublished(string externalId, DateTimeOffset at)
    {
        Status = DraftVariationStatus.Published;
        ExternalId = externalId;
        CreateSentAt = null;
        SearchFirst = false;
        Note = null;
        UpdatedAt = at;
    }

    public void MarkFailed(string note, DateTimeOffset at)
    {
        Status = DraftVariationStatus.Failed;
        CreateSentAt = null;
        SearchFirst = false;
        Note = note.Length > ListingDraftRules.MessageMax ? note[..ListingDraftRules.MessageMax] : note;
        UpdatedAt = at;
    }
}

/// <summary>
/// Memória de variação (<c>marketplaces.variation_memory</c>, MKT-06e CA 2): por conta e categoria do canal, o atributo da grade (nome normalizado) → o atributo
/// de variação do canal escolhido da última vez. Auditada.
/// </summary>
[DocumentName("Memória de variação do canal")]
public sealed class VariationMemory : Entity, IAuditable
{
    public const string AccountCategoryNameIndex = "ux_variation_memory_account_category_name";

    public Guid AccountId { get; private set; }

    public string CategoryId { get; private set; } = string.Empty;

    public string GradeName { get; private set; } = string.Empty;

    public string AttributeId { get; private set; } = string.Empty;

    public DateTimeOffset UsedAt { get; private set; }

    public Guid? UsedBy { get; private set; }

    public static VariationMemory Create(Guid accountId, string categoryId, string gradeName, string attributeId, Guid? by, DateTimeOffset at) =>
        new() { AccountId = accountId, CategoryId = categoryId, GradeName = gradeName, AttributeId = attributeId, UsedBy = by, UsedAt = at };

    /// <summary>Lembra o atributo escolhido agora. O mesmo de antes não muda a linha.</summary>
    public bool Remember(string attributeId, Guid? by, DateTimeOffset at)
    {
        if (AttributeId == attributeId)
        {
            return false;
        }

        AttributeId = attributeId;
        UsedBy = by;
        UsedAt = at;
        return true;
    }
}

/// <summary>O que as regras sabem de uma variação (MKT-06e CA 1): ativa, preço da tabela da conta, mínimo e estoque publicado.</summary>
public sealed record VariantFacts(bool Active, decimal? Price, decimal? Minimum, decimal? PublishedStock);

/// <summary>Uma variação como as pendências a veem (MKT-06e): o rótulo ("Azul M"), se está marcada, por que não publica, os problemas de ligação e o preço.</summary>
public sealed record VariationLine(string Label, bool Selected, string? Reason, IReadOnlyList<string> Problems, decimal? Price, string? Sku = null);

/// <summary>O que as pendências de variação precisam saber (MKT-06e CA 1 a 5).</summary>
public sealed record VariationIssueFacts(
    VariationShape? Shape, VariationPublishRules Rules, int? CategoryMaxVariations, bool CheckLinks, IReadOnlyList<string> UnlinkedNames, IReadOnlyList<VariationLine> Lines,
    int ActiveCount);

/// <summary>
/// Regras puras das variações (MKT-06e): o casamento dos atributos e valores da grade com os do canal, o que impede uma variação de publicar, as fotos de cada
/// variação, os tetos do canal e a regra de mesmo preço. Todo número de canal vem do conector ou da categoria (R-18); o ERP nunca escolhe preço (R-11).
/// </summary>
public static class ListingVariationRules
{
    /// <summary>Teto de segurança de nomes de grade guardados (não é número de canal).</summary>
    public const int MaxGradeNames = 50;

    /// <summary>Teto de segurança de variações lidas por ficha (não é número de canal: o teto do canal vem do conector ou da categoria).</summary>
    public const int MaxVariants = 500;

    public const int NameMax = 60;

    public const int ValueMax = 120;

    public const string Field = "variations";

    /// <summary>CA 9 (R-19): o formato relido difere do da prévia.</summary>
    public const string ShapeChangedNote = "O formato da sua conta no canal mudou: refaça a prévia.";

    /// <summary>Revisão M1: produto com grade só ganha ficha em canal que declara anúncio com variações.</summary>
    public const string NotSupportedNote = "Este canal não publica anúncio com variações: crie a ficha de cada variação.";

    /// <summary>Revisão A1: parte da família já foi ao canal; a ficha não volta a Rascunho.</summary>
    public const string SentNote = "Parte das variações já foi enviada ao canal: use Tentar de novo.";

    /// <summary>Revisão M2: o código (SKU) acha a variação no canal; vazio ou repetido entre as marcadas, não há como achar.</summary>
    public const string SkuClashNote = "Variações sem código ou com o mesmo código (SKU): dê um código diferente a cada uma no produto.";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static class Actions
    {
        public const string EditVariations = "edit_variations";
        public const string KeepPrice = "keep_price";
    }

    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>Atributo da categoria que pode variar (as etiquetas neutras da 06b).</summary>
    public static bool CanVary(SpecFeature attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        return attribute.Has(ChannelAttributeTags.AllowVariations) || attribute.Has(ChannelAttributeTags.VariationAttribute);
    }

    /// <summary>O nome da grade como a memória guarda: normalizado (sem acento, minúsculo) e cortado.</summary>
    public static string Key(string gradeName)
    {
        var key = SpecConversions.Normalize(gradeName);
        return key.Length > NameMax ? key[..NameMax] : key;
    }

    /// <summary>
    /// Liga cada atributo da grade a um atributo de variação do canal (CA 2): a memória da conta (nome normalizado → id) primeiro, depois o nome normalizado igual.
    /// Um atributo do canal liga a um só atributo da grade; o que sobra fica sem par (nulo).
    /// </summary>
    public static IReadOnlyDictionary<string, SpecFeature?> LinkAttributes(
        IReadOnlyList<string> gradeNames, IReadOnlyList<SpecFeature> attributes, IReadOnlyDictionary<string, string> remembered)
    {
        ArgumentNullException.ThrowIfNull(gradeNames);
        ArgumentNullException.ThrowIfNull(attributes);
        ArgumentNullException.ThrowIfNull(remembered);
        var candidates = attributes.Where(CanVary).ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var result = new Dictionary<string, SpecFeature?>(StringComparer.Ordinal);
        foreach (var name in gradeNames.Distinct(StringComparer.Ordinal))
        {
            var key = Key(name);
            var found = remembered.TryGetValue(key, out var id) ? candidates.FirstOrDefault(a => a.Id == id && !used.Contains(a.Id)) : null;
            found ??= candidates.FirstOrDefault(a => !used.Contains(a.Id) && SpecConversions.Normalize(a.Name) == key);
            if (found is not null)
            {
                used.Add(found.Id);
            }

            result[name] = found;
        }

        return result;
    }

    /// <summary>O canal aceita texto livre no atributo (não é lista fechada com valores).</summary>
    public static bool AcceptsText(SpecFeature attribute)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        return attribute.Type != ChannelAttributeType.List || attribute.Values.Count == 0;
    }

    /// <summary>
    /// O valor do canal para um valor da grade (CA 2): a escolha da pessoa (conferida: id da lista ou texto, se o canal aceita), senão o valor da lista com o
    /// nome normalizado igual, senão o texto (se o canal aceita). Sem casamento: o problema, em PT-BR.
    /// </summary>
    public static (string? ValueId, string? Value, string? Problem) MatchValue(string gradeValue, SpecFeature attribute, VariationValueChoice? choice, int valueMax)
    {
        ArgumentNullException.ThrowIfNull(gradeValue);
        ArgumentNullException.ThrowIfNull(attribute);
        var max = valueMax > 0 ? Math.Min(valueMax, ValueMax) : ValueMax;
        if (choice is not null)
        {
            if (choice.ValueId is { } id)
            {
                return attribute.Values.FirstOrDefault(v => v.Id == id) is { } chosen ? (chosen.Id, chosen.Name, null) : (null, null, "Escolha um valor da lista do canal.");
            }

            if (ListingDraftText.Line(choice.Text, max) is { } text)
            {
                return AcceptsText(attribute) ? (null, text, null) : (null, null, "Este atributo do canal só aceita um valor da lista.");
            }
        }

        var key = SpecConversions.Normalize(gradeValue);
        if (attribute.Values.FirstOrDefault(v => SpecConversions.Normalize(v.Name) == key) is { } match)
        {
            return (match.Id, match.Name, null);
        }

        if (AcceptsText(attribute) && ListingDraftText.Line(gradeValue, max) is { } own)
        {
            return (null, own, null);
        }

        var attributeName = ListingDraftText.Line(attribute.Name, NameMax) ?? attribute.Id;
        return (null, null, $"\"{ListingDraftText.Line(gradeValue, NameMax)}\" não está na lista de \"{attributeName}\" do canal: escolha um valor.");
    }

    /// <summary>Por que a variação não publica (CA 1, R-11): inativa, sem preço, sem mínimo, abaixo do mínimo ou sem estoque. Nulo: pode publicar.</summary>
    public static string? Unpublishable(VariantFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!facts.Active)
        {
            return "Variação inativa no produto.";
        }

        if (facts.Price is not > 0m)
        {
            return "Sem preço na tabela da conta.";
        }

        if (facts.Minimum is not { } minimum)
        {
            return "Sem preço mínimo: nada é publicado sem mínimo.";
        }

        if (PriceFloor.IsBelow(facts.Price.Value, minimum))
        {
            return "Preço abaixo do mínimo.";
        }

        return facts.PublishedStock is >= 1m ? null : "Sem estoque para publicar.";
    }

    /// <summary>
    /// O teto de variações que vale (CA 3, R-18): no anúncio com variações, o da categoria em cache, senão o do conector; no formato família, o de anúncios por
    /// produto do conector. Nulo: o canal não diz.
    /// </summary>
    public static int? Ceiling(VariationShape? shape, VariationPublishRules rules, int? categoryMax)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return shape == VariationShape.ListingPerVariation ? Positive(rules.MaxPerFamily) : Positive(categoryMax) ?? Positive(rules.MaxPerListing);
    }

    /// <summary>
    /// O preço que "Publicar só as de R$ X" propõe (CA 5): o que mais variações marcadas têm, e no empate o menor. Nunca vira preço de outra variação: a pessoa
    /// escolhe desmarcar as outras ou ajustar a tabela.
    /// </summary>
    public static decimal? CommonPrice(IEnumerable<decimal> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        return prices.GroupBy(p => p).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => (decimal?)g.Key).FirstOrDefault();
    }

    public static string Money(decimal value) => "R$ " + value.ToString("N2", PtBr);

    /// <summary>"Publicado em parte: 4 de 5." (CA 8).</summary>
    public static string Partial(int published, int total) =>
        $"Publicado em parte: {published.ToString(CultureInfo.InvariantCulture)} de {total.ToString(CultureInfo.InvariantCulture)}.";

    /// <summary>"3 de 5 publicadas" (CA 7).</summary>
    public static string Progress(int published, int total) =>
        $"{published.ToString(CultureInfo.InvariantCulture)} de {total.ToString(CultureInfo.InvariantCulture)} publicadas";

    /// <summary>As pendências das variações (CA 1 a 5). Só para ficha de produto com grade.</summary>
    public static IReadOnlyList<DraftIssue> Issues(VariationIssueFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var issues = new List<DraftIssue>();
        if (facts.ActiveCount == 0)
        {
            issues.Add(Issue("variations_empty", "Este produto não tem variações ativas.", ListingDraftRules.Actions.OpenProduct, "Abrir o produto"));
            return issues;
        }

        if (facts.CheckLinks)
        {
            foreach (var name in facts.UnlinkedNames)
            {
                issues.Add(Issue("variation_attribute_unlinked", $"O atributo \"{ListingDraftText.Line(name, NameMax)}\" da grade não tem par no canal: escolha o atributo.",
                    Actions.EditVariations, "Ligar ao canal"));
            }
        }

        var selected = facts.Lines.Where(l => l.Selected).ToList();
        if (selected.Count == 0)
        {
            issues.Add(Issue("variations_none", "Marque pelo menos uma variação para publicar.", Actions.EditVariations, "Escolher as variações"));
            return issues;
        }

        // Revisão M2: o SKU acha cada variação no canal; vazio ou repetido entre as marcadas, a publicação não sai.
        var skus = selected.Select(l => l.Sku?.Trim() ?? string.Empty).ToList();
        if (skus.Any(s => s.Length == 0) || skus.Distinct(StringComparer.OrdinalIgnoreCase).Count() < skus.Count)
        {
            issues.Add(Issue("variations_sku_clash", SkuClashNote, ListingDraftRules.Actions.OpenProduct, "Abrir o produto"));
        }

        foreach (var line in selected.Where(l => l.Reason is not null).Take(10))
        {
            issues.Add(Issue("variation_blocked", $"{line.Label}: {line.Reason}", Actions.EditVariations, "Ver as variações"));
        }

        if (facts.CheckLinks)
        {
            foreach (var problem in selected.SelectMany(l => l.Problems).Distinct(StringComparer.Ordinal).Take(10))
            {
                issues.Add(Issue("variation_value_unmatched", problem, Actions.EditVariations, "Escolher o valor"));
            }
        }

        if (Ceiling(facts.Shape, facts.Rules, facts.CategoryMaxVariations) is { } ceiling && selected.Count > ceiling)
        {
            issues.Add(facts.Shape == VariationShape.ListingPerVariation
                ? Issue("variations_over_limit", $"O canal aceita até {ceiling} anúncios por produto neste formato: desmarque algumas variações.", Actions.EditVariations,
                    "Escolher as variações")
                : Issue("variations_over_limit", $"Esta categoria aceita até {ceiling} variações por anúncio: desmarque algumas.", Actions.EditVariations,
                    "Escolher as variações"));
        }

        var prices = selected.Where(l => l.Price is not null).Select(l => l.Price!.Value).ToList();
        if (facts.Shape == VariationShape.InListing && facts.Rules.SamePriceInListing && prices.Distinct().Count() > 1)
        {
            var common = CommonPrice(prices)!.Value;
            issues.Add(Issue("variations_price_differs",
                $"Este canal exige o mesmo preço para todas as variações neste formato: as variações custam de {Money(prices.Min())} a {Money(prices.Max())}.",
                Actions.KeepPrice, $"Publicar só as de {Money(common)}"));
        }

        return issues;
    }

    /// <summary>
    /// As fotos de uma variação (CA 4): na ordem que o Catálogo dá para ela (as marcadas com o valor dela primeiro, depois as sem marca), só as escolhidas na ficha,
    /// até o teto por variação. Devolve os hashes, na ordem.
    /// </summary>
    public static IReadOnlyList<string> Pictures(IReadOnlyList<Guid> variantOrder, IReadOnlyDictionary<Guid, string> chosenShaByAttachment, int? max)
    {
        ArgumentNullException.ThrowIfNull(variantOrder);
        ArgumentNullException.ThrowIfNull(chosenShaByAttachment);
        var picked = variantOrder.Where(chosenShaByAttachment.ContainsKey).Select(a => chosenShaByAttachment[a]).Distinct(StringComparer.Ordinal);
        return (max is > 0 ? picked.Take(max.Value) : picked).ToList();
    }

    /// <summary>O rótulo da variação: os valores na ordem da grade ("Azul M").</summary>
    public static string Label(IEnumerable<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return ListingDraftText.Line(string.Join(' ', values), ListingDraftLimits.TitleMax) ?? "Variação";
    }

    private static int? Positive(int? value) => value is > 0 ? value : null;

    private static DraftIssue Issue(string code, string message, string action, string label) =>
        new(Field, code, ListingDraftText.Line(message, ListingDraftRules.MessageMax) ?? code, action, label);
}
