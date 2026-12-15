namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Os <c>{nome}</c> de uma mensagem de verificação (CFG-02a CA 8), lidos à mão: sem expressão regular, uma passada, sem retrocesso.</summary>
public static class Placeholders
{
    /// <summary>Cada trecho entre chaves sem outra chave dentro (<c>{a}</c>, <c>{}</c>); o que não fecha ou abre de novo é ignorado.</summary>
    public static IEnumerable<string> Of(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield break;
        }

        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '{':
                    start = i;
                    break;
                case '}' when start >= 0:
                    yield return text[(start + 1)..i];
                    start = -1;
                    break;
            }
        }
    }
}
