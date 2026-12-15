using System.Globalization;
using System.Xml;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application.Incoming;

/// <summary>Os motivos da recusa do XML da nota emitida por fora (MKT-00p3 CA 18): nenhum repete o conteúdo do arquivo.</summary>
public static class OutsideInvoiceRules
{
    public const string SizeMessage = "O arquivo precisa ter até 2 MB e não pode estar vazio.";
    public const string InvalidMessage = IncomingInvoiceRules.InvalidXmlMessage;
    public const string SchemaMessage = "Este arquivo não é um XML de NF-e válido: não segue o leiaute oficial da NF-e 4.00.";
    public const string NoProtocolMessage = "Este XML não tem o protocolo de autorização da SEFAZ. Envie o XML da nota autorizada (com o protocolo).";
    public const string NotAuthorizedMessage = "A nota deste XML não está autorizada pela SEFAZ.";
    public const string KeyMessage = "A chave de acesso da nota não é válida ou não é a do protocolo de autorização.";
    public const string ModelMessage = "Só a NF-e (modelo 55) é aceita aqui.";
    public const string HomologationMessage = "Esta nota é de homologação (sem valor fiscal) e não é enviada ao canal.";
    public const string IssuerMessage = "A nota não foi emitida pelo CNPJ desta empresa.";
    public const string SystemKeyMessage = "Esta chave já é de uma nota registrada no Fiscal desta empresa: ela segue pelo pedido dela.";

    /// <summary>Protocolo autorizado: 100 (autorizado o uso) e 150 (autorizado fora de prazo).</summary>
    public static readonly IReadOnlySet<int> AuthorizedStatuses = new HashSet<int> { 100, 150 };

    public static Error Refused(string code, string message) =>
        Error.Validation(code, message, new Dictionary<string, string[]> { ["file"] = [message] });
}

/// <summary>
/// <see cref="IOutsideInvoiceReader"/>: a mesma conferência segura do XML da nota de entrada (leitor sem DTD, esquema embutido, assinatura e cadeia ICP-Brasil sem
/// rede), com as regras da nota de <b>saída</b> da própria empresa: o emitente é o CNPJ do tenant e o protocolo pode ser 100 ou 150. Só lê.
/// </summary>
public sealed class OutsideInvoiceReader(IFiscalDb db, ITenantContext tenant, ITenantProfile catalog, INfeTrustAnchors anchors) : IOutsideInvoiceReader
{
    public async Task<Result<OutsideInvoiceRead>> ReadAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var company = tenant.Tenant is { } current ? await catalog.DocumentAsync(current.Id, cancellationToken) : null;
        var read = OutsideNfeValidator.Validate(content, anchors, company);
        if (read.IsFailure)
        {
            return read;
        }

        if (await db.OutgoingInvoices.AsNoTracking().AnyAsync(i => i.AccessKey == read.Value.AccessKey, cancellationToken))
        {
            return OutsideInvoiceRules.Refused("external_invoice_system_key", OutsideInvoiceRules.SystemKeyMessage);
        }

        return read;
    }
}

/// <summary>
/// A conferência do XML da nota de saída emitida por fora (MKT-00p3 CA 18), sem banco: leitor seguro, protocolo, esquema, protocolo autorizado (100 ou 150) com a
/// mesma chave, dígito da chave, modelo 55, produção, emitente (na nota e na chave) igual ao CNPJ da empresa e a assinatura com a cadeia ICP-Brasil.
/// </summary>
public static class OutsideNfeValidator
{
    public static Result<OutsideInvoiceRead> Validate(byte[] content, INfeTrustAnchors anchors, string? company)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(anchors);
        if (content.Length == 0 || content.Length > IOutsideInvoiceReader.MaxBytes)
        {
            return OutsideInvoiceRules.Refused("external_invoice_size", OutsideInvoiceRules.SizeMessage);
        }

        var loaded = NfeXmlReader.Load(content);
        if (loaded.IsFailure)
        {
            return OutsideInvoiceRules.Refused("external_invoice_invalid", OutsideInvoiceRules.InvalidMessage);
        }

        var document = loaded.Value;
        var root = document.DocumentElement;
        if (root is null || root.NamespaceURI != NfeXmlReader.NfeNamespace || root.LocalName is not ("nfeProc" or "NFe"))
        {
            return OutsideInvoiceRules.Refused("external_invoice_invalid", OutsideInvoiceRules.InvalidMessage);
        }

        if (root.LocalName == "NFe" || !root.ChildNodes.OfType<XmlElement>().Any(e => e.LocalName == "protNFe" && e.NamespaceURI == NfeXmlReader.NfeNamespace))
        {
            return OutsideInvoiceRules.Refused("external_invoice_no_protocol", OutsideInvoiceRules.NoProtocolMessage);
        }

        if (NfeSchema.Validate(document).Count > 0)
        {
            return OutsideInvoiceRules.Refused("external_invoice_schema", OutsideInvoiceRules.SchemaMessage);
        }

        ParsedNfe nfe;
        string? recipient;
        IReadOnlyList<InvoiceTaxAmount> taxes;
        try
        {
            var parsed = NfeXmlParser.Parse(document);
            if (parsed.IsFailure)
            {
                return OutsideInvoiceRules.Refused("external_invoice_invalid", OutsideInvoiceRules.InvalidMessage);
            }

            nfe = parsed.Value;
            (recipient, taxes) = ReadOutgoingFields(document);
        }
        catch (Exception e) when (e is FormatException or OverflowException or System.Xml.XPath.XPathException)
        {
            return OutsideInvoiceRules.Refused("external_invoice_invalid", OutsideInvoiceRules.InvalidMessage);
        }

        if (nfe.ProtocolStatus is not { } status || !OutsideInvoiceRules.AuthorizedStatuses.Contains(status) || nfe.Protocol is not { Length: > 0 })
        {
            return OutsideInvoiceRules.Refused("external_invoice_not_authorized", OutsideInvoiceRules.NotAuthorizedMessage);
        }

        if (!IncomingInvoiceRules.IsValidAccessKey(nfe.AccessKey) || !string.Equals(nfe.ProtocolKey, nfe.AccessKey, StringComparison.Ordinal))
        {
            return OutsideInvoiceRules.Refused("external_invoice_key", OutsideInvoiceRules.KeyMessage);
        }

        if (nfe.Model != 55)
        {
            return OutsideInvoiceRules.Refused("external_invoice_model", OutsideInvoiceRules.ModelMessage);
        }

        if (nfe.Environment != 1 || nfe.ProtocolEnvironment != 1)
        {
            return OutsideInvoiceRules.Refused("external_invoice_homologation", OutsideInvoiceRules.HomologationMessage);
        }

        // O emitente na nota e o CNPJ que a chave carrega (posições 7 a 20) têm de ser o da empresa.
        if (company is null || !string.Equals(nfe.IssuerCnpj, company, StringComparison.Ordinal) || !string.Equals(nfe.AccessKey.Substring(6, 14), company, StringComparison.Ordinal))
        {
            return OutsideInvoiceRules.Refused("external_invoice_issuer", OutsideInvoiceRules.IssuerMessage);
        }

        var signer = NfeSignatureValidator.Validate(document, anchors, nfe.IssuedAt);
        if (signer.IsFailure)
        {
            // Os motivos da assinatura são fixos (nunca o conteúdo); só o código ganha o prefixo desta leitura.
            return OutsideInvoiceRules.Refused("external_invoice_signature", signer.Error!.Message);
        }

        return new OutsideInvoiceRead(nfe.AccessKey, nfe.Series, nfe.Number, nfe.IssuedAt, recipient, nfe.Totals.Total, taxes, nfe.Items.Sum(i => i.Quantity), nfe.Items.Count);
    }

    /// <summary>O documento do destinatário (CPF ou CNPJ) e os tributos dos totais da nota (com o DIFAL da UF de destino, quando houver).</summary>
    private static (string? Recipient, IReadOnlyList<InvoiceTaxAmount> Taxes) ReadOutgoingFields(XmlDocument document)
    {
        var ns = new XmlNamespaceManager(document.NameTable);
        ns.AddNamespace("n", NfeXmlReader.NfeNamespace);
        var inf = document.SelectSingleNode("/n:nfeProc/n:NFe/n:infNFe", ns);
        string? Text(string path) => inf?.SelectSingleNode(path, ns)?.InnerText is { } t && t.Trim().Length > 0 ? t.Trim() : null;
        decimal Dec(string path) => Text(path) is { } t ? decimal.Parse(t, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0m;

        var recipient = Text("n:dest/n:CNPJ") ?? Text("n:dest/n:CPF");
        var difal = Dec("n:total/n:ICMSTot/n:vICMSUFDest") + Dec("n:total/n:ICMSTot/n:vFCPUFDest");
        var taxes = new List<InvoiceTaxAmount>
        {
            new(TaxCodes.Icms, Dec("n:total/n:ICMSTot/n:vICMS"), false),
            new(TaxCodes.IcmsSt, Dec("n:total/n:ICMSTot/n:vST"), false),
            new(TaxCodes.Fcp, Dec("n:total/n:ICMSTot/n:vFCP"), false),
            new(TaxCodes.Difal, difal, false),
            new(TaxCodes.Ipi, Dec("n:total/n:ICMSTot/n:vIPI"), false),
            new(TaxCodes.Pis, Dec("n:total/n:ICMSTot/n:vPIS"), false),
            new(TaxCodes.Cofins, Dec("n:total/n:ICMSTot/n:vCOFINS"), false),
        };
        return (recipient, taxes.Where(t => t.Amount != 0m).ToList());
    }
}
