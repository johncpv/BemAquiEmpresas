using System.Net.Mail;
using BemAqui.BuildingBlocks.Tenancy;

namespace BemAqui.BuildingBlocks.Sandbox;

/// <summary>
/// Documentos sintéticos do ambiente de teste (INT-12a CA 9, P7b): os CPFs da lista do guia (INT-16) e os CNPJs do pacote de exemplo. A lista de CNPJ é
/// conferida uma vez contra a base pública antes do merge (O3). Nenhum é de pessoa real conhecida: são os números de exemplo usados em documentação.
/// </summary>
public static class SandboxDocuments
{
    /// <summary>CPFs aceitos em empresa de teste: só estes (outro CPF válido responde 422 <c>sandbox_test_document_required</c>).</summary>
    public static IReadOnlyList<string> TestCpfs { get; } = ["12345678909", "11144477735", "52998224725", "98765432100"];

    /// <summary>CNPJ da "Empresa de Teste Ltda" (identidade fictícia do pacote).</summary>
    public const string CompanyCnpj = "11222333000181";

    /// <summary>CNPJs dos clientes de exemplo do pacote.</summary>
    public static IReadOnlyList<string> CustomerCnpjs { get; } = ["12345678000195", "99999999000191"];

    /// <summary>O CPF (só dígitos) está na lista de teste?</summary>
    public static bool IsTestCpf(string? document)
    {
        var digits = new string((document ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        return TestCpfs.Contains(digits, StringComparer.Ordinal);
    }

    /// <summary>
    /// Regra da P7b, pura: em empresa de teste, um CPF válido fora da lista é recusado. Empresa real, documento vazio, CNPJ ou CPF inválido (a validação do
    /// cadastro trata) seguem o caminho normal.
    /// </summary>
    public static bool RefusesCpf(ResolvedTenant? tenant, string? document) =>
        tenant is { IsSandbox: true } && SharedKernel.BrazilianDocuments.IsValidCpf(document) && !IsTestCpf(document);
}

/// <summary>O que a guarda do convite precisa saber do catálogo (CA 14): Proprietário, contatos técnicos dos aplicativos liberados e endereços aprovados.</summary>
public sealed record SandboxInvitePolicy(string OwnerEmail, IReadOnlyList<string> ContactEmails, IReadOnlyList<string> ApprovedAddresses);

/// <summary>Leitura do catálogo para o ambiente de teste. Implementada na Plataforma (o Identity não lê o catálogo).</summary>
public interface ISandboxDirectory
{
    /// <summary>A política de convite da empresa de teste, ou null quando o tenant não é de teste.</summary>
    Task<SandboxInvitePolicy?> InvitePolicyAsync(Guid tenantId, CancellationToken cancellationToken = default);
}

/// <summary>Quem pode receber e-mail de conta numa empresa de teste (CA 14): usuário dela ou convite em aberto. Implementado pelo Identity.</summary>
public interface ISandboxAccountRecipients
{
    Task<bool> IsAccountRecipientAsync(string email, CancellationToken cancellationToken = default);
}

/// <summary>
/// Pacote de dados de exemplo de um módulo dono (CA 8), gravado na etapa <c>SandboxSeed</c> do provisionamento, só em empresa de teste. Sem dado pessoal (CA 9):
/// nenhuma pessoa física, nomes com "Exemplo" ou "Teste", e-mails só em <c>exemplo.invalid</c>, telefone vazio e CNPJ de <see cref="SandboxDocuments"/>.
/// </summary>
public interface ISandboxSeedPackage
{
    /// <summary>Versão do pacote inteiro (todos os módulos sobem juntos).</summary>
    public const int Version = 2; // INT-12b: banco simulado e emissor simulado

    int Order { get; }

    /// <summary>Grava o pacote no escopo do tenant (idempotente) e devolve o resumo para o log da etapa.</summary>
    Task<string> SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atualização da empresa de teste já existente (revisão B1 da INT-12b): roda no <c>migrate</c>, só em empresa de teste, depois dos seeders. Idempotente e sem
    /// desfazer o que o usuário de teste mudou; devolve nulo quando não há nada a fazer. Padrão: nada (o pacote do módulo só vale para a empresa nova).
    /// </summary>
    Task<string?> UpgradeAsync(IServiceProvider services, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

/// <summary>Regras do convite em empresa de teste (CA 14), puras.</summary>
public static class SandboxInviteRules
{
    /// <summary>Domínios de webmail público: com eles, vale só o endereço exato (nunca "qualquer um do domínio"). Defesa extra: a regra já parte do endereço exato.</summary>
    public static readonly IReadOnlySet<string> PublicWebmailDomains = new HashSet<string>(StringComparer.Ordinal)
    {
        "gmail.com", "googlemail.com", "outlook.com", "outlook.com.br", "hotmail.com", "hotmail.com.br", "live.com", "msn.com", "yahoo.com", "yahoo.com.br",
        "icloud.com", "me.com", "uol.com.br", "bol.com.br", "terra.com.br", "ig.com.br", "proton.me", "protonmail.com", "aol.com", "zoho.com", "gmx.com",
        "mail.com", "yandex.com", "globo.com", "r7.com", "zipmail.com.br", "mac.com", "pm.me", "tutanota.com", "gmx.de", "mail.ru",
    };

    /// <summary>
    /// Teto do convite em empresa de teste (revisão de segurança, M2): o padrão é o endereço exato (Proprietário, contato técnico ou aprovado pelo super admin).
    /// O domínio inteiro vale só para o domínio do contato técnico do aplicativo liberado, que é cadastrado pela plataforma, e nunca para webmail. O domínio do
    /// Proprietário não abre o domínio: o e-mail do Proprietário é digitado no pedido da empresa de teste.
    /// </summary>
    public static bool IsAllowed(string? email, SandboxInvitePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var target = Normalize(email);
        if (target is null)
        {
            return false;
        }

        if (policy.ApprovedAddresses.Append(policy.OwnerEmail).Concat(policy.ContactEmails).Any(a => Normalize(a) == target))
        {
            return true;
        }

        var targetDomain = DomainOf(target);
        return !PublicWebmailDomains.Contains(targetDomain)
            && policy.ContactEmails.Select(Normalize).OfType<string>().Any(contact => DomainOf(contact) == targetDomain);
    }

    /// <summary>Endereço em minúsculas e aparado; inválido = null.</summary>
    public static string? Normalize(string? email)
    {
        var value = (email ?? string.Empty).Trim().ToLowerInvariant();
        return value.Length > 0 && MailAddress.TryCreate(value, out var parsed) && parsed.Address == value ? value : null;
    }

    private static string DomainOf(string email) => email[(email.LastIndexOf('@') + 1)..];
}
