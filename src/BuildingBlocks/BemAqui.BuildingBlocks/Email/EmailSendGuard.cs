using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.BuildingBlocks.Email;

/// <summary>
/// Guarda de envio por template (FIN-09 CA 5): o <see cref="SendEmailJob"/> chama, logo antes de enviar, as guardas registradas para o
/// template do e-mail. Uma guarda que devolve um motivo marca o e-mail <see cref="EmailStatus.Skipped"/> com ele e nada sai. Templates sem
/// guarda não mudam. Registre com <c>TryAddEnumerable(ServiceDescriptor.Scoped&lt;IEmailSendGuard, ...&gt;())</c>.
/// </summary>
public interface IEmailSendGuard
{
    /// <summary>Guarda de todos os modelos (INT-12a CA 14): o <see cref="Template"/> com este valor confere todo e-mail.</summary>
    public const string AllTemplates = "*";

    /// <summary>Template que esta guarda confere (ex.: <c>collection-reminder</c>), ou <see cref="AllTemplates"/>.</summary>
    string Template { get; }

    /// <summary>Null: pode enviar. Texto: o motivo (PT-BR, sem dado pessoal) de o e-mail não sair.</summary>
    Task<string?> SkipReasonAsync(EmailLog log, CancellationToken cancellationToken);
}

/// <summary>
/// Guarda do ambiente de teste (INT-12a CA 14), para todos os modelos: numa empresa de teste sai só o e-mail de conta (lista fechada) cujo destinatário é
/// usuário da empresa ou convite em aberto (conferido pelo Identity, <see cref="ISandboxAccountRecipients"/>), sem cópia. Em empresa real não faz nada; sem
/// tenant resolvido, recusa (falha fechada). Liberado, devolve a prova (<see cref="SandboxEmailClearance"/>) que o transporte confere: o transporte não confia
/// numa marca booleana (revisão de segurança, M6).
/// </summary>
public sealed class SandboxEmailGuard(ITenantContext tenant, IServiceProvider services) : IEmailSendGuard
{
    /// <summary>Modelos de conta: convite, recuperação de senha e aviso de bloqueio da conta. Lista fechada em código.</summary>
    public static readonly IReadOnlySet<string> AccountTemplates = new HashSet<string>(StringComparer.Ordinal) { "invite", "password-reset", "account-locked" };

    /// <summary>
    /// Chaves do modelo que um e-mail de empresa de teste pode levar, por modelo (revisão de segurança, I1): só o que o servidor monta (link e datas). Nenhum
    /// texto digitado (nome do convidado, nome de quem convida, nome da empresa) entra no corpo ou no assunto.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> SandboxModelKeys = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        ["invite"] = new HashSet<string>(StringComparer.Ordinal) { "link", "expires_at" },
        ["password-reset"] = new HashSet<string>(StringComparer.Ordinal) { "link", "expires_at" },
        ["account-locked"] = new HashSet<string>(StringComparer.Ordinal) { "link", "locked_until" },
    };

    /// <summary>Nome da empresa nos e-mails de empresa de teste (texto fixo, CA 14).</summary>
    public const string SandboxTenantName = "uma empresa de teste do BemAqui";

    public string Template => IEmailSendGuard.AllTemplates;

    public async Task<string?> SkipReasonAsync(EmailLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(log);
        var resolved = SandboxEffects.Of(tenant);
        if (SandboxEffects.IsLive(resolved))
        {
            return null;
        }

        if (resolved is { IsDemo: true })
        {
            return Demo.DemoErrors.EmailSkippedReason; // DEMO-02 CA 8: em demonstração, nada chega ao destinatário (conta ou negócio)
        }

        return await ClearAsync(log, cancellationToken) is null ? SandboxErrors.EmailSkippedReason : null;
    }

    /// <summary>A prova de que este e-mail de empresa de teste pode sair, ou null (não sai). Em empresa real, sempre null: lá a prova não é pedida.</summary>
    public async Task<SandboxEmailClearance?> ClearAsync(EmailLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (SandboxEffects.Of(tenant) is not { IsSandbox: true } sandbox || !AccountTemplates.Contains(log.Template) || !string.IsNullOrEmpty(log.Cc)
            || log.AttachmentIds.Length > 0 || services.GetService<ISandboxAccountRecipients>() is not { } recipients
            || !await recipients.IsAccountRecipientAsync(log.To, cancellationToken))
        {
            return null;
        }

        return SandboxEmailClearance.Issue(sandbox.Tenant.Id, log.To, log.Template);
    }

    /// <summary>
    /// Modelo do e-mail de empresa de teste (I1): só as chaves da lista fechada do modelo, só valores de texto, e o nome da empresa fixo. O resto do modelo
    /// gravado é descartado.
    /// </summary>
    public static Dictionary<string, object?> SandboxModel(string template, IReadOnlyDictionary<string, object?> model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var result = new Dictionary<string, object?>(StringComparer.Ordinal) { ["tenant_name"] = SandboxTenantName };
        if (SandboxModelKeys.TryGetValue(template ?? string.Empty, out var keys))
        {
            foreach (var key in keys)
            {
                if (model.TryGetValue(key, out var value) && value is string text)
                {
                    result[key] = text;
                }
            }
        }

        return result;
    }
}

/// <summary>
/// Prova de que um e-mail de empresa de teste passou pela <see cref="SandboxEmailGuard"/> (M6): emitida só por ela, selada com HMAC de uma chave aleatória do
/// processo e presa ao tenant, ao destinatário e ao modelo. O <see cref="SmtpEmailTransport"/> confere o selo e que o e-mail continua sem cópia e sem anexo.
/// </summary>
public sealed class SandboxEmailClearance
{
    private static readonly byte[] ProcessKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    private readonly byte[] seal;

    private SandboxEmailClearance(Guid tenantId, string to, string template)
    {
        TenantId = tenantId;
        To = to;
        Template = template;
        seal = Seal(tenantId, to, template);
    }

    public Guid TenantId { get; }

    public string To { get; }

    public string Template { get; }

    internal static SandboxEmailClearance Issue(Guid tenantId, string to, string template) => new(tenantId, Normalize(to), template);

    /// <summary>A prova vale para este e-mail? Mesmo tenant, mesmo destinatário, modelo de conta, sem cópia, sem anexo e selo íntegro.</summary>
    public bool Covers(OutgoingEmail email, Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(email);
        return TenantId == tenantId && email.TenantId == tenantId && string.Equals(Normalize(email.To), To, StringComparison.Ordinal) && email.Cc.Count == 0
            && email.Attachments.Count == 0 && SandboxEmailGuard.AccountTemplates.Contains(Template)
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(seal, Seal(TenantId, To, Template));
    }

    private static string Normalize(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    private static byte[] Seal(Guid tenantId, string to, string template) =>
        System.Security.Cryptography.HMACSHA256.HashData(ProcessKey, System.Text.Encoding.UTF8.GetBytes(tenantId.ToString("N") + "\n" + to + "\n" + template));
}
