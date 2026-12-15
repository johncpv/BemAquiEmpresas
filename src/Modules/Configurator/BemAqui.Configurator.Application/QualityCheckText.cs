namespace BemAqui.Configurator.Application;

/// <summary>
/// Texto de conferência da Qualidade (CFG-04c CA 1 e 9): "{rótulo}: {valor} {unidade}", só com o que está na especificação. Nunca custo, preço nem nome de
/// cliente; é texto puro (quem mostra escapa). Opção sai pelo rótulo da opção e sim/não por extenso, já em <paramref name="value"/>.
/// </summary>
public static class QualityCheckText
{
    public static string Build(string label, string value, string? unit)
    {
        ArgumentNullException.ThrowIfNull(label);
        ArgumentNullException.ThrowIfNull(value);
        var unitText = string.IsNullOrWhiteSpace(unit) ? string.Empty : " " + unit.Trim();
        return $"{label.Trim()}: {value.Trim()}{unitText}";
    }
}
