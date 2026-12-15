using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.Catalog.Domain;

/// <summary>
/// Marca (CAT-10a CA 2, P6-09): de 1 a 60 caracteres, sem caracteres de controle; o nome é único na empresa sem diferença de maiúsculas, acentos e
/// espaços ("Ferrax", "FERRAX" e " ferrax " são a mesma marca).
/// </summary>
public static class BrandRules
{
    public const int NameMax = 60;
    public const string NoneLabel = "Sem marca";

    /// <summary>Espaços das pontas cortados e os do meio reduzidos a um.</summary>
    public static string Clean(string? name) => string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Chave de unicidade: minúsculas, sem acento e com um espaço só entre as palavras.</summary>
    public static string Normalize(string? name) => SearchText.Normalize(Clean(name));

    /// <summary>Mensagem do erro do nome (já limpo), ou null quando vale.</summary>
    public static string? Validate(string? name)
    {
        var clean = Clean(name);
        if (clean.Length is 0 or > NameMax)
        {
            return $"Informe o nome da marca, com até {NameMax} caracteres.";
        }

        return clean.Any(char.IsControl) ? "O nome da marca tem caracteres inválidos. Digite só letras, números e sinais comuns." : null;
    }
}

/// <summary>
/// Embalagem para envio (CAT-10a CA 5, 6 e 9; P6-10): peso bruto em gramas inteiros (1 a 1.000.000) e altura, largura e comprimento em cm com até
/// 1 casa (0,1 a 1.000). Opcionais, mas os quatro juntos: ou todos ou nenhum. Unidades fixas no banco; a tela converte.
/// </summary>
public static class PackageRules
{
    public const int WeightMin = 1;
    public const int WeightMax = 1_000_000;
    public const decimal SideMin = 0.1m;
    public const decimal SideMax = 1000m;
    public const int DaysMax = 365;
    public const string AllOrNoneMessage = "Informe as quatro medidas da embalagem, ou nenhuma.";
    public const string UnrealisticMessage = "Confira as medidas: a embalagem parece pequena para esse peso.";

    /// <summary>Densidade acima disso (g/cm³) não é embalagem real: chumbo tem 11,3.</summary>
    public const decimal MaxDensity = 20m;

    /// <summary>Campo e mensagem do primeiro erro, ou null quando vale (inclusive os quatro vazios).</summary>
    public static (string Field, string Message)? Validate(int? weightG, decimal? heightCm, decimal? widthCm, decimal? lengthCm)
    {
        var any = weightG is not null || heightCm is not null || widthCm is not null || lengthCm is not null;
        if (!any)
        {
            return null;
        }

        if (weightG is null)
        {
            return ("packageWeightG", AllOrNoneMessage);
        }

        foreach (var (field, value) in new[] { ("packageHeightCm", heightCm), ("packageWidthCm", widthCm), ("packageLengthCm", lengthCm) })
        {
            if (value is null)
            {
                return (field, AllOrNoneMessage);
            }
        }

        if (weightG is < WeightMin or > WeightMax)
        {
            return ("packageWeightG", "O peso vai de 1 g a 1.000.000 g (1 tonelada), em gramas inteiros.");
        }

        foreach (var (field, value) in new[] { ("packageHeightCm", heightCm!.Value), ("packageWidthCm", widthCm!.Value), ("packageLengthCm", lengthCm!.Value) })
        {
            if (!IsValidSide(value))
            {
                return (field, "Cada medida vai de 0,1 cm a 1.000 cm, com até 1 casa.");
            }
        }

        return null;
    }

    public static bool IsValidSide(decimal value) => value >= SideMin && value <= SideMax && decimal.Round(value, 1) == value;

    /// <summary>Prazo de fabricação (CA 8): de 0 a 365 dias inteiros; null = não informado.</summary>
    public static bool IsValidDays(int? days) => days is null or (>= 0 and <= DaysMax);

    /// <summary>
    /// Aviso de realismo (CA 9), sem bloquear: um lado menor que 1 cm com mais de 30 kg, ou densidade acima de 20 g/cm³. Sem as quatro medidas, não
    /// há o que conferir.
    /// </summary>
    public static bool IsUnrealistic(int? weightG, decimal? heightCm, decimal? widthCm, decimal? lengthCm)
    {
        if (weightG is not { } w || heightCm is not { } h || widthCm is not { } wd || lengthCm is not { } l || h <= 0m || wd <= 0m || l <= 0m)
        {
            return false;
        }

        return (Math.Min(h, Math.Min(wd, l)) < 1m && w > 30_000) || w / (h * wd * l) > MaxDensity;
    }
}

/// <summary>
/// Descrição de venda (CAT-10a CA 10, P6-11): texto simples até 5.000 caracteres. Guardada como digitada (nunca interpretada como HTML), com as
/// quebras de linha preservadas, os caracteres de controle (menos a quebra de linha) removidos e as pontas cortadas. Vazia vira null.
/// </summary>
public static class SaleDescriptionRules
{
    public const int Max = 5000;

    public static string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var unified = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var builder = new StringBuilder(unified.Length);
        foreach (var c in unified.Where(c => c == '\n' || !char.IsControl(c)))
        {
            builder.Append(c);
        }

        var clean = builder.ToString().Trim();
        return clean.Length == 0 ? null : clean;
    }
}

/// <summary>Tipo de contato achado no texto (CAT-10a CA 11).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ContactKind>))]
public enum ContactKind
{
    Phone,
    Email,
    Link,
}

/// <summary>
/// Detector de contato (CAT-10a CA 11, R-16): telefone, e-mail ou link no nome de venda ou na descrição. Só avisa (os canais moderam anúncio com
/// contato); nunca bloqueia a gravação.
/// </summary>
public static partial class ContactDetector
{
    /// <summary>Os tipos achados, na ordem telefone, e-mail, link.</summary>
    public static IReadOnlyList<ContactKind> Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var found = new List<ContactKind>(3);
        if (PhonePattern().IsMatch(text))
        {
            found.Add(ContactKind.Phone);
        }

        if (EmailPattern().IsMatch(text))
        {
            found.Add(ContactKind.Email);
        }

        // O domínio do e-mail não conta como link.
        if (LinkPattern().IsMatch(EmailPattern().Replace(text, " ")))
        {
            found.Add(ContactKind.Link);
        }

        return found;
    }

    /// <summary>"A descrição tem um telefone. Os canais costumam moderar anúncio com contato: tire se for publicar."</summary>
    public static string Message(string subject, ContactKind kind) =>
        $"{subject} tem {Noun(kind)}. Os canais costumam moderar anúncio com contato: tire se for publicar.";

    private static string Noun(ContactKind kind) => kind switch
    {
        ContactKind.Phone => "um telefone",
        ContactKind.Email => "um e-mail",
        _ => "um link",
    };

    // (11) 98765-4321, 11 98765 4321, +55 11 987654321, 0800 123 4567, 3333-4444.
    [GeneratedRegex(@"(?<![\d,.])(?:\+?55[\s.-]?)?(?:\(?0?\d{2,3}\)?[\s.-]?)?9?\d{4}[\s.-]?\d{4}(?![\d,.])", RegexOptions.CultureInvariant, 200)]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.CultureInvariant, 200)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"(?:https?://|www\.)\S+|\b[\w-]+\.(?:com|net|org|shop|store|site|online|app|br)(?:\.br)?\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 200)]
    private static partial Regex LinkPattern();
}

/// <summary>Embalagem resolvida (gramas e cm).</summary>
public sealed record PackageDimensions(int WeightG, decimal HeightCm, decimal WidthCm, decimal LengthCm);

/// <summary>
/// Herança da variação (CAT-10a CA 4, 6 e 10): marca e descrição sempre do pai; embalagem e prazo do pai quando a variação não tem os seus.
/// </summary>
public static class SaleDataInheritance
{
    public static PackageDimensions? OwnPackage(Product product)
    {
        ArgumentNullException.ThrowIfNull(product);
        return product is { PackageWeightG: { } w, PackageHeightCm: { } h, PackageWidthCm: { } wd, PackageLengthCm: { } l } ? new PackageDimensions(w, h, wd, l) : null;
    }

    /// <summary>A embalagem que vale: a da variação quando preenchida, senão a do pai.</summary>
    public static PackageDimensions? Package(Product product, Product? parent) => OwnPackage(product) ?? (parent is null ? null : OwnPackage(parent));

    public static int? ManufacturingDays(Product product, Product? parent)
    {
        ArgumentNullException.ThrowIfNull(product);
        return product.ManufacturingDays ?? parent?.ManufacturingDays;
    }

    /// <summary>De quem vêm marca e descrição: o pai na variação, o próprio produto fora dela.</summary>
    public static Product Root(Product product, Product? parent)
    {
        ArgumentNullException.ThrowIfNull(product);
        return product.VariantOfProductId is not null && parent is not null ? parent : product;
    }
}
