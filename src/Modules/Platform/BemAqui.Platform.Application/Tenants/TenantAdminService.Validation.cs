using System.Net.Mail;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Tenants;

public sealed partial class TenantAdminService
{
    [GeneratedRegex("^[a-z][a-z0-9-]{1,29}[a-z0-9]$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?[.])+[a-z][a-z0-9-]*$")]
    private static partial Regex HostPattern();

    /// <summary>
    /// Validação do formulário "Provisionar tenant" com erro por campo (FND-03b CA 3): chave e host únicos e válidos,
    /// CNPJ com dígito verificador e e-mail do proprietário. O serviço da FND-03a valida de novo ao rodar.
    /// </summary>
    public async Task<Error?> ValidateNewAsync(ProvisionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fields = new Dictionary<string, string[]>();
        var key = request.Key?.Trim() ?? string.Empty;
        var sandbox = sandboxOptions.Value;
        // INT-12a CA 5: o host da empresa de teste é montado no servidor; informar um é recusado.
        if (request.Sandbox && !string.IsNullOrWhiteSpace(request.Host))
        {
            fields["host"] = ["O endereço da empresa de teste é fixo e montado pelo sistema."];
        }

        var host = request.Sandbox ? sandbox.HostFor(key)
            : string.IsNullOrWhiteSpace(request.Host) ? string.Empty : TenantDomain.Normalize(request.Host);

        if (!KeyPattern().IsMatch(key))
        {
            fields["key"] = ["Use de 3 a 31 letras minúsculas, números ou hífen, começando por letra."];
        }
        else if (key.StartsWith(SandboxOptions.KeyPrefix, StringComparison.Ordinal) != request.Sandbox)
        {
            fields["key"] = [request.Sandbox ? "A chave da empresa de teste começa por " + SandboxOptions.KeyPrefix + "." : "A chave " + SandboxOptions.KeyPrefix + "… é reservada à empresa de teste."];
        }
        else if (DemoTenants.IsReservedKey(key))
        {
            // Revisão de segurança do #483 (B3): os prefixos demo-, lab- e modelo- são dos ambientes de demonstração, criados só pelo CLI.
            fields["key"] = ["As chaves demo-…, lab-… e modelo-… são reservadas aos ambientes de demonstração."];
        }
        else if (await db.Tenants.AnyAsync(t => t.Key == key, cancellationToken))
        {
            fields["key"] = ["Já existe um tenant com essa chave."];
        }

        if (fields.ContainsKey("host"))
        {
            // já recusado acima (host informado com empresa de teste)
        }
        else if (request.Sandbox && host.Length == 0)
        {
            fields["host"] = ["O sufixo do endereço das empresas de teste não está configurado."];
        }
        else if (!request.Sandbox && sandbox.IsReservedHost(host))
        {
            fields["host"] = [ProvisioningService.ReservedHostMessage];
        }
        else if (demoOptions?.Value.IsReservedHost(host) == true)
        {
            fields["host"] = ["Esse endereço é reservado aos ambientes de demonstração."];
        }
        else if (!HostPattern().IsMatch(host))
        {
            fields["host"] = ["Informe um endereço válido, como empresa.bemaquiapp.com.br."];
        }
        else if (await db.TenantDomains.AnyAsync(d => d.Host == host, cancellationToken))
        {
            fields["host"] = ["Esse endereço já está em uso por outro tenant."];
        }

        if (string.IsNullOrWhiteSpace(request.LegalName))
        {
            fields["legalName"] = ["Informe a razão social."];
        }

        if (request.Sandbox && !string.IsNullOrWhiteSpace(request.Document))
        {
            fields["document"] = ["Empresa de teste não tem CNPJ."];
        }
        else if (!string.IsNullOrWhiteSpace(request.Document) && !BrazilianDocuments.IsValidCnpj(request.Document))
        {
            fields["document"] = ["CNPJ inválido. Confira os dígitos."];
        }

        if (string.IsNullOrWhiteSpace(request.OwnerEmail) || !MailAddress.TryCreate(request.OwnerEmail.Trim(), out _))
        {
            fields["ownerEmail"] = ["Informe um e-mail válido para o proprietário."];
        }

        // PERF-02 CA 1: a tela manda ao menos um perfil; sem o campo (cliente antigo) vale Fábrica, como antes.
        if (request.Sandbox)
        {
            // P9: plano e perfil fixos; o que vier no pedido é ignorado.
        }
        else if (request.Profiles is { Count: 0 })
        {
            fields["profiles"] = ["Escolha ao menos um perfil."];
        }
        else if (request.Profiles?.Any(p => p.Code is null || !BemAqui.BuildingBlocks.Modules.BusinessProfileCatalog.IsKnown(p.Code, p.Segment)) == true)
        {
            fields["profiles"] = ["Perfil de negócio ou segmento desconhecido."];
        }

        return fields.Count == 0 ? null : Error.Validation(Error.Codes.Validation, "Confira os campos destacados.", fields);
    }
}
