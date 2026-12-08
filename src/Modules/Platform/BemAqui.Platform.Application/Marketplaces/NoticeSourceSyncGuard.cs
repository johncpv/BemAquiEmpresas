using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>
/// Guarda do "Sincronizar" das origens confiáveis (MKT-00c3, revisão de segurança):
/// <list type="bullet">
/// <item>limite por operador (<see cref="SyncPerMinute"/> leituras da página oficial por minuto), porque cada clique sai para a internet;</item>
/// <item>selo da lista sincronizada: o "Sincronizar" devolve um selo (HMAC com chave do processo) da lista lida, e o "Salvar lista" só grava como
/// <c>synced</c> na auditoria quando a lista salva é idêntica à selada. Qualquer outra lista é <c>pasted</c>: o cliente não escolhe o que vai para a auditoria.</item>
/// </list>
/// A chave nasce a cada subida da API: selo de antes de reiniciar vale como lista colada.
/// </summary>
public sealed class NoticeSourceSyncGuard(TimeProvider clock)
{
    public const int SyncPerMinute = 5;
    public const int MaxAdmins = 1000;

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<Guid, Window> _windows = new();

    private sealed class Window
    {
        public DateTimeOffset Start;
        public int Count;
    }

    /// <summary>Conta uma leitura do operador; falso quando ele já fez <see cref="SyncPerMinute"/> no minuto.</summary>
    public bool TryAcquire(Guid adminId)
    {
        var now = clock.GetUtcNow();
        if (!_windows.ContainsKey(adminId) && _windows.Count >= MaxAdmins)
        {
            foreach (var (key, old) in _windows)
            {
                if (now - old.Start >= TimeSpan.FromMinutes(1))
                {
                    _windows.TryRemove(key, out _);
                }
            }
        }

        var window = _windows.GetOrAdd(adminId, _ => new Window { Start = now });
        lock (window)
        {
            if (now - window.Start >= TimeSpan.FromMinutes(1))
            {
                window.Start = now;
                window.Count = 0;
            }

            if (window.Count >= SyncPerMinute)
            {
                return false;
            }

            window.Count++;
            return true;
        }
    }

    /// <summary>O selo da lista lida da página oficial do canal (entradas já normalizadas e em ordem).</summary>
    public string Seal(string channel, IReadOnlyList<string> entries) => Base64Url(Mac(channel, entries));

    /// <summary>A lista é a mesma que o "Sincronizar" selou?</summary>
    public bool Matches(string channel, IReadOnlyList<string> entries, string? seal)
    {
        if (string.IsNullOrEmpty(seal) || seal.Length > 64)
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Seal(channel, entries));
        var given = Encoding.ASCII.GetBytes(seal);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    private byte[] Mac(string channel, IReadOnlyList<string> entries) =>
        HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(channel + "\n" + string.Join('\n', entries)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
