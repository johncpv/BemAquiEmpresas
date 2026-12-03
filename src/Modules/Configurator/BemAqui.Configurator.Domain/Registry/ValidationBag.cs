namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Erros por campo da gravação (caminho como <c>questions[2].label</c>), com teto para a resposta não crescer.</summary>
public sealed class ValidationBag
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);
    private int _count;

    public bool IsEmpty => _errors.Count == 0;

    /// <summary>Alguma recusa foi de chave ou tipo travados (CA 16): o erro sai com o código <c>key_locked</c>.</summary>
    public bool KeyLocked { get; private set; }

    public IReadOnlyDictionary<string, string[]> Fields => _errors.ToDictionary(e => e.Key, e => e.Value.ToArray(), StringComparer.Ordinal);

    public string? First => _errors.Values.FirstOrDefault()?.FirstOrDefault();

    public void Add(string path, string message, bool locked = false)
    {
        KeyLocked |= locked;
        if (_count >= RegistryLimits.MaxErrors)
        {
            return;
        }

        _count++;
        if (!_errors.TryGetValue(path, out var list))
        {
            _errors[path] = list = [];
        }

        list.Add(message);
    }
}
