using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Webhooks;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>
/// ATD-99 CA 2 (lado ERP): o assinador e o envio dos avisos de saída produzem exatamente os vetores compartilhados com o Conecta
/// (<c>docs/integracoes/vetores-assinatura-avisos-v1.json</c>, a mesma cópia em <c>bemaqui-atende-api/tests/BemAquiAtende.Tests/Contrato</c>). O hash fixo
/// abaixo é o mesmo do teste do Conecta: mudar o arquivo de um lado sem o outro derruba um dos dois. Segredos só de teste.
/// </summary>
public class OutboundWebhookContractVectorsTests
{
    /// <summary>SHA-256 do arquivo de vetores (quebras de linha normalizadas para LF). Igual ao <c>VectorsSha256</c> do teste do Conecta.</summary>
    private const string VectorsSha256 = "4450f561964bb24baa54c0c677a16c7eff9df2b94dbf988640830fc021b33408";

    private static string VectorsPath([System.Runtime.CompilerServices.CallerFilePath] string here = "")
    {
        var root = Path.GetDirectoryName(here)!;
        while (!File.Exists(Path.Combine(root, "BemAquiEmpresas.slnx")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        return Path.Combine(root, "docs", "integracoes", "vetores-assinatura-avisos-v1.json");
    }

    private static string ReadNormalized() => File.ReadAllText(VectorsPath()).Replace("\r\n", "\n", StringComparison.Ordinal);

    private sealed record Vector(string Name, string Secret, string? PreviousSecret, long Timestamp, string EventType, Guid? ConnectionId, string Environment, string Body,
        Dictionary<string, string> Headers);

    private static List<Vector> Load()
    {
        using var doc = JsonDocument.Parse(ReadNormalized());
        return doc.RootElement.GetProperty("vectors").EnumerateArray().Select(v => new Vector(
            v.GetProperty("name").GetString()!,
            v.GetProperty("secret").GetString()!,
            v.GetProperty("previous_secret").GetString(),
            v.GetProperty("timestamp").GetInt64(),
            v.GetProperty("event_type").GetString()!,
            v.GetProperty("connection_id").GetString() is { } c ? Guid.Parse(c) : null,
            v.GetProperty("environment").GetString()!,
            v.GetProperty("body").GetString()!,
            v.GetProperty("expected_headers").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.OrdinalIgnoreCase))).ToList();
    }

    [Fact]
    public void Hash_do_arquivo_de_vetores_e_o_mesmo_do_Conecta()
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ReadNormalized())));
        hash.Should().Be(VectorsSha256, "o arquivo de vetores mudou: copie-o para bemaqui-atende-api/tests/BemAquiAtende.Tests/Contrato e atualize o hash nos dois testes");
    }

    [Fact]
    public void Assinador_produz_exatamente_os_vetores()
    {
        var vectors = Load();
        vectors.Should().HaveCountGreaterThanOrEqualTo(4);
        foreach (var v in vectors)
        {
            var body = Encoding.UTF8.GetBytes(v.Body);
            OutboundWebhookSigner.Header(v.Secret, v.PreviousSecret, v.Timestamp, body).Should().Be(v.Headers[OutboundWebhookSigner.SignatureHeader], v.Name);
            OutboundWebhookSigner.Sign(v.Secret, v.Timestamp, body).Should().StartWith("v1=").And.HaveLength(67, v.Name);
        }
    }

    [Fact]
    public async Task Envio_leva_os_cabecalhos_e_o_corpo_dos_vetores()
    {
        foreach (var v in Load())
        {
            var handler = new CaptureHandler();
            var evt = new OutboundEvent { Type = v.EventType, Resource = "/api/v1/integration/connection" };
            var body = Encoding.UTF8.GetBytes(v.Body);

            var result = await OutboundWebhookDeliveryJob.PostAsync(new FakeFactory(handler), "https://parceiro.test/avisos", evt, body, v.Secret, v.PreviousSecret, v.Timestamp,
                CancellationToken.None, v.ConnectionId, sandbox: v.Environment == OutboundWebhookSigner.EnvironmentTest);

            result.Success.Should().BeTrue(v.Name);
            handler.Body.Should().Equal(body, v.Name + ": o corpo sai como está, byte a byte");
            foreach (var (name, expected) in v.Headers)
            {
                handler.Headers.Should().ContainKey(name, v.Name);
                handler.Headers[name].Should().Be(expected, v.Name + " / " + name);
            }

            handler.Headers[OutboundWebhookSigner.EventIdHeader].Should().Be(evt.Id.ToString(), "o id do aviso varia e fica fora dos vetores");
            var extra = handler.Headers.Keys.Where(k => k.StartsWith("BemAqui-", StringComparison.OrdinalIgnoreCase)).Except(v.Headers.Keys, StringComparer.OrdinalIgnoreCase)
                .Except([OutboundWebhookSigner.EventIdHeader], StringComparer.OrdinalIgnoreCase);
            extra.Should().BeEmpty(v.Name + ": nenhum cabeçalho BemAqui-* fora do contrato");
            if (v.ConnectionId is null)
            {
                handler.Headers.Should().NotContainKey(OutboundWebhookSigner.ConnectionHeader, v.Name);
            }
        }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public byte[] Body { get; private set; } = [];

        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            foreach (var header in request.Headers)
            {
                Headers[header.Key] = string.Join(" ", header.Value);
            }

            Body = request.Content is { } content ? await content.ReadAsByteArrayAsync(cancellationToken) : [];
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Empty, Encoding.UTF8) };
        }
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
