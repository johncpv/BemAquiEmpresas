using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Connectors;

/// <summary>
/// Leitura do arquivo de repasses enviado por uma pessoa (MKT-00m1 CA 5), como a leitura do aviso (<see cref="ChannelNoticeReader"/>): o conector do canal da conta
/// traduz o arquivo (função pura, sem chamar o canal) e o núcleo confere tudo depois (<see cref="PayoutInput"/>). Exceção do conector, canal sem conector ou layout
/// desconhecido: ilegível (nulo). O conteúdo nunca sai daqui (nem para log).
/// </summary>
public sealed class PayoutFileReader(ConnectorRegistry registry)
{
    public PayoutReportRaw? Read(string channel, ReadOnlyMemory<byte> content)
    {
        if (registry.Find(channel) is not { } connector)
        {
            return null;
        }

        try
        {
            return connector.ParsePayoutFile(content);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>O canal lê o relatório pela API (o job diário) ou só pelo arquivo.</summary>
    public bool ReadsByApi(string channel) => registry.Find(channel) is { } connector && connector.Capabilities.HasFlag(ConnectorCapabilities.PayoutReport);

    /// <summary>O canal tem conector (o envio do arquivo é oferecido; o conector sem leitor recusa como ilegível).</summary>
    public bool AcceptsFile(string channel) => registry.Find(channel) is not null;

    /// <summary>Nome do canal para a tela ("baixe de novo no {canal}", MKT-01h CA 20).</summary>
    public string? ChannelName(string channel) => registry.Find(channel)?.DisplayName;

    /// <summary>A página do canal onde o relatório é baixado (MKT-01h CA 20): só <c>https</c>, porta padrão e sem usuário; senão, nada (a tela não mostra o link).</summary>
    public string? ReportPageUrl(string channel) =>
        registry.Find(channel)?.PayoutReportPageUrl is { IsAbsoluteUri: true } uri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
            ? uri.AbsoluteUri
            : null;
}
