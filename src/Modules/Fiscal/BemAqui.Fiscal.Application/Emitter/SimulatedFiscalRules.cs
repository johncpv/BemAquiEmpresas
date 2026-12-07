using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using BemAqui.BuildingBlocks.Pdf;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Time;

namespace BemAqui.Fiscal.Application.Emitter;

/// <summary>Desfecho previsível do emissor simulado pelos centavos do total (INT-12b CA 7, T8).</summary>
public enum SimulatedOutcome
{
    Authorized,
    Rejected,
    Unavailable,
}

/// <summary>
/// Regras puras do emissor simulado da empresa de teste (INT-12b CA 7, I12 e T17): a nota simulada nunca passa por verdadeira. A chave de acesso tem o
/// CNPJ fictício do pacote (<see cref="SandboxDocuments.CompanyCnpj"/>), a série <see cref="Series"/> e o dígito verificador (o último, módulo 11)
/// <b>propositalmente inválido</b>; o protocolo começa com <see cref="ProtocolPrefix"/>; o XML leva <c>&lt;tpAmb&gt;2&lt;/tpAmb&gt;</c>, não tem
/// <c>&lt;Signature&gt;</c> e leva o marcador <see cref="Marker"/> duas vezes: num comentário logo depois da declaração e no <c>obsCont</c> com
/// <c>xCampo="SIMULACAO"</c> (o destinatário sai como o texto padrão da SEFAZ para homologação, sem dado de ninguém).
/// </summary>
public static class SimulatedFiscalRules
{
    public const int Series = 999;

    /// <summary>cUF da chave (SP). A chave não tem campo de ambiente: o que a denuncia é o CNPJ fictício, a série 999 e o dígito inválido.</summary>
    public const string StateCode = "35";

    public const string Marker = "SIMULADO — AMBIENTE DE TESTE";

    public const string ObsField = "SIMULACAO";

    public const string NoFiscalValue = SandboxPdfMark.FiscalText;

    public const string ProtocolPrefix = "SIM";

    public const int RejectionCode = 999;

    public const string RejectionReason = "Rejeição simulada do ambiente de teste: total terminado em ,81.";

    public const string RejectionAction = "No ambiente de teste, total terminado em ,81 sempre é rejeitado. Mude os centavos para emitir.";

    public const string UnavailableMessage = "Emissor simulado indisponível: total terminado em ,82. A nota fica aguardando; mude os centavos para emitir.";

    /// <summary>Texto padrão da SEFAZ para o destinatário de NF-e de homologação.</summary>
    public const string HomologationRecipient = "NF-E EMITIDA EM AMBIENTE DE HOMOLOGACAO - SEM VALOR FISCAL";

    private static readonly XNamespace Nfe = "http://www.portalfiscal.inf.br/nfe";

    /// <summary>,81 rejeita (código 999), ,82 fica indisponível (<c>fiscal_unavailable</c>), o resto é autorizado na hora.</summary>
    public static SimulatedOutcome OutcomeOf(decimal total) => Math.Round(Math.Abs(total) % 1m, 2, MidpointRounding.AwayFromZero) switch
    {
        0.81m => SimulatedOutcome.Rejected,
        0.82m => SimulatedOutcome.Unavailable,
        _ => SimulatedOutcome.Authorized,
    };

    /// <summary>
    /// Total da NF-e pelo pedido (vNF), quando a nota local não é achada pela chave de idempotência: itens que compõem o total, menos desconto, mais
    /// frete, seguro, outras despesas, IPI e ST.
    /// </summary>
    public static decimal NoteTotal(NfeIssueRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Math.Round(request.Items.Where(i => i.ComposesTotal)
            .Sum(i => i.Total - i.Discount + i.Freight + i.Insurance + i.OtherCosts + (i.Taxes.Ipi?.Amount ?? 0m) + (i.Taxes.Icms.StAmount ?? 0m)), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Chave de 44 dígitos: cUF, AAMM (dia de São Paulo), CNPJ fictício, modelo 55, série 999, número, tpEmis 1, cNF (8 dígitos tirados da semente) e o
    /// dígito verificador <b>errado de propósito</b> (o certo + 1, módulo 10).
    /// </summary>
    public static string AccessKey(DateTimeOffset issuedAt, long number, string seed)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(number);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(number, 999_999_999L);
        var body = StateCode + BusinessTime.ToBusiness(issuedAt).ToString("yyMM", CultureInfo.InvariantCulture) + SandboxDocuments.CompanyCnpj + "55"
            + Series.ToString("000", CultureInfo.InvariantCulture) + number.ToString("000000000", CultureInfo.InvariantCulture) + "1" + RandomCode(seed);
        return body + ((CheckDigit(body) + 1) % 10).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>O dígito certo da chave (módulo 11, pesos 2 a 9 da direita para a esquerda; resto 0 ou 1 dá 0), para errar de propósito.</summary>
    public static int CheckDigit(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var sum = 0;
        var weight = 2;
        for (var i = body.Length - 1; i >= 0; i--)
        {
            sum += (body[i] - '0') * weight;
            weight = weight == 9 ? 2 : weight + 1;
        }

        var rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }

    /// <summary>Protocolo <c>SIM</c> + 15 dígitos (o real tem 15 dígitos, sem letra): tipo (1 autorização, 2 evento, 3 inutilização), cUF, ano e número.</summary>
    public static string Protocol(int kind, DateTimeOffset at, long number) =>
        ProtocolPrefix + kind.ToString("0", CultureInfo.InvariantCulture) + StateCode + BusinessTime.ToBusiness(at).ToString("yy", CultureInfo.InvariantCulture)
        + (number % 10_000_000_000L).ToString("0000000000", CultureInfo.InvariantCulture);

    /// <summary>Código de verificação da NFS-e simulada.</summary>
    public static string VerificationCode(string seed) => ProtocolPrefix + Convert.ToHexString(Hash(seed))[..8];

    /// <summary>Id do documento "no emissor": fixo por empresa e chave de idempotência, para o reenvio com a mesma chave devolver o mesmo documento.</summary>
    public static Guid DocumentId(Guid tenantId, string idempotencyKey) => new(Hash("simulado|" + tenantId.ToString("N") + "|" + idempotencyKey).AsSpan(0, 16));

    /// <summary>A nota local da chave de idempotência (<c>nfe-{id}-{tentativa}</c> ou <c>nfse-{id}-{tentativa}</c>).</summary>
    public static Guid? InvoiceIdOf(string idempotencyKey)
    {
        var parts = (idempotencyKey ?? string.Empty).Split('-', 2);
        if (parts.Length != 2 || parts[1].Length < 38)
        {
            return null;
        }

        return Guid.TryParseExact(parts[1][..36], "D", out var id) ? id : null;
    }

    /// <summary>XML da NF-e simulada (<c>nfeProc</c>): <c>tpAmb</c> 2, sem assinatura, com o marcador no comentário e no <c>obsCont</c>.</summary>
    public static byte[] NfeXml(string accessKey, long number, string? nature, decimal total, DateTimeOffset issuedAt, string? protocol, DateTimeOffset? authorizedAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessKey);
        var at = BusinessTime.ToBusiness(issuedAt).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        var infNfe = new XElement(Nfe + "infNFe", new XAttribute("Id", "NFe" + accessKey), new XAttribute("versao", "4.00"),
            new XElement(Nfe + "ide",
                new XElement(Nfe + "cUF", StateCode),
                new XElement(Nfe + "cNF", accessKey.Substring(35, 8)),
                new XElement(Nfe + "natOp", string.IsNullOrWhiteSpace(nature) ? "VENDA" : nature),
                new XElement(Nfe + "mod", "55"),
                new XElement(Nfe + "serie", Series.ToString(CultureInfo.InvariantCulture)),
                new XElement(Nfe + "nNF", number.ToString(CultureInfo.InvariantCulture)),
                new XElement(Nfe + "dhEmi", at),
                new XElement(Nfe + "tpNF", "1"),
                new XElement(Nfe + "tpEmis", "1"),
                new XElement(Nfe + "cDV", accessKey[^1..]),
                new XElement(Nfe + "tpAmb", "2"),
                new XElement(Nfe + "finNFe", "1")),
            new XElement(Nfe + "emit", new XElement(Nfe + "CNPJ", SandboxDocuments.CompanyCnpj), new XElement(Nfe + "xNome", Marker)),
            new XElement(Nfe + "dest", new XElement(Nfe + "xNome", HomologationRecipient)),
            new XElement(Nfe + "total", new XElement(Nfe + "ICMSTot", new XElement(Nfe + "vNF", Money(total)))),
            new XElement(Nfe + "infAdic",
                new XElement(Nfe + "infCpl", NoFiscalValue),
                new XElement(Nfe + "obsCont", new XAttribute("xCampo", ObsField), new XElement(Nfe + "xTexto", Marker))));
        var root = new XElement(Nfe + "nfeProc", new XAttribute("versao", "4.00"), new XElement(Nfe + "NFe", infNfe));
        if (protocol is not null)
        {
            root.Add(new XElement(Nfe + "protNFe", new XAttribute("versao", "4.00"),
                new XElement(Nfe + "infProt",
                    new XElement(Nfe + "tpAmb", "2"),
                    new XElement(Nfe + "chNFe", accessKey),
                    new XElement(Nfe + "dhRecbto", BusinessTime.ToBusiness(authorizedAt ?? issuedAt).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)),
                    new XElement(Nfe + "nProt", protocol),
                    new XElement(Nfe + "cStat", "100"),
                    new XElement(Nfe + "xMotivo", "Autorizado o uso da NF-e (" + Marker + ")"))));
        }

        return Write(root);
    }

    /// <summary>XML do evento simulado (<c>procEventoNFe</c>): <c>tpAmb</c> 2, sem assinatura, com o marcador.</summary>
    public static byte[] EventXml(string accessKey, NfeEventType type, string? protocol, DateTimeOffset registeredAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessKey);
        var code = type switch
        {
            NfeEventType.Cancellation => "110111",
            NfeEventType.CorrectionLetter => "110110",
            _ => "000000",
        };
        var root = new XElement(Nfe + "procEventoNFe", new XAttribute("versao", "1.00"),
            new XElement(Nfe + "evento", new XAttribute("versao", "1.00"),
                new XElement(Nfe + "infEvento",
                    new XElement(Nfe + "tpAmb", "2"),
                    new XElement(Nfe + "CNPJ", SandboxDocuments.CompanyCnpj),
                    new XElement(Nfe + "chNFe", accessKey),
                    new XElement(Nfe + "tpEvento", code),
                    new XElement(Nfe + "detEvento", new XElement(Nfe + "descEvento", Marker)))),
            new XElement(Nfe + "retEvento", new XAttribute("versao", "1.00"),
                new XElement(Nfe + "infEvento",
                    new XElement(Nfe + "tpAmb", "2"),
                    new XElement(Nfe + "cStat", "135"),
                    new XElement(Nfe + "xMotivo", "Evento registrado (" + Marker + ")"),
                    new XElement(Nfe + "chNFe", accessKey),
                    new XElement(Nfe + "dhRegEvento", BusinessTime.ToBusiness(registeredAt).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)),
                    new XElement(Nfe + "nProt", protocol ?? string.Empty))));
        return Write(root);
    }

    /// <summary>XML da NFS-e simulada: ambiente 2 (homologação), sem assinatura, com o marcador.</summary>
    public static byte[] NfseXml(long number, string verificationCode, decimal servicesAmount, DateTimeOffset issuedAt)
    {
        var root = new XElement("NFSeSimulada",
            new XElement("tpAmb", "2"),
            new XElement("Numero", number.ToString(CultureInfo.InvariantCulture)),
            new XElement("CodigoVerificacao", verificationCode),
            new XElement("DataEmissao", BusinessTime.ToBusiness(issuedAt).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture)),
            new XElement("Prestador", new XElement("CNPJ", SandboxDocuments.CompanyCnpj)),
            new XElement("ValorServicos", Money(servicesAmount)),
            new XElement("Observacao", Marker + ". " + NoFiscalValue + "."));
        return Write(root);
    }

    private static byte[] Write(XElement root)
    {
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", null), new XComment(" " + Marker + ". " + NoFiscalValue + ". Não foi à SEFAZ nem à prefeitura. "), root);
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string RandomCode(string seed) => (BitConverter.ToUInt32(Hash(seed), 0) % 100_000_000u).ToString("00000000", CultureInfo.InvariantCulture);

    private static byte[] Hash(string seed) => SHA256.HashData(Encoding.UTF8.GetBytes(seed ?? string.Empty));
}
