namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// <c>IOptions&lt;T&gt;</c> calculado a cada leitura (INT-05): a configuração do ambiente somada ao que veio pela tela (registro no Conecta). O
/// <c>IOptions</c> padrão guarda o primeiro valor para sempre; este não, então a tela vale sem reiniciar.
/// </summary>
public sealed class EffectiveOptions<T>(Func<T> value) : Microsoft.Extensions.Options.IOptions<T>
    where T : class
{
    public T Value => value();
}
