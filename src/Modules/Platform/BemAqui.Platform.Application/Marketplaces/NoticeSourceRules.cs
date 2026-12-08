using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using BemAqui.Platform.Domain;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>Uma entrada recusada da lista colada: o texto (curto) e o motivo em português.</summary>
public sealed record NoticeSourceProblem(string Value, string Message);

/// <summary>Resultado da leitura de uma lista: as entradas válidas (normalizadas, sem repetição, em ordem), as recusadas e se passou do teto.</summary>
public sealed record NoticeSourceParse(IReadOnlyList<string> Entries, IReadOnlyList<NoticeSourceProblem> Problems, bool TooMany)
{
    public bool IsValid => Problems.Count == 0 && !TooMany;
}

/// <summary>
/// Regras puras das origens confiáveis dos avisos (MKT-00c3), separadas para o teste de unidade: IPv4, IPv6 ou faixa CIDR; faixa escrita pelo início
/// (<c>203.0.113.0/24</c>, não <c>203.0.113.5/24</c>); sem faixa larga demais (IPv4 abaixo de /16, IPv6 abaixo de /32); sem endereço privado, local,
/// de loopback, multicast ou reservado (com o proxy mal configurado, um endereço interno deixaria passar todo aviso); teto de entradas por canal.
/// </summary>
public static partial class NoticeSourceRules
{
    public const int MinIpv4Prefix = 16;
    public const int MinIpv6Prefix = 32;

    /// <summary>Teto do texto colado (500 entradas com folga para espaços, vírgulas e quebras de linha).</summary>
    public const int MaxTextLength = 64 * 1024;

    /// <summary>Quantas entradas recusadas a resposta mostra (o resto é contado na mensagem).</summary>
    public const int MaxProblemsShown = 20;

    private const int ProblemValueMax = 60;

    private static readonly IPNetwork[] Forbidden =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"), IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"), IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"), IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("198.18.0.0/15"),
        // IPv6: IPv4 compatível (::a.b.c.d, inclui :: e ::1), tradução NAT64 (64:ff9b::/96), 6to4 (2002::/16), documentação (2001:db8::/32), ULA, link-local, multicast.
        IPNetwork.Parse("::/96"), IPNetwork.Parse("64:ff9b::/96"), IPNetwork.Parse("2002::/16"), IPNetwork.Parse("2001:db8::/32"), IPNetwork.Parse("fc00::/7"),
        IPNetwork.Parse("fe80::/10"), IPNetwork.Parse("ff00::/8"),
    ];

    /// <summary>IPv4 em quatro partes decimais, sem zero à esquerda (<c>010.0.0.1</c> seria lido como octal).</summary>
    [GeneratedRegex(@"^(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Ipv4Text();

    [GeneratedRegex(@"[\s,;|]+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Separators();

    /// <summary>Endereços dentro de um texto qualquer (a página oficial do canal): IPv4 com ou sem prefixo e IPv6 com ou sem prefixo.</summary>
    [GeneratedRegex(@"(?<![\w.:/])(?:(?:\d{1,3}\.){3}\d{1,3}(?:/\d{1,2})?|(?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f]{0,4}(?:/\d{1,3})?)(?![\w.:/])", RegexOptions.CultureInvariant, 2000)]
    private static partial Regex Addresses();

    /// <summary>Lê a lista colada à mão: um endereço ou faixa por linha (ou separados por vírgula, ponto e vírgula ou espaço). Toda entrada precisa ser válida.</summary>
    public static NoticeSourceParse ParsePasted(string? text)
    {
        var value = text ?? string.Empty;
        if (value.Length > MaxTextLength)
        {
            return new NoticeSourceParse([], [new NoticeSourceProblem(string.Empty, "O texto colado passou de 64 KB. Cole só a lista de endereços.")], false);
        }

        // Palavra sem algarismo nem dois-pontos (o cabeçalho "IP" de uma tabela copiada da página do canal) não é tentativa de endereço: fica de fora.
        var tokens = Separators().Split(value).Where(t => t.Length > 0 && t.Any(c => char.IsAsciiDigit(c) || c == ':'));
        return Build(tokens, ignoreInvalid: false);
    }

    /// <summary>
    /// Lê os endereços de uma página (o "Sincronizar"): pega o que tem forma de IP ou faixa e descarta o resto, inclusive o que não passa nas regras (um exemplo
    /// com endereço local na página não entra). O operador confere a prévia antes de salvar. Nulo quando a leitura passa do tempo (falha de leitura, não página vazia).
    /// </summary>
    public static NoticeSourceParse? ExtractFromPage(string? page)
    {
        if (string.IsNullOrEmpty(page))
        {
            return new NoticeSourceParse([], [], false);
        }

        List<string> tokens;
        try
        {
            tokens = Addresses().Matches(page).Select(m => m.Value).ToList();
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }

        return Build(tokens, ignoreInvalid: true);
    }

    private static NoticeSourceParse Build(IEnumerable<string> tokens, bool ignoreInvalid)
    {
        var networks = new List<IPNetwork>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var problems = new List<NoticeSourceProblem>();
        var refused = 0;
        foreach (var token in tokens)
        {
            if (!TryNormalize(token, out var network, out var problem))
            {
                if (!ignoreInvalid)
                {
                    refused++;
                    if (problems.Count < MaxProblemsShown)
                    {
                        problems.Add(new NoticeSourceProblem(token.Length > ProblemValueMax ? token[..ProblemValueMax] + "…" : token, problem!));
                    }
                }

                continue;
            }

            if (seen.Add(Format(network)))
            {
                networks.Add(network);
            }
        }

        if (refused > problems.Count)
        {
            problems.Add(new NoticeSourceProblem(string.Empty, $"E mais {refused - problems.Count} entradas recusadas."));
        }

        var entries = networks.Order(NetworkComparer.Instance).Select(Format).ToList();
        return new NoticeSourceParse(entries, problems, entries.Count > MarketplaceNoticeSourceList.MaxEntries);
    }

    /// <summary>Confere e normaliza uma entrada. Falso com o motivo em português.</summary>
    public static bool TryNormalize(string? value, out IPNetwork network, out string? problem)
    {
        network = default;
        problem = null;
        var text = value?.Trim() ?? string.Empty;
        if (text.Length is 0 or > MarketplaceNoticeSourceList.EntryMax)
        {
            problem = "Não é um IP nem uma faixa.";
            return false;
        }

        var slash = text.IndexOf('/', StringComparison.Ordinal);
        var addressText = slash < 0 ? text : text[..slash];
        if (!IPAddress.TryParse(addressText, out var address) || addressText.Contains('%', StringComparison.Ordinal)
            || (address.AddressFamily == AddressFamily.InterNetwork && !Ipv4Text().IsMatch(addressText)))
        {
            problem = "Não é um IP nem uma faixa.";
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bits = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = bits;
        if (slash >= 0 && (!int.TryParse(text[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out prefix) || prefix < 0 || prefix > bits))
        {
            problem = $"Prefixo inválido: use de /0 a /{bits}.";
            return false;
        }

        var minimum = bits == 32 ? MinIpv4Prefix : MinIpv6Prefix;
        if (prefix < minimum)
        {
            problem = $"Faixa larga demais: o mínimo é /{minimum}.";
            return false;
        }

        var masked = Mask(address, prefix);
        if (!masked.Equals(address))
        {
            problem = $"A faixa começa em {masked}: use {masked}/{prefix.ToString(CultureInfo.InvariantCulture)}.";
            return false;
        }

        network = new IPNetwork(masked, prefix);
        foreach (var range in Forbidden)
        {
            if (range.BaseAddress.AddressFamily == masked.AddressFamily && (range.Contains(masked) || network.Contains(range.BaseAddress)))
            {
                problem = "Endereço interno, local ou reservado: não pode ser origem de aviso de canal.";
                network = default;
                return false;
            }
        }

        return true;
    }

    /// <summary>A forma gravada: IP sozinho sem prefixo (<c>203.0.113.7</c>) e faixa com prefixo (<c>203.0.113.0/24</c>).</summary>
    public static string Format(IPNetwork network)
    {
        var full = network.BaseAddress.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        return network.PrefixLength == full ? network.BaseAddress.ToString() : network.ToString();
    }

    /// <summary>As redes de uma lista já gravada (entradas inválidas, que só entrariam por fora da tela, são ignoradas).</summary>
    public static IReadOnlyList<IPNetwork> Networks(IEnumerable<string>? entries) =>
        (entries ?? []).Select(e => TryNormalize(e, out var n, out _) ? n : (IPNetwork?)null).Where(n => n is not null).Select(n => n!.Value).ToList();

    /// <summary>O endereço está em alguma das redes (IPv4 mapeado em IPv6 é o mesmo endereço).</summary>
    public static bool Contains(IReadOnlyList<IPNetwork> networks, IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return networks.Any(n => n.Contains(ip));
    }

    /// <summary>O que muda entre a lista atual e a nova: o que entra, o que sai e quantas ficam.</summary>
    public static (IReadOnlyList<string> Added, IReadOnlyList<string> Removed, int Kept) Diff(IReadOnlyCollection<string> current, IReadOnlyCollection<string> proposed)
    {
        var before = new HashSet<string>(current, StringComparer.Ordinal);
        var after = new HashSet<string>(proposed, StringComparer.Ordinal);
        return (proposed.Where(e => !before.Contains(e)).ToList(), current.Where(e => !after.Contains(e)).ToList(), proposed.Count(before.Contains));
    }

    private static IPAddress Mask(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(prefix - (i * 8), 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }

        return new IPAddress(bytes);
    }

    /// <summary>Ordem estável: IPv4 antes de IPv6, depois pelos bytes do endereço e pelo prefixo.</summary>
    private sealed class NetworkComparer : IComparer<IPNetwork>
    {
        public static readonly NetworkComparer Instance = new();

        public int Compare(IPNetwork x, IPNetwork y)
        {
            var a = x.BaseAddress.GetAddressBytes();
            var b = y.BaseAddress.GetAddressBytes();
            if (a.Length != b.Length)
            {
                return a.Length.CompareTo(b.Length);
            }

            var bytes = a.AsSpan().SequenceCompareTo(b);
            return bytes != 0 ? bytes : x.PrefixLength.CompareTo(y.PrefixLength);
        }
    }
}
